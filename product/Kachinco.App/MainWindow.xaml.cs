using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Flamoris.Logging;
using Kachinco.Core;
using Kachinco.Infrastructure;
using Microsoft.Win32;
using Track = Kachinco.Core.Track;

namespace Kachinco.App;

public partial class MainWindow : Window
{
    private readonly FlamorisLogger logger;
    private readonly EditorSession session = new();
    private readonly ProjectFileStore files;
    private readonly IMediaProbe mediaProbe;
    private readonly MediaRelinkService relink;
    private string? savedJson;
    private string? filename;
    private Guid? selectedSequenceId;
    private Guid? selectedMediaId;
    private Guid? selectedClipId;
    private bool refreshing;
    private bool busy;
    private Point mediaDragStart;
    private Guid? draggedMediaId;

    public MainWindow() : this(KachincoLogging.Create().Logger) { }

    public MainWindow(FlamorisLogger logger)
    {
        this.logger = logger;
        files = new(logger);
        mediaProbe = new FfprobeMediaProbe();
        InitializeComponent();
        relink = new(mediaProbe);
        Timeline.KineticEditRequested += (_, e) =>
        {
            // Use the clicked clip, never a stale Media bin selection.
            selectedClipId = e.ClipId;
            KineticEdit_Click(this, new RoutedEventArgs());
        };
        InitializeWindowPlacement();
        InitializeEffects();
        InitializeMcp();
        InitializeProduction();
        BlendBox.ItemsSource = Enum.GetValues<BlendMode>();
        ClipSpeedBox.ItemsSource = new[] { 1, 2, 4, 8 };
        Refresh(EditorText.ImportGuidance);
    }

    private void Language_Click(object sender, RoutedEventArgs e)
    {
        string language = ((MenuItem)sender).Tag?.ToString() == "en" ? "en" : "ja";
        EditorText.Culture = CultureInfo.GetCultureInfo(language == "ja" ? "ja-JP" : "en-US");
        Resources.MergedDictionaries[0] = new ResourceDictionary { Source = new Uri($"/Kachinco.App;component/Strings.{language}.xaml", UriKind.Relative) };
        JapaneseMenu.IsChecked = language == "ja"; EnglishMenu.IsChecked = language == "en";
        Refresh();
    }

    private void NewLandscape_Click(object sender, RoutedEventArgs e) => NewProject(SequenceSettings.Landscape);
    private void NewPortrait_Click(object sender, RoutedEventArgs e) => NewProject(SequenceSettings.Portrait);
    private void NewProject(SequenceSettings settings)
    {
        using var operation = BeginHumanOperation();
        if (!ConfirmDiscard()) return;
        session.ReplaceProject(null);
        filename = savedJson = null;
        selectedSequenceId = Guid.NewGuid(); selectedMediaId = selectedClipId = null;
        if (Apply("新しいプロジェクトを作成しました。",
            new CreateProject(Guid.NewGuid(), "新しいプロジェクト"),
            new CreateSequence(selectedSequenceId.Value, "シーケンス 1", settings, 8 * TimelineTime.TicksPerSecond),
            new AddTrack(selectedSequenceId.Value, Guid.NewGuid(), "音声 1", TrackKind.Audio),
            new AddTrack(selectedSequenceId.Value, Guid.NewGuid(), "映像 1", TrackKind.Video),
            new AddTrack(selectedSequenceId.Value, Guid.NewGuid(), "字幕 1", TrackKind.Subtitle)))
            logger.Info("project", "Project created", ProjectContext());
    }

    private void AddLandscapeSequence_Click(object sender, RoutedEventArgs e) => AddSequence(SequenceSettings.Landscape);
    private void AddPortraitSequence_Click(object sender, RoutedEventArgs e) => AddSequence(SequenceSettings.Portrait);
    private void AddSequence(SequenceSettings settings)
    {
        var snapshot = session.GetProject();
        var id = Guid.NewGuid();
        var commands = new List<EditCommand>();
        if (snapshot.Project is null) commands.Add(new CreateProject(Guid.NewGuid(), "新しいプロジェクト"));
        commands.Add(new CreateSequence(id, $"シーケンス {(snapshot.Project?.Sequences.Length ?? 0) + 1}", settings, 8 * TimelineTime.TicksPerSecond));
        commands.Add(new AddTrack(id, Guid.NewGuid(), "音声", TrackKind.Audio));
        commands.Add(new AddTrack(id, Guid.NewGuid(), "映像", TrackKind.Video));
        commands.Add(new AddTrack(id, Guid.NewGuid(), "字幕", TrackKind.Subtitle));
        var result = session.Execute(new([.. commands], snapshot.Revision));
        if (result.Success) selectedSequenceId = id;
        Show(result, EditorText.PlacementGuidance);
    }

