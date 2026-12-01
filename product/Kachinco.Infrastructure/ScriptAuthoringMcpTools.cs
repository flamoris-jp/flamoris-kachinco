using System.Text.Json;
using System.Text.Json.Nodes;
using Flamoris.Mcp.Core;
namespace Kachinco.Infrastructure;
public static class ScriptAuthoringMcpTools
{
    public static HostTool CreateOutlines() => new HostTool<string>("text_outlines",
        "Return actual native text/Glyph contours as editable numeric data. No project mutation or user file paths.",
        JsonSerializer.SerializeToElement(new { type = "object", additionalProperties = false, required = new[] { "compositionJson" },
            properties = new { compositionJson = new { type = "string", maxLength = ScriptAuthoring.MaximumBytes } } }),
        OperationKind.Query, value => {
            if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Count() != 1) throw new JsonException();
            return value.GetProperty("compositionJson").GetString() ?? throw new JsonException();
        }, (context, value, token) => context.ReadAsync(() => {
            token.ThrowIfCancellationRequested();
            var document = KineticComposition.Parse(value);
            using var renderer = new Kachinco.Native.NativeKineticRenderer(forceWarp: OperatingSystem.IsWindows());
            return JsonSerializer.SerializeToElement(renderer.Outlines(document.ToJsonString()));
        }));
    private sealed record Input(string Domain, string Source, JsonNode Inputs, uint Seed);
    public static HostTool Create(string? runtimeRoot = null) => new HostTool<Input>("author_script",
        "Run Python in the shared WASI authoring sandbox over explicit JSON snapshots. Returns a validated script document; no project edits, host file/network access or automatic execution on open. Apply via ordinary native editing commands.",
        JsonSerializer.SerializeToElement(new { type = "object", additionalProperties = false, required = new[] { "domain", "source", "inputs" },
            properties = new { domain = new { type = "string", @enum = new[] { "kinetai", "effect", "transition", "data", "pixel" } }, source = new { type = "string", maxLength = 65536 },
                inputs = new { type = "object" }, seed = new { type = "integer", minimum = 0, maximum = uint.MaxValue } } }),
        OperationKind.Query, value => {
            if (value.ValueKind != JsonValueKind.Object || value.EnumerateObject().Any(p => p.Name is not ("domain" or "source" or "inputs" or "seed"))) throw new JsonException();
            _ = ScriptAuthoring.Parse(value.GetRawText());
            var inputs = value.GetProperty("inputs"); if (inputs.ValueKind != JsonValueKind.Object) throw new JsonException();
            return new(value.GetProperty("domain").GetString()!, value.GetProperty("source").GetString()!, JsonNode.Parse(inputs.GetRawText())!,
                value.TryGetProperty("seed", out var seed) ? seed.GetUInt32() : 1);
        }, async (context, input, token) => {
            var result = await new ScriptAuthoring(runtimeRoot ?? ScriptAuthoring.DefaultRuntimeDirectory)
                .RunAsync(input.Domain, input.Source, input.Inputs, input.Seed, token);
            return await context.ReadAsync(() => JsonSerializer.SerializeToElement(result));
        });
}
