using Avalonia.Controls;
using Avalonia.Interactivity;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Views;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private void RefreshSingleStepCommands(bool active, bool busy, bool blocked)
    {
        var count = GuidedPages.Length;
        GuidedSingleStep.IsVisible = !Document.Pages.IsEmpty;
        GuidedSingleStep.IsEnabled = !active && !busy && !blocked && BatchAvailable && count > 0;
        var scope = GuidedScope.SelectedIndex switch { 1 => "หน้านี้", 2 => "หน้าที่เลือก", _ => "ทั้งเรื่อง" };
        GuidedReflow.Header = $"จัดไทยตามบอลลูน · {scope} {count} หน้า";
        GuidedSingleScope.Header = $"{scope} · {count} หน้า";
        GuidedSingleRead.Header = GuidedRecipe.Reader switch
        {
            ReadingEngine.Google => "อ่านต้นฉบับ · Google อ่านภาพ",
            ReadingEngine.OneOcr => "อ่านต้นฉบับ · Windows OneOCR",
            ReadingEngine.Local => "อ่านต้นฉบับ",
            _ => $"อ่านต้นฉบับ · {ReadingEngineChoice.For(GuidedRecipe.Reader).Label}"
        };
        var googleReadBlocked = GuidedRecipe.Reader == ReadingEngine.Google && !IsGoogleApiEnabled;
        GuidedSingleRead.IsEnabled = !googleReadBlocked;
        ToolTip.SetTip(GuidedSingleRead, googleReadBlocked ? "ปิด Google Gemini API อยู่ · เปิดใช้หรือเปลี่ยนวิธีอ่านเป็นในเครื่อง" : null);
        GuidedSingleTranslate.Header = GuidedRecipe.Images == ImageInputMode.Page
            ? "แปลภาษา · แนบภาพเต็มหน้าให้ Google" : "แปลภาษา · Google";
        GuidedSingleTranslate.IsEnabled = IsGoogleApiEnabled;
        ToolTip.SetTip(GuidedSingleTranslate, IsGoogleApiEnabled ? null : "ปิด Google Gemini API อยู่ · เปิดใช้ที่แถบด้านบนหรือในการตั้งค่าก่อน");

        var polishCount = GuidedPages.Count(id => Document.Pages.FirstOrDefault(p => p.Id == id) is { } p &&
            p.Texts.Any(t => !string.IsNullOrWhiteSpace(t.Text)));
        GuidedSingleAssistantPolish.Header = polishCount > 0
            ? $"ตรวจและจัดหน้าด้วยผู้ช่วย AI · {scope} {polishCount} หน้า"
            : "ตรวจและจัดหน้าด้วยผู้ช่วย AI";
        GuidedSingleAssistantPolish.IsEnabled = IsMcpEnabled && polishCount > 0 && !HasActiveAssistantSession && !_mcpBusy && !_launchingAssistant;
        ToolTip.SetTip(GuidedSingleAssistantPolish,
            !IsMcpEnabled ? "ปิดผู้ช่วยแปล (MCP) อยู่ · เปิดใช้ที่แถบด้านบนก่อน"
            : polishCount == 0 ? "ยังไม่มีหน้าที่แปลแล้วในขอบเขตนี้"
            : HasActiveAssistantSession ? "ผู้ช่วยกำลังทำงานอยู่"
            : "ให้ผู้ช่วยตรวจภาพและปรับตำแหน่ง ขนาด ขอบ หรือเกลาคำแปลที่วางแล้ว · ย้อนกลับได้ทีละหน้า");
    }

    private async void GuidedSingleStepClicked(object? sender, RoutedEventArgs e)
    {
        if (!GuidedSingleStep.IsEnabled || sender is not MenuItem { Tag: string name } ||
            !Enum.TryParse<WorkflowStep>(name, out var step)) return;
        if (step == WorkflowStep.Translate && !IsGoogleApiEnabled) return;
        if (step == WorkflowStep.Read && GuidedRecipe.Reader == ReadingEngine.Google && !IsGoogleApiEnabled) return;
        var pages = GuidedPages.ToHashSet();
        var recipe = GuidedRecipe with
        {
            Detect = step == WorkflowStep.Detect ? StepPolicy.Automatic : StepPolicy.Skip,
            Read = step == WorkflowStep.Read ? StepPolicy.Automatic : StepPolicy.Skip,
            Translate = step == WorkflowStep.Translate ? StepPolicy.Automatic : StepPolicy.Skip,
            Clean = step == WorkflowStep.Clean ? StepPolicy.Automatic : StepPolicy.Skip,
            Fit = step == WorkflowStep.Fit ? StepPolicy.Automatic : StepPolicy.Skip
        };
        GuidedSingleStep.Flyout?.Hide();
        if (GuidedPrerequisite(recipe, explicitGoogleTranslate: step == WorkflowStep.Translate).Length != 0)
        { TranslationSettingsClicked(null, e); return; }
        await GuidedCommandAsync(() => StartAutomationAsync(pages, recipe, inWorkspace: true, singleStep: true));
    }

    private static string SingleStepSummary(WorkflowRun run)
    {
        var step = WorkflowWindow.Step(run.Jobs[0].Step);
        var applied = run.Jobs.Count(job => job.State == WorkflowJobState.Applied);
        return applied > 0 ? $"{step}เสร็จแล้ว · ใช้ผล {applied} จาก {run.Pages.Length} หน้า"
            : $"{step} · ไม่มีงานใหม่ใน {run.Pages.Length} หน้า";
    }

    private void RefreshGuidedReport() => GuidedReport.IsVisible = ReportButton.IsEnabled &&
        (!_automationLatest || CurrentGuidedRun is null);

    private void GuidedReportClicked(object? sender, RoutedEventArgs e)
    {
        GuidedOptions.Flyout?.Hide();
        ShowBatchReportClicked(sender, e);
    }
}
