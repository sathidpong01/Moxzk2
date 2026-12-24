using Avalonia.Controls;
using Avalonia.Input;
using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop.Views;

public sealed record WorkflowPageChoice(Guid Id, string Label) { public override string ToString() => Label; }
public sealed record WorkflowJobRow(int Index, string Label) { public override string ToString() => Label; }

public sealed partial class WorkflowWindow : Window
{
    private enum SetupSection { Steps, Pages, Advanced }
    private bool _destroy, _refreshing, _forWorkspace;
    public event Action? StartRequested, ContinueRequested, RetryRequested, StopRequested, EndRequested, AcceptRequested, SkipRequested, Changed, SingleOperationRequested;
    public event Action<int>? ReviewRequested;
    public event Action? CoverageRequested;
    public event Action? ReportFilterChanged;
    public event Action<string>? HintChanged;
    public WorkflowWindow()
    {
        InitializeComponent();
        Win32WindowEffects.Apply(this);
        foreach (var combo in new[] { DetectPolicy, ReadPolicy, TranslatePolicy, CleanPolicy, FitPolicy })
        {
            combo.ItemsSource = new[] { "ข้าม", "ทำแล้วหยุดให้ตรวจ", "ทำต่ออัตโนมัติ" };
            combo.SelectionChanged += (_, _) => SetupChanged();
        }
        ReaderInput.ItemsSource = ReadingEngineChoice.All;
        ImagesInput.ItemsSource = new[] { "ไม่แนบภาพ", "แนบภาพเต็มหน้า" };
        TraversalInput.ItemsSource = new[] { "ทั้งเรื่องทีละขั้น", "ทำจบทีละหน้า" };
        foreach (var combo in new[] { ReaderInput, ImagesInput, TraversalInput })
            combo.SelectionChanged += (_, _) => SetupChanged();
        foreach (var option in new[] { ReplaceInput, CompareSourceInput, ReadOverviewInput })
            option.IsCheckedChanged += (_, _) => SetupChanged();
        PagesInput.SelectionChanged += (_, _) => SetupChanged();
        AllPagesButton.Click += (_, _) => PagesInput.SelectAll();
        EditPageSelection.Click += (_, _) => ShowSetupSection(PageOptions.IsVisible ? SetupSection.Steps : SetupSection.Pages);
        EditProcessingOptions.Click += (_, _) => ShowSetupSection(ProcessingOptions.IsVisible ? SetupSection.Steps : SetupSection.Advanced);
        StartRunButton.Click += (_, _) => StartRequested?.Invoke(); ContinueRunButton.Click += (_, _) => ContinueRequested?.Invoke();
        SingleOperationButton.Click += (_, _) => SingleOperationRequested?.Invoke();
        CoverageButton.Click += (_, _) => CoverageRequested?.Invoke();
        NeedsAttentionInput.IsCheckedChanged += (_, _) => ReportFilterChanged?.Invoke();
        RetryRunButton.Click += (_, _) => RetryRequested?.Invoke(); StopRunButton.Click += (_, _) => StopRequested?.Invoke();
        EndRunButton.Click += (_, _) => EndRequested?.Invoke(); AcceptDraftButton.Click += (_, _) => AcceptRequested?.Invoke();
        SkipDraftButton.Click += (_, _) => SkipRequested?.Invoke(); CloseButton.Click += (_, _) => Hide();
        JobsInput.SelectionChanged += (_, _) => { if (!_refreshing && JobsInput.SelectedItem is WorkflowJobRow row) ReviewRequested?.Invoke(row.Index); };
        Closing += (_, e) => { if (!_destroy && e.CloseReason != WindowCloseReason.OwnerWindowClosing) { e.Cancel = true; Hide(); } };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) { Hide(); e.Handled = true; } };
    }
    public void Destroy() { _destroy = true; Close(); }
    public bool IsSettingUp => SetupPanel.IsVisible;
    public Guid[] SelectedPages => PagesInput.SelectedItems!.OfType<WorkflowPageChoice>().Select(p => p.Id).ToArray();
    public bool ReplaceTranslations => Recipe.Translate != StepPolicy.Skip && ReplaceInput.IsChecked == true;
    public bool CompareSource => Recipe.Read != StepPolicy.Skip && CompareSourceInput.IsChecked == true;
    public bool RememberRecipe => RememberInput.IsChecked == true;
    public WorkflowRecipe Recipe => new()
    {
        Detect = (StepPolicy)DetectPolicy.SelectedIndex, Read = (StepPolicy)ReadPolicy.SelectedIndex,
        Translate = (StepPolicy)TranslatePolicy.SelectedIndex, Clean = (StepPolicy)CleanPolicy.SelectedIndex, Fit = (StepPolicy)FitPolicy.SelectedIndex,
        Reader = (ReaderInput.SelectedItem as ReadingEngineChoice)?.Engine ?? ReadingEngine.Local, ReadOverview = ReadOverviewInput.IsChecked == true,
        Images = ImagesInput.SelectedIndex == 1 ? ImageInputMode.Page : ImageInputMode.None, Traversal = (WorkflowTraversal)TraversalInput.SelectedIndex
    };
    private void SetRecipe(WorkflowRecipe recipe)
    {
        _refreshing = true;
        DetectPolicy.SelectedIndex = (int)recipe.Detect; ReadPolicy.SelectedIndex = (int)recipe.Read;
        TranslatePolicy.SelectedIndex = (int)recipe.Translate; CleanPolicy.SelectedIndex = (int)recipe.Clean; FitPolicy.SelectedIndex = (int)recipe.Fit;
        ReaderInput.SelectedItem = ReadingEngineChoice.For(recipe.Reader); ImagesInput.SelectedIndex = recipe.Images == ImageInputMode.Page ? 1 : 0; TraversalInput.SelectedIndex = (int)recipe.Traversal;
        ReadOverviewInput.IsChecked = recipe.ReadOverview;
        _refreshing = false;
    }
    public bool ChoosingPages { get; private set; }

    public void ShowSetup(IEnumerable<WorkflowPageChoice> pages, IReadOnlySet<Guid> selected, WorkflowRecipe recipe,
        bool choosingPages, bool replace, bool compare)
    {
        ChoosingPages = choosingPages;
        _refreshing = true;
        var choices = pages.ToArray();
        PagesInput.ItemsSource = choices;
        PagesInput.SelectedItems = choices.Where(p => selected.Contains(p.Id)).ToList();
        CompareSourceInput.IsChecked = compare;
        ReplaceInput.IsChecked = replace;
        RememberInput.IsChecked = false;
        SetRecipe(recipe);

        SetupPanel.IsVisible = StartRunButton.IsVisible = true; ReportPanel.IsVisible = false;
        ReportHeader.IsVisible = Summary.IsVisible = false;
        ContinueRunButton.IsVisible = RetryRunButton.IsVisible = StopRunButton.IsVisible = EndRunButton.IsVisible = false;
        EditPageSelection.IsVisible = EditProcessingOptions.IsVisible = !choosingPages;
        StartRunButton.Content = choosingPages ? "ใช้หน้าที่เลือก" : _forWorkspace ? "ใช้ขั้นตอนนี้" : "เริ่มงาน";
        ToolTip.SetTip(StartRunButton, choosingPages ? "ใช้หน้าที่เลือกเป็นขอบเขตงาน" : _forWorkspace ? "ใช้ค่าที่เลือก แล้วกลับไปเริ่มงานบนหน้าหลัก" : null);
        ShowSetupSection(choosingPages ? SetupSection.Pages : SetupSection.Steps);
        CloseButton.Content = "ยกเลิก";
        SetupChanged();
    }

    private void ShowSetupSection(SetupSection section)
    {
        PageOptions.IsVisible = section == SetupSection.Pages;
        StepOptions.IsVisible = section == SetupSection.Steps;
        ProcessingOptions.IsVisible = section == SetupSection.Advanced;
        EditPageSelection.Content = PageOptions.IsVisible ? "กลับไปขั้นตอน" : "เลือกหน้า…";
        EditProcessingOptions.Content = ProcessingOptions.IsVisible ? "กลับไปขั้นตอน" : "ตัวเลือกขั้นสูง";
        Title = section switch
        {
            SetupSection.Pages => "เลือกหน้าที่จะทำ",
            SetupSection.Advanced => "ตัวเลือกขั้นสูง",
            _ => _forWorkspace ? "ปรับขั้นตอน" : "การทำงานอัตโนมัติ"
        };
    }

    private void SetupChanged()
    {
        if (_refreshing || !IsSettingUp) return;

        var recipe = Recipe;
        var enabledSteps = Enum.GetValues<WorkflowStep>().Where(step => recipe.Policy(step) != StepPolicy.Skip).ToArray();
        var reviewSteps = enabledSteps.Where(step => recipe.Policy(step) == StepPolicy.Review).Select(SetupStep).ToArray();
        var selected = SelectedPages.Length;
        SetupPageCount.Text = selected == 0 ? "ยังไม่ได้เลือกหน้า"
            : selected == PagesInput.ItemCount ? $"ทั้งหมด {selected} หน้า" : $"เลือก {selected} หน้า";
        AllPagesButton.IsEnabled = selected < PagesInput.ItemCount;
        SetOptionalText(SetupReview, ChoosingPages ? "" : enabledSteps.Length == 0 ? "ยังไม่ได้เลือกขั้นตอน" : reviewSteps.Length == 0
            ? CompareSource ? "หยุดให้ตรวจเมื่ออ่านต่างจากต้นฉบับเดิม" : ""
            : "หยุดให้ตรวจบนภาพหลังขั้น " + string.Join(", ", reviewSteps));
        ReaderInput.IsEnabled = CompareSourceInput.IsEnabled = recipe.Read != StepPolicy.Skip;
        ReadOverviewInput.IsEnabled = ReaderInput.IsEnabled && recipe.Reader == ReadingEngine.Google;
        ImagesInput.IsEnabled = ReplaceInput.IsEnabled = recipe.Translate != StepPolicy.Skip;
        Changed?.Invoke();
    }

    private static string SetupStep(WorkflowStep step) => step switch
    {
        WorkflowStep.Clean => "ลบข้อความเดิม",
        WorkflowStep.Fit => "จัดข้อความ",
        _ => Step(step)
    };

    private static void SetOptionalText(TextBlock target, string text)
    {
        target.Text = text;
        target.IsVisible = text.Length > 0;
    }

    public void ShowReport(WorkflowRun run, IReadOnlyDictionary<Guid, string> names, bool busy)
    {
        _refreshing = true;
        var selected = (JobsInput.SelectedItem as WorkflowJobRow)?.Index;
        var rows = run.Jobs.Select((j, i) => new WorkflowJobRow(i, $"{names.GetValueOrDefault(j.PageId, "หน้าที่ถูกลบ")} · {Step(j.Step)}\n{State(j.State)}{(j.Error.Length > 0 ? " · " + DisplayMessage(j.Error) : "")}"))
            .Where(row => NeedsAttentionInput.IsChecked != true || run.Jobs[row.Index].State is not (WorkflowJobState.Applied or WorkflowJobState.Skipped)).ToArray();
        JobsInput.ItemsSource = rows;
        JobsInput.SelectedItem = rows.FirstOrDefault(r => r.Index == selected) ?? rows.FirstOrDefault(r => run.Jobs[r.Index].State == WorkflowJobState.Review) ?? rows.FirstOrDefault();
        _refreshing = false;
        SetupPanel.IsVisible = StartRunButton.IsVisible = false; ReportPanel.IsVisible = true;
        Title = WorkflowHeading.Text = "การทำงานอัตโนมัติ";
        CloseButton.Content = "กลับไปแก้งาน";
        ReportHeader.IsVisible = Summary.IsVisible = true;
        ContinueRunButton.IsVisible = RetryRunButton.IsVisible = EndRunButton.IsVisible = true; StopRunButton.IsVisible = busy;
        ContinueRunButton.IsEnabled = !busy && !run.Ended && run.Next() is not null;
        RetryRunButton.IsEnabled = !busy && !run.Ended && run.Jobs.Any(j => j.State == WorkflowJobState.Failed);
        EndRunButton.IsEnabled = !busy;
        CoverageButton.IsEnabled = !busy && !run.Ended && JobsInput.SelectedItem is WorkflowJobRow coverageRow && run.Jobs[coverageRow.Index].State == WorkflowJobState.Applied;
        RunStatus.Text = busy ? "กำลังทำงาน · แก้หน้าหรือหยุดได้" : run.Ended ? "จบงานแล้ว" : run.Complete ? "ทำครบแล้ว" : "พักไว้ · ตรวจผลหรือกลับไปแก้หน้าก่อนต่อ";
        Summary.Text = $"ใช้แล้ว {run.Jobs.Count(j => j.State == WorkflowJobState.Applied)} · รอตรวจ {run.Jobs.Count(j => j.State == WorkflowJobState.Review)} · ไม่สำเร็จ {run.Jobs.Count(j => j.State == WorkflowJobState.Failed)} · ข้าม {run.Jobs.Count(j => j.State == WorkflowJobState.Skipped)}" +
            MainWindow.WorkflowTimeLabel(run);
        var timing = busy ? "" : MainWindow.WorkflowTimingDetails(run);
        ToolTip.SetTip(Summary, timing.Length > 0 ? timing : null);
        AcceptDraftButton.IsEnabled = SkipDraftButton.IsEnabled = !busy && JobsInput.SelectedItem is WorkflowJobRow selectedRow && run.Jobs[selectedRow.Index].State == WorkflowJobState.Review;
    }
    internal static string Step(WorkflowStep step) => step switch
    {
        WorkflowStep.Detect => "ตรวจกรอบ",
        WorkflowStep.Read => "อ่านต้นฉบับ",
        WorkflowStep.Translate => "แปลภาษา",
        WorkflowStep.Clean => "ลบข้อความบนภาพ",
        _ => "ปรับข้อความให้พอดี"
    };

    internal static string ReadingStatus(string status) => status == "readable" ? "อ่านได้" : "ไม่พบข้อความ";

    internal static string ReadingLanguage(string language)
    {
        const string auto = " · Auto";
        var automatic = language.EndsWith(auto, StringComparison.Ordinal);
        var name = automatic ? language[..^auto.Length] : language;
        var label = name.ToLowerInvariant() switch
        {
            "thai" or "th" => "ไทย",
            "english" or "en" => "อังกฤษ",
            "japanese" or "ja" => "ญี่ปุ่น",
            "chinese" or "zh" => "จีน",
            "hans" or "zh-cn" => "จีนตัวย่อ",
            "hant" or "zh-tw" => "จีนตัวเต็ม",
            "hangul" or "korean" or "ko" => "เกาหลี",
            "latin" => "อักษรละติน",
            "vietnamese" or "vi" => "เวียดนาม",
            "fraktur" => "อักษรฟรักทัวร์",
            "cyrillic" => "อักษรซีริลลิก",
            "russian" or "ru" => "รัสเซีย",
            "greek" or "el" => "กรีก",
            "arabic" or "ar" => "อาหรับ",
            "devanagari" => "อักษรเทวนาครี",
            "hindi" or "hi" => "ฮินดี",
            "tamil" or "ta" => "ทมิฬ",
            "telugu" or "te" => "เตลูกู",
            "" or "und" or "unknown" or "common" => "ไม่ทราบภาษา",
            _ => name
        };
        return automatic ? label + " · ตรวจอัตโนมัติ" : label;
    }

    // Cached reports can contain Thai labels with an English translation appended.
    internal static string DisplayMessage(string message)
    {
        if (message == WorkflowRun.NoInputError) return "ไม่มีข้อมูลให้ทำขั้นนี้ หรือขั้นนี้เสร็จแล้ว";
        var separator = message.IndexOf(" / ", StringComparison.Ordinal);
        return separator >= 0 && separator + 3 < message.Length && char.IsAsciiLetter(message[separator + 3])
            && message[..separator].Any(c => c is >= '\u0E00' and <= '\u0E7F')
            ? message[..separator] : message;
    }

    public static string State(WorkflowJobState state) => state switch
    { WorkflowJobState.Waiting => "ยังไม่ทำ", WorkflowJobState.Running => "กำลังทำ", WorkflowJobState.Review => "รอตรวจ",
        WorkflowJobState.Applied => "ใช้ผลแล้ว", WorkflowJobState.Failed => "ไม่สำเร็จ", _ => "ข้าม" };
    public StackPanel ReviewBody => ReviewContent;
    public void SelectJob(int index)
    {
        _refreshing = true;
        JobsInput.SelectedItem = JobsInput.Items.OfType<WorkflowJobRow>().FirstOrDefault(r => r.Index == index);
        _refreshing = false;
    }
    public Control TakeReviewBody() { ReviewScroll.Content = null; return ReviewContent; }
    public void ReturnReviewBody() => ReviewScroll.Content = ReviewContent;
    public void ConfigureForWorkspace()
    {
        _forWorkspace = true; RememberInput.IsVisible = false;
        Title = "ปรับขั้นตอน";
        SingleOperationButton.IsVisible = false;
    }
    public void SetReviewAvailable(bool value) => AcceptDraftButton.IsEnabled = SkipDraftButton.IsEnabled = value;
    public void SetCoverageAvailable(bool value) => CoverageButton.IsEnabled = value;
    public void Hint(string text) { ReviewHint.Text = text; HintChanged?.Invoke(text); }
    public void SetPreflight(string notice, bool ready, string google = "", int replacing = 0)
    {
        SetOptionalText(SetupNotice, notice);
        SetOptionalText(SetupGoogle, google);
        SetOptionalText(ReplacementImpact, replacing > 0 ? $"จะทับคำแปลเดิม {replacing} กรอบ" : "");
        StartRunButton.IsEnabled = ready;
    }
    public int SelectedJobIndex => (JobsInput.SelectedItem as WorkflowJobRow)?.Index ?? -1;
}
