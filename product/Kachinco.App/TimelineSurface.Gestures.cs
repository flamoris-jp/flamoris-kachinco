using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Kachinco.Core;
using Track = Kachinco.Core.Track;

namespace Kachinco.App;

public partial class TimelineSurface
{
    private TrackDragState? trackDrag;
    private Line? trackMarker;
    private Line? trimMarker;
    private TextBlock? trimFeedback;

    private void AttachTrackDrag(StackPanel panel, Track track)
    {
        // Keep the enable checkbox independent; the name/grip is the drag surface.
        panel.Children.RemoveAt(1);
        var text = new FrameworkElementFactory(typeof(TextBlock));
        text.SetValue(TextBlock.TextProperty, "↕ " + track.Name);
        text.SetValue(TextBlock.ForegroundProperty, Brushes.LightGray);
        text.SetValue(TextBlock.FontSizeProperty, 10d);
        text.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        text.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        border.AppendChild(text);
        var thumb = new Thumb { Height = 32, Cursor = Cursors.SizeNS, Tag = track.Id,
            Template = new ControlTemplate(typeof(Thumb)) { VisualTree = border },
            ToolTip = EditorText.Choose("ドラッグしてトラックの上下順を変更（同じ種類の行へ）",
                "Drag to reorder tracks (drop on the same track kind)") };
        thumb.DragStarted += (_, _) =>
        {
            if (project is null || sequence is null || HasActiveGesture) { thumb.CancelDrag(); return; }
            followSuspended = true;
            trackDrag = new(track.Id, thumb, Mouse.GetPosition(TrackHeaders));
            Focus();
        };
        thumb.DragDelta += (_, _) =>
        {
            if (trackDrag is not { } moving) return;
            var pointer = Mouse.GetPosition(TrackHeaders);
            if (Math.Abs(pointer.Y - moving.Start.Y) >= SystemParameters.MinimumVerticalDragDistance)
                UpdateTrackPreview(pointer.Y);
        };
        thumb.DragCompleted += (_, e) =>
        {
            if (trackDrag is not { } moving) return;
            trackDrag = null;
            ClearTrackMarker();
            if (!e.Canceled && moving.Plan is { Success: true } plan) Dispatch(plan);
            else Rebuild();
        };
        panel.Children.Add(thumb);
    }

    private void UpdateTrackPreview(double y)
    {
        if (trackDrag is not { } moving || sequence is null) return;
        ClearTrackMarker();
        moving.Plan = null;
        int row = geometry.HitRow(y);
        var lanes = TimelineLanes.Create(sequence);
        if (row < 0 || lanes[row].TrackId is not { } target)
        { moving.Thumb.Cursor = Cursors.No; return; }
        var bounds = geometry.Row(row);
        bool above = y < bounds.Top + bounds.Height / 2;
        var plan = TimelineGestures.ReorderTrack(sequence, moving.TrackId, target, above);
        moving.Plan = plan;
        moving.Thumb.Cursor = plan.Success ? Cursors.SizeNS : Cursors.No;
        if (!plan.Success) return;
        double edge = above ? bounds.Top : bounds.Bottom;
        trackMarker = new Line { X1 = 0, X2 = TimelineTrackGeometry.HeaderWidth,
            Y1 = edge, Y2 = edge, Stroke = Brushes.Gold, StrokeThickness = 3, IsHitTestVisible = false };
        Panel.SetZIndex(trackMarker, 5);
        TrackHeaders.Children.Add(trackMarker);
    }

    private void ClearTrackMarker()
    {
        if (trackMarker is not null) TrackHeaders.Children.Remove(trackMarker);
        trackMarker = null;
    }

