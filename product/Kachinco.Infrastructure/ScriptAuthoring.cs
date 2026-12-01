using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kachinco.Core;

namespace Kachinco.Infrastructure;

/// <summary>Data authoring only. All destinations share this supervised WASI runner.</summary>
public sealed class ScriptAuthoring(string runtimeDirectory, string? hostPython = null, ulong fuelLimit = 20_000_000_000)
{
    public static string DefaultRuntimeDirectory => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
        Path.GetFileName(Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)) == "kinetai" ? ".." : ".", "script-runtime"));
    public const int MaximumBytes = 64 * 1024 * 1024;
    private static readonly HashSet<string> Domains = ["kinetai", "effect", "transition", "data", "pixel"];

    private static readonly SemaphoreSlim Admission = new(1, 1);
    public async Task<JsonObject> RunAsync(string domain, string source, JsonNode inputs, uint seed = 1,
        CancellationToken token = default)
    {
        if (!await Admission.WaitAsync(0, token)) throw new InvalidDataException("SCRIPT_BUSY");
        try { return await RunCoreAsync(domain, source, inputs, seed, token); }
        finally { Admission.Release(); }
    }
    private async Task<JsonObject> RunCoreAsync(string domain, string source, JsonNode inputs, uint seed = 1,
        CancellationToken token = default)
    {
        if (fuelLimit < 1 || fuelLimit > 20_000_000_000) throw new InvalidDataException("SCRIPT_FUEL_LIMIT");
        if (!Domains.Contains(domain) || string.IsNullOrWhiteSpace(source) || Encoding.UTF8.GetByteCount(source) > 65536)
            throw new InvalidDataException("SCRIPT_REQUEST: domain/source limit.");
        // Freeze caller inputs before starting asynchronous work.
        var request = new JsonObject { ["domain"] = domain, ["source"] = source, ["inputs"] = inputs.DeepClone(), ["seed"] = seed, ["fuel"] = fuelLimit };
        string wire = request.ToJsonString();
        if (Encoding.UTF8.GetByteCount(wire) > MaximumBytes) throw new InvalidDataException("SCRIPT_INPUT_LIMIT");
        string runtime = Path.GetFullPath(runtimeDirectory); VerifyRuntime(runtime);
        string job = Path.Combine(Path.GetTempPath(), "kachinco-script-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(job, "bootstrap"));
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(job, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(30));
        nint limits = 0; Process? process = null;
        try
        {
            await File.WriteAllTextAsync(Path.Combine(job, "request.json"), wire, new UTF8Encoding(false), timeout.Token);
            File.Copy(Path.Combine(AppContext.BaseDirectory, "Scripting", "guest.py"), Path.Combine(job, "bootstrap", "guest.py"));
            if (domain == "pixel") File.Copy(Path.Combine(AppContext.BaseDirectory, "Scripting", "pixel_api.py"), Path.Combine(job, "bootstrap", "pixel_api.py"));
            var start = MediaProcess.StartInfo(hostPython ?? (OperatingSystem.IsWindows() ? "python" : "python3"),
                ["-I", "-S", "-B", Path.Combine(AppContext.BaseDirectory, "Scripting", "host.py"), runtime, job]);
            start.RedirectStandardInput = start.RedirectStandardOutput = true;
            start.WorkingDirectory = job;
            // Host Python may need its install system root on Windows. Nothing is
            // inherited by WASI; the host itself receives no tokens or service env.
            string? systemRoot = Environment.GetEnvironmentVariable("SystemRoot");
            start.Environment.Clear();
            if (OperatingSystem.IsWindows() && systemRoot is not null) start.Environment["SystemRoot"] = systemRoot;
            process = new Process { StartInfo = start }; process.Start();
            using var cancellation = timeout.Token.Register(() => MediaProcess.Kill(process));
            if (OperatingSystem.IsWindows()) limits = WorkerLimits.Assign(process, 1024);
            // Both streams are drained concurrently and bounded. No guest output
            // files exist, so output flooding cannot fill the operator's disk.
            var output = ReadBounded(process.StandardOutput, MaximumBytes, timeout.Token);
            var errors = ReadBounded(process.StandardError, 65536, timeout.Token);
            try
            {
                await process.StandardInput.WriteAsync(wire.AsMemory(), timeout.Token); process.StandardInput.Close();
                await Task.WhenAll(output, errors, process.WaitForExitAsync(timeout.Token));
                if (process.ExitCode != 0) throw new InvalidDataException("SCRIPT_GUEST_FAILED: " + errors.Result[^Math.Min(errors.Result.Length, 4096)..]);
                JsonNode result = Parse(output.Result);
                // Destination validation is outside the untrusted guest and runs
                // before publication or any native editor mutation.
                ScriptAuthoringAdapters.Validate(domain, result);
                var document = new JsonObject { ["format"] = "kachinco-script", ["version"] = 1, ["domain"] = domain,
                    ["source"] = source, ["inputs"] = request["inputs"]!.DeepClone(), ["seed"] = seed,
                    ["runtime"] = "cpython-3.15.2-wasi/wasmtime-51.0.0", ["result"] = result };
                if (Encoding.UTF8.GetByteCount(document.ToJsonString()) > MaximumBytes) throw new InvalidDataException("SCRIPT_DOCUMENT_LIMIT");
                return document;
            }
            finally { MediaProcess.Kill(process); await process.WaitForExitAsync(); }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { throw new InvalidDataException("SCRIPT_TIMEOUT"); }
        finally
        {
            if (process is not null) { MediaProcess.Kill(process); process.Dispose(); }
            if (limits != 0) WorkerLimits.CloseHandle(limits);
            Directory.Delete(job, true);
        }
    }

    public static JsonNode Parse(string text)
    {
        if (Encoding.UTF8.GetByteCount(text) > MaximumBytes) throw new InvalidDataException("SCRIPT_DATA_LIMIT");
        using var parsed = JsonDocument.Parse(text, new() { MaxDepth = 64 });
        CheckDuplicates(parsed.RootElement);
        return JsonNode.Parse(text, documentOptions: new() { MaxDepth = 64 }) ?? throw new InvalidDataException("SCRIPT_NULL_RESULT");
    }
    private static void CheckDuplicates(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var p in value.EnumerateObject()) { if (!keys.Add(p.Name)) throw new InvalidDataException("SCRIPT_DUPLICATE_KEY"); CheckDuplicates(p.Value); }
        }
        else if (value.ValueKind == JsonValueKind.Array) foreach (var item in value.EnumerateArray()) CheckDuplicates(item);
    }
    public static JsonObject Open(string text)
    {
        var d = Parse(text).AsObject();
        string[] fields = ["format", "version", "domain", "source", "inputs", "seed", "runtime", "result"];
        if (d.Count != fields.Length || fields.Any(k => !d.ContainsKey(k)) || d["format"]?.GetValue<string>() != "kachinco-script" ||
            d["version"]?.GetValue<int>() != 1 || !Domains.Contains(d["domain"]!.GetValue<string>()) ||
            Encoding.UTF8.GetByteCount(d["source"]!.GetValue<string>()) > 65536 || d["runtime"]!.GetValue<string>() != "cpython-3.15.2-wasi/wasmtime-51.0.0")
            throw new InvalidDataException("SCRIPT_DOCUMENT_INVALID");
        _ = d["seed"]!.GetValue<uint>();
        if (d["inputs"] is null || d["result"] is null) throw new InvalidDataException("SCRIPT_DOCUMENT_INVALID");
        ScriptAuthoringAdapters.Validate(d["domain"]!.GetValue<string>(), d["result"]!);
        return d; // Deliberately never executes source on open.
    }
    private static async Task<string> ReadBounded(StreamReader reader, int limit, CancellationToken token)
    {
        var output = new StringBuilder(); char[] chunk = new char[8192]; int n;
        while ((n = await reader.ReadAsync(chunk.AsMemory(), token)) != 0)
        {
            if (output.Length + n > limit) throw new InvalidDataException("SCRIPT_OUTPUT_LIMIT");
            output.Append(chunk, 0, n);
        }
        string value = output.ToString();
        if (Encoding.UTF8.GetByteCount(value) > limit) throw new InvalidDataException("SCRIPT_OUTPUT_LIMIT");
        return value;
    }
    private static void VerifyRuntime(string root)
    {
        if (new DirectoryInfo(root).LinkTarget is not null) throw new InvalidDataException("SCRIPT_RUNTIME_LINK");
        var manifestPath = Path.Combine(root, "runtime-manifest.json");
        if (!File.Exists(manifestPath)) throw new InvalidDataException("SCRIPT_RUNTIME_UNAVAILABLE: install the pinned WASI runtime.");
        var manifest = Parse(File.ReadAllText(manifestPath)).AsObject();
        if (manifest["version"]!.GetValue<int>() != 1 || manifest["python"]!.GetValue<string>() != "3.15.2-wasi-sdk33" || manifest["wasmtime"]!.GetValue<string>() != "51.0.0")
            throw new InvalidDataException("SCRIPT_RUNTIME_VERSION");
        var files = manifest["files"]!.AsObject();
        string expectedTree = OperatingSystem.IsWindows() ? "0dfe0ca4bfd65e1b86934be81d1ca9c8f312a68cea4894e80419fe5a8b3c921b" : "e8bba7f9fcb5adeb41328875cd1c803aaa4eed5bfef2319ed1afa0687486b8e3";
        string inventory = string.Concat(files.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => p.Key + "\0" + p.Value!.GetValue<string>() + "\n"));
        if (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(inventory))) != expectedTree)
            throw new InvalidDataException("SCRIPT_RUNTIME_UNTRUSTED_INVENTORY");
        var actual = Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories).ToArray();
        foreach (var path in actual)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new InvalidDataException("SCRIPT_RUNTIME_LINK");
            if (!File.Exists(path) || path == manifestPath) continue;
            string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            if (!files.TryGetPropertyValue(relative, out var digest) || digest is null ||
                Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))) != digest.GetValue<string>())
                throw new InvalidDataException("SCRIPT_RUNTIME_INTEGRITY");
        }
        if (actual.Count(File.Exists) != files.Count + 1) throw new InvalidDataException("SCRIPT_RUNTIME_INTEGRITY");
    }
}

