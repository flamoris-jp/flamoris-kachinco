using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Flamoris.Mcp.Core;
using Kachinco.Core;

namespace Kachinco.Infrastructure;

public static class WorkspaceMediaImportMcpTools
{
    public sealed record BeginInput(Guid JobId, string RelativeName, long SizeBytes, string Sha256);
    public sealed record IdInput(Guid JobId);
    public sealed record FinishInput(Guid JobId, string ReadyVersion);
    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = JsonNumberHandling.AllowReadingFromString, RespectRequiredConstructorParameters = true };
    public static IReadOnlyList<HostTool> Create(EditorSession session, Func<WorkspaceMediaImportStore> store, Action changed)
    {
        JsonElement Json(object value) => JsonSerializer.SerializeToElement(value, Wire);
        return [
            new HostTool<BeginInput>("media_import_begin", "Prepare existing write-once workspace media, without transferring bytes. Edit and current guards required. Max 10 GiB; preparation never edits or saves. Caller jobId becomes asset ID. Operator configuration required.",
                Schema<BeginInput>(), OperationKind.Mutation, Decode<BeginInput>,
                (context, input, token) => context.CommitAsync(() => Json(store().Begin(input.JobId, input.RelativeName, input.SizeBytes, input.Sha256, session.GetProject(), session.DocumentToken))), foreground: false),
            new HostTool<IdInput>("media_import_status", "Read an owned bounded import status/receipt under Edit guards. Committed is historical; currentAsset may be absent after Undo. No raw bytes or absolute source paths.",
                Schema<IdInput>(), OperationKind.Mutation, Decode<IdInput>,
                (context, input, token) => context.CommitAsync(() => Json(store().Status(input.JobId, session.GetProject(), session.DocumentToken))), foreground: false),
            new HostTool<FinishInput>("media_import_finish", "Explicitly commit one Ready import with its readyVersion and fresh guards through ordinary RegisterMedia/Undo/Redo. Does not insert a clip. Consumed IDs never replay, including after Undo. Unknown outcomes require inspection.",
                Schema<FinishInput>(), OperationKind.Mutation, Decode<FinishInput>, async (context, input, token) => {
                    await context.ReadAsync(() => Json(new { ready = true }));
                    var owner = store();
                    var prepared = await owner.PrepareFinishAsync(input.JobId, input.ReadyVersion, token);
                    return await context.CommitAsync(() => {
                        long before = session.GetProject().Revision;
                        try { return Json(owner.Finish(prepared, session, token)); }
                        finally { if (session.GetProject().Revision != before) try { changed(); } catch { /* notification cannot uncommit */ } }
                    });
                }),
            new HostTool<IdInput>("media_import_cancel", "Cancel unfinished import preparation. Wait for Cancelled after Cancelling. Never deletes original media and never implicitly undoes a committed registration.",
                Schema<IdInput>(), OperationKind.Mutation, Decode<IdInput>,
                (context, input, token) => context.CommitAsync(() => Json(store().Cancel(input.JobId, session.GetProject(), session.DocumentToken))), foreground: false)
        ];
    }
    public static JsonElement Schema<T>()
    {
        var schema = McpTypedSchema.Describe(typeof(T));
        var p = schema["properties"]!.AsObject();
        if (p["sha256"] is { } sha) { sha["pattern"] = "^[0-9a-f]{64}$"; sha["maxLength"] = 64; }
        if (p["sizeBytes"] is { } size) { size["pattern"] = "^(0|[1-9][0-9]*)$"; size["maxLength"] = 19; }
        if (p["relativeName"] is { } name) { name["minLength"] = 1; name["maxLength"] = 1024; }
        if (p["readyVersion"] is { } version) { version["pattern"] = "^[0-9a-f]{32}$"; version["maxLength"] = 32; }
        return JsonSerializer.SerializeToElement(schema);
    }
    private static T Decode<T>(JsonElement value)
    {
        McpTypedSchema.Validate(typeof(T), value);
        if (value.TryGetProperty("sizeBytes", out var size) && (size.GetString() is not { } text ||
            !long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long n) || n.ToString(CultureInfo.InvariantCulture) != text)) throw new JsonException();
        return value.Deserialize<T>(Wire) ?? throw new JsonException();
    }
}
