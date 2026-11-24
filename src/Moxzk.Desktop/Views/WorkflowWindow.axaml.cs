using Avalonia.Controls;
using Avalonia.Input;
using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop.Views;

public sealed record WorkflowPageChoice(Guid Id, string Label) { public override string ToString() => Label; }
public sealed record WorkflowJobRow(int Index, string Label) { public override string ToString() => Label; }

public sealed partial class WorkflowWindow : Window
{
    private bool _destroy, _refreshing, _forWorkspace;
    private WorkflowRecipe _initial = new();
    public event Action? StartRequested, ContinueRequested, RetryRequested, StopRequested, EndRequested, AcceptRequested, SkipRequested, Changed, SingleOperationRequested;
    public event Action<int>? ReviewRequested;
    public event Action? CoverageRequested;
    public event Action? ReportFilterChanged;
    public event Action<string>? HintChanged;
    public WorkflowWindow()
    {
        InitializeComponent();
        foreach (var combo in new[] { DetectPolicy, ReadPolicy, TranslatePolicy, CleanPolicy, FitPolicy })
        {
            combo.ItemsSource = new[] { "ไม่ทำ / Skip", "ทำแล้วหยุดตรวจ / Review", "ทำแล้วต่ออัตโนมัติ / Automatic" };
            combo.SelectionChanged += (_, _) => { if (!_refreshing) Changed?.Invoke(); };
        }
        ReaderInput.ItemsSource = new[] { "ในเครื่อง · Auto หลายภาษา / Local Auto", "Google · อ่านภาพ / Read images" };
        ImagesInput.ItemsSource = new[] { "ไม่แนบภาพ / None", "Crop", "Crop + ภาพรวม / Overview" };
        TraversalInput.ItemsSource = new[] { "ทั้งเรื่องทีละขั้น / By stage", "ทำจบทีละหน้า / By page" };
        PresetInput.ItemsSource = new[] { "ค่าปัจจุบัน / Current", "ตรวจกรอบอย่างเดียว / Detect only", "อ่านจากกรอบเดิม / Read only", "แปลจากต้นฉบับ / Translate", "อัตโนมัติครบ / Full automatic", "ตรวจกรอบก่อน แล้วทำต่อ / Review regions first" };
        PresetInput.SelectionChanged += (_, _) =>
        {
            if (_refreshing) return;
            var recipe = PresetInput.SelectedIndex switch { 1 => WorkflowRecipe.DetectOnly, 2 => WorkflowRecipe.ReadOnly, 3 => WorkflowRecipe.TranslateOnly, 4 => WorkflowRecipe.FullAutomatic,
                5 => _initial with { Detect = StepPolicy.Review, Read = StepPolicy.Automatic, Translate = StepPolicy.Automatic, Clean = StepPolicy.Automatic, Fit = StepPolicy.Automatic }, _ => _initial };
            if (_forWorkspace) recipe = recipe with { Reader = _initial.Reader, Images = _initial.Images, ReadOverview = _initial.ReadOverview, Traversal = _initial.Traversal };
            SetRecipe(recipe); Changed?.Invoke();
        };
        foreach (var combo in new[] { ReaderInput, ImagesInput, TraversalInput }) combo.SelectionChanged += (_, _) => { if (!_refreshing) Changed?.Invoke(); };
        ReplaceInput.IsCheckedChanged += (_, _) => { if (!_refreshing) Changed?.Invoke(); }; CompareSourceInput.IsCheckedChanged += (_, _) => { if (!_refreshing) Changed?.Invoke(); };
        ReadOverviewInput.IsCheckedChanged += (_, _) => { if (!_refreshing) Changed?.Invoke(); };
        PagesInput.SelectionChanged += (_, _) => { if (!_refreshing) Changed?.Invoke(); };
        AllPagesButton.Click += (_, _) => PagesInput.SelectAll();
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
    public Guid[] SelectedPages => PagesInput.SelectedItems!.OfType<WorkflowPageChoice>().Select(p => p.Id).ToArray();
    public bool ReplaceTranslations => ReplaceInput.IsChecked == true;
    public bool CompareSource => CompareSourceInput.IsChecked == true;
    public bool RememberRecipe => RememberInput.IsChecked == true;
    public WorkflowRecipe Recipe => new()
    {
        Detect = (StepPolicy)DetectPolicy.SelectedIndex, Read = (StepPolicy)ReadPolicy.SelectedIndex,
        Translate = (StepPolicy)TranslatePolicy.SelectedIndex, Clean = (StepPolicy)CleanPolicy.SelectedIndex, Fit = (StepPolicy)FitPolicy.SelectedIndex,
        Reader = (ReadingEngine)ReaderInput.SelectedIndex, ReadOverview = ReadOverviewInput.IsChecked == true, Images = (ImageInputMode)ImagesInput.SelectedIndex, Traversal = (WorkflowTraversal)TraversalInput.SelectedIndex
    };
    private void SetRecipe(WorkflowRecipe recipe)
    {
        _refreshing = true;
        DetectPolicy.SelectedIndex = (int)recipe.Detect; ReadPolicy.SelectedIndex = (int)recipe.Read;
        TranslatePolicy.SelectedIndex = (int)recipe.Translate; CleanPolicy.SelectedIndex = (int)recipe.Clean; FitPolicy.SelectedIndex = (int)recipe.Fit;
        ReaderInput.SelectedIndex = (int)recipe.Reader; ImagesInput.SelectedIndex = (int)recipe.Images; TraversalInput.SelectedIndex = (int)recipe.Traversal;
        ReadOverviewInput.IsChecked = recipe.ReadOverview;
        _refreshing = false;
    }
    public void ShowSetup(IEnumerable<WorkflowPageChoice> pages, Guid? current, WorkflowRecipe recipe)
    {
        _refreshing = true; _initial = recipe; PagesInput.ItemsSource = pages.ToArray();
        PagesInput.SelectedItem = PagesInput.Items.OfType<WorkflowPageChoice>().FirstOrDefault(p => p.Id == current);
        PresetInput.SelectedIndex = 0; CompareSourceInput.IsChecked = ReplaceInput.IsChecked = false; RememberInput.IsChecked = false;
        _refreshing = false; SetRecipe(recipe);
        SetupPanel.IsVisible = StartRunButton.IsVisible = true; ReportPanel.IsVisible = false;
        ContinueRunButton.IsVisible = RetryRunButton.IsVisible = StopRunButton.IsVisible = EndRunButton.IsVisible = false;
        RunStatus.Text = "เลือกขั้นตอนและจุดหยุดตรวจ / Choose steps and review boundaries";
        Changed?.Invoke();
    }
    public void ShowReport(WorkflowRun run, IReadOnlyDictionary<Guid, string> names, bool busy)
    {
        _refreshing = true;
        var selected = (JobsInput.SelectedItem as WorkflowJobRow)?.Index;
        var rows = run.Jobs.Select((j, i) => new WorkflowJobRow(i, $"{names.GetValueOrDefault(j.PageId, "หน้าที่ถูกลบ")} · {j.Step}\n{State(j.State)}{(j.Error.Length > 0 ? " · " + j.Error : "")}"))
            .Where(row => NeedsAttentionInput.IsChecked != true || run.Jobs[row.Index].State is not (WorkflowJobState.Applied or WorkflowJobState.Skipped)).ToArray();
        JobsInput.ItemsSource = rows;
        JobsInput.SelectedItem = rows.FirstOrDefault(r => r.Index == selected) ?? rows.FirstOrDefault(r => run.Jobs[r.Index].State == WorkflowJobState.Review) ?? rows.FirstOrDefault();
        _refreshing = false;
        SetupPanel.IsVisible = StartRunButton.IsVisible = false; ReportPanel.IsVisible = true;
        ContinueRunButton.IsVisible = RetryRunButton.IsVisible = EndRunButton.IsVisible = true; StopRunButton.IsVisible = busy;
        ContinueRunButton.IsEnabled = !busy && !run.Ended && run.Next() is not null;
        RetryRunButton.IsEnabled = !busy && !run.Ended && run.Jobs.Any(j => j.State == WorkflowJobState.Failed);
        EndRunButton.IsEnabled = !busy;
        CoverageButton.IsEnabled = !busy && !run.Ended && JobsInput.SelectedItem is WorkflowJobRow coverageRow && run.Jobs[coverageRow.Index].State == WorkflowJobState.Applied;
        RunStatus.Text = busy ? "กำลังทำงาน · แก้หน้าหรือหยุดได้ / Running" : run.Ended ? "จบงานแล้ว / Ended" : run.Complete ? "ทำครบแล้ว / Finished" : "พักไว้ · ตรวจผลหรือกลับไปแก้หน้าก่อนต่อ / Paused";
        Summary.Text = $"ใช้แล้ว {run.Jobs.Count(j => j.State == WorkflowJobState.Applied)} · รอตรวจ {run.Jobs.Count(j => j.State == WorkflowJobState.Review)} · ไม่สำเร็จ {run.Jobs.Count(j => j.State == WorkflowJobState.Failed)} · ข้าม {run.Jobs.Count(j => j.State == WorkflowJobState.Skipped)}";
        AcceptDraftButton.IsEnabled = SkipDraftButton.IsEnabled = !busy && JobsInput.SelectedItem is WorkflowJobRow selectedRow && run.Jobs[selectedRow.Index].State == WorkflowJobState.Review;
    }
    public static string State(WorkflowJobState state) => state switch
    { WorkflowJobState.Waiting => "ยังไม่ทำ / Waiting", WorkflowJobState.Running => "กำลังทำ / Running", WorkflowJobState.Review => "รอตรวจ / Review",
        WorkflowJobState.Applied => "ใช้ผลแล้ว / Applied", WorkflowJobState.Failed => "ไม่สำเร็จ / Failed", _ => "ข้าม / Skipped" };
    public StackPanel ReviewBody => ReviewContent;
    public void SelectPages(IEnumerable<Guid> ids)
    {
        var selected = ids.ToHashSet();
        PagesInput.SelectedItems = PagesInput.Items.OfType<WorkflowPageChoice>().Where(p => selected.Contains(p.Id)).ToList();
    }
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
        Title = "ปรับขั้นตอน / Customize steps";
        StartRunButton.Content = "ใช้ขั้นตอนนี้ / Apply";
        SingleOperationButton.IsVisible = false;
        if (CloudRunOptions.Parent != AdvancedWorkflowOptions)
        {
            if (CloudRunOptions.Parent is Panel parent) parent.Children.Remove(CloudRunOptions);
            AdvancedWorkflowOptions.Children.Insert(0, CloudRunOptions);
        }
    }
    public void SetReviewAvailable(bool value) => AcceptDraftButton.IsEnabled = SkipDraftButton.IsEnabled = value;
    public void SetCoverageAvailable(bool value) => CoverageButton.IsEnabled = value;
    public void Hint(string text) { ReviewHint.Text = text; HintChanged?.Invoke(text); }
    public void SetPreflight(string text, bool ready) { Summary.Text = text; StartRunButton.IsEnabled = ready; }
    public int SelectedJobIndex => (JobsInput.SelectedItem as WorkflowJobRow)?.Index ?? -1;
}
