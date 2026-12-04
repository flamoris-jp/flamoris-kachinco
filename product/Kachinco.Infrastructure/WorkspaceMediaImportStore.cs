using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Flamoris.Mcp.Core;
using Kachinco.Core;

namespace Kachinco.Infrastructure;

// Preparation owns no session. Only Finish (inside CommitAsync) may Execute.
// Never copies, renames, deletes, acknowledges or changes permissions on media.
public sealed class WorkspaceMediaImportStore : IDisposable
{
    public const long MaximumFileBytes = 10L * 1024 * 1024 * 1024;
    private const int MaximumJobs = 4096;
    private const long MaximumJournalBytes = 64L * 1024 * 1024;
    private readonly object gate = new();
    private readonly string root, projectDirectory, journalPath;
    private readonly string? relativePrefix;
    private readonly IMediaProbe probe;
    private readonly Action verifyWorkspace;
    private readonly TimeProvider clock;
    private readonly Dictionary<Guid, Job> jobs = [];
    private static readonly SemaphoreSlim HashLane = new(1);
    private readonly CancellationTokenSource lifetime = new();
    private readonly ITimer sweep;
    private FileStream? journal;
    private bool loaded, disposed, storageFault;
    private long sequence;
    private sealed class Job(Record value)
    {
        public Record Value = value;
        public WorkspaceMediaSource? Source;
        public MediaProbeInfo? Info;
        public CancellationTokenSource? Cancellation;
        public Task? Worker;
        public long BytesHashed;
    }
    // Small host receipt, never serialized into a Project or treated as authority.
    public sealed record Record(Guid JobId, string RelativeName, long SizeBytes, string Sha256,
        Guid ProjectId, string DocumentToken, string State, DateTimeOffset Updated,
        string? ReadyVersion = null, string? SourceFingerprint = null, string? Revision = null, string? Error = null, MediaProbeInfo? Media = null, string Checkpoint = "unconfirmed", string? SavedRevision = null);
    private sealed record JournalLine(int Version, long Sequence, string Payload, string Sha256);
    public sealed record Prepared(Guid JobId, string ReadyVersion);
    public sealed record View(Guid JobId, Guid MediaAssetId, string RelativeName, string SizeBytes, string Sha256,
        string State, string BytesHashed, string? ReadyVersion, MediaProbeInfo? Media,
        string RegistrationOutcome, string CurrentAsset, string? CommittedRevision, string? Error,
        string Checkpoint = "unconfirmed", string ApplicationUse = "unverified", string FilesAcknowledgement = "not_observed", string? ReadyExpiresAt = null);

