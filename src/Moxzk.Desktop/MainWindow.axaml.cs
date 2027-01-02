using System.Diagnostics;
using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Controls;

namespace Moxzk.Desktop;

public sealed record PageListEntry(Guid Id, string Name, string Position, string Status = "")
{
    public string DisplayName => Path.GetFileNameWithoutExtension(Name) is { Length: > 0 } stem ? stem : Name;
    public string NameCaption => Position == $"หน้า {DisplayName}" ? "" : $"· {DisplayName}";
    public bool HasFinishedWork => Status is "เสร็จแล้ว" or "พร้อมส่งออก";
}
public sealed record TextListEntry(Guid Id, string Label, bool IsRegion = false, string FullText = "");

public sealed partial class MainWindow : Window
{
    private const double IdleZoomOpacity = 0.55;
    private static readonly TimeSpan ZoomIdleDelay = TimeSpan.FromMilliseconds(1500);
    private readonly DispatcherTimer _zoomIdleTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Transitions _zoomFade = [new DoubleTransition { Property = OpacityProperty, Duration = TimeSpan.FromMilliseconds(220) }];
    private PageImages _images = new();
    internal long CachedArtworkBytes => _images.Bytes;
    internal bool ImagesIdle => _images.Idle;
    private (Guid Id, string Name, ReadOnlyMemory<byte> Artwork)[] _listedPages = [];
    private TextListEntry[] _listedTexts = [];
    private bool _refreshing;
    private bool _closed;
    private bool _allowClose;
    private bool _importing;
    private long _lastViewportChange;
    private bool _zoomBarKeyboardFocus;
    private double _displayedZoomScale;
    private bool _shellTranslucent;
    private Guid[] _fontTargets = [];
    private string? _displayedFontFamily;
    public EditorDocument Document { get; } = new();

    public MainWindow() : this(null) { }
    public MainWindow(string? recoveryRoot, string? workspaceFile = null) : this(new TranslationSettingsStore(), new GoogleApiClient(CloudHttp), recoveryRoot, workspaceFile) { }

