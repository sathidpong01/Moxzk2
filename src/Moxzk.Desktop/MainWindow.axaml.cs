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

public sealed record PageListEntry(Guid Id, string Name, string Dimensions, Bitmap Thumbnail);
public sealed record TextListEntry(Guid Id, string Label);

public sealed partial class MainWindow : Window
{
    private readonly Dictionary<Guid, ImportedPage> _images = new();
    private Guid[] _listedPages = [];
    private Guid[] _listedTexts = [];
    private bool _refreshing;
    private bool _closed;
    private bool _allowClose;
    private bool _importing;
    public EditorDocument Document { get; } = new();

    public MainWindow() : this(new TranslationSettingsStore(), new OllamaCloudClient(CloudHttp)) { }

    public MainWindow(TranslationSettingsStore settingsStore, OllamaCloudClient cloud)
    {
        _translationStore = settingsStore;
        _cloud = cloud;
        InitializeComponent();
        InitializeTranslation();
        FontFamilyInput.ItemsSource = FontManager.Current.SystemFonts.Select(f => f.Name).Order().ToArray();
        Document.Changed += RefreshDocument;
        Canvas.ViewChanged += UpdateZoomLabel;
        Canvas.EditTextRequested += FocusTextEditor;
        AddHandler(KeyDownEvent, HandleShortcut, RoutingStrategies.Tunnel);
        foreach (var button in new[] { ColorButton, SpacingButton, GeometryButton, HelpButton })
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
        TypographyControls.AddHandler(LostFocusEvent, (_, _) => EndInspectorEdit(), RoutingStrategies.Bubble);
        ShowProperties();
        Closing += OnClosing;
        Closed += (_, _) =>
        {
            _closed = true;
            CancelTranslation();
            _settingsCancellation?.Cancel();
            Document.Changed -= RefreshDocument;
            Canvas.ClearLayouts();
            foreach (var image in _images.Values) image.Dispose();
        };
        RefreshDocument();
    }

    public void AddImages(IReadOnlyList<ImportedPage> images)
    {
        foreach (var image in images) _images.Add(image.Document.Id, image);
        Document.AddPages(images.Select(image => image.Document));
        StatusText.Text = $"นำเข้า {images.Count} หน้า · T เพื่อวางข้อความ";
    }

    private async void ImportClicked(object? sender, RoutedEventArgs e)
    {
        if (_importing || _fileOperation) return;
        SetImportBusy(true);
        ImportReport.IsVisible = false;
        var imported = new List<ImportedPage>();
        var failures = new List<string>();
        try
        {
            Document.EndEdit();
            var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "นำเข้าภาพ / Import pages", AllowMultiple = true,
                FileTypeFilter = [new FilePickerFileType("Page images") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp"] }]
            });
            if (files.Count == 0) StatusText.Text = "ยกเลิกนำเข้าภาพ";
            ImportProgress.IsVisible = files.Count > 0;
            foreach (var file in files)
            {
                try
                {
                    StatusText.Text = $"กำลังนำเข้า {file.Name}…";
                    await using var stream = await file.OpenReadAsync();
                    var image = await ImageImport.ReadAsync(file.Name, stream);
                    if (_closed) { image.Dispose(); break; }
                    imported.Add(image);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or InvalidOperationException)
                {
                    failures.Add($"{file.Name}: {ex.Message}");
                }
            }
            if (!_closed && imported.Count > 0) { AddImages(imported); imported.Clear(); }
            if (!_closed && failures.Count > 0)
            {
                ImportErrors.Text = string.Join('\n', failures);
                ImportReport.IsVisible = true;
                StatusText.Text = $"นำเข้าไม่ได้ {failures.Count} ไฟล์ · หน้าที่นำเข้าได้และงานเดิมยังอยู่";
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            ImportErrors.Text = $"เปิดหน้าต่างนำเข้าไม่ได้: {ex.Message}";
            ImportReport.IsVisible = true;
        }
        finally
        {
            foreach (var image in imported) image.Dispose();
            SetImportBusy(false);
        }
    }

    private void SetImportBusy(bool busy)
    {
        _importing = busy;
        RefreshFileState();
        if (!busy) ImportProgress.IsVisible = _translationCancellation is not null;
    }