    public WorkspaceMediaImportStore(string mediaRoot, string projectDirectory, string controlRoot,
        IMediaProbe probe, Action verifyWorkspace, TimeProvider? clock = null, string? relativePrefix = null)
    {
        root = Path.GetFullPath(mediaRoot); this.projectDirectory = Path.GetFullPath(projectDirectory);
        if (relativePrefix is not null) WorkspaceMediaSource.ValidateName(relativePrefix, requireMediaFormat: false);
        this.relativePrefix = relativePrefix;
        if (!Path.IsPathFullyQualified(controlRoot) || Inside(root, controlRoot) || Inside(controlRoot, root))
            throw new ArgumentException("Control and media roots must be separate.");
        var binding = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(OperatingSystem.IsWindows()
            ? this.projectDirectory.ToUpperInvariant() : this.projectDirectory)));
        journalPath = Path.Combine(Path.GetFullPath(controlRoot), binding + ".imports.jsonl");
        this.probe = probe; this.verifyWorkspace = verifyWorkspace; this.clock = clock ?? TimeProvider.System;
        sweep = this.clock.CreateTimer(_ => { lock (gate) { if (!disposed) { try { Expire(); } catch { storageFault = true; } } } },
            null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
    }
    private static bool Inside(string path, string root) => Path.GetRelativePath(root, path) is var r &&
        !Path.IsPathRooted(r) && r != ".." && !r.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    public View Begin(Guid id, string name, long size, string sha256, ProjectSnapshot snapshot, string documentToken)
    {
        WorkspaceMediaSource.ValidateName(name);
        if (relativePrefix is not null && !name.StartsWith(relativePrefix + "/", StringComparison.Ordinal))
            throw new McpFault("import_source_not_allowed");
        if (id == Guid.Empty || size is < 1 or > MaximumFileBytes || !MediaUploadStore.DigestValid(sha256)) throw new McpFault("invalid_import");
        lock (gate)
        {
            Demand(); Load(); Expire();
            if (jobs.TryGetValue(id, out var old))
            {
                if (old.Value.RelativeName != name || old.Value.SizeBytes != size || old.Value.Sha256 != sha256 || old.Value.ProjectId != snapshot.Project!.Id)
                    throw new McpFault("import_conflict");
                return Describe(old, snapshot, documentToken);
            }
            if (jobs.Count >= MaximumJobs) throw new McpFault("import_receipt_capacity");
            if (jobs.Values.Count(j => Active(j.Value.State)) >= 2) throw new McpFault("import_limit");
            if (snapshot.Project!.Assets.Any(a => a.Id == id || a.SourcePath.Replace('\\', '/') == RelativePath(name)) ||
                jobs.Values.Any(j => Active(j.Value.State) && string.Equals(j.Value.RelativeName, name, StringComparison.OrdinalIgnoreCase)))
                throw new McpFault("import_conflict");
            var job = new Job(new(id, name, size, sha256, snapshot.Project.Id, documentToken, "Queued", clock.GetUtcNow()));
            Persist(job.Value); jobs.Add(id, job);
            job.Cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            job.Cancellation.CancelAfter(TimeSpan.FromHours(2));
            job.Worker = Task.Run(() => PrepareAsync(job), CancellationToken.None);
            return Describe(job, snapshot, documentToken);
        }
    }
    public View Status(Guid id, ProjectSnapshot snapshot, string documentToken)
    {
        lock (gate) { Demand(); Load(); Expire(); return Describe(Get(id), snapshot, documentToken); }
    }
    public View Cancel(Guid id, ProjectSnapshot snapshot, string documentToken)
    {
        lock (gate)
        {
            Demand(); Load(); var j = Get(id); Bind(j, snapshot, documentToken);
            if (!Active(j.Value.State)) return Describe(j, snapshot, documentToken);
            j.Cancellation?.Cancel();
            bool running = j.Value.State != "Ready" && j.Worker is { IsCompleted: false };
            Set(j, j.Value with { State = running ? "Cancelling" : "Cancelled", ReadyVersion = null });
            if (!running) Release(j);
            return Describe(j, snapshot, documentToken);
        }
    }
    private async Task PrepareAsync(Job job)
    {
        WorkspaceMediaSource? source = null;
        var token = job.Cancellation!.Token;
        bool admitted = false;
        try
        {
            using var queue = CancellationTokenSource.CreateLinkedTokenSource(token);
            queue.CancelAfter(TimeSpan.FromMinutes(10));
            await HashLane.WaitAsync(queue.Token); admitted = true;
            token.ThrowIfCancellationRequested(); verifyWorkspace();
            source = WorkspaceMediaSource.Open(root, job.Value.RelativeName);
            if (source.Stream.Length != job.Value.SizeBytes) throw new McpFault("size_mismatch");
            lock (gate) {
                token.ThrowIfCancellationRequested();
                if (jobs.Values.Any(j => j != job && Active(j.Value.State) && j.Value.SourceFingerprint == source.Fingerprint))
                    throw new McpFault("import_conflict");
                Set(job, job.Value with { State = "Hashing", SourceFingerprint = source.Fingerprint });
            }
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            byte[] buffer = new byte[1024 * 1024]; long read = 0; int n;
            while ((n = await source.Stream.ReadAsync(buffer, token)) != 0)
            {
                read = checked(read + n);
                if (read > job.Value.SizeBytes) throw new McpFault("size_mismatch");
                hash.AppendData(buffer, 0, n); Interlocked.Exchange(ref job.BytesHashed, read);
            }
            if (read != job.Value.SizeBytes || Convert.ToHexStringLower(hash.GetHashAndReset()) != job.Value.Sha256)
                throw new McpFault("digest_mismatch");
            source.Verify();
            lock (gate) { token.ThrowIfCancellationRequested(); Set(job, job.Value with { State = "Probing" }); }
            using var probing = CancellationTokenSource.CreateLinkedTokenSource(token);
            probing.CancelAfter(TimeSpan.FromSeconds(60));
            var result = await probe.ProbeAsync(source.FullPath, probing.Token);
            probing.Token.ThrowIfCancellationRequested();
            if (!result.Success || result.Value!.SourcePath != source.FullPath) throw new McpFault("media_invalid");
            source.Verify(); verifyWorkspace();
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                if (disposed) throw new OperationCanceledException(token);
                job.Info = result.Value;
                Set(job, job.Value with { State = "Ready", ReadyVersion = Guid.NewGuid().ToString("N"), SourceFingerprint = source.Fingerprint, Media = result.Value with { SourcePath = job.Value.RelativeName } });
                job.Source = source; source = null;
            }
        }
        catch (Exception e)
        {
            lock (gate)
            {
                string state = disposed ? "Revoked" : job.Value.State == "Cancelling" ? "Cancelled" : "Failed";
                string error = e is McpFault fault ? fault.Message : e is OperationCanceledException ? "import_cancelled_or_timeout" : "import_storage_unavailable";
                job.Value = job.Value with { State = state, Error = error, ReadyVersion = null, Updated = clock.GetUtcNow() };
                if (!disposed) try { Persist(job.Value); } catch { storageFault = true; }
                Release(job);
            }
        }
        finally
        {
            source?.Dispose(); if (admitted) HashLane.Release();
            lock (gate)
            {
                if (!disposed && job.Value.State == "Cancelling")
                { try { Set(job, job.Value with { State = "Cancelled", ReadyVersion = null }); } catch { storageFault = true; } Release(job); }
                job.Cancellation?.Dispose(); job.Cancellation = null;
            }
        }
    }
    public async Task<Prepared> PrepareFinishAsync(Guid id, string readyVersion, CancellationToken token)
    {
        string name, expected;
        lock (gate)
        {
            Demand(); Load(); Expire(); var j = Get(id);
            // A consumed job may only return its historical result, including after Undo.
            if (j.Value.State == "Committed") return new(id, readyVersion);
            if (j.Value.State == "OutcomeUnknown") throw new McpFault("outcome_unknown");
            if (j.Value.State != "Ready" || j.Value.ReadyVersion != readyVersion) throw new McpFault("stale_preparation");
            name = j.Value.RelativeName; expected = j.Value.SourceFingerprint!;
        }
        // No hash or probe in finish. A fresh safe open checks the lease's version.
        try
        {
            await Task.Run(() => { token.ThrowIfCancellationRequested(); verifyWorkspace();
                using var current = WorkspaceMediaSource.Open(root, name);
                if (current.Fingerprint != expected) throw new McpFault("source_changed");
            }, token);
        }
        catch (Exception e) when (e is McpFault or IOException or UnauthorizedAccessException)
        {
            lock (gate)
            {
                var j = Get(id);
                if (!disposed && j.Value.State == "Ready" && j.Value.ReadyVersion == readyVersion)
                { Set(j, j.Value with { State = "Failed", ReadyVersion = null, Error = "source_changed_or_unavailable" }); Release(j); }
            }
            throw;
        }
        token.ThrowIfCancellationRequested();
        return new(id, readyVersion);
    }
    // Exactly one caller enters this method from RequestContext.CommitAsync.
    public View Finish(Prepared prepared, EditorSession session, CancellationToken token)
    {
        lock (gate)
        {
            Demand(); Load(); Expire(); var j = Get(prepared.JobId);
            var before = session.GetProject(); Bind(j, before, session.DocumentToken, historical: true);
            if (j.Value.State == "Committed") return Describe(j, before, session.DocumentToken);
            if (j.Value.State == "OutcomeUnknown") throw new McpFault("outcome_unknown");
            if (j.Value.State != "Ready" || j.Value.ReadyVersion != prepared.ReadyVersion || j.Source is null || j.Info is null)
                throw new McpFault("stale_preparation");
            // Final synchronous checks use the retained lease and write-once contract;
            // the potentially blocking fresh file open was done outside this callback.
            token.ThrowIfCancellationRequested();
            Set(j, j.Value with { State = "CommitPending" }); // flushed intent BEFORE Execute
            EditResult result;
            try
            {
                token.ThrowIfCancellationRequested();
                var asset = (j.Info with { SourcePath = RelativePath(j.Value.RelativeName) }).ToMediaAsset(j.Value.JobId, Path.GetFileName(j.Value.RelativeName));
                result = session.Execute(new([new RegisterMedia(asset)], before.Revision), token);
            }
            catch
            {
                // Even exceptional native outcomes must not be replayed on absence.
                j.Value = j.Value with { State = "OutcomeUnknown", ReadyVersion = null, Error = "outcome_unknown" };
                try { Persist(j.Value); } catch { storageFault = true; }
                Release(j); throw;
            }
            if (!result.Success)
            {
                Set(j, j.Value with { State = "Ready", Error = "registration_failed" });
                throw new McpFault("registration_failed");
            }
            // Consume in memory first. A receipt failure cannot roll back Execute.
            j.Value = j.Value with { State = "Committed", Revision = result.Revision.ToString(CultureInfo.InvariantCulture), ReadyVersion = null, Error = null };
            Release(j);
            try { Persist(j.Value); }
            catch { storageFault = true; j.Value = j.Value with { Error = "receipt_write_failed" }; }
            return Describe(j, session.GetProject(), session.DocumentToken);
        }
    }
    private string RelativePath(string name) => Path.GetRelativePath(projectDirectory, Path.Combine(root, name.Replace('/', Path.DirectorySeparatorChar))).Replace('\\', '/');
    private static bool Active(string state) => state is "Queued" or "Hashing" or "Probing" or "Ready" or "CommitPending" or "Cancelling";
    private Job Get(Guid id) => jobs.TryGetValue(id, out var j) ? j : throw new McpFault("import_not_found");
    private void Bind(Job j, ProjectSnapshot snapshot, string documentToken, bool historical = false)
    {
        if (snapshot.Project?.Id != j.Value.ProjectId || (!historical && Active(j.Value.State) && documentToken != j.Value.DocumentToken))
            throw new McpFault("import_other_document");
        if (Active(j.Value.State) && j.Value.DocumentToken != documentToken) throw new McpFault("import_other_document");
    }
    private View Describe(Job j, ProjectSnapshot snapshot, string documentToken)
    {
        Bind(j, snapshot, documentToken, historical: true);
        var asset = snapshot.Project!.Assets.FirstOrDefault(a => a.Id == j.Value.JobId);
        string current = asset is null ? "absent" : Matches(j, asset) ? "present" : "conflicting";
        string outcome = j.Value.State == "Committed" ? "committed" : j.Value.State == "OutcomeUnknown" || j.Value.State == "CommitPending" ? "unknown" : "not_committed";
        // Never disclose absolute source paths from IMediaProbe through the job API.
        var info = j.Value.Media;
        return new(j.Value.JobId, j.Value.JobId, j.Value.RelativeName, j.Value.SizeBytes.ToString(CultureInfo.InvariantCulture), j.Value.Sha256,
            j.Value.State, Interlocked.Read(ref j.BytesHashed).ToString(CultureInfo.InvariantCulture), j.Value.ReadyVersion, info,
            outcome, current, j.Value.Revision, j.Value.Error, j.Value.Checkpoint, ReadyExpiresAt: j.Value.State == "Ready" ? (j.Value.Updated + TimeSpan.FromMinutes(10)).ToString("O", CultureInfo.InvariantCulture) : null);
    }
    private bool Matches(Job j, MediaAsset asset) => asset.SourcePath.Replace('\\', '/') == RelativePath(j.Value.RelativeName) &&
        (j.Value.Media is not { } m || (asset.Kind == m.Kind && asset.DurationTicks == m.DurationTicks && asset.SampleRate == m.SampleRate && asset.Channels == m.Channels));
    public void Checkpoint(ProjectSnapshot snapshot, bool saved)
    {
        lock (gate)
        {
            if (disposed || !loaded) return;
            foreach (var j in jobs.Values.Where(j => j.Value.State == "Committed" && j.Value.ProjectId == snapshot.Project?.Id))
            {
                bool present = snapshot.Project!.Assets.Any(a => a.Id == j.Value.JobId && Matches(j, a));
                try { Set(j, j.Value with { Checkpoint = !saved ? "failed" : present ? "saved" : "asset_absent_in_saved_snapshot",
                    SavedRevision = saved ? snapshot.Revision.ToString(CultureInfo.InvariantCulture) : j.Value.SavedRevision }); }
                catch { storageFault = true; } // Cannot reverse a successful project save.
            }
        }
    }
    private void Demand() { if (disposed) throw new McpFault("import_closed"); }
    private void Expire()
    {
        foreach (var j in jobs.Values.Where(j => j.Value.State == "Ready" && clock.GetUtcNow() - j.Value.Updated >= TimeSpan.FromMinutes(10)))
        { Set(j, j.Value with { State = "Expired", ReadyVersion = null }); Release(j); }
    }
    private void Set(Job j, Record value)
    {
        value = value with { Updated = clock.GetUtcNow() }; Persist(value); j.Value = value;
    }
    private void Load()
    {
        if (loaded) return;
        verifyWorkspace();
        string directory = Path.GetDirectoryName(journalPath)!;
        // Control root is operator-created and trusted, never a caller path.
        NoLinks(directory); NoLinks(journalPath);
        if (!Directory.Exists(directory)) throw new McpFault("import_control_unavailable");
        var opened = new FileStream(journalPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        try
        {
            if (opened.Length > MaximumJournalBytes) throw new InvalidDataException();
            using var reader = new StreamReader(opened, Encoding.UTF8, false, 4096, leaveOpen: true);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (Encoding.UTF8.GetByteCount(line) > 16384) throw new InvalidDataException();
                var item = JsonSerializer.Deserialize<JournalLine>(line) ?? throw new InvalidDataException();
                if (item.Version != 1 || item.Sequence != ++sequence || MediaUploadStore.Hash(Encoding.UTF8.GetBytes(item.Payload)) != item.Sha256) throw new InvalidDataException();
                var r = JsonSerializer.Deserialize<Record>(item.Payload) ?? throw new InvalidDataException();
                WorkspaceMediaSource.ValidateName(r.RelativeName);
                jobs[r.JobId] = new(r with { State = r.State is "CommitPending" or "OutcomeUnknown" ? "OutcomeUnknown" : Active(r.State) ? "Interrupted" : r.State, ReadyVersion = null });
                if (jobs.Count > MaximumJobs) throw new InvalidDataException();
            }
            opened.Flush(true); WorkspaceMediaSource.FlushDirectory(directory);
            journal = opened; loaded = true;
        }
        catch { opened.Dispose(); storageFault = true; throw new McpFault("import_recovery_required"); }
    }
    private void Persist(Record record)
    {
        if (storageFault) throw new McpFault("import_recovery_required");
        if (journal is null) throw new McpFault("import_control_unavailable");
        string payload = JsonSerializer.Serialize(record);
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new JournalLine(1, sequence + 1, payload, MediaUploadStore.Hash(Encoding.UTF8.GetBytes(payload)))) + "\n");
        if (bytes.Length > 16384 || journal.Length + bytes.Length > MaximumJournalBytes) throw new McpFault("import_receipt_capacity");
        try { journal.Position = journal.Length; journal.Write(bytes); journal.Flush(true); sequence++; }
        catch { storageFault = true; throw; }
    }
    private static void NoLinks(string path)
    {
        for (string? p = path; p is not null; p = Path.GetDirectoryName(p))
            if ((File.Exists(p) || Directory.Exists(p)) && (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                throw new McpFault("import_control_unavailable");
    }
    private static void Release(Job j) { j.Source?.Dispose(); j.Source = null; }
    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return; disposed = true; sweep.Dispose(); lifetime.Cancel();
            foreach (var j in jobs.Values.Where(j => Active(j.Value.State)))
            {
                j.Cancellation?.Cancel();
                j.Value = j.Value with { State = "Revoked", ReadyVersion = null };
                try { Persist(j.Value); } catch { storageFault = true; }
                // Active workers own their local handle and release it on exit.
                Release(j);
            }
            // Revoked receipts are durable before closing. Cancelled workers may
            // finish cleanup, but never write to the closed journal or edit.
            // The process-wide hash admission remains held until actual exit.
            journal?.Dispose();
        }
    }
}