    private async void Open_Click(object sender, RoutedEventArgs e)
    {
        using var operation = BeginHumanOperation();
        if (!ConfirmDiscard()) return;
        var dialog = new OpenFileDialog { Filter = "Kachinco project (*.fkproj)|*.fkproj" };
        if (dialog.ShowDialog(this) != true) return;
        var revision = session.GetProject().Revision;
        SetBusy(true);
        try
        {
            var result = await files.LoadAsync(dialog.FileName);
            if (!result.Success) { LogFailure("document.open", "Project open failed", result.Diagnostics); ShowErrors(result.Diagnostics); return; }
            var opened = session.ReplaceProject(result.Value!, revision);
            if (!opened.Success) { LogFailure("document.open", "Project switch failed", opened.Diagnostics); ShowErrors(opened.Diagnostics); return; }
            filename = dialog.FileName; savedJson = ProjectJson.Serialize(result.Value!).Value;
            selectedSequenceId = selectedMediaId = selectedClipId = null;
            int missing = MediaReferenceResolver.Inspect(result.Value!, filename).Count(x => !x.IsAvailable);
            logger.Info("document.open", "Project opened",
                ProjectContext(new Dictionary<string, object?> { ["missingMediaCount"] = missing }));
            Refresh(missing == 0 ? "プロジェクトを開きました。" : $"プロジェクトを開きました。見つからない素材: {missing} 件");
        }
        finally { SetBusy(false); }
    }