    private void RefreshDocument()
    {
        _refreshing = true;
        try
        {
            var ids = Document.Pages.Select(p => p.Id).ToArray();
            if (!_listedPages.SequenceEqual(ids))
            {
                _listedPages = ids;
                PageList.ItemsSource = Document.Pages.Select(p => new PageListEntry(p.Id, p.Name,
                    $"{p.PixelWidth} × {p.PixelHeight}", _images[p.Id].Thumbnail)).ToArray();
            }
            PageList.SelectedItem = PageList.Items.OfType<PageListEntry>().FirstOrDefault(p => p.Id == Document.SelectedPageId);
            PageCount.Text = $"หน้า · {Document.Pages.Length}";
            UndoButton.IsEnabled = Document.CanUndo;
            RedoButton.IsEnabled = Document.CanRedo;
            Canvas.ShowPage(Document, Document.SelectedPageId is { } pageId ? _images[pageId].Image : null);
            EmptyCanvas.IsVisible = Document.SelectedPage is null;
            ZoomBar.IsVisible = Document.SelectedPage is not null;
            TextTool.IsEnabled = SelectTool.IsEnabled = HandTool.IsEnabled = Document.SelectedPage is not null;
            var text = Document.SelectedText;
            var textIds = Document.SelectedPage?.Texts.Select(t => t.Id).ToArray() ?? [];
            if (!_listedTexts.SequenceEqual(textIds))
            {
                _listedTexts = textIds;
                ObjectPicker.ItemsSource = textIds.Select((id, index) => new TextListEntry(id, $"ข้อความ {index + 1}")).ToArray();
            }
            ObjectPicker.SelectedItem = ObjectPicker.Items.OfType<TextListEntry>().FirstOrDefault(item => item.Id == Document.SelectedTextId);
            ObjectPicker.IsEnabled = textIds.Length > 0;
            EmptyLayers.IsVisible = textIds.Length == 0;
            TypographyControls.IsEnabled = DeleteButton.IsEnabled = text is not null;
            GeometryButton.IsEnabled = text is not null;
            FloatingToolbar.IsVisible = text is not null;
            SourceText.Text = text?.Source ?? "";
            TranslationText.Text = text?.Text ?? "";
            BoldButton.IsChecked = FloatingBoldButton.IsChecked = text?.Bold == true;
            foreach (var button in new[] { Align0, Align1, Align2, FloatingAlign0, FloatingAlign1, FloatingAlign2 })
                button.IsChecked = text is not null && int.Parse(button.Tag!.ToString()!) == (int)text.Alignment;
            BlackColorButton.Classes.Set("active", text?.Color == 0xFF000000);
            WhiteColorButton.Classes.Set("active", text?.Color == 0xFFFFFFFF);
            var color = Color.FromUInt32(text?.Color ?? 0xFF000000);
            if (ColorSwatch.Background is not ISolidColorBrush swatch || swatch.Color != color)
                ColorSwatch.Background = new SolidColorBrush(color);
            if (text is not null)
            {
                if (!FontFamilyInput.Items.Contains(text.FontFamily))
                    FontFamilyInput.ItemsSource = FontFamilyInput.Items.OfType<string>().Append(text.FontFamily).ToArray();
                FontFamilyInput.SelectedItem = text.FontFamily;
                FontSizeInput.Value = (decimal)text.FontSize;
                LineSpacingInput.Value = (decimal)text.LineSpacing;
                SelectedObjectName.Text = $"ข้อความ {Document.SelectedPage!.Texts.IndexOf(text) + 1}";
                ToolTip.SetTip(SpacingButton, $"ระยะบรรทัด {text.LineSpacing:0.##}% / Line spacing");
                PositionX.Maximum = (decimal)(Document.SelectedPage!.PixelWidth - text.Width);
                PositionY.Maximum = (decimal)(Document.SelectedPage.PixelHeight - text.Height);
                BoxWidth.Maximum = (decimal)(Document.SelectedPage.PixelWidth - text.X);
                BoxHeight.Maximum = (decimal)(Document.SelectedPage.PixelHeight - text.Y);
                PositionX.Value = (decimal)text.X;
                PositionY.Value = (decimal)text.Y;
                BoxWidth.Value = (decimal)text.Width;
                BoxHeight.Value = (decimal)text.Height;
                SelectionHint.Text = $"กรอบ {text.Width:0} × {text.Height:0} px · X {text.X:0} / Y {text.Y:0}" +
                    (Canvas.SelectedTextOverflows ? "\nข้อความล้นกรอบ · ขยายกรอบหรือลดขนาดอักษร" : "");
            }
            else
            {
                SelectedObjectName.Text = "ยังไม่ได้เลือกข้อความ";
                SelectionHint.Text = "เลือกข้อความบนหน้าเพื่อแก้ไข";
                ColorButton.Flyout?.Hide();
                SpacingButton.Flyout?.Hide();
                GeometryButton.Flyout?.Hide();
            }
            RefreshFileState();
        }
        finally { _refreshing = false; }
    }

