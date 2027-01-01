using Avalonia;
using Avalonia.Controls;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Views;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private int _toastPickers;
    private bool _recoveryToastReported;
    private Guid? _announcedWorkflowCompletion;

    private void InitializeToasts()
    {
        WorkspaceToasts.AttachHistory(ToastHistoryButton);
        CanvasWorkspace.PropertyChanged += (_, change) =>
        {
            if (change.Property == BoundsProperty)
                WorkspaceToasts.Margin = new Thickness(0, GuidedToolbarSurface.IsVisible
                    ? Math.Max(0, CanvasWorkspace.Bounds.Top - GuidedToolbarSurface.Padding.Bottom / 2)
                    : 6, 0, 0);
        };
        _applicationSettingsWindow!.SettingsToasts.AttachHistory(_applicationSettingsWindow.SettingsToastHistory);
        _applicationSettingsWindow.SettingsToasts.Suspend(true);
        _applicationSettingsWindow.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
                _applicationSettingsWindow.SettingsToasts.Suspend(!_applicationSettingsWindow.IsVisible);
        };
        foreach (var control in new Control[] { ClosePrompt, RecoveryPrompt, BatchPrompt, DetectionPrompt,
                     OcrPrompt, CleanPrompt, AssistantInstallPrompt, ProjectLoading, _applicationSettingsWindow })
            control.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty) RefreshToastVisibility();
            };
    }

    private bool HasBlockingModal(Control? except = null, bool includeRecovery = true) =>
        (except != ClosePrompt && ClosePrompt.IsVisible) ||
        (includeRecovery && except != RecoveryPrompt && RecoveryPrompt.IsVisible) ||
        (except != BatchPrompt && BatchPrompt.IsVisible) ||
        (except != DetectionPrompt && DetectionPrompt.IsVisible) ||
        (except != OcrPrompt && OcrPrompt.IsVisible) ||
        (except != CleanPrompt && CleanPrompt.IsVisible) ||
        (except != AssistantInstallPrompt && AssistantInstallPrompt.IsVisible) ||
        (except != ProjectLoading && ProjectLoading.IsVisible) ||
        (except != TranslationPrompt && TranslationPrompt.IsVisible);

    private void RefreshToastVisibility() => WorkspaceToasts.Suspend(_toastPickers != 0 ||
        HasBlockingModal(TranslationPrompt) || _applicationSettingsWindow?.IsVisible == true || _automationWindow?.IsVisible == true);

    private async Task<T> PauseToastsForPickerAsync<T>(Func<Task<T>> showPicker)
    {
        _toastPickers++;
        RefreshToastVisibility();
        try { return await showPicker(); }
        finally { _toastPickers--; RefreshToastVisibility(); }
    }

    private void Notify(ToastActivity activity, ToastKind kind, string title, string? summary = null, string? details = null, TimeSpan? lifetime = null)
    {
        if (!_closed) WorkspaceToasts.Publish(new(kind, activity, title, summary, details, lifetime));
    }

    private void NotifySettings(ToastActivity activity, ToastKind kind, string title, string? summary = null, string? details = null)
    {
        if (_closed) return;
        if (_applicationSettingsWindow is { } settings)
            settings.SettingsToasts.Publish(new(kind, activity, title, summary, details));
        else Notify(activity, kind, title, summary, details);
    }

    private void NotifyObsolete(ToastActivity activity, string title, string summary) =>
        Notify(activity, ToastKind.Warning, title, summary, lifetime: TimeSpan.FromSeconds(7));

    private void NotifyBatchResult(ToastActivity activity, string title, string summary, bool stopped, bool needsReview,
        IEnumerable<(string Label, string Error)> issues)
    {
        var details = IssueDetails(issues);
        needsReview |= details.Length > 0;
        var kind = stopped ? ToastKind.Stopped : needsReview ? ToastKind.Warning : ToastKind.Success;
        Notify(activity, kind, stopped ? "หยุดคิวแล้ว" : title, summary,
            needsReview ? details + "เปิดตรวจงานที่ค้างเพื่อดูผลรายหน้าหรือลองงานที่เหลือ" : null);
    }

    private static string IssueDetails(IEnumerable<(string Label, string Error)> issues)
    {
        var lines = issues.Where(i => !string.IsNullOrWhiteSpace(i.Error))
            .DistinctBy(i => i.Error).Take(3).Select(i => $"{i.Label} · {i.Error}").ToArray();
        return lines.Length == 0 ? "" : string.Join("\n", lines) + "\n\n";
    }

    private void NotifyWorkflow(WorkflowRun run, ToastKind kind, string title, string? summary = null, string? details = null,
        TimeSpan? lifetime = null, ToastActivity? activity = null)
    {
        if (_closed) return;
        var host = !run.InWorkspace && _automationWindow is { IsVisible: true } window ? window.WorkflowToasts : WorkspaceToasts;
        var task = activity ?? (run.SingleStep && run.Jobs.FirstOrDefault() is { } job
            ? ActivityForStep(job.Step) : ToastActivity.Workflow);
        host.Publish(new(kind, task, title, summary, details, lifetime));
    }

    private static ToastActivity ActivityForStep(WorkflowStep step) => step switch
    {
        WorkflowStep.Detect => ToastActivity.Detect,
        WorkflowStep.Read => ToastActivity.Read,
        WorkflowStep.Translate => ToastActivity.Translate,
        WorkflowStep.Clean => ToastActivity.Clean,
        WorkflowStep.Fit => ToastActivity.Fit,
        _ => ToastActivity.Workflow
    };

    private static ToastActivity ImportActivity(Guid? beforePageId) =>
        beforePageId is null ? ToastActivity.Import : ToastActivity.Insert;

    private void NotifyWorkflowResult(WorkflowRun run, bool cancelled)
    {
        if (run.DocumentId != Document.DocumentId || !ReferenceEquals(run, _automationRun) || run.Ended) return;
        var applied = run.Jobs.Count(job => job.State == WorkflowJobState.Applied);
        var failures = run.Jobs.Where(j => j.State == WorkflowJobState.Failed).ToArray();
        var issues = IssueDetails(failures.DistinctBy(j => j.Error)
            .Select(j => ($"{Document.Pages.FirstOrDefault(p => p.Id == j.PageId)?.Name ?? "หน้าที่ถูกลบ"} · {WorkflowWindow.Step(j.Step)}", j.Error)));
        if (cancelled)
        {
            NotifyWorkflow(run, ToastKind.Stopped, "หยุดงานอัตโนมัติแล้ว", $"ใช้ผลแล้ว {applied} จาก {run.Jobs.Count} ขั้น", issues.Length > 0 ? issues : null);
            return;
        }
        var notes = run.InWorkspace ? AvailableGuidedNotes(run).Count() : run.Notes.Count(note => !note.Reviewed);
        var failed = failures.Length;
        if (run.Complete || HasFinishedNotes(run, false))
        {
            if (_announcedWorkflowCompletion == run.Id) return;
            _announcedWorkflowCompletion = run.Id;
            var ready = run.InWorkspace && !run.SingleStep && run.Recipe.Translate != StepPolicy.Skip ? run.ReadyPageIds(Document.Pages) : null;
            var pending = ready is null ? 0 : Document.Pages.Count(page => run.Pages.Contains(page.Id) && !ready.Contains(page.Id));
            var duration = run.ProcessingTime is { } time ? FormatWorkflowDuration(time) : null;
            var timing = WorkflowTimingDetails(run);
            if (notes == 0 && failed == 0 && pending == 0)
                NotifyWorkflow(run, ToastKind.Success, run.SingleStep ? SingleStepSummary(run) : $"ทำงานครบ {run.Pages.Length} หน้าแล้ว", duration,
                    timing.Length > 0 ? timing : null);
            else
                NotifyWorkflow(run, ToastKind.Warning, pending > 0 ? $"จบรอบแล้ว · ค้าง {pending} หน้า" : "จบรอบแล้ว · มีจุดให้ตรวจ",
                    string.Join(" · ", new[] { notes > 0 ? $"{notes} จุดให้ตรวจ" : null, failed > 0 ? $"ไม่สำเร็จ {failed} ขั้น" : null, duration }
                        .Where(part => part is not null)),
                    issues + "เปิดรายการจุดที่ต้องตรวจบน Canvas" + (timing.Length > 0 ? $"\n\n{timing}" : ""));
        }
        else if (failed > 0)
            NotifyWorkflow(run, ToastKind.Warning, "บางขั้นตอนไม่สำเร็จ", $"ไม่สำเร็จ {failed} ขั้น",
                issues + "เปิดรายงานเพื่อดูสาเหตุและลองงานที่เหลือ");
    }

    internal static string WorkflowTimeLabel(WorkflowRun run, string separator = " · ")
    {
        return run.ProcessingTime is { } time ? $"{separator}เวลาประมวลผลสุทธิ {FormatWorkflowDuration(time)}" : "";
    }

    internal static string WorkflowTimingDetails(WorkflowRun run)
    {
        var lines = new List<string>();
        foreach (var group in run.Jobs.GroupBy(job => job.Step).OrderBy(group => group.Key))
        {
            var elapsed = TimeSpan.FromTicks(group.Sum(job => job.Timing.Elapsed.Ticks));
            if (elapsed > TimeSpan.Zero) lines.Add($"{WorkflowWindow.Step(group.Key)} {FormatWorkflowDuration(elapsed)}");
        }
        if (lines.Count > 0) lines.Insert(0, "เวลารายขั้น");
        var google = TimeSpan.FromTicks(run.Jobs.Sum(job => job.Timing.Google.Ticks));
        var clean = run.Jobs.Where(job => job.Step == WorkflowStep.Clean).Select(job => job.Timing).ToArray();
        var crop = TimeSpan.FromTicks(clean.Sum(value => value.Crop.Ticks));
        var mask = TimeSpan.FromTicks(clean.Sum(value => value.Mask.Ticks));
        var render = TimeSpan.FromTicks(clean.Sum(value => value.Clean.Ticks));
        (string Label, long Count)[] cleanCounts = [("ถมสี", clean.Sum(value => (long)value.FlatFills)),
            ("GPU", clean.Sum(value => (long)value.GpuCleans)), ("CPU", clean.Sum(value => (long)value.CpuCleans))];
        var fallbacks = clean.Sum(value => (long)value.GpuFallbacks);
        if (google > TimeSpan.Zero || crop + mask + render > TimeSpan.Zero)
        {
            if (lines.Count > 0) lines.Add("");
            lines.Add("เวลาย่อยที่รวมในเวลารายขั้นและเวลารวม");
        }
        if (google > TimeSpan.Zero) lines.Add($"รอ Google รวมช่วงลองใหม่ {FormatWorkflowDuration(google)}");
        if (crop > TimeSpan.Zero) lines.Add($"เตรียมภาพ {FormatWorkflowDuration(crop)}");
        if (mask > TimeSpan.Zero) lines.Add($"เตรียมมาสก์ {FormatWorkflowDuration(mask)}");
        if (render > TimeSpan.Zero) lines.Add($"ลบข้อความด้วยมาสก์ {FormatWorkflowDuration(render)}");
        var used = string.Join(" · ", cleanCounts.Where(count => count.Count > 0).Select(count => $"{count.Label} {count.Count}"));
        if (used.Length > 0 || fallbacks > 0)
        {
            lines.Add("");
            if (used.Length > 0) lines.Add($"กรอบที่ลบข้อความ · {used}");
            if (fallbacks > 0) lines.Add($"สลับจาก GPU ไป CPU {fallbacks} กรอบ");
        }
        return string.Join('\n', lines);
    }

    private static string FormatWorkflowDuration(TimeSpan time) =>
        time == TimeSpan.Zero ? "0 วินาที"
        : time.TotalSeconds < 1 ? "ไม่ถึง 1 วินาที"
        : time.TotalHours >= 1 ? $"{(long)time.TotalHours} ชม. {time.Minutes} นาที {time.Seconds} วินาที"
        : time.TotalMinutes >= 1 ? $"{time.Minutes} นาที {time.Seconds} วินาที"
        : $"{time.Seconds} วินาที";

    private void ClearProcessingToastStatus()
    {
        TranslationStatus.Text = "";
        GuidedStatus.Text = "";
    }

    // Only use these descriptions for arbitrary exceptions. Known service messages are mapped at their sources.
    private static string FileToastDetails(Exception error) => error switch
    {
        Imaging.PageExport.ExportConflictException => "ไฟล์ปลายทางเปลี่ยนระหว่างส่งออก · ตรวจไฟล์แล้วลองอีกครั้ง",
        Imaging.PageExport.ExportDirectoryConflictException => "มีโฟลเดอร์ย่อยชื่อเดียวกับไฟล์ที่จะส่งออก · เปลี่ยนชื่อโฟลเดอร์ย่อยหรือเลือกปลายทางอื่น",
        UnauthorizedAccessException => "ตรวจสิทธิ์ของไฟล์หรือโฟลเดอร์",
        FileNotFoundException => "ไม่พบไฟล์ · ตรวจชื่อและตำแหน่งไฟล์",
        DirectoryNotFoundException => "ไม่พบโฟลเดอร์ · ตรวจตำแหน่งและไดรฟ์",
        PathTooLongException => "ตำแหน่งไฟล์ยาวเกินไป · ย้ายไปยังโฟลเดอร์ที่มีชื่อสั้นลง",
        IOException { HResult: unchecked((int)0x80070070) or unchecked((int)0x80070027) } => "พื้นที่จัดเก็บไม่พอ · เพิ่มพื้นที่ว่างแล้วลองใหม่",
        IOException { HResult: unchecked((int)0x80070020) or unchecked((int)0x80070021) } => "ไฟล์ถูกล็อก · ปิดโปรแกรมที่กำลังใช้ไฟล์แล้วลองใหม่",
        InvalidDataException or FormatException or System.Text.Json.JsonException => "ข้อมูลในไฟล์ไม่ครบหรือรูปแบบไม่รองรับ",
        _ => "ตรวจไฟล์และพื้นที่จัดเก็บ แล้วลองใหม่"
    };
}
