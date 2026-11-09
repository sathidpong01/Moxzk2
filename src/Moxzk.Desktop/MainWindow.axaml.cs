using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Translation;

namespace Moxzk.Desktop;

public sealed record PageListEntry(Guid Id, string Name, string Dimensions, Bitmap Thumbnail, string Position);
public sealed record TextListEntry(Guid Id, string Label, bool IsRegion = false, string FullText = "");

public sealed partial class MainWindow : Window
{
    private readonly Dictionary<Guid, ImportedPage> _images = new();
    private Guid[] _listedPages = [];
    private TextListEntry[] _listedTexts = [];
    private bool _refreshing;
    private bool _closed;
    private bool _allowClose;
    private bool _importing;
    private Guid? _fontTarget;
    public EditorDocument Document { get; } = new();

    public MainWindow() : this(new TranslationSettingsStore(), new OllamaCloudClient(CloudHttp)) { }

    public MainWindow(TranslationSettingsStore settingsStore, OllamaCloudClient cloud)
    {
        _translationStore = settingsStore;
        _cloud = cloud;
        InitializeComponent();
        OutlineWidthInput.Maximum = (decimal)TextObject.MaximumOutlineWidth;
        InitializeTranslation();
        FontFamilyInput.ItemsSource = FontManager.Current.SystemFonts.Select(f => f.Name).Order().ToArray();
        Document.Changed += RefreshDocument;
        Document.HistoryRestored += CancelTranslation;
        Canvas.ViewChanged += UpdateZoomLabel;
        Canvas.EditTextRequested += FocusTextEditor;
        Canvas.EditSourceRequested += FocusSourceEditor;
        Canvas.EditGestureEnded += RefreshOcrBatchState;
        Canvas.EditGestureEnded += RefreshDetectionState;
        Canvas.EditGestureEnded += RefreshCleanBatchState;
        Canvas.EditGestureEnded += RefreshSearchActions;
        Canvas.EditGestureEnded += RefreshLayerCommands;
        DetectionImage.CandidateClicked += index =>
        {
            if (_detectionChoices is not { } choices || index < 0 || index >= choices.Count) return;
            choices[index].Included = !choices[index].Included;
            RefreshDetectionChoices(); DetectionResults.SelectedIndex = index;
        };
        CleanMask.MaskChanged += CleanMaskChanged;
        AddHandler(KeyDownEvent, HandleShortcut, RoutingStrategies.Tunnel);
        PageList.AddHandler(KeyDownEvent, PageListKeyDown, RoutingStrategies.Tunnel);
        ObjectPicker.AddHandler(KeyDownEvent, LayerListKeyDown, RoutingStrategies.Tunnel);
        InitializePageDrop();
        foreach (var button in new[] { ColorButton, OutlineButton, SpacingButton, GeometryButton, HelpButton })
            ((Control)((Flyout)button.Flyout!).Content!).AddHandler(KeyDownEvent, (sender, e) =>
            {
                if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
                {
                    button.Flyout!.Hide();
                    e.Handled = true;
                }
                else HandleShortcut(sender, e);
            }, RoutingStrategies.Tunnel);
        var helpContent = (Control)((Flyout)HelpButton.Flyout!).Content!;
        helpContent.Focusable = true;
        HelpButton.Flyout.Opened += (_, _) => helpContent.Focus();
        InspectorControls.AddHandler(LostFocusEvent, (_, _) => EndInspectorEdit(), RoutingStrategies.Bubble);
        StoryPane.AddHandler(LostFocusEvent, (_, _) => EndInspectorEdit(), RoutingStrategies.Bubble);
        ShowProperties();
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _closed = true;
            _searchCancellation?.Cancel();
            ClearPageDrop();
            CancelTranslation();
            CancelOcr();
            CancelClean();
            CancelDetection();
            _settingsCancellation?.Cancel();
            Document.Changed -= RefreshDocument;
            Canvas.ClearLayouts();
            foreach (var image in _images.Values) image.Dispose();
        };
        _searchReady = true;
        RefreshDocument();
    }

    public void AddImages(IReadOnlyList<ImportedPage> images, Guid? beforePageId = null)
    {
        if (beforePageId is not null && !Document.Pages.Any(p => p.Id == beforePageId))
            throw new ArgumentException("หน้าที่เลือกสำหรับแทรกไม่มีอยู่แล้ว กรุณาเลือกตำแหน่งใหม่", nameof(beforePageId));
        CommitPendingEdits();
        foreach (var image in images) _images.Add(image.Document.Id, image);
        Document.AddPages(images.Select(image => image.Document), beforePageId);
        StatusText.Text = $"นำเข้า {images.Count} หน้า · T เพื่อวางข้อความ";
    }

    private async void ImportClicked(object? sender, RoutedEventArgs e)
    {
        if (_importing || _fileOperation) return;
        var beforePageId = sender == InsertPagesButton ? Document.SelectedPageId : null;
        SetImportBusy(true);
        ImportReport.IsVisible = false;
        try
        {
            CommitPendingEdits();
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = beforePageId is null ? "นำเข้าภาพต่อท้าย / Append pages" : "แทรกภาพก่อนหน้าที่เลือก / Insert pages", AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("Page images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"] }]
            });
            await ImportFilesAsync(files, beforePageId);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            ImportErrors.Text = $"นำเข้าภาพไม่สำเร็จ: {ex.Message}";
            ImportReport.IsVisible = true;
        }
        finally { SetImportBusy(false); }
    }

    private async Task ImportFilesAsync(IReadOnlyList<IStorageFile> files, Guid? beforePageId)
    {
        var lifetime = Document.DocumentId;
        var imported = new List<ImportedPage>();
        var failures = new List<string>();
        try
        {
            if (files.Count == 0) StatusText.Text = "ยกเลิกนำเข้าภาพ";
            ImportProgress.IsVisible = files.Count > 0;
            foreach (var file in files)
            {
                try
                {
                    StatusText.Text = $"กำลังนำเข้า {file.Name}…";
                    await using var stream = await file.OpenReadAsync();
                    var image = await ImageImport.ReadAsync(file.Name, stream);
                    if (_closed || Document.DocumentId != lifetime) { image.Dispose(); return; }
                    imported.Add(image);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
                { failures.Add($"{file.Name}: {ex.Message}"); }
            }
            if (!_closed && imported.Count > 0) { AddImages(imported, beforePageId); imported.Clear(); }
            if (!_closed && failures.Count > 0)
            {
                ImportErrors.Text = string.Join('\n', failures);
                ImportReport.IsVisible = true;
                StatusText.Text = $"นำเข้าไม่ได้ {failures.Count} ไฟล์ · หน้าที่นำเข้าได้และงานเดิมยังอยู่";
            }
        }
        finally { foreach (var image in imported) image.Dispose(); }
    }

    private void SetImportBusy(bool busy)
    {
        _importing = busy;
        RefreshFileState();
        if (!busy) ImportProgress.IsVisible = IsProcessing;
    }

    private void RefreshDocument()
    {
        _refreshing = true;
        try
        {
            RefreshStory();
            var ids = Document.Pages.Select(p => p.Id).ToArray();
            if (!_listedPages.SequenceEqual(ids))
            {
                _listedPages = ids;
                PageList.ItemsSource = Document.Pages.Select((p, i) => new PageListEntry(p.Id, p.Name,
                    $"{p.PixelWidth} × {p.PixelHeight}", _images[p.Id].Thumbnail, $"{i + 1} / {Document.Pages.Length}")).ToArray();
            }
            PageList.SelectedItem = PageList.Items.OfType<PageListEntry>().FirstOrDefault(p => p.Id == Document.SelectedPageId);
            PageCount.Text = $"หน้า · {Document.Pages.Length}";
            UndoButton.IsEnabled = Document.CanUndo;
            RedoButton.IsEnabled = Document.CanRedo;
            Canvas.ShowPage(Document, Document.SelectedPageId is { } pageId ? _images[pageId].Image : null);
            EmptyCanvas.IsVisible = Document.SelectedPage is null;
            ZoomBar.IsVisible = Document.SelectedPage is not null;
            TextTool.IsEnabled = SelectTool.IsEnabled = HandTool.IsEnabled = SourceRegionTool.IsEnabled = Document.SelectedPage is not null;
            var text = Document.SelectedText;
            var region = Document.SelectedRegion;
            var entries = (Document.SelectedPage?.Regions.Select(r => new TextListEntry(r.Id, $"ต้นฉบับ · {LayerCaption(r.Source, "ว่าง")}", true, r.Source)) ?? [])
                .Concat(Document.SelectedPage?.Texts.Select(t => new TextListEntry(t.Id, LayerCaption(t.Text, "ข้อความว่าง"), FullText: t.Text)).Reverse() ?? []).ToArray();
            if (!_listedTexts.SequenceEqual(entries))
            {
                _listedTexts = entries;
                ObjectPicker.ItemsSource = entries;
            }
            ObjectPicker.SelectedItem = ObjectPicker.Items.OfType<TextListEntry>().FirstOrDefault(item => item.Id == (Document.SelectedRegionId ?? Document.SelectedTextId));
            ObjectPicker.IsEnabled = entries.Length > 0;
            EmptyLayers.IsVisible = entries.Length == 0;
            TypographyControls.IsEnabled = TranslationText.IsEnabled = text is not null;
            FitTextButton.IsEnabled = text is not null;
            ApplyAllButton.IsEnabled = text is not null && CanManagePages && !Canvas.IsEditingSelection;
            GeometryButton.IsEnabled = DeleteButton.IsEnabled = SourceText.IsEnabled = text is not null || region is not null;
            var deleteLabel = region is not null ? "ลบกรอบต้นฉบับ เก็บคำแปลไว้ / Delete source region, keep lettering · Del"
                : Document.SourceOfSelection is not null ? "ลบข้อความ เก็บต้นฉบับไว้ / Delete lettering, keep source · Del" : "ลบข้อความ / Delete text · Del";
            ToolTip.SetTip(DeleteButton, deleteLabel);
            Avalonia.Automation.AutomationProperties.SetName(DeleteButton, deleteLabel);
            ToolTip.SetTip(GeometryButton, region is not null ? "ตำแหน่งและขนาดกรอบต้นฉบับ / Source region geometry" : "ตำแหน่งและขนาดข้อความ / Lettering geometry");
            FloatingToolbar.IsVisible = text is not null && region is null;
            SourceText.Text = Document.SelectedSource;
            TranslationText.Text = text?.Text ?? "";
            BoldButton.IsChecked = FloatingBoldButton.IsChecked = text?.Bold == true;
            ItalicButton.IsChecked = FloatingItalicButton.IsChecked = text?.Italic == true;
            UnderlineButton.IsChecked = FloatingUnderlineButton.IsChecked = text?.Underline == true;
            OutlineButton.Classes.Set("active", text?.OutlineWidth > 0);
            BlackOutlineButton.Classes.Set("active", text?.OutlineColor == 0xFF000000);
            WhiteOutlineButton.Classes.Set("active", text?.OutlineColor == 0xFFFFFFFF);
            OutlineWidthInput.Value = (decimal)(text?.OutlineWidth ?? 0);
            var outlineRange = Math.Max(100, text?.OutlineWidth ?? 0);
            OutlineWidthSlider.Maximum = OutlineButton.Flyout?.IsOpen == true
                ? Math.Max(OutlineWidthSlider.Maximum, outlineRange) : outlineRange;
            OutlineWidthSlider.Value = text?.OutlineWidth ?? 0;
            LineSpacingSlider.Value = text?.LineSpacing ?? 120;
            foreach (var button in new[] { Align0, Align1, Align2, FloatingAlign0, FloatingAlign1, FloatingAlign2 })
                button.IsChecked = text is not null && int.Parse(button.Tag!.ToString()!) == (int)text.Alignment;
            BlackColorButton.Classes.Set("active", text?.Color == 0xFF000000);
            WhiteColorButton.Classes.Set("active", text?.Color == 0xFFFFFFFF);
            var color = Color.FromUInt32(text?.Color ?? 0xFF000000);
            if (ColorSwatch.Background is not ISolidColorBrush swatch || swatch.Color != color)
                ColorSwatch.Background = new SolidColorBrush(color);
            if (text is not null)
            {
                if (!FontFamilyInput.IsKeyboardFocusWithin || _fontTarget != text.Id)
                {
                    if (FontFamilyInput.ItemsSource is string[] fonts && !fonts.Contains(text.FontFamily))
                        FontFamilyInput.ItemsSource = fonts.Append(text.FontFamily).ToArray();
                    FontFamilyInput.SelectedItem = text.FontFamily;
                    FontFamilyInput.Text = text.FontFamily;
                    _fontTarget = text.Id;
                }
                FontSizeInput.Value = (decimal)text.FontSize;
                LineSpacingInput.Value = (decimal)text.LineSpacing;
                ToolTip.SetTip(SpacingButton, $"ระยะบรรทัด {text.LineSpacing:0.##}% / Line spacing");
            }
            if (text is not null || region is not null)
            {
                var (x, y, width, height) = region is not null ? (region.X, region.Y, region.Width, region.Height)
                    : (text!.X, text.Y, text.Width, text.Height);
                SelectedObjectName.Text = region is not null ? $"ต้นฉบับ · {LayerCaption(region.Source, "ว่าง")}" : LayerCaption(text!.Text, "ข้อความว่าง");
                ToolTip.SetTip(SelectedObjectName, region?.Source ?? text!.Text);
                PositionX.Maximum = (decimal)(Document.SelectedPage!.PixelWidth - width);
                PositionY.Maximum = (decimal)(Document.SelectedPage.PixelHeight - height);
                BoxWidth.Maximum = (decimal)(Document.SelectedPage.PixelWidth - x);
                BoxHeight.Maximum = (decimal)(Document.SelectedPage.PixelHeight - y);
                PositionX.Value = (decimal)x;
                PositionY.Value = (decimal)y;
                BoxWidth.Value = (decimal)width;
                BoxHeight.Value = (decimal)height;
                SelectionHint.Text = $"{(region is not null ? "กรอบต้นฉบับ" : "กรอบข้อความ")} {width:0} × {height:0} px · X {x:0} / Y {y:0}" +
                    (region is not null ? "\nกรอบสีทองใช้ระบุพื้นที่ต้นฉบับ · ไม่ปรากฏในภาพส่งออก" : "") +
                    (region is not null && text is null ? "\nอ่าน OCR English/Latin หรือใส่ต้นฉบับ แล้วกดแปลเพื่อสร้างข้อความบนหน้า" : "") +
                    (text is not null && Canvas.SelectedTextOverflows ? "\nข้อความล้นกรอบ · กดย่ออักษรให้พอดี หรือขยายกรอบคำแปลก่อนส่งออก" : "");
            }
            else
            {
                SelectedObjectName.Text = "ยังไม่ได้เลือกข้อความ";
                ToolTip.SetTip(SelectedObjectName, null);
                SelectionHint.Text = "เลือกข้อความบนหน้าเพื่อแก้ไข";
                ColorButton.Flyout?.Hide();
                SpacingButton.Flyout?.Hide();
                GeometryButton.Flyout?.Hide();
            }
            if (text is null) { ColorButton.Flyout?.Hide(); OutlineButton.Flyout?.Hide(); SpacingButton.Flyout?.Hide(); }
            RefreshFileState();
        }
        finally { _refreshing = false; }
        RefreshSearchDocument();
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
        if (!_refreshing && PageList.SelectedItem is PageListEntry page)
        { CommitPendingEdits(); Document.SelectPage(page.Id); }
    }

    private void ObjectSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && ObjectPicker.SelectedItem is TextListEntry item)
        {
            Canvas.EndInteraction();
            if (item.IsRegion) { Canvas.RegionMode = true; Document.SelectRegion(item.Id); }
            else { Canvas.RegionMode = false; Document.SelectText(item.Id); }
        }
    }

    private void GeometryChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_refreshing || e.NewValue is not { } value) return;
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
        if (_refreshing) return;
        if (sender == SourceText)
        {
            if ((Document.SelectedText is null && Document.SelectedRegion is null) || SourceText.Text == Document.SelectedSource) return;
            Document.BeginEdit();
            Document.UpdateSource(SourceText.Text ?? "");
            return;
        }
        if (Document.SelectedText is not { } text) return;
        var next = text with { Text = TranslationText.Text ?? "" };
        if (next == text) return;
        Document.BeginEdit();
        Document.UpdateText(next);
    }

    private void TypographyChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_refreshing || Document.SelectedText is not { } text || e.NewValue is not { } value) return;
        var next = sender == FontSizeInput ? text with { FontSize = (double)value }
            : sender == OutlineWidthInput ? text with { OutlineWidth = (double)value } : text with { LineSpacing = (double)value };
        if (next == text) return;
        Document.BeginEdit();
        Document.UpdateText(next);
    }

    private void FontFamilyChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && FontFamilyInput.SelectedItem is string family)
            EditSelection(t => t with { FontFamily = family });
    }

    private void TypographySliderChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_refreshing || Document.SelectedText is null) return;
        var input = sender == OutlineWidthSlider ? OutlineWidthInput : LineSpacingInput;
        input.Value = (decimal)Math.Round(e.NewValue, 2);
        if (input.Value is { } value) ((Slider)sender!).Value = (double)value;
    }

    private void EditSelection(Func<TextObject, TextObject> edit)
    {
        Document.EndEdit();
        if (Document.SelectedText is { } text) Document.UpdateText(edit(text));
    }

    private void ColorClicked(object? sender, RoutedEventArgs e) => EditSelection(t => t with { Color = (sender as Button)?.Tag?.ToString() == "white" ? 0xFFFFFFFF : 0xFF000000 });
    private void OutlineColorClicked(object? sender, RoutedEventArgs e) => EditSelection(t => t with { OutlineColor = (sender as Button)?.Tag?.ToString() == "black" ? 0xFF000000 : 0xFFFFFFFF });
    private void BoldClicked(object? sender, RoutedEventArgs e) => EditSelection(t => t with { Bold = !t.Bold });
    private void ItalicClicked(object? sender, RoutedEventArgs e) => EditSelection(t => t with { Italic = !t.Italic });
    private void UnderlineClicked(object? sender, RoutedEventArgs e) => EditSelection(t => t with { Underline = !t.Underline });
    private void AlignmentClicked(object? sender, RoutedEventArgs e)
    {
        EditSelection(t => t with { Alignment = (ParagraphAlignment)int.Parse(((Button)sender!).Tag!.ToString()!) });
        RefreshDocument();
    }
    private void UndoClicked(object? sender, RoutedEventArgs e) { Canvas.EndInteraction(); Document.Undo(); }
    private void RedoClicked(object? sender, RoutedEventArgs e) { Canvas.EndInteraction(); Document.Redo(); }
    private void DeleteClicked(object? sender, RoutedEventArgs e) { Canvas.EndInteraction(); Document.DeleteSelection(); }
    private void SelectClicked(object? sender, RoutedEventArgs e)
    { Canvas.AddMode = false; Canvas.PanMode = false; Canvas.RegionMode = false; Document.SelectText(Document.SelectedTextId); Canvas.Focus(); }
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
    private void ZoomInClicked(object? sender, RoutedEventArgs e) => Canvas.ZoomAt(new Point(Canvas.Bounds.Width / 2, Canvas.Bounds.Height / 2), 1.2);
    private void ZoomOutClicked(object? sender, RoutedEventArgs e) => Canvas.ZoomAt(new Point(Canvas.Bounds.Width / 2, Canvas.Bounds.Height / 2), 1 / 1.2);
    private void UpdateZoomLabel()
    {
        ZoomLabel.Text = $"{Canvas.Scale:P0}";
        SelectTool.Classes.Set("active", Document.SelectedPage is not null && !Canvas.AddMode && !Canvas.IsPanActive && !Canvas.RegionMode);
        SourceRegionTool.Classes.Set("active", Document.SelectedPage is not null && Canvas.RegionMode && !Canvas.IsPanActive);
        TextTool.Classes.Set("active", Document.SelectedPage is not null && Canvas.AddMode);
        HandTool.Classes.Set("active", Document.SelectedPage is not null && Canvas.IsPanActive);
    }
    private void FocusTextEditor()
    {
        ShowProperties();
        TranslationText.Focus();
        TranslationText.SelectAll();
        StatusText.Text = "พิมพ์ข้อความใน inspector · เปลี่ยนหน้าได้โดยไม่เสียการแก้ไข";
    }
    private void FocusSourceEditor()
    {
        ShowProperties();
        SourceText.Focus();
        SourceText.SelectAll();
        StatusText.Text = "กรอกหรือแก้ต้นฉบับ แล้วแปลได้ · กรอบต้นฉบับแยกจากตำแหน่งคำแปล";
    }
    private void DismissImportReport(object? sender, RoutedEventArgs e) => ImportReport.IsVisible = false;
    private void FormattingFlyoutClosed(object? sender, EventArgs e) => EndInspectorEdit();
    private void EndInspectorEdit()
    {
        Document.EndEdit();
        if (!_refreshing) RefreshDocument();
    }
    private void PropertiesClicked(object? sender, RoutedEventArgs e) => ShowProperties();
    private void LayersClicked(object? sender, RoutedEventArgs e)
    {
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
    }
    private void KeepEditingClicked(object? sender, RoutedEventArgs e) => _unsavedChoice?.TrySetResult(UnsavedChoice.Cancel);
    private void DiscardClicked(object? sender, RoutedEventArgs e) => _unsavedChoice?.TrySetResult(UnsavedChoice.Discard);

    private void HandleShortcut(object? sender, KeyEventArgs e)
    {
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
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.F && WorkspaceSurface.IsEffectivelyEnabled) SearchClicked(null, e);
        else if (e.Key == Key.F3 && SearchPane.IsVisible && (e.KeyModifiers == KeyModifiers.None || e.KeyModifiers == KeyModifiers.Shift))
            MoveSearchResult(e.KeyModifiers == KeyModifiers.Shift ? -1 : 1);
        else if (FocusManager?.GetFocusedElement() is TextBox box && (box == SearchQuery || box == SearchReplacement || FontFamilyInput.IsKeyboardFocusWithin) &&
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
        else return;
        e.Handled = true;
    }
}
