using Avalonia.Controls;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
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
    private bool _busy, _processing, _gpuChecking, _gpuChoice;
    public event Action? InstallGpuRequested;
    public event Action? RecheckGpuRequested;
    public event Action? GpuDriverRequested;
    public event Action? InstallAutoOcrRequested;
    public event Action? CancelRequested;
    public event Action<bool>? InstallRequested;
    public event Action? OpenStorageRequested;
    public event Action<bool>? TestRequested;
    public SettingsWindow() : this(new Panel(), new Panel()) { }
    public SettingsWindow(Control googleContent, Control footer)
    {
        InitializeComponent();
        GooglePage.Content = googleContent; Footer.Content = footer;
        Categories.SelectionChanged += (_, _) =>
        {
            GoogleSection.IsVisible = Categories.SelectedIndex == 0;
            WorkflowPage.IsVisible = Categories.SelectedIndex == 1;
            ImagesPage.IsVisible = Categories.SelectedIndex == 2;
            LocalPage.IsVisible = Categories.SelectedIndex == 3;
        };
        DefaultPreset.ItemsSource = new[] { "ตรวจและอ่าน / Review stages", "Detect อย่างเดียว / Detect only", "อ่านอย่างเดียว / Read only", "แปลและ Fit / Translate", "อัตโนมัติครบ / Full automatic", "กำหนดเอง / Custom" };
        foreach (var combo in new[] { DefaultDetect, DefaultRead, DefaultTranslate, DefaultClean, DefaultFit })
        {
            combo.ItemsSource = new[] { "ไม่ทำ / Skip", "ทำแล้วหยุดตรวจ / Review", "ต่ออัตโนมัติ / Automatic" };
            combo.SelectionChanged += (_, _) => { if (!_loading) DefaultPreset.SelectedIndex = 5; };
        }
        DefaultPreset.SelectionChanged += (_, _) =>
        {
            if (_loading || DefaultPreset.SelectedIndex == 5) return;
            var recipe = DefaultPreset.SelectedIndex switch { 1 => WorkflowRecipe.DetectOnly, 2 => WorkflowRecipe.ReadOnly,
                3 => WorkflowRecipe.TranslateOnly, 4 => WorkflowRecipe.FullAutomatic, _ => new WorkflowRecipe() };
            _loading = true; SetPolicies(recipe); _loading = false;
        };
        Traversal.ItemsSource = new[] { "ทั้งเรื่องทีละขั้น / By stage", "ทำจบทีละหน้า / By page" };
        ReadingEngineInput.ItemsSource = new[] { "ในเครื่อง · ตรวจภาษาอัตโนมัติ / Local Auto", "Google · อ่านจากภาพ / Image reading" };
        TranslationImagesInput.ItemsSource = new[] { "ไม่แนบภาพ / Text only", "Crop ของกรอบ / Crops", "Crop และภาพรวม / Crops + page" };
        ReadingModelInput.SelectionChanged += (_, _) => { if (!_loading) UpdateReadingLevels(_original.Google.Model); };
        InstallDetector.Click += (_, _) => InstallRequested?.Invoke(false);
        InstallClean.Click += (_, _) => InstallRequested?.Invoke(true);
        InstallAutoOcr.Click += (_, _) => InstallAutoOcrRequested?.Invoke();
        AutoOcrDownloadText.Text = $"ชุดเสริมทั้งหมด {AutoOcrModels.DownloadBytes / 1048576.0:N0} MiB · ดาวน์โหลดครั้งเดียว ไม่รวมในตัวติดตั้ง / Optional one-time download.";
        InstallGpu.Click += (_, _) => InstallGpuRequested?.Invoke();
        GpuEnabledInput.IsCheckedChanged += (_, _) => { if (!_loading) _gpuChoice = GpuEnabledInput.IsChecked == true; };
        RecheckGpu.Click += (_, _) => RecheckGpuRequested?.Invoke();
        GpuDriver.Click += (_, _) => GpuDriverRequested?.Invoke();
        GpuDownloadText.Text = $"ชุดเสริมดาวน์โหลดแยกประมาณ {GpuAddon.DownloadBytes / 1048576:N0} MiB · ไม่ต้องลง CUDA Toolkit / Optional download; no CUDA Toolkit required.";
        OpenStorage.Click += (_, _) => OpenStorageRequested?.Invoke();
        TestTextButton.Click += (_, _) => TestRequested?.Invoke(false);
        TestImageButton.Click += (_, _) => TestRequested?.Invoke(true);
        Closing += (_, e) => { if (!_destroy && e.CloseReason != WindowCloseReason.OwnerWindowClosing) { e.Cancel = true; CancelRequested?.Invoke(); } };
    }
    public void Destroy() { _destroy = true; Close(); }
    public void LoadDraft(AppPreferences settings, string directory)
    {
        _original = settings; _loading = true;
        var recipe = settings.Workflow;
        SetPolicies(recipe);
        DefaultPreset.SelectedIndex = recipe == WorkflowRecipe.DetectOnly ? 1 : recipe == WorkflowRecipe.ReadOnly ? 2 : recipe == WorkflowRecipe.TranslateOnly ? 3 : recipe == WorkflowRecipe.FullAutomatic ? 4 : recipe == new WorkflowRecipe() ? 0 : 5;
        Traversal.SelectedIndex = (int)recipe.Traversal; ReadingEngineInput.SelectedIndex = (int)recipe.Reader;
        TranslationImagesInput.SelectedIndex = (int)recipe.Images;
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
        ReadingModelInput.ItemsSource = new[] { "ใช้โมเดลแปล / Same as translation" }.Concat(models).Concat(new[] { reading }.Where(s => s.Length > 0)).Distinct().ToArray();
        ReadingModelInput.SelectedIndex = reading.Length == 0 ? 0 : ReadingModelInput.Items.Cast<string>().ToList().IndexOf(reading);
        UpdateReadingLevels(translationModel);
    }
    public void UpdateReadingLevels(string translationModel)
    {
        var model = ReadingModelInput.SelectedIndex > 0 ? ReadingModelInput.SelectedItem as string : translationModel;
        var previous = ReadingThinkingInput.SelectedItem as string ?? _original.ReadingThinking;
        var levels = GoogleApiClient.ThinkingLevels(model);
        ReadingThinkingInput.ItemsSource = levels;
        ReadingThinkingInput.SelectedItem = levels.Contains(previous) ? previous : levels.Contains("low") ? "low" : "default";
    }
    public AppPreferences ReadDraft(TranslationPreferences google)
    {
        var recipe = new WorkflowRecipe { Detect = (StepPolicy)DefaultDetect.SelectedIndex, Read = (StepPolicy)DefaultRead.SelectedIndex,
            Translate = (StepPolicy)DefaultTranslate.SelectedIndex, Clean = (StepPolicy)DefaultClean.SelectedIndex, Fit = (StepPolicy)DefaultFit.SelectedIndex };
        return _original with { Google = google,
            Workflow = recipe with { Traversal = (WorkflowTraversal)Traversal.SelectedIndex, Reader = (ReadingEngine)ReadingEngineInput.SelectedIndex, ReadOverview = ReadOverviewInput.IsChecked == true, Images = (ImageInputMode)TranslationImagesInput.SelectedIndex },
            ReadingModel = ReadingModelInput.SelectedIndex > 0 ? ReadingModelInput.SelectedItem as string ?? "" : "",
            ReadingThinking = ReadingThinkingInput.SelectedItem as string ?? "default",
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
        TestTextButton.IsEnabled = TestImageButton.IsEnabled = !busy && !processing;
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
        InstallGpu.Content = status.Installed ? "ชุด GPU ติดตั้งแล้ว / Installed" : "ดาวน์โหลดชุด GPU / Install GPU support";
        InstallGpu.IsEnabled = status.Supported && !status.Installed && !_busy && !_processing && !_gpuChecking;
        RecheckGpu.IsEnabled = !_busy && !_processing && !_gpuChecking;
        GpuDriver.IsEnabled = !_busy;
    }
    public void SetGpuChecking(bool value) { _gpuChecking = value; RefreshGpu(); }
    public void RefreshModels()
    {
        ModelStatus.Text = $"Detect: {(File.Exists(LocalDetection.ModelPath) ? "พร้อม / Ready" : "ยังไม่มี / Not installed")}\nLaMa: {(File.Exists(LocalClean.ModelPath) ? "พร้อม / Ready" : "ยังไม่มี / Not installed")}";
        AutoOcrStatus.Text = AutoOcrModels.Installed ? "พร้อม · เลือกภาษาให้เอง / Ready · automatic script selection" : $"เตรียมแล้ว {AutoOcrModels.InstalledFiles}/{AutoOcrModels.Assets.Length} ไฟล์ · ดาวน์โหลดส่วนที่ขาดเมื่อเริ่มอ่าน / Downloads missing models when reading starts.";
        InstallAutoOcr.Content = AutoOcrModels.Installed ? "ตรวจไฟล์ตัวอ่าน / Verify auto OCR" : "เตรียมตัวอ่านทุกชุด / Install auto OCR";
    }
}
