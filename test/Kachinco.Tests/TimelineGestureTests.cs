using Kachinco.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Kachinco.Tests;

[TestClass]
public sealed class TimelineGestureTests
{
    [TestMethod]
    public void TrackReorderUsesBottomToTopIndicesAndPreservesNativeHistory()
    {
        var f = new Fixture(); var v2 = Fixture.Id(20); var v3 = Fixture.Id(21);
        Assert.IsTrue(f.Edit(new AddTrack(f.SequenceId, v2, "V2", TrackKind.Video),
            new AddTrack(f.SequenceId, v3, "V3", TrackKind.Video)).Success);
        var before = NativeProjectCodec.Serialize(f.Project).Value;
        var sequence = f.Project.Sequences[0];
        var command = TimelineGestures.ReorderTrack(sequence, f.VideoTrackId, v3, true);
        Assert.IsTrue(command.Success); Assert.AreEqual(4, command.Value!.NewIndex);
        Assert.IsTrue(f.Edit(command.Value).Success);
        Assert.AreEqual(f.VideoTrackId, f.Project.Sequences[0].Tracks[^1].Id);
        CollectionAssert.AreEqual(sequence.Tracks[0].Clips.Select(c => c.Id).ToArray(),
            f.Project.Sequences[0].Tracks[^1].Clips.Select(c => c.Id).ToArray());
        Assert.AreEqual(sequence.Tracks[0].Name, f.Project.Sequences[0].Tracks[^1].Name);
        Assert.IsTrue(f.Session.Undo().Success);
        Assert.AreEqual(before, NativeProjectCodec.Serialize(f.Project).Value);
        Assert.IsTrue(f.Session.Redo().Success);
        var down = TimelineGestures.ReorderTrack(f.Project.Sequences[0], f.VideoTrackId, v2, false);
        Assert.IsTrue(down.Success); Assert.AreEqual(2, down.Value!.NewIndex);
        Assert.IsTrue(f.Edit(down.Value).Success);
        Assert.AreEqual(f.VideoTrackId, f.Project.Sequences[0].Tracks[2].Id);
        Assert.AreEqual("TRACK_KIND_MISMATCH", TimelineGestures.ReorderTrack(sequence,
            f.VideoTrackId, f.AudioTrackId, true).Diagnostics[0].Code);
        Assert.AreEqual("REORDER_UNCHANGED", TimelineGestures.ReorderTrack(sequence,
            v2, v3, false).Diagnostics[0].Code);
    }

    [TestMethod]
    public void TrimBoundsStopAtNeighborsWithoutMovingOrOverlappingThem()
    {
        var f = new Fixture();
        Assert.IsTrue(f.Edit(new TrimClip(f.SequenceId, f.ClipId, 2 * Fixture.T, 2 * Fixture.T, 3 * Fixture.T),
            new InsertClip(f.SequenceId, f.VideoTrackId,
                Fixture.Clip(Fixture.Id(20), f.MovId, 0, 0, Fixture.T)),
            new InsertClip(f.SequenceId, f.VideoTrackId,
                Fixture.Clip(Fixture.Id(21), f.MovId, 6 * Fixture.T, 0, Fixture.T))).Success);
        var sequence = f.Project.Sequences[0]; var track = sequence.Tracks[0]; var clip = f.VideoClip;
        var asset = f.Project.Assets.First(a => a.Id == f.MovId);
        var start = TimelineGestures.TrimBounds(sequence, track, clip, asset, TrimEdge.Start).Value;
        var end = TimelineGestures.TrimBounds(sequence, track, clip, asset, TrimEdge.End).Value;
        Assert.AreEqual(Fixture.T, start.Minimum); Assert.AreEqual(5 * Fixture.T - 1, start.Maximum);
        Assert.AreEqual(2 * Fixture.T + 1, end.Minimum); Assert.AreEqual(6 * Fixture.T, end.Maximum);
        var trim = TimelineEditPlanner.Trim(f.Project, f.SequenceId, f.ClipId, TrimEdge.End, end.Maximum);
        Assert.IsTrue(trim.Success); Assert.IsTrue(f.Edit(trim.Value!).Success);
        Assert.AreEqual(6 * Fixture.T, f.VideoClip.EndTicks);
        Assert.AreEqual(track.Clips[1], f.Project.Sequences[0].Tracks[0].Clips[1]);
        Assert.AreEqual(track.Clips[2], f.Project.Sequences[0].Tracks[0].Clips[2]);
    }

    [TestMethod]
    public void SourceSpeedRemainderAndStillImageLimitsUseNativeValidCommands()
    {
        var f = new Fixture();
        Assert.IsTrue(f.Edit(new TrimClip(f.SequenceId, f.ClipId, 2 * Fixture.T, Fixture.T, 4 * Fixture.T - 1),
            new SetClipSpeed(f.SequenceId, f.ClipId, 2)).Success);
        var sequence = f.Project.Sequences[0]; var clip = f.VideoClip;
        var bounds = TimelineGestures.TrimBounds(sequence, sequence.Tracks[0], clip,
            f.Project.Assets[0], TrimEdge.Start).Value;
        Assert.AreEqual(2 * Fixture.T - Fixture.T / 2, bounds.Minimum);
        Assert.IsTrue(TimelineEditPlanner.Trim(f.Project, f.SequenceId, f.ClipId, TrimEdge.Start, bounds.Minimum).Success);
        bounds = TimelineGestures.TrimBounds(sequence, sequence.Tracks[0], clip,
            f.Project.Assets[0], TrimEdge.End).Value;
        Assert.IsTrue(TimelineEditPlanner.Trim(f.Project, f.SequenceId, f.ClipId, TrimEdge.End, bounds.Maximum).Success);

        var image = Fixture.Id(22); var imageClip = Fixture.Id(23); var track = Fixture.Id(24);
        Assert.IsTrue(f.Edit(new RegisterMedia(new(image, "Image", "image.png", MediaKind.Image, Fixture.T)),
            new AddTrack(f.SequenceId, track, "Still", TrackKind.Video),
            new InsertClip(f.SequenceId, track, Fixture.Clip(imageClip, image, Fixture.T, 0, 2 * Fixture.T))).Success);
        sequence = f.Project.Sequences[0]; var still = sequence.Tracks[^1].Clips[0];
        bounds = TimelineGestures.TrimBounds(sequence, sequence.Tracks[^1], still,
            f.Project.Assets.First(a => a.Id == image), TrimEdge.End).Value;
        Assert.AreEqual(sequence.DurationTicks, bounds.Maximum);
        Assert.IsTrue(TimelineEditPlanner.Trim(f.Project, f.SequenceId, imageClip, TrimEdge.End, bounds.Maximum).Success);
    }
}
