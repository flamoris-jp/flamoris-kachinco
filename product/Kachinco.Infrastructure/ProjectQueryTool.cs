using System.Globalization;
using System.Text;
using System.Text.Json;
using Flamoris.Mcp.Core;
using Kachinco.Core;

namespace Kachinco.Infrastructure;

// Query projections of the one native snapshot; no project/file/history authority.
internal static class ProjectQueryTool
{
    private const int MaximumFullBytes = 512 * 1024;
    private const int MaximumPageBytes = 256 * 1024;
    private const int MaximumItems = 64;
    private sealed record Input(string View, Guid? SequenceId, Guid? TrackId, int Offset, int Limit);
    private static readonly JsonElement Schema = JsonSerializer.SerializeToElement(new {
        type = "object", additionalProperties = false,
        properties = new {
            view = new { type = "string", @enum = new[] { "full", "summary", "assets", "sequences", "tracks", "clips", "captions" } },
            sequenceId = new { type = "string", format = "uuid" },
            trackId = new { type = "string", format = "uuid" },
            offset = new { type = "integer", minimum = 0, maximum = int.MaxValue },
            limit = new { type = "integer", minimum = 1, maximum = MaximumItems },
        }
    });

    internal static HostTool Create(EditorSession session, Func<object> editorContext, Func<object, JsonElement> json) =>
        new HostTool<Input>("get_project",
            "Inspect the native project. Default full is bounded to 512 KiB; use summary or paged assets/sequences/tracks/clips/captions for large projects. Pin the returned revision across pages. Metadata views omit embedded programs/outlines.",
            Schema, OperationKind.Query, Decode,
            (context, input, token) => context.ReadAsync(() => {
                var snapshot = session.GetProject();
                string revision = snapshot.Revision.ToString(CultureInfo.InvariantCulture);
                var project = snapshot.Project!;
                if (input.View == "full")
                {
                    var encoded = ProjectJson.Serialize(project);
                    if (!encoded.Success || encoded.Value is null) throw new McpFault("project_serialization_failed");
                    if (Encoding.UTF8.GetByteCount(encoded.Value) > MaximumFullBytes)
                        throw new McpFault("project_snapshot_too_large");
                    var document = JsonSerializer.Deserialize<JsonElement>(encoded.Value);
                    return Bounded(json(new { revision, project = document, context = editorContext(),
                        snapshot.CanUndo, snapshot.CanRedo }), MaximumFullBytes, "project_snapshot_too_large");
                }
                if (input.View == "summary")
                    return Bounded(json(new { view = "summary", revision, project = new {
                        project.Id, project.Name, assetCount = project.Assets.Length,
                        sequenceCount = project.Sequences.Length }, context = editorContext(),
                        snapshot.CanUndo, snapshot.CanRedo }), MaximumPageBytes, "project_query_too_large");

                object[] Page<T>(IEnumerable<T> values, Func<T, object> select, out int total)
                {
                    var ordered = values.ToArray();
                    total = ordered.Length;
                    if (input.Offset > total) throw new McpFault(McpErrors.InvalidRequest);
                    return ordered.Skip(input.Offset).Take(input.Limit).Select(select).ToArray();
                }
                Sequence Sequence() => project.Sequences.FirstOrDefault(s => s.Id == input.SequenceId)
                    ?? throw new McpFault("sequence_not_found");
                Track Track() => Sequence().Tracks.FirstOrDefault(t => t.Id == input.TrackId)
                    ?? throw new McpFault("track_not_found");
                int total;
                object[] items = input.View switch {
                    "assets" => Page(project.Assets.OrderBy(a => a.Id.ToString("D"), StringComparer.Ordinal),
                        a => new { a.Id, a.Name, a.SourcePath, a.Kind, a.DurationTicks, a.SampleRate, a.Channels,
                            a.MaskSourcePath, hasTextComposition = a.TextComposition is not null,
                            hasProvenance = a.Provenance is not null }, out total),
                    "sequences" => Page(project.Sequences.OrderBy(s => s.Id.ToString("D"), StringComparer.Ordinal),
                        s => new { s.Id, s.Name, s.Settings, s.DurationTicks, trackCount = s.Tracks.Length,
                            clipCount = s.Tracks.Sum(t => t.Clips.Length), captionCount = s.Tracks.Sum(t => t.Captions.Length),
                            clapperCount = s.Clappers.Length, recipeCount = s.Recipes.Length }, out total),
                    "tracks" => Page(Sequence().Tracks, t => new { t.Id, t.Name, t.Kind, t.Enabled,
                        clipCount = t.Clips.Length, captionCount = t.Captions.Length }, out total),
                    "clips" => Page(Track().Clips.OrderBy(c => c.StartTicks).ThenBy(c => c.Id.ToString("D"), StringComparer.Ordinal),
                        c => new { c.Id, c.MediaAssetId, c.StartTicks, c.SourceInTicks, c.DurationTicks,
                            c.Enabled, c.PlaybackRate, c.SourceDurationTicks, c.FrameWarp,
                            appearance = new { c.Appearance.Transform, c.Appearance.Opacity, c.Appearance.Blend,
                                automationCurveCount = c.Appearance.Automation.Length },
                            audio = new { c.Audio.Gain, c.Audio.Muted, volumePointCount = c.Audio.VolumePoints.Length },
                            hasPixelProgram = c.PixelProgram is not null }, out total),
                    "captions" => Page(Track().Captions.OrderBy(c => c.StartTicks).ThenBy(c => c.Id.ToString("D"), StringComparer.Ordinal),
                        c => new { c.Id, c.StartTicks, c.DurationTicks, c.Text, c.Enabled, c.Style }, out total),
                    _ => throw new McpFault(McpErrors.InvalidRequest),
                };
                return Bounded(json(new { view = input.View, revision, projectId = project.Id,
                    sequenceId = input.SequenceId, trackId = input.TrackId, items, total,
                    offset = input.Offset, limit = input.Limit,
                    nextOffset = input.Offset + items.Length < total ? (int?)(input.Offset + items.Length) : null,
                    context = editorContext(), snapshot.CanUndo, snapshot.CanRedo }),
                    MaximumPageBytes, "project_query_too_large");
            }), foreground: false);

