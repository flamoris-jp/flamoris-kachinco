using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Kachinco.App;
using Kachinco.Core;

internal static class TimelineGestureChecks
{
    public static async Task Run()
    {
        using var session = new EditorSession();
        var sequence = Guid.NewGuid(); var track = Guid.NewGuid(); var top = Guid.NewGuid();
        var audio = Guid.NewGuid(); var asset = Guid.NewGuid(); var clip = Guid.NewGuid();
        const long t = TimelineTime.TicksPerSecond;
        Check(session.Execute(new([
            new CreateProject(Guid.NewGuid(), "Track and trim fixture"),
            new CreateSequence(sequence, "Timeline", SequenceSettings.Landscape, 20 * t),
            new RegisterMedia(new(asset, "Missing fixture.mov", "missing.mov", MediaKind.Mov, 20 * t)),
            new AddTrack(sequence, track, "Bottom video", TrackKind.Video),
            new AddTrack(sequence, top, "Top video", TrackKind.Video),
            new AddTrack(sequence, audio, "Audio", TrackKind.Audio),
            new InsertClip(sequence, track, Clip(clip, 3 * t, 4 * t)),
            new InsertClip(sequence, track, Clip(Guid.NewGuid(), 9 * t, 2 * t)),
            new InsertClip(sequence, top, Clip(Guid.NewGuid(), 8 * t, t))])).Success, "fixture");
        var surface = new TimelineSurface { Width = 950, Height = 400 };
        var window = new Window { Content = surface, Width = 990, Height = 470, ShowInTaskbar = false };
        int edits = 0;
        surface.CommandRequested += (_, e) => { Check(session.Execute(e.Batch).Success, "native commit"); edits++; Load(); };
        window.Show(); Load(); await Layout();
        try
        {
            var original = NativeProjectCodec.Serialize(session.GetProject().Project!).Value;
            var grip = Grip(track); grip.RaiseEvent(new DragStartedEventArgs(0, 0));
            Check(surface.HasActiveGesture, "track gesture active");
            TrackPreview(top, true);
            Check(Headers().Children.OfType<Line>().Any(), "track insertion marker");
            Check(edits == 0 && NativeProjectCodec.Serialize(session.GetProject().Project!).Value == original, "track preview is transient");
            grip.RaiseEvent(new DragCompletedEventArgs(0, 1, true)); await Layout();
            Check(edits == 0 && !surface.HasActiveGesture && !Headers().Children.OfType<Line>().Any(), "track cancel");
            grip = Grip(track); grip.RaiseEvent(new DragStartedEventArgs(0, 0));
            TrackPreview(top, true); Load(); await Layout();
            Check(!surface.HasActiveGesture && edits == 0, "document refresh cancels track drag even without capture");
            grip = Grip(track); grip.RaiseEvent(new DragStartedEventArgs(0, 0));
            TrackPreview(audio, true);
            Check(!Headers().Children.OfType<Line>().Any(), "reject different track kind");
            TrackPreview(top, true);
            grip.RaiseEvent(new DragCompletedEventArgs(0, 1, false)); await Layout();
            Check(edits == 1 && session.GetProject().Project!.Sequences[0].Tracks[1].Id == track, "track commit");
            Check(session.Undo().Success, "track Undo"); Load(); await Layout();
            Check(NativeProjectCodec.Serialize(session.GetProject().Project!).Value == original, "track Undo identity");
            Check(session.Redo().Success, "track Redo"); Load(); await Layout();
            Check(session.Undo().Success, "reset track"); Load(); await Layout();

            // The red playhead must not steal the trim handle's mouse hit.
            surface.SetCursorTicks(7 * t); await Layout();
            var grid = Grid(); var end = grid.Children.OfType<Thumb>().Last();
            Check(end.Width == 14 && end.Cursor == Cursors.SizeWE, "usable trim handle");
            var point = grid.TranslatePoint(new(grid.ActualWidth - 2, grid.ActualHeight / 2), surface);
            var hit = surface.InputHitTest(point) as DependencyObject;
            while (hit is not null && hit is not Thumb) hit = VisualTreeHelper.GetParent(hit);
            Check(ReferenceEquals(hit, end), "trim beats playhead hit testing");

            // Near 8s: snapping is already visible during drag, and drop is identical.
            var thumb = BeginTrim(false); PreviewTrim(83);
            Near(Grid().Width, 5 * 80, "snapped preview");
            Check(edits == 1, "trim preview does not mutate");
            thumb.RaiseEvent(new DragCompletedEventArgs(83, 0, false)); await Layout();
            Check(CurrentClip().EndTicks == 8 * t && edits == 2, "snapped commit matches preview");
            Check(session.Undo().Success, "trim Undo"); Load(); await Layout();
            Check(session.Redo().Success, "trim Redo"); Load(); await Layout();
            Check(CurrentClip().EndTicks == 8 * t, "trim Redo range");
            Check(session.Undo().Success, "reset trim"); Load(); await Layout();

            surface.ToggleSnapping(); await Layout();
            thumb = BeginTrim(false); PreviewTrim(83);
            Near(Grid().Width, 4 * 80 + 83, "unsnapped preview");
            thumb.RaiseEvent(new DragCompletedEventArgs(83, 0, false)); await Layout();
            Check(CurrentClip().EndTicks == 7 * t + new TimelineViewport(80m).DeltaPixelsToTicks(83), "snap off commit");
            Check(session.Undo().Success, "unsnapped Undo"); Load(); await Layout();

            thumb = BeginTrim(false); PreviewTrim(600);
            Near(Grid().Width, 6 * 80, "neighbor clamps preview");
            Check(Canvas().Children.OfType<TextBlock>().Any(x => x.Text.Contains("Trim limit") || x.Text.Contains("変更できる範囲の端")), "boundary feedback");
            thumb.RaiseEvent(new DragCompletedEventArgs(600, 0, false)); await Layout();
            Check(CurrentClip().EndTicks == 9 * t, "overshoot commits boundary without bounce");
            Check(session.Undo().Success, "boundary Undo"); Load(); await Layout();
            thumb = BeginTrim(true); PreviewTrim(-600);
            Near(System.Windows.Controls.Canvas.GetLeft(Grid()), 80, "source-in clamps start");
            thumb.RaiseEvent(new DragCompletedEventArgs(-600, 0, true)); await Layout();
            Check(NativeProjectCodec.Serialize(session.GetProject().Project!).Value == original, "trim cancel preserves project");
            Check(!surface.HasActiveGesture, "trim cancellation clears state");
            BeginTrim(false); PreviewTrim(40); Load(); await Layout();
            Check(!surface.HasActiveGesture && NativeProjectCodec.Serialize(session.GetProject().Project!).Value == original,
                "document refresh cancels trim without mutation");
            surface.ZoomBy(.05m); surface.SetCursorTicks(0); await Layout();
            grid = Grid();
            point = grid.TranslatePoint(new(grid.ActualWidth / 2, grid.ActualHeight / 2), surface);
            hit = surface.InputHitTest(point) as DependencyObject;
            while (hit is not null && hit is not Thumb) hit = VisualTreeHelper.GetParent(hit);
            Check(ReferenceEquals(hit, grid.Children.OfType<Thumb>().First()), "short clip retains its center move target");
            Console.WriteLine("WPF track drag/cancel/native history, trim/playhead hit testing, snapped and unsnapped preview/commit, source/neighbor limits: PASS");
        }
        finally { surface.DisposeVisualizations(); window.Close(); }

        Clip Clip(Guid id, long start, long duration) => new(id, asset, start, 2 * t, duration, true, ClipAppearance.Default, AudioProperties.Default);
        Clip CurrentClip() => session.GetProject().Project!.Sequences[0].Tracks.First(x => x.Id == track).Clips.First(x => x.Id == clip);
        Canvas Canvas() => (Canvas)surface.FindName("TimelineCanvas");
        Canvas Headers() => (Canvas)surface.FindName("TrackHeaders");
        Grid Grid() => Canvas().Children.OfType<Grid>().Single(g => Equals(g.Tag, clip));
        Thumb Grip(Guid id) => Descendants<Thumb>(Headers().Children.OfType<Border>().Single(b => Equals(b.Tag, id))).Single();
        void Load() { var snapshot = session.GetProject(); surface.LoadProject(snapshot.Project, sequence, clip, snapshot.Revision); }
        async Task Layout() { surface.UpdateLayout(); await surface.Dispatcher.InvokeAsync(() => surface.UpdateLayout(), DispatcherPriority.ContextIdle); }
        void Invoke(string name, params object[] args) => typeof(TimelineSurface).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(surface, args);
        void TrackPreview(Guid id, bool above)
        {
            var header = Headers().Children.OfType<Border>().Single(b => Equals(b.Tag, id));
            Invoke("UpdateTrackPreview", System.Windows.Controls.Canvas.GetTop(header) + (above ? 1 : header.ActualHeight - 1));
        }
        Thumb BeginTrim(bool start)
        {
            var thumbs = Grid().Children.OfType<Thumb>().ToArray(); var thumb = thumbs[start ? 1 : 2];
            thumb.RaiseEvent(new DragStartedEventArgs(0, 0)); return thumb;
        }
        void PreviewTrim(double delta)
        {
            var state = typeof(TimelineSurface).GetField("drag", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(surface)!;
            state.GetType().GetProperty("DeltaX")!.SetValue(state, delta); Invoke("UpdateTrimPreview");
        }
    }
    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T value) yield return value;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception("Timeline gestures: " + message); }
    private static void Near(double actual, double expected, string message) => Check(Math.Abs(actual - expected) < .1, message);
}
