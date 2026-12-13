using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Processing.Gpu;
using Moxzk.Desktop.Ocr;

namespace Moxzk.Desktop.Views;

public sealed partial class SettingsWindow : Window
{
    private bool _destroy;
    private bool _loading;
    private AppPreferences _original = new();
    private string _defaultFontDraft = TextObject.DefaultFontFamily;
    private bool _busy, _processing, _gpuChecking, _gpuChoice;
    public event Action? InstallGpuRequested;
    public event Action? RecheckGpuRequested;
    public event Action? GpuDriverRequested;
    public event Action? InstallAutoOcrRequested;
    public event Action? CancelRequested;
    public event Action<bool>? InstallRequested;
    public event Action? OpenStorageRequested;
    public event Action? TestImageRequested;
    public SettingsWindow() : this(new Panel(), new Panel()) { }
    public SettingsWindow(Control googleContent, Control footer)
    {
        InitializeComponent();
        GoogleSection.Content = googleContent; Footer.Content = footer;
        Opened += (_, _) => WorkspaceMotion.PrepareButtons(this);
        SettingsBody.SizeChanged += (_, e) =>
        {
            // Expand gaps only when the eight rows still fit above Save and Cancel.
            WorkflowOptions.RowSpacing = Math.Clamp(4 + (e.NewSize.Height - 386) / 8, 4, 14);
        };
        WorkspaceMotion.WatchContent(GoogleSection, WorkflowPage, ImagesPage, LocalPage, GpuPage, FilesPage,
            ImagesBasicsPane, ImagesAdvancedPane);
        Categories.SelectionChanged += (_, _) =>
        {
            GoogleSection.IsVisible = Categories.SelectedIndex == 0;
            WorkflowPage.IsVisible = Categories.SelectedIndex == 1;
            ImagesPage.IsVisible = Categories.SelectedIndex == 2;
            LocalPage.IsVisible = Categories.SelectedIndex == 3;
            GpuPage.IsVisible = Categories.SelectedIndex == 4;
            FilesPage.IsVisible = Categories.SelectedIndex == 5;
        };
        ImagesAdvanced.Click += (_, _) => ShowImagesAdvanced(!ImagesAdvancedPane.IsVisible);
        foreach (var combo in new[] { DefaultDetect, DefaultRead, DefaultTranslate, DefaultClean, DefaultFit })
            combo.ItemsSource = new[] { "ไม่ทำ", "ทำแล้วหยุดตรวจ", "ต่ออัตโนมัติ" };
        Traversal.ItemsSource = new[] { "ทั้งเรื่องทีละขั้น", "ทำจบทีละหน้า" };
        DefaultFontInput.SelectionChanged += (_, _) =>
        {
            if (!_loading && DefaultFontInput.SelectedItem is string family) _defaultFontDraft = family;
        };
        DefaultFontInput.LostFocus += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (!DefaultFontInput.IsKeyboardFocusWithin) DefaultFontInput.Text = _defaultFontDraft;
        });
        ReadingEngineInput.ItemsSource = ReadingEngineChoice.All;
        TranslationImagesInput.ItemsSource = new[] { "ไม่แนบภาพ", "แนบภาพเต็มหน้า" };
        ReadingModelInput.SelectionChanged += (_, _) => { if (!_loading) UpdateReadingLevels(_original.Google.Model); };
        InstallDetector.Click += (_, _) => InstallRequested?.Invoke(false);
        InstallClean.Click += (_, _) => InstallRequested?.Invoke(true);
        InstallAutoOcr.Click += (_, _) => InstallAutoOcrRequested?.Invoke();
        SetHelp(AutoOcrHelp, $"Auto เลือกตัวอ่านอังกฤษ จีน หรือญี่ปุ่นตามอักษรในกรอบ · อักษรอื่นลอง Windows OneOCR จาก Snipping Tool ก่อน\nเมื่อ OneOCR ใช้ไม่ได้หรืออ่านไม่สำเร็จ Auto จะลองโมเดลในเครื่องตามอักษรที่ตรวจพบ\nโหลดโมเดลตามที่ใช้ หรือเตรียมทุกชุดได้ ({AutoOcrModels.DownloadBytes / 1048576.0:N0} MiB)");
        InstallGpu.Click += (_, _) => InstallGpuRequested?.Invoke();
        GpuEnabledInput.IsCheckedChanged += (_, _) => { if (!_loading) _gpuChoice = GpuEnabledInput.IsChecked == true; };
        RecheckGpu.Click += (_, _) => RecheckGpuRequested?.Invoke();
        GpuDriver.Click += (_, _) => GpuDriverRequested?.Invoke();
        SetHelp(GpuHelp, $"ชุด GPU ดาวน์โหลดแยกประมาณ {GpuAddon.DownloadBytes / 1048576:N0} MiB โดยไม่ต้องลง CUDA Toolkit\nแอปตรวจ VRAM ตามกรอบและใช้ CPU ต่อเมื่อพื้นที่ GPU ไม่พอ");
        OpenStorage.Click += (_, _) => OpenStorageRequested?.Invoke();
        TestImageButton.Click += (_, _) => TestImageRequested?.Invoke();
        Closing += (_, e) => { if (!_destroy && e.CloseReason != WindowCloseReason.OwnerWindowClosing) { e.Cancel = true; CancelRequested?.Invoke(); } };
    }
    public void Destroy() { _destroy = true; Close(); }

    private void ShowImagesAdvanced(bool advanced)
    {
        ImagesAdvancedPane.IsVisible = advanced;
        ImagesBasicsPane.IsVisible = !advanced;
        ImagesAdvanced.Content = advanced ? "กลับไปทั่วไป" : "ขั้นสูง…";
    }

    private void ShowHelp(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button) ToolTip.SetIsOpen(button, true);
    }

    private static void SetHelp(Button button, string text) =>
        ToolTip.SetTip(button, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 340 });

    public void LoadDraft(AppPreferences settings, string directory)
    {
        _original = settings; _loading = true;
        _defaultFontDraft = settings.DefaultFontFamily;
        DefaultFontInput.ItemsSource = FontManager.Current.SystemFonts.Select(font => font.Name).Where(TextObject.IsValidFontFamily)
            .Append(TextObject.DefaultFontFamily).Append(_defaultFontDraft).Distinct().Order().ToArray();
        DefaultFontInput.SelectedItem = _defaultFontDraft;
        DefaultFontInput.Text = _defaultFontDraft;
        var recipe = settings.Workflow;
        SetPolicies(recipe);
        ShowImagesAdvanced(false);
        Traversal.SelectedIndex = (int)recipe.Traversal; ReadingEngineInput.SelectedItem = ReadingEngineChoice.For(recipe.Reader);
        TranslationImagesInput.SelectedIndex = recipe.Images == ImageInputMode.Page ? 1 : 0;
        ReadOverviewInput.IsChecked = recipe.ReadOverview;
        RequestTimeout.Value = settings.RequestTimeoutSeconds; CropsInput.Value = settings.CropsPerRequest;
        PayloadInput.Value = settings.ImageRequestMiB; RecoverySecondsInput.Value = settings.RecoverySeconds;
        RecoveryEnabledInput.IsChecked = settings.RecoveryEnabled;
        _gpuChoice = settings.GpuEnabled;
        GpuEnabledInput.IsChecked = settings.GpuEnabled && GpuAcceleration.Status.Ready;
        RefreshGpu();
        StoragePath.Text = directory;
        SetModels([], settings.Google.Model);
        _loading = false; RefreshModels(); Categories.SelectedIndex = 0;
    }
    public void SetModels(IEnumerable<string> models, string translationModel)
    {
        var selected = ReadingModelInput.SelectedItem as string;
        var reading = selected is not null && ReadingModelInput.SelectedIndex > 0 ? selected : _original.ReadingModel;
        ReadingModelInput.ItemsSource = new[] { "ใช้โมเดลแปล" }.Concat(models).Concat(new[] { reading }.Where(s => s.Length > 0)).Distinct().ToArray();
        ReadingModelInput.SelectedIndex = reading.Length == 0 ? 0 : ReadingModelInput.Items.Cast<string>().ToList().IndexOf(reading);
        UpdateReadingLevels(translationModel);
    }
    public void UpdateReadingLevels(string translationModel)
    {
        var model = ReadingModelInput.SelectedIndex > 0 ? ReadingModelInput.SelectedItem as string : translationModel;
        var previous = (ReadingThinkingInput.SelectedItem as ThinkingChoice)?.Level ?? _original.ReadingThinking;
        var levels = GoogleApiClient.ThinkingLevels(model);
        var selected = levels.Contains(previous) ? previous : levels.Contains("low") ? "low" : "default";
        var choices = levels.Select(level => new ThinkingChoice(level)).ToArray();
        ReadingThinkingInput.ItemsSource = choices;
        ReadingThinkingInput.SelectedItem = choices.FirstOrDefault(choice => choice.Level == selected);
    }
    public AppPreferences ReadDraft(TranslationPreferences google)
    {
        var recipe = new WorkflowRecipe { Detect = (StepPolicy)DefaultDetect.SelectedIndex, Read = (StepPolicy)DefaultRead.SelectedIndex,
            Translate = (StepPolicy)DefaultTranslate.SelectedIndex, Clean = (StepPolicy)DefaultClean.SelectedIndex, Fit = (StepPolicy)DefaultFit.SelectedIndex };
        return _original with { Google = google,
            DefaultFontFamily = _defaultFontDraft,
            Workflow = recipe with { Traversal = (WorkflowTraversal)Traversal.SelectedIndex, Reader = (ReadingEngineInput.SelectedItem as ReadingEngineChoice)?.Engine ?? recipe.Reader, ReadOverview = ReadOverviewInput.IsChecked == true,
                Images = TranslationImagesInput.SelectedIndex == 1 ? ImageInputMode.Page : ImageInputMode.None },
            ReadingModel = ReadingModelInput.SelectedIndex > 0 ? ReadingModelInput.SelectedItem as string ?? "" : "",
            ReadingThinking = (ReadingThinkingInput.SelectedItem as ThinkingChoice)?.Level ?? "default",
            RequestTimeoutSeconds = (int)(RequestTimeout.Value ?? 300), CropsPerRequest = (int)(CropsInput.Value ?? 4), ImageRequestMiB = (int)(PayloadInput.Value ?? 8),
            RecoveryEnabled = RecoveryEnabledInput.IsChecked == true, RecoverySeconds = (int)(RecoverySecondsInput.Value ?? 30),
            GpuEnabled = _gpuChoice && (GpuAcceleration.Status.Ready || GpuAcceleration.Status.Checking && _original.GpuEnabled) };
    }
    private void SetPolicies(WorkflowRecipe recipe)
    {
        DefaultDetect.SelectedIndex = (int)recipe.Detect; DefaultRead.SelectedIndex = (int)recipe.Read;
        DefaultTranslate.SelectedIndex = (int)recipe.Translate; DefaultClean.SelectedIndex = (int)recipe.Clean; DefaultFit.SelectedIndex = (int)recipe.Fit;
    }
    public void SetBusy(bool busy, bool processing)
    {
        _busy = busy; _processing = processing;
        Categories.IsEnabled = !busy;
        DefaultFontInput.IsEnabled = !busy;
        TestImageButton.IsEnabled = !busy && !processing;
        InstallDetector.IsEnabled = InstallClean.IsEnabled = InstallAutoOcr.IsEnabled = !busy && !processing;
        RefreshGpu();
    }
    public void RefreshGpu()
    {
        var status = GpuAcceleration.Status;
        GpuStatusText.Text = status.Message;
        var loading = _loading; _loading = true;
        GpuEnabledInput.IsChecked = _gpuChoice && status.Ready;
        _loading = loading;
        GpuEnabledInput.IsEnabled = status.Ready && !_busy && !_processing && !_gpuChecking;
        InstallGpu.Content = status.Installed ? "ชุด GPU ติดตั้งแล้ว" : "ดาวน์โหลดชุด GPU";
        InstallGpu.IsEnabled = status.Supported && !status.Installed && !_busy && !_processing && !_gpuChecking;
        RecheckGpu.IsEnabled = !_busy && !_processing && !_gpuChecking;
        GpuDriver.IsEnabled = !_busy;
    }
    public void SetGpuChecking(bool value) { _gpuChecking = value; RefreshGpu(); }
    public void RefreshModels()
    {
        DetectorStatus.Text = File.Exists(LocalDetection.ModelPath) ? "พร้อม" : "ยังไม่ติดตั้ง";
        CleanModelStatus.Text = File.Exists(LocalClean.ModelPath) ? "พร้อม" : "ยังไม่ติดตั้ง";
        AutoOcrStatus.Text = AutoOcrModels.Installed ? "พร้อม · เลือกภาษาให้อัตโนมัติ" : $"พร้อม {AutoOcrModels.InstalledFiles}/{AutoOcrModels.Assets.Length} ไฟล์";
        InstallAutoOcr.Content = AutoOcrModels.Installed ? "ตรวจไฟล์ตัวอ่าน" : "เตรียมตัวอ่าน";
    }
}
