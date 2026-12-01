using System.Collections.Immutable;

namespace Kachinco.Core;

// Typed contracts: adapters never receive mutable domain objects or a generic setter.
public abstract record EditCommand;
public sealed record CreateProject(Guid ProjectId, string Name) : EditCommand;
public sealed record CreateSequence(Guid SequenceId, string Name, SequenceSettings Settings, long DurationTicks) : EditCommand;
public sealed record SetSequenceDuration(Guid SequenceId, long DurationTicks) : EditCommand;
public sealed record RegisterMedia(MediaAsset Asset) : EditCommand;
// Embedded geometry only; no caller-supplied filesystem path or media probe.
public sealed record RegisterKineticText(Guid MediaAssetId, string Name, string TextComposition) : EditCommand;
public sealed record UnregisterMedia(Guid MediaAssetId) : EditCommand;
public sealed record SetTitleImage(Guid SequenceId, TitleImageSelection? Selection) : EditCommand;
public sealed record ReserveTitleFrame(Guid SequenceId, Guid TrackId, Guid ClipId) : EditCommand;
public sealed record ReleaseTitleFrame(Guid SequenceId) : EditCommand;
// Incoming opacity is an ordinary editable curve; no second transition renderer.
public sealed record ApplyCrossfade(Guid SequenceId, Guid OutgoingClipId, Guid IncomingClipId,
    long DurationTicks, Guid StartPointId, Guid EndPointId) : EditCommand;
public sealed record RelinkMedia(Guid MediaAssetId, string SourcePath, long DurationTicks,
    int? SampleRate = null, int? Channels = null) : EditCommand;
public sealed record AddTrack(Guid SequenceId, Guid TrackId, string Name, TrackKind Kind) : EditCommand;
public sealed record InsertClip(Guid SequenceId, Guid TrackId, Clip Clip) : EditCommand;
public sealed record MoveClip(Guid SequenceId, Guid ClipId, Guid TargetTrackId, long StartTicks) : EditCommand;
public sealed record RippleReorderClip(Guid SequenceId, Guid ClipId, Guid? BeforeClipId) : EditCommand;
public sealed record TrimClip(Guid SequenceId, Guid ClipId, long StartTicks, long SourceInTicks, long DurationTicks) : EditCommand;
public sealed record SetClipSpeed(Guid SequenceId, Guid ClipId, int PlaybackRate) : EditCommand;
public sealed record SetClipPixelProgram(Guid SequenceId, Guid ClipId, string? PixelProgram) : EditCommand;
public sealed record SetClipFrameWarp(Guid SequenceId, Guid ClipId, FrameWarp? FrameWarp) : EditCommand;
public sealed record SplitClip(Guid SequenceId, Guid ClipId, long SplitTicks, Guid RightClipId) : EditCommand;
public sealed record DeleteClip(Guid SequenceId, Guid ClipId) : EditCommand;
public sealed record SetClipProperties(Guid SequenceId, Guid ClipId, bool Enabled, ClipAppearance Appearance, AudioProperties Audio) : EditCommand;
public sealed record AddClipVolumePoint(Guid SequenceId, Guid ClipId, VolumePoint Point) : EditCommand;
public sealed record UpdateClipVolumePoint(Guid SequenceId, Guid ClipId, VolumePoint Point) : EditCommand;
public sealed record DeleteClipVolumePoint(Guid SequenceId, Guid ClipId, Guid PointId) : EditCommand;
public sealed record SetClipPropertyCurve(Guid SequenceId, Guid ClipId, PropertyCurve Curve) : EditCommand;
public sealed record AddClipPropertyPoint(Guid SequenceId, Guid ClipId, VisualProperty Property, PropertyPoint Point) : EditCommand;
public sealed record UpdateClipPropertyPoint(Guid SequenceId, Guid ClipId, VisualProperty Property, PropertyPoint Point) : EditCommand;
public sealed record DeleteClipPropertyPoint(Guid SequenceId, Guid ClipId, VisualProperty Property, Guid PointId) : EditCommand;
public sealed record SetTrackEnabled(Guid SequenceId, Guid TrackId, bool Enabled) : EditCommand;
public sealed record ReorderTrack(Guid SequenceId, Guid TrackId, int NewIndex) : EditCommand;
public sealed record AddCaption(Guid SequenceId, Guid TrackId, Caption Caption) : EditCommand;
public sealed record UpdateCaption(Guid SequenceId, Guid CaptionId, long StartTicks, long DurationTicks, string Text, bool Enabled) : EditCommand;
public sealed record SetCaptionStyle(Guid SequenceId, Guid CaptionId, CaptionStyle? Style) : EditCommand;
public sealed record PatchCaptionStyles(Guid SequenceId, ImmutableArray<Guid> CaptionIds, CaptionStylePatch Patch) : EditCommand;
public sealed record DeleteCaption(Guid SequenceId, Guid CaptionId) : EditCommand;

public sealed record EditBatch(ImmutableArray<EditCommand> Commands, long? ExpectedRevision = null, bool DryRun = false);
public sealed record EditResult(bool Success, long Revision, ImmutableArray<Diagnostic> Diagnostics);
public sealed record ProjectSnapshot(long Revision, Project? Project, bool CanUndo, bool CanRedo);


public sealed record SetTextComposition(Guid MediaAssetId, string TextComposition) : EditCommand;