    public MainWindow(TranslationSettingsStore settingsStore, GoogleApiClient cloud, string? recoveryRoot = null, string? workspaceFile = null)
    {
        _translationStore = settingsStore;
        _cloud = cloud;
        InitializeComponent();
        Views.Win32WindowEffects.Apply(this, ApplyShellTransparency);
        PropertyChanged += (_, change) =>
        {
            if (change.Property == WindowStateProperty) RefreshWindowCaption();
        };
        OutlineWidthInput.Maximum = (decimal)TextObject.MaximumOutlineWidth;
        InitializeTranslation();
        InitializeSettingsSurface();
        OnInitializeMcpHost(_applicationPreferences.McpEnabled);
        InitializeToasts();
        InitializeRecovery(recoveryRoot);
        FontFamilyInput.ItemsSource = FloatingFontFamilyInput.ItemsSource = FontManager.Current.SystemFonts.Select(f => f.Name).Order().ToArray();
        Document.LimitReached += message => Notify(ToastActivity.Workflow, ToastKind.Warning, "เพิ่มงานเกินขีดจำกัด", message);
        Document.Changed += RefreshDocument;
        Document.Changed += TrackAutomationPages;
        Document.HistoryRestored += CancelTranslation;
        Document.HistoryRestored += CancelColorPicker;
        Canvas.ViewChanged += UpdateCanvasTools;
        Canvas.ViewChanged += UpdateFloatingToolbar;
        InitializePaintControls();
        InitializeColorPicker();
        Canvas.ViewportChanged += ShowZoomBarActivity;
        Canvas.ViewportChanged += UpdateFloatingToolbar;
        Canvas.LetteringPreviewChanged += UpdateFloatingToolbar;
        Canvas.LetteringResizePreviewChanged += RefreshLetteringResizePreview;
        Canvas.EditGestureEnded += UpdateFloatingToolbar;
        CanvasWorkspace.SizeChanged += (_, _) => UpdateFloatingToolbar();
        InitializeZoomBar();
        Canvas.EditTextRequested += FocusTextEditor;
        Canvas.EditSourceRequested += FocusSourceEditor;
        Canvas.AddHandler(ContextRequestedEvent, CanvasOcrRequested, RoutingStrategies.Tunnel);
        Canvas.EditGestureEnded += RestoreAfterEdit;
        Canvas.EditGestureEnded += RefreshOcrBatchState;
        Canvas.EditGestureEnded += RefreshDetectionState;
        Canvas.EditGestureEnded += RefreshCleanBatchState;
        Canvas.EditGestureEnded += RefreshSearchActions;
        Canvas.EditGestureEnded += RefreshLayerCommands;
        Canvas.EditGestureEnded += RefreshPageCommands;
        Canvas.EditGestureEnded += RefreshFitState;
        DetectionImage.CandidateClicked += index =>
        {
            if (!DetectionResults.IsEnabled || _detectionChoices is not { } choices || index < 0 || index >= choices.Count) return;
            choices[index].Included = !choices[index].Included;
            RefreshDetectionChoices(); DetectionResults.SelectedIndex = index;
        };
        CleanMask.MaskChanged += CleanMaskChanged;
        AddHandler(KeyDownEvent, HandleShortcut, RoutingStrategies.Tunnel);
        EditHistoryList.AddHandler(KeyDownEvent, EditHistoryKeyDown, RoutingStrategies.Tunnel);
        PageList.AddHandler(KeyDownEvent, PageListKeyDown, RoutingStrategies.Tunnel);
        ObjectPicker.AddHandler(KeyDownEvent, LayerListKeyDown, RoutingStrategies.Tunnel);
        InitializePageDrop();
        InitializeWorkspacePanels();
        InitializeWorkspaceFeedback();
        InitializeAngleControls();
        foreach (var button in new[] { GeometryButton, HelpButton })
            ((Control)((Flyout)button.Flyout!).Content!).AddHandler(KeyDownEvent, (sender, e) =>
            {
                if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
                {
                    if (button == GeometryButton) CancelAnglePreview();
                    button.Flyout!.Hide();
                    e.Handled = true;
                }
                else HandleShortcut(sender, e);
            }, RoutingStrategies.Tunnel);
        var helpContent = (Control)((Flyout)HelpButton.Flyout!).Content!;
        helpContent.Focusable = true;
        HelpButton.Flyout.Opened += (_, _) => helpContent.Focus();
        InspectorControls.AddHandler(LostFocusEvent, (_, _) => EndInspectorEdit(), RoutingStrategies.Bubble);
        FloatingToolbar.AddHandler(LostFocusEvent, (_, _) => EndInspectorEdit(), RoutingStrategies.Bubble);
        StoryPane.AddHandler(LostFocusEvent, (_, _) => EndStoryEdit(), RoutingStrategies.Bubble);
        InitializeGuidedWorkflow();
        InitializeWorkspaceMemory(workspaceFile);
        Closing += OnClosing;
        Closing += OnWorkspaceClosing;
        Closed += (_, _) =>
        {
            CancelColorPicker();
            _closed = true;
            _recoveryTimer?.Stop();
            _pagePreviewCloseDelay.Stop();
            _guidedActivityDelay.Stop();
            ClearCanvasReviewCue();
            _zoomIdleTimer.Stop();
            _searchCancellation?.Cancel();
            ClearPageDrop();
            CancelTranslation();
            _fitCancellation?.Cancel();
            CancelOcr();
            CancelClean();
            CancelDetection();
            _settingsCancellation?.Cancel();
            OnShutdownMcpHost();
            Document.Changed -= RefreshDocument;
            Document.HistoryRestored -= CancelColorPicker;
            Canvas.ClearLayouts();
            _images.Dispose();
        };
        _searchReady = true;
        SearchPane.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) RefreshSearchHighlight();
        };
        RefreshDocument();
    }

    private void MinimizeWindowClicked(object? sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeWindowClicked(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseWindowClicked(object? sender, RoutedEventArgs e) => Close();

    private void RefreshWindowCaption()
    {
        var maximized = WindowState == WindowState.Maximized;
        var label = maximized ? "คืนขนาดเดิม" : "ขยายหน้าต่าง";
        var icon = maximized ? "IconWindowRestore" : "IconWindowMaximize";
        MaximizeWindowIcon.Data = (Geometry)this.FindResource(icon)!;
        ToolTip.SetTip(MaximizeWindowButton, label);
        AutomationProperties.SetName(MaximizeWindowButton, label);
    }

    public void AddImages(IReadOnlyList<ImportedPage> images, Guid? beforePageId = null)
    {
        if (beforePageId is not null && !Document.Pages.Any(p => p.Id == beforePageId))
            throw new ArgumentException("หน้าที่เลือกสำหรับแทรกไม่มีอยู่แล้ว กรุณาเลือกตำแหน่งใหม่", nameof(beforePageId));
        if (!Document.CanAddPages(images.Count)) return;
        CommitPendingEdits();
        foreach (var image in images) _images.Add(image);
        Document.AddPages(images.Select(image => image.Document), beforePageId);
        StatusText.Text = "T เพื่อวางข้อความ";
    }

    private async void ImportClicked(object? sender, RoutedEventArgs e)
    {
        if (_importing || _fileOperation || GuidedPagesLocked) return;
        var beforePageId = sender == InsertPagesButton ? Document.SelectedPageId : null;
        SetImportBusy(true);
        try
        {
            CommitPendingEdits();
            var files = await PauseToastsForPickerAsync(() => StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = beforePageId is null ? "นำเข้าภาพต่อท้าย" : "แทรกภาพก่อนหน้าที่เลือก", AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("ไฟล์ภาพ") { Patterns = ImageImport.Extensions.Select(ext => "*" + ext).ToArray() }]
            }));
            await ImportFilesAsync(files, beforePageId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            StatusText.Text = "";
            Notify(ImportActivity(beforePageId), ToastKind.Error, "นำเข้าภาพไม่สำเร็จ", details: FileToastDetails(ex));
        }
        finally { SetImportBusy(false); }
    }

    private CancellationTokenSource? _importCancellation;
    private (Guid Document, Guid? Before, IStorageFile[] Files)? _failedImport;

    private async void RetryImportClicked(object? sender, RoutedEventArgs e)
    {
        if (_importing || _fileOperation || GuidedPagesLocked || _failedImport is not { } retry ||
            retry.Document != Document.DocumentId || retry.Before is { } id && !Document.Pages.Any(p => p.Id == id)) return;
        SetImportBusy(true);
        try { await ImportFilesAsync(retry.Files, retry.Before); }
        finally { SetImportBusy(false); }
    }

    internal async Task ImportFilesAsync(IReadOnlyList<IStorageFile> files, Guid? beforePageId)
    {
        if (GuidedPagesLocked || !Document.CanAddPages(files.Count)) return;
        var lifetime = Document.DocumentId;
        var imported = new List<PageDocument>();
        var initial = new List<ImportedPage>();
        long remaining = PageImages.Budget;
        var failures = new List<string>();
        var retry = new List<IStorageFile>();
        using var cancellation = new CancellationTokenSource();
        _importCancellation = cancellation;
        try
        {
            if (files.Count == 0) StatusText.Text = "ยกเลิกนำเข้าภาพ";
            ImportProgress.IsVisible = files.Count > 0;
            foreach (var file in files.OrderBy(f => f.Name, PageFileOrder))
            {
                try
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    StatusText.Text = $"กำลังนำเข้า {file.Name}… · Esc เพื่อยกเลิก";
                    await using var stream = await file.OpenReadAsync();
                    var image = await ImageImport.ReadAsync(file.Name, stream, cancellation.Token);
                    if (_closed || Document.DocumentId != lifetime || cancellation.IsCancellationRequested)
                    { image.Dispose(); cancellation.Token.ThrowIfCancellationRequested(); return; }
                    imported.Add(image.Document);
                    var size = 4L * image.Document.PixelWidth * image.Document.PixelHeight;
                    if (imported.Count <= 3 && size <= remaining) { initial.Add(image); remaining -= size; }
                    else image.Dispose();
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
                {
                    retry.Add(file);
                    failures.Add($"{file.Name} · {FileToastDetails(ex)}");
                }
            }
            if (_closed || Document.DocumentId != lifetime || GuidedPagesLocked ||
                beforePageId is { } anchor && !Document.Pages.Any(p => p.Id == anchor)) return;
            cancellation.Token.ThrowIfCancellationRequested();
            if (files.Count > 0)
            {
                _failedImport = retry.Count == 0 ? null : (lifetime, beforePageId, retry.ToArray());
                RetryImportButton.IsVisible = retry.Count != 0;
                ToolTip.SetTip(RetryImportButton, $"ลองนำเข้า {retry.Count} ไฟล์ที่เปิดไม่สำเร็จอีกครั้ง");
            }
            var added = imported.Count;
            if (added > 0)
            {
                if (!Document.CanAddPages(added)) return;
                CommitPendingEdits();
                foreach (var image in initial) _images.Add(image);
                initial.Clear();
                Document.AddPages(imported, beforePageId);
            }
            if (failures.Count > 0)
            {
                if (added == 0) StatusText.Text = "";
                Notify(ImportActivity(beforePageId), added == 0 ? ToastKind.Error : ToastKind.Warning,
                    $"นำเข้าได้ {added} จาก {files.Count} ไฟล์",
                    $"เปิดดู {failures.Count} ไฟล์ที่ต้องนำเข้าใหม่", string.Join('\n', failures));
            }
            else if (added > 0) Notify(ImportActivity(beforePageId), ToastKind.Success, $"นำเข้าภาพ {added} หน้าแล้ว");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        { StatusText.Text = "ยกเลิกนำเข้าแล้ว · ยังไม่ได้เพิ่มหน้า"; }
        finally
        {
            _importCancellation = null;
            foreach (var image in initial) image.Dispose();
        }
    }

    private void SetImportBusy(bool busy)
    {
        _importing = busy;
        RefreshFileState();
        if (!busy) ImportProgress.IsVisible = IsProcessing;
    }

    private void ArtworkReady(Guid id, Bitmap? image)
    {
        if (_closed || Document.SelectedPageId != id) return;
        ArtworkLoading.IsVisible = false;
        if (image is null)
        {
            StatusText.Text = "โหลดภาพไม่ได้ · เลือกหน้าอื่นแล้วกลับมาลองอีกครั้ง";
            return;
        }
        Canvas.ShowPage(Document, image);
        Canvas.IsHitTestVisible = true;
    }

    private void ThumbnailLoaded(object? sender, RoutedEventArgs e) => ThumbnailChanged(sender, e);

    private void ThumbnailChanged(object? sender, EventArgs e)
    {
        if (sender is Image view)
            _images.Bind(view, view.IsLoaded && view.DataContext is PageListEntry entry ? entry.Id : null);
    }

    private void ThumbnailUnloaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Image view) _images.Bind(view, null);
    }

    private void RefreshDocument()
    {
        if (Document.IsRestoringIntermediateHistory) return;
        _refreshing = true;
        try
        {
            ValidateColorPicker();
            RefreshStory();
            var pages = Document.Pages.Select(p => (p.Id, p.Name, p.Artwork)).ToArray();
            var reordered = !_listedPages.SequenceEqual(pages);
            if (reordered)
            {
                var current = pages.ToDictionary(p => p.Id, p => p.Artwork);
                foreach (var old in _listedPages)
                    if (!current.TryGetValue(old.Id, out var artworkBytes) || !old.Artwork.Equals(artworkBytes))
                        _images.Invalidate(old.Id);
                _listedPages = pages;
                SetPageRows(Document.Pages.Select((p, i) => new PageListEntry(p.Id, p.Name, $"หน้า {i + 1}")).ToArray());
            }
            else if (Document.SelectedPageId is { } selectedId && !SelectedPageIds().Contains(selectedId))
                PageList.SelectedItem = PageList.Items.OfType<PageListEntry>().FirstOrDefault(p => p.Id == selectedId);
            UndoButton.IsEnabled = Document.CanUndo;
            RedoButton.IsEnabled = Document.CanRedo;
            if (_failedImport is { } failed && failed.Document != Document.DocumentId) _failedImport = null;
            RetryImportButton.IsVisible = _failedImport is { } retry && (retry.Before == null || Document.Pages.Any(p => p.Id == retry.Before));
            UpdateEditHistoryButton();
            var artwork = _images.Select(Document.Pages, Document.SelectedPage,
                id => Document.Pages.FirstOrDefault(p => p.Id == id), ArtworkReady, reordered);
            Canvas.ShowPage(Document, artwork);
            Canvas.IsHitTestVisible = Document.SelectedPage is null || artwork is not null;
            ArtworkLoading.IsVisible = !Canvas.IsHitTestVisible && !_images.Failed;
            RestoreAfterEdit();
            EmptyCanvas.IsVisible = Document.SelectedPage is null;
            EditorTools.IsVisible = !EmptyCanvas.IsVisible;
            // Keep the disabled scope slot measured so importing the first page never shifts the canvas.
            GuidedScope.Opacity = EmptyCanvas.IsVisible ? 0 : 1;
            ZoomBar.IsVisible = Document.SelectedPage is not null;
            TextTool.IsEnabled = SelectTool.IsEnabled = HandTool.IsEnabled = SourceRegionTool.IsEnabled = Document.SelectedPage is not null;
            var text = Document.SelectedText;
            var region = Document.SelectedRegion;
            var hasSelection = text is not null || region is not null || Document.HasRegionGroup;
            InspectorControls.IsVisible = Document.SelectedPage is not null;
            SelectedObjectHeader.IsVisible = SourceTextControls.IsVisible = TextStyleDivider.IsVisible = hasSelection;
            InspectorEmptyHint.IsVisible = Document.SelectedPage is not null && !hasSelection;
            SelectionHint.IsVisible = hasSelection;
            var entries = (Document.SelectedPage?.Regions.Select(r => new TextListEntry(r.Id,
                r.Kind == TextRegionKind.BackgroundText
                    ? $"เก็บภาพต้นฉบับ · {LayerCaption(r.Source, "ว่าง")}"
                    : $"ต้นฉบับ · {LayerCaption(r.Source, "ว่าง")}",
                true, r.Source)) ?? [])
                .Concat(Document.SelectedPage?.Texts.Select(t => new TextListEntry(t.Id, LayerCaption(t.Text, "ข้อความว่าง"), FullText: t.Text)).Reverse() ?? []).ToArray();
            var pagePreservedCount = Document.SelectedPage?.Regions.Count(r => r.Kind == TextRegionKind.BackgroundText) ?? 0;
            LayersPreservedSummary.IsVisible = pagePreservedCount > 0;
            LayersPreservedSummary.Text = pagePreservedCount > 0 ? $"หน้านี้: เก็บภาพต้นฉบับ {pagePreservedCount} กรอบ" : "";
            if (!_listedTexts.SequenceEqual(entries))
            {
                _listedTexts = entries;
                ObjectPicker.ItemsSource = entries;
            }
            var selectedIds = Document.SelectedTexts.Select(t => t.Id).ToHashSet();
            var picked = entries.Where(item => item.IsRegion ? Document.IsRegionSelected(item.Id) :
                Document.SelectedRegionId is null && selectedIds.Contains(item.Id)).ToList();
            if (ObjectPicker.SelectedItems?.Count != picked.Count ||
                ObjectPicker.SelectedItems.OfType<TextListEntry>().Any(item => !picked.Contains(item)))
                ObjectPicker.SelectedItems = picked;
            ObjectPicker.IsEnabled = entries.Length > 0;
            EmptyLayers.IsVisible = entries.Length == 0;
            var multiple = Document.HasMultipleTexts || Document.HasRegionGroup;
            TypographyControls.IsEnabled = text is not null;
            TranslationText.IsEnabled = text is not null && !multiple;
            TranslationText.IsVisible = TranslationTextLabel.IsVisible = TranslationText.IsEnabled;
            FloatingDeleteButton.IsEnabled = text is not null;
            ApplyAllButton.IsEnabled = text is not null && (!multiple || Document.HasCopiedStyle) && CanManagePages && !Canvas.IsEditingSelection;
            CopyStyleButton.IsEnabled = ApplyStylePageButton.IsEnabled = ApplyStyleProjectButton.IsEnabled = !multiple;
            PasteStyleButton.IsEnabled = Document.HasCopiedStyle;
            DeleteButton.IsEnabled = hasSelection;
            GeometryButton.IsEnabled = SourceText.IsEnabled = !multiple && (text is not null || region is not null);
            var isPreserved = !multiple && (region ?? Document.SourceOfSelection)?.Kind == TextRegionKind.BackgroundText;
            PreservedRegionBanner.IsVisible = isPreserved;
            RestorePreservedRegionButton.IsEnabled = isPreserved;
            SourceText.Classes.Set("preserved", isPreserved);
            if (multiple) { GeometryButton.Flyout?.Hide(); ApplyAllButton.Flyout?.Hide(); }
            var deleteLabel = Document.HasRegionGroup ? $"ลบกรอบต้นฉบับ {picked.Count} กรอบ เก็บคำแปลไว้ · Delete"
                : multiple ? $"ลบข้อความที่เลือก {selectedIds.Count} กรอบ · เก็บกรอบต้นฉบับและชั้นแก้ภาพ · เลิกทำได้ทั้งชุด · Delete"
                : region is not null ? "ลบกรอบต้นฉบับ เก็บคำแปลไว้ · Delete"
                : Document.SourceOfSelection is not null ? "ลบข้อความ เก็บต้นฉบับไว้ · Delete" : "ลบข้อความ · Delete";
            foreach (var button in new[] { DeleteButton, FloatingDeleteButton })
            { ToolTip.SetTip(button, deleteLabel); Avalonia.Automation.AutomationProperties.SetName(button, deleteLabel); }
            ToolTip.SetTip(GeometryButton, region is not null ? "ตำแหน่งและขนาดกรอบต้นฉบับ" : "ตำแหน่งและขนาดข้อความ");
            SourceText.Text = Document.SelectedSource;
            TranslationChangedPanel.IsVisible = Document.SelectedTranslationChanged;
            var missingSource = string.IsNullOrWhiteSpace(Document.SelectedSource);
            TranslationChangedHint.Text = missingSource ? "ยังเก็บคำแปลไว้ · ใส่ต้นฉบับก่อนตรวจอีกครั้ง" :
                "ตรวจคำแปลเดิมกับต้นฉบับที่แก้ไข";
            KeepTranslationButton.IsEnabled = !missingSource;
            var editingInline = TranslationText.IsKeyboardFocusWithin && text is { Wrap: null } &&
                (TranslationText.Text ?? "") == text.Text;
            if (!editingInline)
                TranslationText.Text = multiple || text is null ? "" : Imaging.ThaiLineBreaking.EditableText(text);
            TranslationText.PlaceholderText = multiple ? "เลือกกรอบเดียวเพื่อแก้ข้อความ" : "ข้อความแปลที่จะแสดงบนหน้า";
            RefreshTypography();
            UpdateFloatingToolbar();
            if (Document.HasRegionGroup)
            {
                SelectedObjectName.Text = $"ต้นฉบับ {picked.Count} กรอบ";
                ToolTip.SetTip(SelectedObjectName, "เลือกกรอบเดียวเพื่อแก้ต้นฉบับ");
                SelectionHint.Text = "Ctrl+C คัดลอก · Ctrl+X ตัด · Ctrl+V วาง · Ctrl+D ทำสำเนา";
            }
            else if (multiple)
            {
                SelectedObjectName.Text = $"ข้อความ {selectedIds.Count} กรอบ";
                ToolTip.SetTip(SelectedObjectName, "ปรับรูปแบบ ย้าย ย่ออักษร หรือลบข้อความทั้งชุด");
                SelectionHint.Text = "ช่องว่างหรือขีดแสดงค่าที่ต่างกันในกลุ่ม";
            }
            else if (text is not null || region is not null)
            {
                ToolTip.SetTip(SelectedObjectName, region?.Source ?? text!.Text);
                RefreshSelectionGeometry(Canvas.LetteringResizePreview ?? text, region);
            }
            else
            {
                SelectedObjectName.Text = "";
                ToolTip.SetTip(SelectedObjectName, null);
                SelectionHint.Text = "คลิกข้อความ หรือลากพื้นที่ว่างคลุมหลายข้อความเพื่อปรับรูปแบบ";
                GeometryButton.Flyout?.Hide();
            }
            RefreshPaintControls();
            RefreshFileState();
        }
        finally { _refreshing = false; }
        RefreshSearchDocument();
    }

    private void RefreshLetteringResizePreview()
    {
        if (_refreshing || Document.HasMultipleTexts || Document.SelectedRegionId is not null ||
            (Canvas.LetteringResizePreview ?? Document.SelectedText) is not { } text) return;

        _refreshing = true;
        try
        {
            FontSizeInput.Value = FloatingFontSizeInput.Value = (decimal)text.FontSize;
            RefreshSelectionGeometry(text, null);
            ApplyAllButton.IsEnabled = CanManagePages && !Canvas.IsEditingSelection;
            RefreshFitState();
            UpdateFloatingToolbar();
        }
        finally { _refreshing = false; }
    }

    private void RefreshSelectionGeometry(TextObject? text, SourceRegion? region)
    {
        var (x, y, width, height) = region is not null ? (region.X, region.Y, region.Width, region.Height)
            : (text!.X, text.Y, text.Width, text.Height);
        var overflows = text is not null && Canvas.SelectedTextOverflows;
        var kind = (region ?? Document.SourceOfSelection)?.Kind;
        var isPreserved = kind == TextRegionKind.BackgroundText;
        SelectedObjectName.Text = region is not null
            ? $"{(isPreserved ? "เก็บภาพต้นฉบับ" : "ต้นฉบับ")} · {LayerCaption(region.Source, "ว่าง")}"
            : (overflows ? "ล้นกรอบ · " : "") + LayerCaption(text!.Text, "ข้อความว่าง");
        PositionX.Maximum = (decimal)(Document.SelectedPage!.PixelWidth - width);
        PositionY.Maximum = (decimal)(Document.SelectedPage.PixelHeight - height);
        BoxWidth.Maximum = (decimal)(Document.SelectedPage.PixelWidth - x);
        BoxHeight.Maximum = (decimal)(Document.SelectedPage.PixelHeight - y);
        PositionX.Value = (decimal)x;
        PositionY.Value = (decimal)y;
        BoxWidth.Value = (decimal)width;
        BoxHeight.Value = (decimal)height;
        AngleTools.IsVisible = region == null && text != null;
        SyncAngle(text);
        SelectionHint.Text = $"{(region is not null ? "กรอบต้นฉบับ" : "กรอบข้อความ")} {width:0} × {height:0} px · X {x:0} / Y {y:0}" +
            (kind switch
            {
                TextRegionKind.Balloon => "\nข้อความในบอลลูน",
                TextRegionKind.FreeText => "\nข้อความนอกบอลลูน",
                TextRegionKind.SoundEffect => "\nเสียงเอฟเฟกต์",
                TextRegionKind.Aside => "\nคำพูดเสริมนอกบอลลูน",
                TextRegionKind.BackgroundText => "\nเก็บภาพต้นฉบับ (ข้ามการแปลและลบข้อความ)",
                _ => ""
            }) +
            (region is not null ? "\nกรอบต้นฉบับจะไม่ติดภาพส่งออก" : "") +
            (region is not null && text is null
                ? (isPreserved ? "\nกด \"เปิดแปลกรอบนี้\" หากต้องการแปลและลบข้อความ" : "\nอ่านหรือพิมพ์ต้นฉบับ แล้วกดแปล")
                : "") +
            (overflows ? "\nข้อความล้นกรอบ · กดย่ออักษรให้พอดี หรือเพิ่มความกว้าง/สูงในตำแหน่งและขนาด" : "");
    }

    private static string LayerCaption(string content, string empty)
    {
        content = content.Trim();
        if (content.Length == 0) return empty;
        var elements = StringInfo.GetTextElementEnumerator(content);
        var end = 0;
        for (var count = 0; count < 80 && elements.MoveNext(); count++) end = elements.ElementIndex + elements.GetTextElement().Length;
        return content[..end].ReplaceLineEndings(" ").Replace('\t', ' ') + (end < content.Length ? "…" : "");
    }

    private void PageSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_refreshing) return;
        var page = e.AddedItems.OfType<PageListEntry>().LastOrDefault() ?? PageList.SelectedItem as PageListEntry;
        if (page is not null)
        {
            CancelColorPicker();
            CommitPendingEdits();
            Document.SelectPage(page.Id);
        }
        RefreshPageCommands();
    }

    private void ObjectSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing)
        {
            var items = ObjectPicker.SelectedItems?.OfType<TextListEntry>().ToArray() ?? [];
            var added = e.AddedItems.OfType<TextListEntry>().LastOrDefault();
            Canvas.EndInteraction();
            if (added is { IsRegion: true } || items.Length > 0 && items.All(i => i.IsRegion))
            { Canvas.RegionMode = true; Document.SelectRegions(items.Where(i => i.IsRegion).Select(i => i.Id)); }
            else { Canvas.RegionMode = false; Document.SelectTexts(items.Where(i => !i.IsRegion).Select(i => i.Id), added?.Id); }
        }
    }

    private void GeometryChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_refreshing || Document.HasMultipleTexts || e.NewValue is not { } value) return;
        if (Document.SelectedRegion is { } region)
        {
            var nextRegion = sender == PositionX ? region with { X = (double)value }
                : sender == PositionY ? region with { Y = (double)value }
                : sender == BoxWidth ? region with { Width = (double)value } : region with { Height = (double)value };
            if (nextRegion != region) { Document.BeginEdit(); Document.UpdateRegion(nextRegion); }
            return;
        }
        if (Document.SelectedText is not { } text) return;
        var next = sender == PositionX ? text with { X = (double)value }
            : sender == PositionY ? text with { Y = (double)value }
            : sender == BoxWidth ? text with { Width = (double)value }
            : text with { Height = (double)value };
        if (next == text) return;
        Document.BeginEdit();
        Document.UpdateText(next);
    }

    private void DocumentTextChanged(object? sender, TextChangingEventArgs e)
    {
        if (_refreshing || Document.HasMultipleTexts) return;
        if (sender == SourceText)
        {
            if ((Document.SelectedText is null && Document.SelectedRegion is null) || SourceText.Text == Document.SelectedSource) return;
            Document.BeginEdit();
            Document.UpdateSource(SourceText.Text ?? "");
            return;
        }
        if (Document.SelectedText is not { } text) return;
        var edited = TranslationText.Text ?? "";
        if (edited == Imaging.ThaiLineBreaking.EditableText(text)) return;
        var next = text with { Text = edited, Wrap = null };
        if (next == text) return;
        Document.BeginEdit();
        Document.UpdateText(next);
    }

    private void TypographyChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_refreshing || Document.SelectedText is null || e.NewValue is not { } value) return;
        var change = sender == FontSizeInput || sender == FloatingFontSizeInput ? new TypographyChange(FontSize: (double)value)
            : sender == OutlineWidthInput ? new TypographyChange(OutlineWidth: (double)value) : new TypographyChange(LineSpacing: (double)value);
        Document.BeginEdit();
        Document.UpdateTypography(change);
    }

    private void FontFamilyChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && sender is AutoCompleteBox { SelectedItem: string family })
            EditSelection(new(FontFamily: family));
    }

    private void CompareOriginalClicked(object? sender, RoutedEventArgs e)
    {
        Canvas.CompareOriginal = CompareOriginalButton.IsChecked == true;
        Canvas.Focus();
    }

    internal void ApplyShellTransparency(bool translucent)
    {
        if (!translucent && !_shellTranslucent) return;
        _shellTranslucent = translucent;
        var opaque = FindBrush("SemiColorBackground1");
        var brush = translucent ? Views.Win32WindowEffects.MicaShellBrush : opaque;
        WindowTitleBar.Background = brush;
        CommandRail.Background = brush;
        InspectorPanel.Background = brush;
        PagesPanel.Background = PagesPanel.Classes.Contains("floating") ? opaque : brush;
    }

    private void InspectorSliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_refreshing || _syncingPaintSettings ||
            sender is not Slider { Tag: NumericUpDown input, IsEffectivelyEnabled: true } slider) return;
        input.Value = (decimal)Math.Round(e.NewValue, 2);
        if (input.Value is { } value) slider.Value = (double)value;
    }

    private void EditSelection(TypographyChange change)
    {
        Document.EndEdit();
        Document.UpdateTypography(change);
    }

    private void BoldClicked(object? sender, RoutedEventArgs e) => EditSelection(new(Bold: !Document.SelectedTexts.All(t => t.Bold)));
    private void ItalicClicked(object? sender, RoutedEventArgs e) => EditSelection(new(Italic: !Document.SelectedTexts.All(t => t.Italic)));
    private void UnderlineClicked(object? sender, RoutedEventArgs e) => EditSelection(new(Underline: !Document.SelectedTexts.All(t => t.Underline)));
    private void AlignmentClicked(object? sender, RoutedEventArgs e)
    {
        EditSelection(new(Alignment: (ParagraphAlignment)int.Parse(((Button)sender!).Tag!.ToString()!)));
        RefreshDocument();
    }
    private void UndoClicked(object? sender, RoutedEventArgs e) { Canvas.EndInteraction(); Document.Undo(); }
    private void RedoClicked(object? sender, RoutedEventArgs e) { Canvas.EndInteraction(); Document.Redo(); }
    private void DeleteClicked(object? sender, RoutedEventArgs e) { Canvas.EndInteraction(); Document.DeleteSelection(); }
    private void SelectClicked(object? sender, RoutedEventArgs e)
    { Canvas.SetPaintTool(PaintTool.None); Canvas.AddMode = false; Canvas.PanMode = false; Canvas.RegionMode = false; if (Document.SelectedRegionId is not null || Document.HasRegionGroup) Document.SelectText(Document.SelectedTextId); Canvas.Focus(); }
    private void SourceRegionClicked(object? sender, RoutedEventArgs e)
    {
        Canvas.RegionMode = true;
        Canvas.Focus();
        StatusText.Text = "ลากกรอบต้นฉบับบนภาพ · R, Enter เพิ่มด้วยคีย์บอร์ด · V กลับไปเลือกคำแปล · Esc ยกเลิก";
    }
    private void PanClicked(object? sender, RoutedEventArgs e) { Canvas.PanMode = true; Canvas.Focus(); }
    private void AddTextClicked(object? sender, RoutedEventArgs e)
    {
        Canvas.AddMode = true;
        Canvas.Focus();
        StatusText.Text = "คลิกบนหน้าเพื่อวางข้อความ · Esc ยกเลิก";
    }
    private void FitClicked(object? sender, RoutedEventArgs e) => Canvas.FitPage();
    private void ActualSizeClicked(object? sender, RoutedEventArgs e) =>
        Canvas.ZoomAt(new Point(Canvas.Bounds.Width / 2, Canvas.Bounds.Height / 2), 1 / Canvas.Scale);
    private void ZoomInClicked(object? sender, RoutedEventArgs e) => Canvas.ZoomAt(new Point(Canvas.Bounds.Width / 2, Canvas.Bounds.Height / 2), 1.2);
    private void ZoomOutClicked(object? sender, RoutedEventArgs e) => Canvas.ZoomAt(new Point(Canvas.Bounds.Width / 2, Canvas.Bounds.Height / 2), 1 / 1.2);
    private void InitializeZoomBar()
    {
        ZoomBar.Opacity = IdleZoomOpacity;
        _zoomIdleTimer.Tick += (_, _) =>
        {
            if (Stopwatch.GetElapsedTime(_lastViewportChange) < ZoomIdleDelay) return;
            _zoomIdleTimer.Stop();
            RefreshZoomBarOpacity();
        };
        ZoomBar.PointerEntered += (_, _) => RefreshZoomBarOpacity();
        ZoomBar.PointerExited += (_, _) => RefreshZoomBarOpacity();
        ZoomBar.GotFocus += (_, e) =>
        {
            _zoomBarKeyboardFocus = e.NavigationMethod != NavigationMethod.Pointer;
            RefreshZoomBarOpacity();
        };
        ZoomBar.LostFocus += (_, _) =>
        {
            _zoomBarKeyboardFocus = false;
            RefreshZoomBarOpacity();
        };
    }

    private void ShowZoomBarActivity()
    {
        if (_displayedZoomScale != Canvas.Scale)
        {
            _displayedZoomScale = Canvas.Scale;
            ZoomLabel.Text = $"{Canvas.Scale:P0}";
        }
        _lastViewportChange = Stopwatch.GetTimestamp();
        if (_zoomIdleTimer.IsEnabled) return;
        _zoomIdleTimer.Start();
        RefreshZoomBarOpacity();
    }

    private void RefreshZoomBarOpacity()
    {
        var clear = _zoomIdleTimer.IsEnabled || ZoomBar.IsPointerOver || _zoomBarKeyboardFocus;
        ZoomBar.Transitions = !clear && ClientAreaAnimation.Enabled ? _zoomFade : null;
        ZoomBar.Opacity = clear ? 1 : IdleZoomOpacity;
    }

    private void UpdateCanvasTools()
    {
        SelectTool.Classes.Set("active", Document.SelectedPage is not null && !Canvas.AddMode && !Canvas.IsPanActive && !Canvas.RegionMode && Canvas.PaintMode == PaintTool.None);
        SourceRegionTool.Classes.Set("active", Document.SelectedPage is not null && Canvas.RegionMode && !Canvas.IsPanActive);
        TextTool.Classes.Set("active", Document.SelectedPage is not null && Canvas.AddMode);
        HandTool.Classes.Set("active", Document.SelectedPage is not null && Canvas.IsPanActive);
    }
    private void FocusTextEditor()
    {
        ShowInspectorForEdit();
        TranslationText.Focus();
        TranslationText.SelectAll();
        StatusText.Text = "พิมพ์ข้อความในแผงด้านขวา · เปลี่ยนหน้าได้โดยไม่เสียการแก้ไข";
    }
    private void FocusSourceEditor()
    {
        ShowInspectorForEdit();
        SourceText.Focus();
        SourceText.SelectAll();
        StatusText.Text = "กรอกหรือแก้ต้นฉบับ แล้วแปลได้ · กรอบต้นฉบับแยกจากตำแหน่งคำแปล";
    }
    private void RestorePreservedRegionClicked(object? sender, RoutedEventArgs e)
    {
        if (Document.SelectedPageId is not { } pageId || Document.HasMultipleTexts) return;
        var region = Document.SelectedRegion ?? Document.SourceOfSelection;
        if (region is not { Kind: TextRegionKind.BackgroundText }) return;
        CommitPendingEdits();
        if (!Document.TryRestorePreservedRegion(pageId, region.Id)) return;
        StatusText.Text = "เปิดแปลกรอบนี้แล้ว · Ctrl+Z เพื่อกลับเป็นเก็บภาพต้นฉบับ";
        Canvas.InvalidateVisual();
    }
    private void FormattingFlyoutClosed(object? sender, EventArgs e) => EndInspectorEdit();
    private void EndInspectorEdit()
    {
        Document.EndEdit();
        if (!_refreshing) RefreshDocument();
    }
    private void EndStoryEdit()
    {
        if (Document.EndEdit() && !_refreshing) RefreshDocument();
    }
    private void PropertiesClicked(object? sender, RoutedEventArgs e)
    {
        ChooseInspector("properties");
        SetInspectorDocked(true, PropertiesTab);
        ShowProperties();
    }
    private void LayersClicked(object? sender, RoutedEventArgs e)
    {
        ChooseInspector("layers");
        SetInspectorDocked(true, LayersTab);
        CommitPendingEdits(); HideStory();
        SearchPane.IsVisible = false; SearchTab.Classes.Set("active", false);
        PropertiesPane.IsVisible = false;
        LayersPane.IsVisible = true;
        PropertiesTab.Classes.Set("active", false);
        LayersTab.Classes.Set("active", true);
    }
    private void ShowProperties()
    {
        HideStory();
        SearchPane.IsVisible = false; SearchTab.Classes.Set("active", false);
        PropertiesPane.IsVisible = true;
        LayersPane.IsVisible = false;
        PropertiesTab.Classes.Set("active", true);
        LayersTab.Classes.Set("active", false);
        RefreshGuidedWorkflow();
    }
    private void KeepEditingClicked(object? sender, RoutedEventArgs e) => _unsavedChoice?.TrySetResult(UnsavedChoice.Cancel);
    private void DiscardClicked(object? sender, RoutedEventArgs e) => _unsavedChoice?.TrySetResult(UnsavedChoice.Discard);

    private void HandleShortcut(object? sender, KeyEventArgs e)
    {
        if (_importCancellation != null && e.Key == Key.Escape)
        { _importCancellation.Cancel(); e.Handled = true; return; }
        if (ProjectLoading.IsVisible)
        {
            if (e.Key == Key.Escape) { _fileCancellation?.Cancel(); e.Handled = true; }
            return;
        }
        if (e.Key == Key.OemComma && e.KeyModifiers.HasFlag(KeyModifiers.Control))
        { TranslationSettingsClicked(AppSettingsButton, e); e.Handled = true; return; }
        if (RecoveryPrompt.IsVisible)
        {
            if (e.Key == Key.Escape) { HideRecoveryPrompt(); e.Handled = true; }
            return;
        }
        if (DetectionPrompt.IsVisible)
        {
            if (e.Key == Key.Escape) { DetectionCancelClicked(null, e); e.Handled = true; }
            return;
        }
        if (BatchPrompt.IsVisible)
        {
            if (e.Key == Key.Escape) { CloseBatchClicked(null, e); e.Handled = true; }
            return;
        }
        if (CleanPrompt.IsVisible)
        {
            if (e.Key == Key.Escape) { CleanCancelClicked(null, e); e.Handled = true; }
            else if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.Z or Key.Y && !CleanBrushSize.IsKeyboardFocusWithin)
            {
                if (e.Key == Key.Z && CleanUndoButton.IsEnabled) CleanMask.Undo();
                if (e.Key == Key.Y && CleanRedoButton.IsEnabled) CleanMask.Redo();
                e.Handled = true;
            }
            return;
        }
        if (OcrPrompt.IsVisible)
        {
            if (e.Key == Key.Escape) { CancelOcrReviewClicked(null, e); e.Handled = true; }
            return;
        }
        if (TranslationPrompt.IsVisible)
        {
            if (e.Key == Key.Escape) { CancelCloudSettingsClicked(null, e); e.Handled = true; }
            return;
        }
        if (ClosePrompt.IsVisible)
        {
            if (e.Key == Key.Escape) { KeepEditingClicked(null, e); e.Handled = true; }
            return;
        }
        if (e.Key == Key.F11 && e.KeyModifiers == KeyModifiers.None && WorkspaceSurface.IsEffectivelyEnabled)
        {
            FocusModeClicked(null, e);
            e.Handled = true;
            return;
        }
        if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Escape && EditHistoryPopup.IsOpen)
        { CloseEditHistory(restoreFocus: true); e.Handled = true; return; }
        if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Escape && ClosePagePreview())
        { e.Handled = true; return; }
        if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.Escape && SharedColorPopup.IsOpen)
        { EscapeColorPicker(); e.Handled = true; return; }
        if (BrushPanel.IsVisible && BrushOptions.IsChecked == true && !Canvas.GestureActive &&
            e.KeyModifiers == KeyModifiers.None && (e.Key == Key.Escape || e.Key == Key.Enter && BrushPanel.IsKeyboardFocusWithin && FocusManager?.GetFocusedElement() is TextBox) &&
            (Canvas.IsKeyboardFocusWithin || BrushPanel.IsKeyboardFocusWithin))
        {
            BrushOptions.IsChecked = false;
            BrushOptionsClicked(null, e);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.F6 && (e.KeyModifiers is KeyModifiers.None or KeyModifiers.Shift) &&
            WorkspaceSurface.IsEffectivelyEnabled && FocusWorkspaceRegion(e.KeyModifiers == KeyModifiers.Shift))
        { e.Handled = true; return; }
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.F && WorkspaceSurface.IsEffectivelyEnabled) SearchClicked(null, e);
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.H && WorkspaceSurface.IsEffectivelyEnabled)
        {
            if (!SearchPane.IsVisible) SearchClicked(sender, e);
            else SetInspectorDocked(true);
            SearchReplacement.Focus();
            SearchReplacement.SelectAll();
        }
        else if (e.Key == Key.F3 && SearchPane.IsVisible && (e.KeyModifiers == KeyModifiers.None || e.KeyModifiers == KeyModifiers.Shift))
        {
            SetInspectorDocked(true);
            MoveSearchResult(e.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
        }
        else if (FocusManager?.GetFocusedElement() is TextBox box &&
                 (box == SearchQuery || box == SearchReplacement || FontFamilyInput.IsKeyboardFocusWithin || FloatingFontFamilyInput.IsKeyboardFocusWithin ||
                  ColorPicker.IsKeyboardFocusWithin || BrushPanel.IsKeyboardFocusWithin) &&
                 (e.Key == Key.Z || e.Key == Key.Y) && e.KeyModifiers.HasFlag(KeyModifiers.Control)) return;
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.O && ImportButton.IsEnabled) ImportClicked(null, e);
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.N && NewProjectButton.IsEnabled) NewProjectClicked(null, e);
        else if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.O && OpenProjectButton.IsEnabled) OpenProjectClicked(null, e);
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.S && SaveButton.IsEnabled) SaveProjectClicked(null, e);
        else if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.S && SaveAsButton.IsEnabled) SaveAsClicked(null, e);
        else if (e.KeyModifiers == KeyModifiers.None && e.Key == Key.F1) HelpButton.Flyout?.ShowAt(HelpButton);
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Z) UndoClicked(null, e);
        else if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift) && e.Key == Key.Z ||
                 e.KeyModifiers == KeyModifiers.Control && e.Key == Key.Y) RedoClicked(null, e);
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.D0) Canvas.FitPage();
        else if (FocusManager?.GetFocusedElement() is TextBox || !WorkspaceSurface.IsEffectivelyEnabled) return;
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.C or Key.X or Key.V or Key.D &&
                 (Canvas.IsKeyboardFocusWithin || ObjectPicker.IsKeyboardFocusWithin) && CanManagePages && !Canvas.IsEditingSelection)
            FrameShortcut(e.Key);
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.D1 or Key.NumPad1) ActualSizeClicked(sender, e);
        else if ((e.KeyModifiers == KeyModifiers.Control || e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift)) &&
                 e.Key is Key.OemPlus or Key.Add) ZoomInClicked(sender, e);
        else if (e.KeyModifiers == KeyModifiers.Control && e.Key is Key.OemMinus or Key.Subtract) ZoomOutClicked(sender, e);
        else if (e.KeyModifiers == KeyModifiers.None && e.Key is Key.OemOpenBrackets or Key.OemCloseBrackets)
        {
            if (!StepBrushSize(e.Key == Key.OemCloseBrackets)) return;
        }
        else return;
        e.Handled = true;
    }
}