    private static JsonElement Bounded(JsonElement value, int maximum, string error)
    {
        if (Encoding.UTF8.GetByteCount(value.GetRawText()) > maximum) throw new McpFault(error);
        return value;
    }

    private static Input Decode(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) throw new JsonException();
        var fields = value.EnumerateObject().Select(p => p.Name).ToArray();
        string[] allowed = ["view", "sequenceId", "trackId", "offset", "limit"];
        if (fields.Distinct(StringComparer.Ordinal).Count() != fields.Length || fields.Any(p => !allowed.Contains(p)))
            throw new JsonException();
        string view = value.TryGetProperty("view", out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()! : fields.Contains("view") ? throw new JsonException() : "full";
        if (!new[] { "full", "summary", "assets", "sequences", "tracks", "clips", "captions" }.Contains(view))
            throw new JsonException();
        Guid? Id(string key)
        {
            if (!value.TryGetProperty(key, out var item)) return null;
            if (item.ValueKind != JsonValueKind.String || !item.TryGetGuid(out var id) || id == Guid.Empty)
                throw new JsonException();
            return id;
        }
        int Number(string key, int fallback, int minimum, int maximum)
        {
            if (!value.TryGetProperty(key, out var item)) return fallback;
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int n) || n < minimum || n > maximum)
                throw new JsonException();
            return n;
        }
        Guid? sequence = Id("sequenceId"), track = Id("trackId");
        bool needsSequence = view is "tracks" or "clips" or "captions";
        bool needsTrack = view is "clips" or "captions";
        if (sequence.HasValue != needsSequence || track.HasValue != needsTrack ||
            ((view is "full" or "summary") && fields.Any(p => p != "view"))) throw new JsonException();
        return new(view, sequence, track, Number("offset", 0, 0, int.MaxValue), Number("limit", 32, 1, MaximumItems));
    }
}