    private void PageSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && PageList.SelectedItem is PageListEntry page) Document.SelectPage(page.Id);
    }

    private void ObjectSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && ObjectPicker.SelectedItem is TextListEntry text) Document.SelectText(text.Id);
    }

    private void GeometryChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_refreshing || Document.SelectedText is not { } text || e.NewValue is not { } value) return;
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
        if (_refreshing || Document.SelectedText is not { } text) return;
        var next = sender == SourceText ? text with { Source = SourceText.Text ?? "" } : text with { Text = TranslationText.Text ?? "" };
        if (next == text) return;
        Document.BeginEdit();
        Document.UpdateText(next);
    }

    private void TypographyChanged(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_refreshing || Document.SelectedText is not { } text || e.NewValue is not { } value) return;
        var next = sender == FontSizeInput ? text with { FontSize = (double)value } : text with { LineSpacing = (double)value };
        if (next == text) return;
        Document.BeginEdit();
        Document.UpdateText(next);
    }

    private void FontFamilyChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing && FontFamilyInput.SelectedItem is string family)
            EditSelection(t => t with { FontFamily = family });
    }

    private void EditSelection(Func<TextObject, TextObject> edit)
    {
        Document.EndEdit();
        if (Document.SelectedText is { } text) Document.UpdateText(edit(text));
    }

    private void ColorClicked(object? sender, RoutedEventArgs e) => EditSelection(t => t with { Color = (sender as Button)?.Tag?.ToString() == "white" ? 0xFFFFFFFF : 0xFF000000 });
    private void BoldClicked(object? sender, RoutedEventArgs e) => EditSelection(t => t with { Bold = !t.Bold });
    private void AlignmentClicked(object? sender, RoutedEventArgs e)
    {
        EditSelection(t => t with { Alignment = (ParagraphAlignment)int.Parse(((Button)sender!).Tag!.ToString()!) });
        RefreshDocument();
    }
    private void UndoClicked(object? sender, RoutedEventArgs e) { Canvas.EndInteraction(); Document.Undo(); }
    private void RedoClicked(object? sender, RoutedEventArgs e) { Canvas.EndInteraction(); Document.Redo(); }
    private void DeleteClicked(object? sender, RoutedEventArgs e) => Document.DeleteText();
    private void SelectClicked(object? sender, RoutedEventArgs e) { Canvas.AddMode = false; Canvas.PanMode = false; Canvas.Focus(); }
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
        SelectTool.Classes.Set("active", Document.SelectedPage is not null && !Canvas.AddMode && !Canvas.IsPanActive);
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
        PropertiesPane.IsVisible = false;
        LayersPane.IsVisible = true;
        PropertiesTab.Classes.Set("active", false);
        LayersTab.Classes.Set("active", true);
    }
    private void ShowProperties()
    {
        PropertiesPane.IsVisible = true;
        LayersPane.IsVisible = false;
        PropertiesTab.Classes.Set("active", true);
        LayersTab.Classes.Set("active", false);
    }
    private void KeepEditingClicked(object? sender, RoutedEventArgs e) => _unsavedChoice?.TrySetResult(UnsavedChoice.Cancel);
    private void DiscardClicked(object? sender, RoutedEventArgs e) => _unsavedChoice?.TrySetResult(UnsavedChoice.Discard);

    private void HandleShortcut(object? sender, KeyEventArgs e)
    {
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
        if (e.KeyModifiers == KeyModifiers.Control && e.Key == Key.O && ImportButton.IsEnabled) ImportClicked(null, e);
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
