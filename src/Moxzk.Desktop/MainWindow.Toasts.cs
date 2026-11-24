using Avalonia.Controls;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private int _toastPickers;
    private bool _recoveryToastReported;
    private Guid? _announcedWorkflowCompletion;

    private void InitializeToasts()
    {
        WorkspaceToasts.AttachHistory(ToastHistoryButton);
        _applicationSettingsWindow!.SettingsToasts.AttachHistory(_applicationSettingsWindow.SettingsToastHistory);
        _applicationSettingsWindow.SettingsToasts.Suspend(true);
        _applicationSettingsWindow.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty)
                _applicationSettingsWindow.SettingsToasts.Suspend(!_applicationSettingsWindow.IsVisible);
        };
        foreach (var control in new Control[] { ClosePrompt, RecoveryPrompt, BatchPrompt, DetectionPrompt,
                     OcrPrompt, CleanPrompt, _applicationSettingsWindow })
            control.PropertyChanged += (_, e) =>
            {
                if (e.Property == IsVisibleProperty) RefreshToastVisibility();
            };
    }

    private void RefreshToastVisibility() => WorkspaceToasts.Suspend(_toastPickers != 0 || ClosePrompt.IsVisible ||
        RecoveryPrompt.IsVisible || BatchPrompt.IsVisible || DetectionPrompt.IsVisible || OcrPrompt.IsVisible ||
        CleanPrompt.IsVisible || _applicationSettingsWindow?.IsVisible == true || _automationWindow?.IsVisible == true);

    private async Task<T> PauseToastsForPickerAsync<T>(Func<Task<T>> showPicker)
    {
        _toastPickers++;
        RefreshToastVisibility();
        try { return await showPicker(); }
        finally { _toastPickers--; RefreshToastVisibility(); }
    }

    private void Notify(ToastKind kind, string title, string? summary = null, string? details = null, TimeSpan? lifetime = null)
    {
        if (!_closed) WorkspaceToasts.Publish(new(kind, title, summary, details, lifetime));
    }

    private void NotifySettings(ToastKind kind, string title, string? summary = null, string? details = null)
    {
        if (_closed) return;
        if (_applicationSettingsWindow is { } settings)
            settings.SettingsToasts.Publish(new(kind, title, summary, details));
        else Notify(kind, title, summary, details);
    }

    private void NotifyObsolete(string title, string summary) =>
        Notify(ToastKind.Warning, title, summary, lifetime: TimeSpan.FromSeconds(7));

    private void NotifyBatchResult(string title, string summary, bool stopped, bool needsReview)
    {
        var kind = stopped ? ToastKind.Stopped : needsReview ? ToastKind.Warning : ToastKind.Success;
        Notify(kind, stopped ? "หยุดคิวแล้ว / Queue stopped" : title, summary,
            needsReview ? "เปิดตรวจงานที่ค้างเพื่อดูผลรายหน้าหรือลองงานที่เหลือ" : null);
    }

    private void NotifyWorkflow(WorkflowRun run, ToastKind kind, string title, string? summary = null, string? details = null,
        TimeSpan? lifetime = null)
    {
        if (_closed) return;
        if (!run.InWorkspace && _automationWindow is { IsVisible: true } window)
            window.WorkflowToasts.Publish(new(kind, title, summary, details, lifetime));
        else Notify(kind, title, summary, details, lifetime);
    }

    private void NotifyWorkflowResult(WorkflowRun run, bool cancelled)
    {
        if (run.DocumentId != Document.DocumentId || !ReferenceEquals(run, _automationRun) || run.Ended) return;
        var applied = run.Jobs.Count(job => job.State == WorkflowJobState.Applied);
        if (cancelled)
        {
            NotifyWorkflow(run, ToastKind.Stopped, "หยุด Workflow แล้ว / Workflow stopped", $"ใช้ผลแล้ว {applied} จาก {run.Jobs.Count} ขั้น");
            return;
        }
        var notes = run.Notes.Count(note => !note.Reviewed);
        var failed = run.Jobs.Count(job => job.State == WorkflowJobState.Failed);
        if (run.Complete || HasFinishedNotes(run, false))
        {
            if (_announcedWorkflowCompletion == run.Id) return;
            _announcedWorkflowCompletion = run.Id;
            if (notes == 0 && failed == 0)
                NotifyWorkflow(run, ToastKind.Success, $"ทำงานครบ {run.Pages.Length} หน้าแล้ว / Workflow finished");
            else
                NotifyWorkflow(run, ToastKind.Warning, "ทำงานเสร็จแล้ว มีจุดให้ตรวจ / Review workflow results",
                    $"{notes} จุดในรายการตรวจท้ายงาน · ไม่สำเร็จ {failed} ขั้น", "เปิดตรวจผลเพื่อเลือกหน้าและกรอบที่ต้องแก้");
        }
        else if (failed > 0)
            NotifyWorkflow(run, ToastKind.Warning, "มีงานใน Workflow ไม่สำเร็จ / Workflow needs attention", $"ไม่สำเร็จ {failed} ขั้น",
                "เปิดรายงานเพื่อดูสาเหตุและลองงานที่เหลือ");
    }

    private void ClearProcessingToastStatus()
    {
        TranslationStatus.Text = "";
        GuidedStatus.Text = "";
    }

    // Only use these descriptions for arbitrary exceptions. Known service messages are mapped at their sources.
    private static string FileToastDetails(Exception error) => error switch
    {
        UnauthorizedAccessException => "ตรวจสิทธิ์ของไฟล์หรือโฟลเดอร์ / Check file or folder permissions.",
        FileNotFoundException or DirectoryNotFoundException => "ตรวจตำแหน่งไฟล์และลองใหม่ / Check the file location and retry.",
        InvalidDataException or FormatException or System.Text.Json.JsonException => "ข้อมูลในไฟล์ไม่ครบหรือรูปแบบไม่รองรับ / The file is incomplete or unsupported.",
        _ => "ตรวจไฟล์และพื้นที่จัดเก็บ แล้วลองใหม่ / Check the file and storage, then retry."
    };
}