    private void UpdateTrimPreview()
    {
        if (drag is not { Edge: { } edge } current || project is null || sequence is null) return;
        var clip = current.Visual.Clip;
        var track = sequence.Tracks.First(t => t.Id == current.Visual.TrackId);
        var asset = project.Assets.First(a => a.Id == clip.MediaAssetId);
        var bounds = TimelineGestures.TrimBounds(sequence, track, clip, asset, edge);
        if (!bounds.Success)
        {
            current.TrimPlan = new(null, bounds.Diagnostics);
            ShowTrimFeedback(current, edge == TrimEdge.Start ? clip.StartTicks : clip.EndTicks,
                EditorText.Choose("既存の重なりを解消してください", "Resolve the existing overlap"), false);
            return;
        }
        try
        {
            long original = edge == TrimEdge.Start ? clip.StartTicks : clip.EndTicks;
            long candidate = Math.Max(0, checked(original + viewport.DeltaPixelsToTicks((decimal)current.DeltaX)));
            // Snap only to legal targets, during preview as well as commit.
            long snapped = SnappingEnabled ? TimelineSnapping.Snap(candidate, SnapThresholdPixels, viewport,
                TimelineEditPlanner.SnapTargets(sequence, clip.Id, playheadTicks)
                    .Where(t => t >= bounds.Value.Minimum && t <= bounds.Value.Maximum)).Ticks : candidate;
            long effective = Math.Clamp(snapped, bounds.Value.Minimum, bounds.Value.Maximum);
            if (current.TrimTicks != effective)
            {
                current.TrimTicks = effective;
                current.TrimPlan = effective == original ? null :
                    TimelineEditPlanner.Trim(project, sequence.Id, clip.Id, edge, effective);
            }
            bool valid = current.TrimPlan is not { Success: false };
            if (valid)
            {
                long start = edge == TrimEdge.Start ? effective : clip.StartTicks;
                long end = edge == TrimEdge.End ? effective : clip.EndTicks;
                Canvas.SetLeft(current.Element, ToDouble(viewport.TicksToPixels(start)));
                current.Element.Width = ToDouble(viewport.TicksToPixels(end - start));
            }
            string hint = !valid ? EditorText.Choose("この範囲には変更できません", "This trim range is unavailable") :
                effective != snapped ? EditorText.Choose("変更できる範囲の端", "Trim limit") :
                snapped != candidate ? EditorText.Choose("スナップ", "Snap") :
                EditorText.Choose("長さ変更", "Trim");
            ShowTrimFeedback(current, effective, hint, valid);
        }
        catch (OverflowException)
        {
            current.TrimTicks = null;
            current.TrimPlan = Result<TrimClip>.Fail(Diagnostic.Error("INVALID_TRIM", "Trim edge is outside the supported range.", clip.Id));
            ShowTrimFeedback(current, originalTicks(), EditorText.Choose("範囲外", "Out of range"), false);
        }
        long originalTicks() => edge == TrimEdge.Start ? clip.StartTicks : clip.EndTicks;
    }

    private void ShowTrimFeedback(DragState current, long ticks, string text, bool valid)
    {
        ClearTrimFeedback();
        var row = geometry.Row(current.Visual.Row);
        double x = ToDouble(viewport.TicksToPixels(ticks));
        var color = valid ? Brushes.Gold : Brushes.OrangeRed;
        current.Thumb.Cursor = valid ? Cursors.SizeWE : Cursors.No;
        trimMarker = new Line { X1 = x, X2 = x, Y1 = row.Top, Y2 = row.Bottom,
            Stroke = color, StrokeThickness = 2, IsHitTestVisible = false };
        trimFeedback = new TextBlock { Text = text + " · " + FormatTime(ticks), Foreground = color,
            Background = new SolidColorBrush(Color.FromArgb(220, 25, 28, 34)), FontSize = 11, IsHitTestVisible = false };
        Canvas.SetLeft(trimFeedback, Math.Clamp(x + 6, HorizontalScroll.Value,
            HorizontalScroll.Value + Math.Max(0, TimelineViewportHost.ActualWidth - 220)));
        Canvas.SetTop(trimFeedback, row.Top);
        Panel.SetZIndex(trimMarker, 6); Panel.SetZIndex(trimFeedback, 6);
        TimelineCanvas.Children.Add(trimMarker); TimelineCanvas.Children.Add(trimFeedback);
    }

    private void ClearTrimFeedback()
    {
        if (trimMarker is not null) TimelineCanvas.Children.Remove(trimMarker);
        if (trimFeedback is not null) TimelineCanvas.Children.Remove(trimFeedback);
        trimMarker = null; trimFeedback = null;
    }

    private sealed class TrackDragState(Guid trackId, Thumb thumb, Point start)
    {
        public Guid TrackId { get; } = trackId;
        public Thumb Thumb { get; } = thumb;
        public Point Start { get; } = start;
        public Result<ReorderTrack>? Plan { get; set; }
    }
}
