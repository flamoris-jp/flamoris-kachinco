using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Flamoris.Mcp.Core;
using Kachinco.Core;
using Kachinco.Infrastructure;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kachinco.Tests;

[TestClass]
public sealed class WorkspaceMediaImportTests
{
    private static readonly byte[] Bytes = Encoding.UTF8.GetBytes("write-once staged media fixture");
    [TestMethod]
    public async Task OperatorPrefixRejectsEditableNeighborsBeforeWorkAndPreservesNativeRelativePaths()
    {
        using var h = new Harness(relativePrefix: "published"); using var grant = await h.Enable();
        long revision = h.F.Session.GetProject().Revision;
        foreach (string name in new[] { "voice.wav", "published-other/voice.wav", "published", "Published/take/voice.wav" })
        {
            var rejected = await h.Call(grant, "media_import_begin", new { jobId = Guid.NewGuid(), relativeName = name, sizeBytes = Bytes.Length.ToString(), sha256 = MediaUploadStore.Hash(Bytes) });
            Assert.IsTrue(rejected.IsError);
        }
        Assert.AreEqual(0, h.Probe.Calls); Assert.AreEqual(0, Directory.GetFiles(h.Control).Length);
        Assert.AreEqual(revision, h.F.Session.GetProject().Revision);
        Directory.CreateDirectory(Path.Combine(h.Root, "published", "take"));
        File.WriteAllBytes(Path.Combine(h.Root, "published", "take", "voice.wav"), Bytes);
        Guid id = Guid.NewGuid();
        Assert.IsFalse((await h.Call(grant, "media_import_begin", new { jobId = id, relativeName = "published/take/voice.wav", sizeBytes = Bytes.Length.ToString(), sha256 = MediaUploadStore.Hash(Bytes) })).IsError);
        var ready = await h.Ready(id);
        Assert.IsFalse((await h.Call(grant, "media_import_finish", new { jobId = id, readyVersion = ready.ReadyVersion })).IsError);
        Assert.AreEqual("media/published/take/voice.wav", h.F.Project.Assets.Single(a => a.Id == id).SourcePath);
        Assert.IsTrue(h.F.Session.Undo().Success);
        Assert.IsFalse((await h.Call(grant, "media_import_finish", new { jobId = id, readyVersion = ready.ReadyVersion })).IsError);
        Assert.IsFalse(h.F.Project.Assets.Any(a => a.Id == id));
    }
    [TestMethod]
    public void CatalogPinsActualCoreEnvelopeAndEditAdmission()
    {
        using var h = new Harness();
        var describe = typeof(McpBoundary).Assembly.GetType("Flamoris.Mcp.Core.McpProtocol")!.GetMethod("Describe", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var tools = WorkspaceMediaImportMcpTools.Create(h.F.Session, () => h.Store, () => { });
        CollectionAssert.AreEqual(new[] { "media_import_finish" }, tools.Where(t => t.Foreground).Select(t => t.Name).ToArray());
        var actual = JsonSerializer.SerializeToElement(tools.Select(t => {
            var wire = (ModelContextProtocol.Protocol.Tool)describe.Invoke(null, [t])!;
            return new { name = wire.Name, description = wire.Description, inputSchema = wire.InputSchema };
        }));
        string fixture = Path.Combine(AppContext.BaseDirectory, "Fixtures", "media-import-tools.json");
        if (Environment.GetEnvironmentVariable("KACHINCO_EXPORT_IMPORT_CATALOG") is { } path)
        { File.WriteAllText(path, actual.GetRawText() + "\n"); return; }
        Assert.IsTrue(System.Text.Json.Nodes.JsonNode.DeepEquals(System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(fixture)), System.Text.Json.Nodes.JsonNode.Parse(actual.GetRawText())));
    }
    [TestMethod]
    public async Task PreparationDoesNotEditFinishSharesHistoryAndNeverReplaysUndo()
    {
        using var h = new Harness(); using var grant = await h.Enable();
        Guid id = Guid.NewGuid(); long revision = h.F.Session.GetProject().Revision;
        Assert.IsFalse((await h.Begin(grant, id)).IsError);
        var ready = await h.Ready(id);
        Assert.AreEqual(revision, h.F.Session.GetProject().Revision);
        Assert.AreEqual("not_committed", ready.RegistrationOutcome);
        var finish = await h.Call(grant, "media_import_finish", new { jobId = id, readyVersion = ready.ReadyVersion });
        Assert.IsFalse(finish.IsError, finish.Error);
        Assert.AreEqual(revision + 1, h.F.Session.GetProject().Revision);
        Assert.AreEqual("media/voice.wav", h.F.Project.Assets.Single(a => a.Id == id).SourcePath);
        Assert.AreEqual(1, h.Changes);
        Assert.IsTrue(h.F.Session.Undo().Success);
        Assert.IsFalse((await h.Call(grant, "media_import_finish", new { jobId = id, readyVersion = ready.ReadyVersion })).IsError);
        Assert.IsFalse(h.F.Project.Assets.Any(a => a.Id == id));
        Assert.AreEqual(1, h.Changes);
        Assert.AreEqual("absent", h.Status(id).CurrentAsset);
        Assert.IsTrue(h.F.Session.Redo().Success);
        h.Store.Checkpoint(h.F.Session.GetProject(), true);
        Assert.AreEqual("saved", h.Status(id).Checkpoint);
        CollectionAssert.AreEqual(Bytes, File.ReadAllBytes(h.Source));
    }
    [TestMethod]
    public async Task ReadOnlyStaleMalformedAndOldPreparationCannotCommit()
    {
        using (var readHost = new Harness())
        using (var read = await readHost.Enable(McpPermission.ReadOnly))
        {
            Assert.IsTrue((await readHost.Begin(read, Guid.NewGuid())).IsError);
            Assert.AreEqual(0, Directory.GetFiles(readHost.Control).Length);
        }
        using var h = new Harness(); using var edit = await h.Enable(); Guid id = Guid.NewGuid();
        var stale = h.Guard(); h.F.Session.Execute(new([new SetTrackEnabled(h.F.SequenceId, h.F.VideoTrackId, false)]));
        Assert.IsTrue((await h.Call(edit, "media_import_begin", h.Input(id), stale)).IsError);
        Assert.IsTrue((await h.Call(edit, "media_import_begin", new { jobId = id, relativeName = "voice.wav", sizeBytes = Bytes.Length, sha256 = MediaUploadStore.Hash(Bytes) })).IsError);
        Assert.IsTrue((await h.Call(edit, "media_import_begin", new { jobId = id, relativeName = "voice.wav", sizeBytes = "01", sha256 = MediaUploadStore.Hash(Bytes) })).IsError);
        Assert.IsFalse((await h.Begin(edit, id)).IsError); var ready = await h.Ready(id);
        Assert.IsTrue((await h.Call(edit, "media_import_finish", new { jobId = id, readyVersion = Guid.NewGuid().ToString("N") })).IsError);
        var guard = h.Guard(); h.F.Session.Execute(new([new SetTrackEnabled(h.F.SequenceId, h.F.VideoTrackId, true)]));
        Assert.IsTrue((await h.Call(edit, "media_import_finish", new { jobId = id, readyVersion = ready.ReadyVersion }, guard)).IsError);
        Assert.IsFalse(h.F.Project.Assets.Any(a => a.Id == id));
        Assert.IsFalse((await h.Call(edit, "media_import_finish", new { jobId = id, readyVersion = ready.ReadyVersion })).IsError);
    }
    [TestMethod]
    public async Task CancellationRevocationAndReplacementKeepOriginal()
    {
        using var h = new Harness(); using var grant = await h.Enable();
        h.Probe.Pause = true; Guid id = Guid.NewGuid();
        Assert.IsFalse((await h.Begin(grant, id)).IsError);
        await h.Probe.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.IsFalse((await h.Call(grant, "media_import_cancel", new { jobId = id })).IsError);
        await h.Terminal(id);
        Assert.AreEqual("Cancelled", h.Status(id).State);
        Assert.IsFalse(h.F.Project.Assets.Any(a => a.Id == id));
        h.Probe.Pause = false; Guid second = Guid.NewGuid(); await h.Begin(grant, second); await h.Ready(second);
        h.F.Session.ReplaceProject(h.F.Project);
        Assert.IsFalse(h.F.Project.Assets.Any(a => a.Id == second));
        Assert.IsTrue((await h.Call(grant, "media_import_finish", new { jobId = second, readyVersion = new string('a', 32) })).IsError);
        grant.Revoke(); h.Store.Dispose();
        CollectionAssert.AreEqual(Bytes, File.ReadAllBytes(h.Source));
    }
    [TestMethod]
    public async Task ReadyCancellationCompletesWithoutWaitingForTaskEpilogue()
    {
        using var h = new Harness(); using var grant = await h.Enable(); Guid id = Guid.NewGuid();
        await h.Begin(grant, id); await h.Ready(id);
        var cancel = await h.Call(grant, "media_import_cancel", new { jobId = id });
        Assert.IsFalse(cancel.IsError, cancel.Error);
        Assert.AreEqual("Cancelled", cancel.Value!.Value.GetProperty("state").GetString());
        CollectionAssert.AreEqual(Bytes, File.ReadAllBytes(h.Source));
    }
    [TestMethod]
    public async Task DigestFailureInvalidMediaAndSizeBoundsDoNotRemovePayload()
    {
        using var h = new Harness(); using var grant = await h.Enable();
        foreach (long n in new[] { 0L, WorkspaceMediaImportStore.MaximumFileBytes + 1 })
            Assert.IsTrue((await h.Call(grant, "media_import_begin", h.Input(Guid.NewGuid(), size: n))).IsError);
        Guid bad = Guid.NewGuid(); await h.Call(grant, "media_import_begin", h.Input(bad, sha: new string('0', 64))); await h.Terminal(bad);
        Assert.AreEqual("Failed", h.Status(bad).State); Assert.AreEqual(0, h.Probe.Calls);
        h.Probe.Reject = true; Guid invalid = Guid.NewGuid(); await h.Begin(grant, invalid); await h.Terminal(invalid);
        Assert.AreEqual("Failed", h.Status(invalid).State);
        CollectionAssert.AreEqual(Bytes, File.ReadAllBytes(h.Source));
    }
    [TestMethod]
    public void PortablePathsLinksAndSourceVersionFailClosed()
    {
        using var h = new Harness();
        foreach (string name in new[] { "../voice.wav", ".hidden/voice.wav", "x//voice.wav", "C:/voice.wav", "a\\voice.wav", "voice.wav:ads", "CON.wav", "x /voice.wav", "x/../voice.wav", "https://x/voice.wav", "x.blend" })
            Assert.ThrowsExactly<McpFault>(() => WorkspaceMediaSource.Open(h.Root, name), name);
        using (var source = WorkspaceMediaSource.Open(h.Root, "voice.wav")) source.Verify();
        string link = Path.Combine(h.Root, "link.wav");
        File.CreateSymbolicLink(link, h.Source);
        Assert.ThrowsExactly<McpFault>(() => WorkspaceMediaSource.Open(h.Root, "link.wav"));
        if (OperatingSystem.IsLinux())
        {
            using var source = WorkspaceMediaSource.Open(h.Root, "voice.wav");
            File.WriteAllBytes(h.Source, Encoding.UTF8.GetBytes("different same-or-other size"));
            Assert.ThrowsExactly<McpFault>(source.Verify);
        }
        else
        {
            using var source = WorkspaceMediaSource.Open(h.Root, "voice.wav");
            Assert.ThrowsExactly<IOException>(() => File.WriteAllBytes(h.Source, Bytes));
        }
    }
    [TestMethod]
    public async Task RestartInterruptsReadyAndPreservesCommittedTombstoneAfterUndo()
    {
        using var h = new Harness(); using var grant = await h.Enable();
        Guid id = Guid.NewGuid(); await h.Begin(grant, id); var ready = await h.Ready(id);
        Assert.IsFalse((await h.Call(grant, "media_import_finish", new { jobId = id, readyVersion = ready.ReadyVersion })).IsError);
        h.F.Session.Undo(); h.Store.Dispose();
        using var restored = h.NewStore();
        var status = restored.Status(id, h.F.Session.GetProject(), h.F.Session.DocumentToken);
        Assert.AreEqual("Committed", status.State); Assert.AreEqual("absent", status.CurrentAsset);
        var prepared = await restored.PrepareFinishAsync(id, ready.ReadyVersion!, default);
        restored.Finish(prepared, h.F.Session, default);
        Assert.IsFalse(h.F.Project.Assets.Any(a => a.Id == id));
        CollectionAssert.AreEqual(Bytes, File.ReadAllBytes(h.Source));
    }
    [TestMethod]
    public async Task ChangedVersionAndRegistrationFailureDoNotCommitAndReadyExpires()
    {
        var clock = new Clock(); using var h = new Harness(clock: clock); using var grant = await h.Enable();
        Guid id = Guid.NewGuid(); await h.Begin(grant, id); var ready = await h.Ready(id);
        Assert.IsTrue(h.F.Session.Execute(new([new RegisterMedia(new(id, "Human", "existing.wav", MediaKind.Wav, Fixture.T, 48000, 1))])).Success);
        Assert.IsTrue((await h.Call(grant, "media_import_finish", new { jobId = id, readyVersion = ready.ReadyVersion })).IsError);
        Assert.AreEqual("Ready", h.Status(id).State);
        clock.Now += TimeSpan.FromMinutes(11);
        Assert.AreEqual("Expired", h.Status(id).State);
        CollectionAssert.AreEqual(Bytes, File.ReadAllBytes(h.Source));
    }
    [TestMethod]
    public async Task TornIntentIsUnknownAndCorruptJournalBlocksNewWork()
    {
        using var h = new Harness(); using var grant = await h.Enable(); Guid id = Guid.NewGuid();
        await h.Begin(grant, id); await h.Ready(id); h.Store.Dispose();
        string journal = Directory.GetFiles(h.Control).Single();
        var lines = File.ReadAllLines(journal);
        using var outer = JsonDocument.Parse(lines[^1]);
        var record = JsonSerializer.Deserialize<WorkspaceMediaImportStore.Record>(outer.RootElement.GetProperty("Payload").GetString()!)!;
        var payload = JsonSerializer.Serialize(record with { State = "CommitPending" });
        File.AppendAllText(journal, JsonSerializer.Serialize(new { Version = 1, Sequence = outer.RootElement.GetProperty("Sequence").GetInt64() + 1, Payload = payload, Sha256 = MediaUploadStore.Hash(Encoding.UTF8.GetBytes(payload)) }) + "\n");
        using (var recovered = h.NewStore())
        {
            Assert.AreEqual("OutcomeUnknown", recovered.Status(id, h.F.Session.GetProject(), h.F.Session.DocumentToken).State);
            await Assert.ThrowsExactlyAsync<McpFault>(() => recovered.PrepareFinishAsync(id, new string('a', 32), default));
        }
        File.AppendAllText(journal, "{broken");
        using var corrupt = h.NewStore();
        Assert.ThrowsExactly<McpFault>(() => corrupt.Begin(Guid.NewGuid(), "voice.wav", Bytes.Length, MediaUploadStore.Hash(Bytes), h.F.Session.GetProject(), h.F.Session.DocumentToken));
        CollectionAssert.AreEqual(Bytes, File.ReadAllBytes(h.Source));
    }
    [TestMethod]
    public async Task RealWavMovAndPngProbeUseExistingImportPolicy()
    {
        foreach (string ext in new[] { ".wav", ".mov", ".png" })
        {
            using var h = new Harness(realProbe: true); using var grant = await h.Enable();
            string name = "real" + ext, path = Path.Combine(h.Root, name);
            var start = new System.Diagnostics.ProcessStartInfo("ffmpeg") { UseShellExecute = false, RedirectStandardError = true };
            foreach (string arg in ext == ".wav" ? new[] { "-v", "error", "-f", "lavfi", "-i", "sine=frequency=440:duration=0.1", path }
                : ext == ".png" ? new[] { "-v", "error", "-f", "lavfi", "-i", "color=c=red:s=32x32", "-frames:v", "1", path }
                : new[] { "-v", "error", "-f", "lavfi", "-i", "color=c=red:s=32x32:r=24:d=0.2", "-c:v", "libx264", "-pix_fmt", "yuv420p", path }) start.ArgumentList.Add(arg);
            using var process = System.Diagnostics.Process.Start(start)!; string error = await process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(); Assert.AreEqual(0, process.ExitCode, error);
            var bytes = File.ReadAllBytes(path); Guid id = Guid.NewGuid();
            Assert.IsFalse((await h.Call(grant, "media_import_begin", new { jobId = id, relativeName = name, sizeBytes = bytes.Length.ToString(), sha256 = MediaUploadStore.Hash(bytes) })).IsError);
            var ready = await h.Ready(id);
            Assert.IsFalse((await h.Call(grant, "media_import_finish", new { jobId = id, readyVersion = ready.ReadyVersion })).IsError);
            Assert.IsTrue(File.Exists(path));
        }
    }
    [TestMethod]
    public async Task CliOptInBindsActualWorkspaceAndReportsSavedSnapshot()
    {
        using var h = new Harness();
        string projects = Path.Combine(h.Parent, "projects"), temporary = Path.Combine(h.Parent, "exports-temp"), config = Path.Combine(h.Parent, "workspace.json");
        Directory.CreateDirectory(projects);
        File.WriteAllText(config, JsonSerializer.Serialize(new { projectsRoot = projects, projectName = "Jubaku", temporaryExportRoot = temporary, sourcePolicy = "writeOnce", importJournalRoot = h.Control }));
        var workspace = await Kachinco.Cli.WorkspaceStorage.LoadAsync(config); workspace.Prepare();
        using var host = new Kachinco.Cli.HeadlessSession(workspace.ProjectPath, writable: true, outputRoot: temporary, workspace: workspace);
        await host.LoadAsync(default, createIfMissing: true);
        using var grant = await host.Boundary.EnableAsync(McpPermission.Edit);
        using var revocation = grant.Revoked.Register(host.RevokeImports);
        string source = Path.Combine(workspace.MediaDirectory, "voice.wav");
        using (var writer = new BinaryWriter(File.Create(source)))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + 9600); writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16); writer.Write((short)1); writer.Write((short)1); writer.Write(48000); writer.Write(96000); writer.Write((short)2); writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(9600); writer.Write(new byte[9600]);
        }
        Guid id = Guid.NewGuid(); var bytes = File.ReadAllBytes(source);
        Task<McpResult> Call(string name, object input) => host.Boundary.InvokeAsync(grant, name, JsonSerializer.SerializeToElement(input), host.Guard());
        var begin = await Call("media_import_begin", new { jobId = id, relativeName = "voice.wav", sizeBytes = bytes.Length.ToString(), sha256 = MediaUploadStore.Hash(bytes) });
        Assert.IsFalse(begin.IsError, begin.Error); string? ready = null;
        for (int i = 0; i < 1000; i++)
        {
            var state = await Call("media_import_status", new { jobId = id }); Assert.IsFalse(state.IsError, state.Error);
            if (state.Value!.Value.GetProperty("state").GetString() == "Ready") { ready = state.Value.Value.GetProperty("readyVersion").GetString(); break; }
            await Task.Delay(10);
        }
        Assert.IsNotNull(ready);
        Assert.IsFalse((await Call("media_import_finish", new { jobId = id, readyVersion = ready })).IsError);
        Assert.IsTrue(host.Dirty);
        Assert.IsFalse((await Call("project_save", new { })).IsError);
        var status = await Call("media_import_status", new { jobId = id });
        Assert.AreEqual("saved", status.Value!.Value.GetProperty("checkpoint").GetString());
        var reopened = await new ProjectFileStore().LoadAsync(workspace.ProjectPath);
        Assert.IsTrue(reopened.Success); Assert.AreEqual("media/voice.wav", reopened.Value!.Assets.Single(a => a.Id == id).SourcePath);
        CollectionAssert.AreEqual(bytes, File.ReadAllBytes(source));
    }
    [TestMethod]
    public async Task SourceTimestampChangeInvalidatesReadyAndNeverRegisters()
    {
        using var h = new Harness(); using var grant = await h.Enable(); Guid id = Guid.NewGuid();
        await h.Begin(grant, id); var ready = await h.Ready(id);
        File.SetLastWriteTimeUtc(h.Source, DateTime.UtcNow.AddMinutes(-3));
        Assert.IsTrue((await h.Call(grant, "media_import_finish", new { jobId = id, readyVersion = ready.ReadyVersion })).IsError);
        Assert.AreEqual("Failed", h.Status(id).State);
        Assert.IsFalse(h.F.Project.Assets.Any(a => a.Id == id));
        CollectionAssert.AreEqual(Bytes, File.ReadAllBytes(h.Source));
    }
    [TestMethod]
    public void HardlinksAndDirectoryLinksAreRejectedByNativeIdentity()
    {
        using var h = new Harness(); string alias = Path.Combine(h.Root, "hard.wav");
        if (OperatingSystem.IsWindows()) Assert.IsTrue(CreateHardLinkW(alias, h.Source, IntPtr.Zero));
        else Assert.AreEqual(0, link(h.Source, alias));
        Assert.ThrowsExactly<McpFault>(() => WorkspaceMediaSource.Open(h.Root, "voice.wav"));
        Assert.ThrowsExactly<McpFault>(() => WorkspaceMediaSource.Open(h.Root, "hard.wav"));
        File.Delete(alias);
        Directory.CreateSymbolicLink(Path.Combine(h.Root, "alias"), h.Root);
        Assert.ThrowsExactly<McpFault>(() => WorkspaceMediaSource.Open(h.Root, "alias/voice.wav"));
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateHardLinkW(string name, string existing, IntPtr security);
    [DllImport("libc", SetLastError = true)] private static extern int link(string existing, string name);

    private sealed class Clock : TimeProvider { public DateTimeOffset Now = DateTimeOffset.UtcNow; public override DateTimeOffset GetUtcNow() => Now; }
    private sealed class Probe : IMediaProbe
    {
        public bool Pause, Reject; public int Calls;
        public TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<Result<MediaProbeInfo>> ProbeAsync(string path, CancellationToken cancellationToken = default)
        {
            Calls++; Entered.TrySetResult(); if (Pause) await Task.Delay(Timeout.Infinite, cancellationToken);
            return Reject ? Result<MediaProbeInfo>.Fail(Diagnostic.Error("BAD", "Rejected.")) : Result<MediaProbeInfo>.Ok(new(path, MediaKind.Wav, Fixture.T, 48000, 1, null, null, null, ImmutableArray.Create("pcm_s16le")));
        }
    }
    private sealed class Harness : IDisposable
    {
        public string Parent = Path.Combine(Path.GetTempPath(), "kachinco-import-" + Guid.NewGuid().ToString("N"));
        public string Root => Path.Combine(Parent, "media"); public string Control => Path.Combine(Parent, "control"); public string Source => Path.Combine(Root, "voice.wav");
        public Fixture F = new(); public Probe Probe = new(); public WorkspaceMediaImportStore Store;
        public KachincoMcpHost Host; public McpBoundary Boundary; public int Changes;
        private readonly TimeProvider? clock; private readonly bool real;
        private readonly string? relativePrefix;
        private readonly SemaphoreSlim lane = new(1);
        public Harness(bool realProbe = false, TimeProvider? clock = null, string? relativePrefix = null)
        {
            this.clock = clock; this.relativePrefix = relativePrefix; real = realProbe; Directory.CreateDirectory(Root); Directory.CreateDirectory(Control); File.WriteAllBytes(Source, Bytes);
            Store = NewStore(); Host = new(F.Session, () => false, async (action, token) => { await lane.WaitAsync(token); try { action(); } finally { lane.Release(); } });
            F.Session.DocumentReplacing += Store.Dispose;
            Boundary = new(Host, WorkspaceMediaImportMcpTools.Create(F.Session, () => Store, () => Changes++), new(), new(KachincoLogging.Create().Logger));
        }
        public WorkspaceMediaImportStore NewStore() => new(Root, Parent, Control, real ? new FfprobeMediaProbe() : Probe, () => { }, clock, relativePrefix);
        public async Task<CapabilityGrant> Enable(McpPermission permission = McpPermission.Edit) { var grant = await Boundary.EnableAsync(permission); grant.Revoked.Register(Store.Dispose); return grant; }
        public RequestGuard Guard() => new(Host.Snapshot.RuntimeId, Host.Snapshot.DocumentToken, Host.Snapshot.Revision);
        public Task<McpResult> Call(CapabilityGrant grant, string tool, object input, RequestGuard? guard = null) => Boundary.InvokeAsync(grant, tool, JsonSerializer.SerializeToElement(input), guard ?? Guard(), default);
        public object Input(Guid id, long? size = null, string? sha = null) => new { jobId = id, relativeName = "voice.wav", sizeBytes = (size ?? Bytes.Length).ToString(), sha256 = sha ?? MediaUploadStore.Hash(Bytes) };
        public Task<McpResult> Begin(CapabilityGrant grant, Guid id) => Call(grant, "media_import_begin", Input(id));
        public WorkspaceMediaImportStore.View Status(Guid id) => Store.Status(id, F.Session.GetProject(), F.Session.DocumentToken);
        public async Task<WorkspaceMediaImportStore.View> Ready(Guid id) { var result = await Terminal(id); Assert.AreEqual("Ready", result.State, result.Error); return result; }
        public async Task<WorkspaceMediaImportStore.View> Terminal(Guid id)
        {
            for (int i = 0; i < 1000; i++) { var s = Status(id); if (s.State is not ("Queued" or "Hashing" or "Probing" or "Cancelling")) return s; await Task.Delay(10); }
            throw new TimeoutException();
        }
        public void Dispose()
        {
            Boundary.Dispose(); Host.Dispose(); Store.Dispose(); F.Session.Dispose();
            try { Directory.Delete(Parent, true); } catch (IOException) { }
        }
    }
}