    private async void Save_Click(object sender, RoutedEventArgs e) => await SaveProjectAsync(false);
    private async void SaveAs_Click(object sender, RoutedEventArgs e) => await SaveProjectAsync(true);
    private async Task SaveProjectAsync(bool saveAs)
    {
        if (busy) return;
        using var operation = BeginHumanOperation();
        if (!CaptionTextInspector.TryApply()) return;
        var snapshot = session.GetProject();
        if (snapshot.Project is null) { Refresh(EditorText.SequenceGuidance); return; }
        string? target = filename;
        if (saveAs || target is null)
        {
            var dialog = new SaveFileDialog
            {
                Filter = "Kachinco project (*.fkproj)|*.fkproj", DefaultExt = ".fkproj", AddExtension = true,
                FileName = filename is null ? "project.fkproj" : System.IO.Path.GetFileName(filename)
            };
            if (dialog.ShowDialog(this) != true) return;
            target = dialog.FileName;
        }
        if (filename is not null && System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(target!)) != System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(filename)) &&
            (hasImportStore?.Invoke() == true || snapshot.Project.Assets.Any(a => a.SourcePath.Replace('\\', '/').StartsWith("media/", StringComparison.Ordinal))))
        {
            ShowErrors([Diagnostic.Error("WORKSPACE_SAVE_AS_REFUSED", EditorText.Choose(
                "共有素材の参照を保つため、同じフォルダーへ保存してください。移動する場合は制作フォルダー全体を別途移動します。",
                "Save in the same directory to preserve workspace media references. Relocate the complete workspace separately."))]);
            return;
        }
        SetBusy(true);
        try
        {
            var result = await files.SaveAsync(target, snapshot.Project);
            importCheckpoint?.Invoke(snapshot, result.Success);
            if (!result.Success) { LogFailure("document.save", "Project save failed", result.Diagnostics); ShowErrors(result.Diagnostics); return; }
            filename = result.Value; savedJson = ProjectJson.Serialize(snapshot.Project).Value;
            logger.Info("document.save", "Project saved", ProjectContext());
            Refresh(EditorText.Choose("プロジェクトを保存しました。", "Project saved."));
        }
        finally { SetBusy(false); }
    }

    private async void Register_Click(object sender, RoutedEventArgs e)
    {
        using var operation = BeginHumanOperation();
        var picker = new OpenFileDialog { Filter = MediaFilter() };
        if (picker.ShowDialog(this) != true) return;
        await ImportMediaPath(picker.FileName);
    }

    // Picker and single-file media-bin drops share this exact probe/command path.
    private async Task ImportMediaPath(string path)
    {
        var snapshot = session.GetProject();
        SetBusy(true);
        try
        {
            var probed = await mediaProbe.ProbeAsync(path);
            if (!probed.Success) { LogFailure("media", "Media probe failed", probed.Diagnostics); ShowErrors(probed.Diagnostics); return; }
            var asset = probed.Value!.ToMediaAsset(Guid.NewGuid());
            var audioImporter = new Mp4AudioImport(System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FLAMORIS", "Kachinco", "imported-audio"), mediaProbe);
            using var audio = await audioImporter.PrepareAsync(probed.Value);
            var batch = EditorStartup.Import(snapshot, asset, Guid.NewGuid(), "新しいプロジェクト");
            if (audio is not null) batch = batch with { Commands = batch.Commands.Add(new RegisterMedia(audio.Asset)) };
            var imported = session.Execute(batch);
            if (imported.Success) audio?.Keep();
            if (imported.Success) { selectedMediaId = asset.Id; selectedClipId = null; }
            Show(imported, audio is null ? $"{asset.Name} を読み込みました。" :
                EditorText.Choose($"{asset.Name} と分離したWAV音声を素材に登録しました。", $"Imported {asset.Name} and extracted WAV audio."));
            if (imported.Success) logger.Info("document", "Media imported", ProjectContext(new Dictionary<string, object?>
            {
                ["mediaAssetId"] = asset.Id,
                ["mediaKind"] = asset.Kind.ToString(),
                ["durationTicks"] = asset.DurationTicks,
            }));
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or OperationCanceledException)
        {
            logger.Error("media", "Media import preparation failed", properties: ProjectContext(new Dictionary<string, object?>
            { ["diagnosticCode"] = "MEDIA_IMPORT_PREPARATION_FAILED", ["errorType"] = ex.GetType().Name }));
            Status.Text = EditorText.Choose("素材を読み込めませんでした：", "Media import failed: ") + ex.Message;
        }
        finally { SetBusy(false); }
    }

    private static string MediaFilter(MediaKind? kind = null)
    {
        var extensions = kind switch
        {
            MediaKind.Mov => MediaSourceFormats.VideoExtensions,
            MediaKind.Wav => MediaSourceFormats.AudioExtensions,
            MediaKind.Image => MediaSourceFormats.ImageExtensions,
            _ => MediaSourceFormats.VideoExtensions.AddRange(MediaSourceFormats.AudioExtensions).AddRange(MediaSourceFormats.ImageExtensions)
        };
        string patterns = string.Join(";", extensions.Select(extension => "*" + extension));
        return $"{EditorText.Choose("素材", "Media")} ({patterns})|{patterns}";
    }

    private void MediaFiles_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = !busy && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } paths &&
            MediaSourceFormats.TryGetKind(paths[0], out _) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void MediaFiles_Drop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (busy || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: 1 } paths) return;
        using var operation = BeginHumanOperation();
        await ImportMediaPath(paths[0]);
    }

    private static string MediaDescription(MediaAsset asset) =>
        (asset.Kind != MediaKind.Wav ? EditorText.Choose("映像", "Video") : EditorText.Choose("音声", "Audio")) +
        " · " + System.IO.Path.GetExtension(asset.SourcePath).TrimStart('.').ToUpperInvariant();

    private void Insert_Click(object sender, RoutedEventArgs e)
    {
        if (MediaList.SelectedItem is not MediaAssetRow row || selectedSequenceId is not { } sequenceId)
        { Refresh("素材とシーケンスを選択してください。"); return; }
        var project = session.GetProject().Project!;
        var sequence = project.Sequences.First(s => s.Id == sequenceId);
        var kind = row.Asset.Kind != MediaKind.Wav ? TrackKind.Video : TrackKind.Audio;
        var track = sequence.Tracks.FirstOrDefault(x => x.Kind == kind);
        if (track is null) { Refresh("互換トラックがありません。"); return; }
        PlaceMedia(row.Asset.Id, track.Id, Timeline.PlayheadTicks);
    }

    private void PlaceMedia(Guid mediaId, Guid trackId, long startTicks)
    {
        var snapshot = session.GetProject();
        if (snapshot.Project is null || selectedSequenceId is not { } sequenceId) return;
        var clipId = Guid.NewGuid();
        var planned = trackId == Guid.Empty ?
            TimelineEditPlanner.PlaceOnNewTrack(snapshot.Project, sequenceId, mediaId, Guid.NewGuid(), clipId, startTicks, snapshot.Revision) :
            TimelineEditPlanner.Place(snapshot.Project, sequenceId, mediaId, trackId, clipId, startTicks, snapshot.Revision);
        if (!planned.Success) { ShowErrors(planned.Diagnostics); return; }
        var result = session.Execute(planned.Value!);
        if (result.Success) selectedClipId = clipId;
        Show(result, "素材をタイムラインへ配置しました。");
    }

    private void Media_MouseDown(object sender, MouseButtonEventArgs e)
    {
        mediaDragStart = e.GetPosition(MediaList);
        draggedMediaId = (ItemsControl.ContainerFromElement(MediaList, e.OriginalSource as DependencyObject) as ListBoxItem)?.DataContext is MediaAssetRow row ? row.Asset.Id : null;
    }
    private void Media_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || draggedMediaId is not { } id) return;
        var point = e.GetPosition(MediaList);
        if (Math.Abs(point.X - mediaDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(point.Y - mediaDragStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        draggedMediaId = null;
        DragDrop.DoDragDrop(MediaList, new DataObject(TimelineSurface.MediaDragFormat, id), DragDropEffects.Copy);
    }
    private void Timeline_MediaPlacementRequested(object sender, MediaPlacementEventArgs e) => PlaceMedia(e.MediaId, e.TrackId, e.StartTicks);
    private void Timeline_PlayheadChanged(object? sender, EventArgs e) { RefreshTimelineStatus(); SeekPreview(); RefreshEditNoteOverlay(); }
    private void FitTimeline_Click(object sender, RoutedEventArgs e) { Timeline.FitSequence(); RefreshTimelineStatus(); }
    private void SequenceDuration_Click(object sender, RoutedEventArgs e)
    {
        using var operation = BeginHumanOperation();
        var sequence = session.GetProject().Project?.Sequences.FirstOrDefault(x => x.Id == selectedSequenceId);
        if (sequence is null) return;
        var input = new TextBox { Text = Seconds(sequence.DurationTicks), Margin = new Thickness(12) };
        var ok = new Button { Content = "適用", IsDefault = true, Margin = new Thickness(12) };
        var panel = new StackPanel(); panel.Children.Add(input); panel.Children.Add(ok);
        var dialog = new Window { Owner = this, Title = "シーケンスの長さ（秒）", Width = 320, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = panel };
        ok.Click += (_, _) => { if (TrySeconds(input.Text, out var ticks) && ticks > 0) dialog.DialogResult = true; };
        if (dialog.ShowDialog() == true && TrySeconds(input.Text, out var duration))
            Apply("シーケンスの長さを変更しました。", new SetSequenceDuration(sequence.Id, duration));
    }

    private async void Relink_Click(object sender, RoutedEventArgs e)
    {
        using var operation = BeginHumanOperation();
        var snapshot = session.GetProject();
        var project = snapshot.Project;
        var asset = SelectedAsset(project);
        if (project is null || asset is null) return;
        var picker = new OpenFileDialog { Filter = MediaFilter(asset.Kind) };
        if (picker.ShowDialog(this) != true) return;
        SetBusy(true);
        try
        {
            var prepared = await relink.PrepareAsync(project, asset.Id, picker.FileName);
            if (!prepared.Success) { LogFailure("media", "Media relink preparation failed", prepared.Diagnostics,
                new Dictionary<string, object?> { ["mediaAssetId"] = asset.Id }); ShowErrors(prepared.Diagnostics); return; }
            var result = session.Execute(new([prepared.Value!], snapshot.Revision));
            Show(result, "素材を再リンクしました。");
            if (result.Success)
                logger.Info("document", "Media relinked",
                    ProjectContext(new Dictionary<string, object?> { ["mediaAssetId"] = asset.Id }));
        }
        finally { SetBusy(false); }
    }

    private void AddTrack_Click(object sender,RoutedEventArgs e)
    {
        if(selectedSequenceId is not { } id || sender is not MenuItem menu || !Enum.TryParse<TrackKind>(menu.Tag?.ToString(),out var kind)) return;
        Apply("トラックを追加しました。",new AddTrack(id,Guid.NewGuid(),kind == TrackKind.Video ? "映像" : "音声",kind));
    }
    private void Duplicate_Click(object sender,RoutedEventArgs e)
    {
        var found=FindSelectedClip(session.GetProject().Project); if(found is null || selectedSequenceId is not { } id) return;
        try
        {
            var clip=found.Value.Clip with { Id=Guid.NewGuid(), StartTicks=found.Value.Clip.EndTicks };
            var sequence=session.GetProject().Project!.Sequences.First(s=>s.Id==id);
            var commands=new List<EditCommand>(); if(clip.EndTicks>sequence.DurationTicks) commands.Add(new SetSequenceDuration(id,clip.EndTicks));
            commands.Add(new InsertClip(id,found.Value.Track.Id,clip));
            if(Apply("クリップを複製しました。",commands.ToArray())) { selectedClipId=clip.Id; Refresh(); }
        }
        catch(OverflowException) { Status.Text="時間が大きすぎます。"; }
    }

    private void Delete_Click(object sender, RoutedEventArgs e) => Timeline.DeleteSelected();
    private void Split_Click(object sender, RoutedEventArgs e) => Timeline.SplitSelected();
    private void Undo_Click(object sender, RoutedEventArgs e) => Show(session.Undo(session.GetProject().Revision), "元に戻しました。");
    private void Redo_Click(object sender, RoutedEventArgs e) => Show(session.Redo(session.GetProject().Revision), "やり直しました。");
    private void ZoomIn_Click(object sender, RoutedEventArgs e) { Timeline.ZoomBy(1.25m); RefreshTimelineStatus(); }
    private void ZoomOut_Click(object sender, RoutedEventArgs e) { Timeline.ZoomBy(0.8m); RefreshTimelineStatus(); }
    private void Snapping_Click(object sender, RoutedEventArgs e)
    {
        bool desired = sender switch
        {
            ToggleButton toggle => toggle.IsChecked == true,
            MenuItem item => item.IsChecked,
            _ => !Timeline.SnappingEnabled
        };
        if (desired != Timeline.SnappingEnabled) Timeline.ToggleSnapping();
        SnappingButton.IsChecked = Timeline.SnappingEnabled;
        SnappingMenuItem.IsChecked = Timeline.SnappingEnabled;
        RefreshTimelineStatus();
    }

    private void Sequence_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (refreshing) return;
        var nextSequence = (SequenceList.SelectedItem as Sequence)?.Id;
        if (!CaptionTextInspector.TryApply(notify: false)) { Refresh(); return; }
        selectedSequenceId = nextSequence;
        selectedClipId = null;
        Refresh();
    }

    private void Media_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (refreshing) return;
        if (!CaptionTextInspector.TryApply(notify: false)) { Refresh(); return; }
        selectedMediaId = (MediaList.SelectedItem as MediaAssetRow)?.Asset.Id;
        if (selectedMediaId is not null)
        {
            selectedClipId = null;
            var snapshot = session.GetProject();
            Timeline.LoadProject(snapshot.Project, selectedSequenceId, null, snapshot.Revision);
        }
        RefreshInspector();
    }

    private void Media_DoubleClick(object sender, MouseButtonEventArgs e) => Insert_Click(sender, e);
    private void Timeline_CommandRequested(object sender, TimelineCommandEventArgs e) =>
        Show(session.Execute(e.Batch), "タイムラインを編集しました。");
    private void Timeline_ClipSelectionChanged(object sender, TimelineSelectionEventArgs e)
    {
        bool appliedText = CaptionTextInspector.HasChanges;
        if (!CaptionTextInspector.TryApply(notify: false)) { Refresh(); return; }
        selectedClipId = e.ClipId;
        if (selectedClipId is not null)
        {
            refreshing = true; MediaList.SelectedItem = null; refreshing = false;
            selectedMediaId = null;
        }
        if (appliedText) Refresh(); else { RefreshInspector(); RefreshTimelineStatus(); }
    }
    private void Timeline_InteractionFailed(object sender, TimelineDiagnosticsEventArgs e) => ShowErrors(e.Diagnostics);

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        bool editingText = Keyboard.FocusedElement is TextBoxBase { IsReadOnly: false } or PasswordBox;
        if (!editingText && Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Space) { Play_Click(sender, e); e.Handled = true; }
        else if (Keyboard.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift) && e.Key == Key.S) { SaveAs_Click(sender, e); e.Handled = true; }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.S) { Save_Click(sender, e); e.Handled = true; }
        else if (!editingText && Keyboard.Modifiers == ModifierKeys.None && e.Key == Key.Home) { GoToStart_Click(sender, e); e.Handled = true; }
        else if (!editingText && e.Key == Key.Delete) { Timeline.DeleteSelected(); e.Handled = true; }
        else if (!editingText && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Z) { Undo_Click(sender, e); e.Handled = true; }
        else if (!editingText && Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.Y) { Redo_Click(sender, e); e.Handled = true; }
        else if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.O) { Open_Click(sender, e); e.Handled = true; }
    }

    private bool Apply(string successMessage, params EditCommand[] commands)
    {
        var result = session.Execute(new([.. commands], session.GetProject().Revision));
        Show(result, successMessage);
        return result.Success;
    }

    private void Show(EditResult result, string successMessage)
    {
        if (!result.Success)
        {
            LogFailure("command.failure", "Command failed", result.Diagnostics,
                new Dictionary<string, object?> { ["resultRevision"] = result.Revision });
            ShowErrors(result.Diagnostics);
        }
        else Refresh(successMessage);
    }

    private void LogFailure(string category, string message, IEnumerable<Diagnostic> diagnostics,
        IReadOnlyDictionary<string, object?>? properties = null)
    {
        var items = diagnostics.ToArray();
        var context = ProjectContext(properties);
        context["diagnosticCodes"] = string.Join(",", items.Select(item => item.Code).Distinct(StringComparer.Ordinal));
        logger.Error(category, message, properties: context);
    }

    private Dictionary<string, object?> ProjectContext(IReadOnlyDictionary<string, object?>? additional = null)
    {
        var snapshot = session.GetProject();
        var properties = new Dictionary<string, object?>
        {
            ["projectId"] = snapshot.Project?.Id,
            ["revision"] = snapshot.Revision,
        };
        if (additional is not null)
            foreach (var pair in additional) properties[pair.Key] = pair.Value;
        return properties;
    }

    private void ShowErrors(IEnumerable<Diagnostic> diagnostics) =>
        Refresh(string.Join("  ", diagnostics.Select(d => d.Code == "CLIP_OVERLAP" ? EditorText.Choose("クリップが重なります。空いている位置か「+ V / + A」の追加行へ配置してください。", d.Message) : $"[{d.Code}] {d.Message}")));

    private void Refresh(string? message = null)
    {
        // All UI and MCP edits/history refresh synchronously on this dispatcher.
        // Invalidate at document loss, before AddSequence/import or human Redo.
        UpdateMcpStatus();
        refreshing = true;
        var snapshot = session.GetProject();
        var project = snapshot.Project;
        var availability = project is null ? new Dictionary<Guid, MediaAvailability>() :
            MediaReferenceResolver.Inspect(project, filename).ToDictionary(x => x.MediaAssetId);
        var rows = project is null ? Array.Empty<MediaAssetRow>() : TimelineQueries.ListMediaAssets(project)
            .Select(asset => MediaAssetRow.Create(asset, availability[asset.Id])).ToArray();
        MediaList.ItemsSource = rows;
        MediaList.SelectedItem = rows.FirstOrDefault(x => x.Asset.Id == selectedMediaId);
        SequenceList.ItemsSource = project is null ? Array.Empty<Sequence>() : TimelineQueries.ListSequences(project);
        var sequence = project?.Sequences.FirstOrDefault(s => s.Id == selectedSequenceId) ?? project?.Sequences.FirstOrDefault();
        selectedSequenceId = sequence?.Id; SequenceList.SelectedItem = sequence;
        Timeline.SetMediaContext(filename);
        Timeline.LoadProject(project, selectedSequenceId, selectedClipId, snapshot.Revision);
        var guidance = EditorStartup.Guidance(project, sequence);
        MediaGuidance.Text = guidance switch { EditorGuidance.ImportMedia => EditorText.ImportGuidance, EditorGuidance.CreateSequence => EditorText.SequenceGuidance, EditorGuidance.PlaceMedia => EditorText.PlacementGuidance, _ => EditorText.EditGuidance };
        WelcomeText.Text = MediaGuidance.Text;
        WelcomeSequenceChoices.Visibility = guidance == EditorGuidance.CreateSequence ? Visibility.Visible : Visibility.Collapsed;
        WelcomePanel.Visibility = sequence is null ? Visibility.Visible : Visibility.Collapsed;
        PreviewInfo.Visibility = sequence is null || PreviewImage.Source is not null ? Visibility.Collapsed : Visibility.Visible;
        SaveButton.IsEnabled = project is not null;
        PlayButton.IsEnabled = PrepareButton.IsEnabled = sequence is not null;
        selectedClipId = Timeline.SelectedClipId;
        PreviewInfo.Text = sequence is null ? EditorText.Choose("シーケンスがありません", "No sequence") :
            $"{sequence.Settings.Width} × {sequence.Settings.Height}\n{sequence.Settings.FrameRate.Numerator}/{sequence.Settings.FrameRate.Denominator} fps · {Seconds(sequence.DurationTicks)} s";
        UndoButton.IsEnabled = UndoMenuItem.IsEnabled = snapshot.CanUndo;
        RedoButton.IsEnabled = RedoMenuItem.IsEnabled = snapshot.CanRedo;
        SplitButton.IsEnabled = FindSelectedClip(session.GetProject().Project) is not null;
        SnappingButton.IsChecked = Timeline.SnappingEnabled;
        SnappingMenuItem.IsChecked = Timeline.SnappingEnabled;
        ZoomText.Text = $"{Timeline.PixelsPerSecond:0.#} px/s";
        string documentName = filename is null ? project?.Name ?? "FLAMORIS Kachinco" : System.IO.Path.GetFileNameWithoutExtension(filename);
        Title = $"{(IsDirty() ? "* " : "")}{documentName} — Kachinco";
        if (message is not null) Status.Text = message;
        refreshing = false;
        RefreshInspector(); RefreshTimelineStatus();
        RefreshInteractiveContext(); RefreshPlaybackFeedback();
    }

    private void RefreshTimelineStatus()
    {
        RefreshClapperOverlay();
        RefreshEditNoteOverlay();
        PlayheadText.Text = $"{EditorText.Choose("再生ヘッド", "Playhead")} {Seconds(Timeline.PlayheadTicks)} s";
        ZoomText.Text = $"{Timeline.PixelsPerSecond:0.#} px/s";
        SplitButton.IsEnabled = FindSelectedClip(session.GetProject().Project) is not null;
    }

    private void RefreshInspector()
    {
        CancelInspectorGesture();
        inspectorRefreshing = true;
        try
        {
        var baseline = session.GetProject();
        var project = baseline.Project;
        var selected = FindSelectedClip(project);
        var caption = project?.Sequences.FirstOrDefault(s=>s.Id==selectedSequenceId)?.Tracks.SelectMany(t=>t.Captions).FirstOrDefault(c=>c.Id==selectedClipId);
        bool note = project?.Sequences.FirstOrDefault(s => s.Id == selectedSequenceId)?.Tracks.Any(t => t.Kind == TrackKind.EditNote && t.Captions.Any(c => c.Id == selectedClipId)) == true;
        CaptionInspector.Visibility = caption is null || note ? Visibility.Collapsed : Visibility.Visible;
        CaptionTextInspector.Visibility = caption is null ? Visibility.Collapsed : Visibility.Visible;
        if(caption is not null && selectedSequenceId is { } captionSequence)
        {
            CaptionTextInspector.Configure(session, captionSequence, caption.Id, result => Show(result, note ? EditorText.Choose("編集メモを変更しました。", "Editing note updated.") : EditorText.Choose("字幕を変更しました。", "Caption updated.")), isEditNote: note);
            CaptionInspector.Configure(session,captionSequence,[caption.Id],result=>Show(result,EditorText.Choose("字幕スタイルを変更しました。", "Caption style updated.")));
        }
        else CaptionTextInspector.Clear();
        ClipContext.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        ContextClipName.Text = selected is { } chosen ? project?.Assets.FirstOrDefault(a => a.Id == chosen.Clip.MediaAssetId)?.Name : "";
        InspectorEmpty.Visibility = caption is null && selected is null && SelectedAsset(project) is null ? Visibility.Visible : Visibility.Collapsed;
        ClipInspector.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        AssetInspector.Visibility = selected is null && SelectedAsset(project) is not null ? Visibility.Visible : Visibility.Collapsed;
        if (selected is { } value && project is not null)
        {
            var asset = project.Assets.First(x => x.Id == value.Clip.MediaAssetId);
            ClipNameText.Text = asset.Name; ClipIdText.Text = value.Clip.Id.ToString();
            ClipStartBox.Text = Seconds(value.Clip.StartTicks);
            ClipSourceInBox.Text = Seconds(value.Clip.SourceInTicks);
            ClipDurationBox.Text = Seconds(value.Clip.DurationTicks);
            ClipSpeedBox.SelectedItem = value.Clip.PlaybackRate;
            ClipEnabledBox.IsChecked = value.Clip.Enabled;
            BlendBox.SelectedItem = value.Clip.Appearance.Blend; OpacityControl.Value = value.Clip.Appearance.Opacity;
            AppearanceSection.Visibility = TransformSection.Visibility = value.Track.Kind == TrackKind.Video ? Visibility.Visible : Visibility.Collapsed;
            AudioSection.Visibility = value.Track.Kind == TrackKind.Audio ? Visibility.Visible : Visibility.Collapsed;
            var transform = value.Clip.Appearance.Transform;
            TransformXBox.Text = transform.X.ToString(); TransformYBox.Text = transform.Y.ToString();
            ScaleXControl.Value = transform.ScaleX; ScaleYControl.Value = transform.ScaleY; RotationControl.Value = transform.RotationDegrees;
            GainControl.Value = value.Clip.Audio.Gain; MutedBox.IsChecked = value.Clip.Audio.Muted;
            RefreshVolumePoints(value.Clip);
            RefreshPropertyPoints(value.Clip);
        }
        else if (SelectedAsset(project) is { } asset)
        {
            var state = MediaReferenceResolver.Inspect(project!, filename).First(x => x.MediaAssetId == asset.Id);
            AssetNameText.Text = asset.Name; AssetIdText.Text = asset.Id.ToString();
            AssetPathText.Text = state.ResolvedPath ?? asset.SourcePath;
            AssetMetadataText.Text = $"{MediaDescription(asset)} · {Seconds(asset.DurationTicks)} s" +
                (asset.SampleRate is { } rate ? $"\n{rate} Hz · {asset.Channels ?? 0} ch" : "") +
                "\n" + (state.IsAvailable ? EditorText.Choose("利用可能", "Available") : EditorText.Choose("見つかりません", "Missing"));
        }
        }
        finally { RememberInspectorNumbers(session.GetProject(), FindSelectedClip(session.GetProject().Project)?.Clip); inspectorRefreshing = false; }
    }

    private MediaAsset? SelectedAsset(Project? project)
    {
        if (project is null) return null;
        if (selectedClipId is { } clipId)
        {
            var clip = project.Sequences.SelectMany(x => x.Tracks).SelectMany(x => x.Clips).FirstOrDefault(x => x.Id == clipId);
            if (clip is not null) return project.Assets.FirstOrDefault(x => x.Id == clip.MediaAssetId);
        }
        return project.Assets.FirstOrDefault(x => x.Id == selectedMediaId);
    }

    private (Track Track, Clip Clip)? FindSelectedClip(Project? project)
    {
        if (project is null || selectedSequenceId is not { } sequenceId || selectedClipId is not { } clipId) return null;
        var sequence = project.Sequences.FirstOrDefault(x => x.Id == sequenceId);
        if (sequence is null) return null;
        foreach (var track in sequence.Tracks)
            if (track.Clips.FirstOrDefault(x => x.Id == clipId) is { } clip) return (track, clip);
        return null;
    }

    private bool IsDirty() => CaptionTextInspector.HasChanges || session.GetProject().Project is { } p && ProjectJson.Serialize(p).Value != savedJson;
    private bool ConfirmDiscard() => !IsDirty() || MessageBox.Show(this, "未保存の変更を破棄しますか？", "Kachinco", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (busy) { e.Cancel = true; return; }
        using var operation = BeginHumanOperation();
        if (!ConfirmDiscard()) { e.Cancel = true; return; }
        SaveWindowPlacement();
    }
    private void SetBusy(bool value) { busy = value; IsEnabled = !value; }
    private static string Seconds(long ticks) => ((decimal)ticks / TimelineTime.TicksPerSecond).ToString("0.###", CultureInfo.CurrentCulture);
    private static bool TrySeconds(string text, out long ticks)
    {
        ticks = 0;
        if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out var seconds) &&
            !decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out seconds)) return false;
        try { ticks = TimelineTime.SecondsToTicks(seconds); return true; }
        catch (Exception e) when (e is ArgumentOutOfRangeException or OverflowException) { return false; }
    }

    private sealed record MediaAssetRow(MediaAsset Asset, string Name, string Details, string State, Brush StateBrush)
    {
        public static MediaAssetRow Create(MediaAsset asset, MediaAvailability availability) => new(asset, asset.Name,
            $"{MediaDescription(asset)} · {Seconds(asset.DurationTicks)} s",
            availability.IsAvailable ? "●" : "⚠",
            availability.IsAvailable ? Brushes.SeaGreen : Brushes.OrangeRed);
    }
}