public static class ScriptAuthoringAdapters
{
    public static void Validate(string domain, JsonNode result)
    {
        if (domain == "pixel") { using var program = new Kachinco.Native.NativePixelProgram(result.ToJsonString()); return; }
        if (domain == "kinetai") { KineticComposition.Validate(result.AsObject()); return; }
        if (domain is "effect" or "transition" && ScriptFramePack.IsPack(result)) { _ = ScriptFramePack.Validate(result); return; }
        if (domain == "effect") { _ = Effect(result); return; }
        if (domain == "transition")
        {
            var pair = result.AsObject();
            if (pair.Count != 2 || pair["outgoing"] is null || pair["incoming"] is null) throw new InvalidDataException("SCRIPT_TRANSITION_PAIR");
            _ = Effect(pair["outgoing"]!); _ = Effect(pair["incoming"]!); return;
        }
        if (domain != "data") throw new InvalidDataException("SCRIPT_DOMAIN");
    }
    public static EffectDefinition Effect(JsonNode value)
    {
        var decoded = EffectLibrary.Decode(Encoding.UTF8.GetBytes(value.ToJsonString()));
        if (!decoded.Success) throw new InvalidDataException(string.Join("; ", decoded.Diagnostics.Select(x => x.Message)));
        if (decoded.Value!.RecipeSource is not null) throw new InvalidDataException("SCRIPT_EFFECT_CURVES_REQUIRED");
        return decoded.Value;
    }
    public static Result<EditBatch> Plan(ProjectSnapshot snapshot, Guid sequenceId, Guid outgoing, Guid? incoming, JsonObject script)
    {
        var d = ScriptAuthoring.Open(script.ToJsonString());
        if (d["domain"]!.GetValue<string>() == "pixel") return Result<EditBatch>.Ok(new([new SetClipPixelProgram(sequenceId, outgoing, d["result"]!.ToJsonString())], snapshot.Revision));
        if (ScriptFramePack.IsPack(d["result"]!)) return Result<EditBatch>.Fail(Diagnostic.Error("SCRIPT_FRAME_MATERIALIZE", "Materialize the frame pack to a native project before placing its generated media."));
        if (d["domain"]!.GetValue<string>() == "effect") return EffectComposition.Plan(snapshot, sequenceId, outgoing, Effect(d["result"]!));
        if (d["domain"]!.GetValue<string>() != "transition" || incoming is null || incoming == outgoing)
            return Result<EditBatch>.Fail(Diagnostic.Error("SCRIPT_TARGET", "Choose two distinct visual clips for the transition."));
        var first = EffectComposition.Plan(snapshot, sequenceId, outgoing, Effect(d["result"]!["outgoing"]!));
        if (!first.Success) return first;
        var second = EffectComposition.Plan(snapshot, sequenceId, incoming.Value, Effect(d["result"]!["incoming"]!));
        if (!second.Success) return second;
        var commands = first.Value!.Commands.AddRange(second.Value!.Commands);
        return Result<EditBatch>.Ok(new(commands, snapshot.Revision));
    }
}
