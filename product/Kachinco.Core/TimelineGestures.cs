namespace Kachinco.Core;

// Transient authoring bounds. Native TrimClip remains the final validator/authority.
public readonly record struct TimelineTrimBounds(long Minimum, long Maximum);

public static class TimelineGestures
{
    public static Result<TimelineTrimBounds> TrimBounds(Sequence sequence, Track track, Clip clip,
        MediaAsset asset, TrimEdge edge)
    {
        long span = clip.SourceOutTicks - clip.SourceInTicks;
        long removable = Math.Min(clip.DurationTicks - 1, (span - 1) / clip.PlaybackRate);
        long minimum, maximum;
        if (edge == TrimEdge.Start)
        {
            minimum = clip.StartTicks - Math.Min(clip.StartTicks, clip.SourceInTicks / clip.PlaybackRate);
            maximum = clip.StartTicks + removable;
            foreach (var other in track.Clips.Where(c => c.Id != clip.Id && c.StartTicks < clip.EndTicks))
                minimum = Math.Max(minimum, other.EndTicks);
        }
        else
        {
            minimum = clip.EndTicks - removable;
            long sourceLimit = asset.Kind == MediaKind.Image ? long.MaxValue : asset.DurationTicks;
            long extension = Math.Min(sequence.DurationTicks - clip.EndTicks,
                (sourceLimit - clip.SourceOutTicks) / clip.PlaybackRate);
            maximum = clip.EndTicks + extension;
            foreach (var other in track.Clips.Where(c => c.Id != clip.Id && c.EndTicks > clip.StartTicks))
                maximum = Math.Min(maximum, other.StartTicks);
        }
        return minimum <= maximum ? Result<TimelineTrimBounds>.Ok(new(minimum, maximum)) :
            Result<TimelineTrimBounds>.Fail(Diagnostic.Error("CLIP_OVERLAP",
                "Resolve the existing overlap before trimming this edge.", clip.Id));
    }

    public static Result<ReorderTrack> ReorderTrack(Sequence sequence, Guid trackId,
        Guid targetId, bool above)
    {
        int source = Array.FindIndex(sequence.Tracks.ToArray(), t => t.Id == trackId);
        int target = Array.FindIndex(sequence.Tracks.ToArray(), t => t.Id == targetId);
        if (source < 0 || target < 0)
            return Result<ReorderTrack>.Fail(Diagnostic.Error("TRACK_NOT_FOUND", "Track not found."));
        if (sequence.Tracks[source].Kind != sequence.Tracks[target].Kind)
            return Result<ReorderTrack>.Fail(Diagnostic.Error("TRACK_KIND_MISMATCH",
                "Drop between tracks of the same kind.", trackId));
        int index = target + (above ? 1 : 0) - (source < target ? 1 : 0);
        if (source == target || source == index)
            return Result<ReorderTrack>.Fail(Diagnostic.Error("REORDER_UNCHANGED", "Track order is unchanged.", trackId));
        return Result<ReorderTrack>.Ok(new(sequence.Id, trackId, index));
    }
}
