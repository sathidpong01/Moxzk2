using Avalonia.Interactivity;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private async void ReflowClicked(object? sender, RoutedEventArgs e) => await ReflowAsync();

    private async void GuidedReflowClicked(object? sender, RoutedEventArgs e)
    {
        if (!GuidedSingleStep.IsEnabled) return;
        var scope = GuidedPages.ToHashSet();
        GuidedSingleStep.Flyout?.Hide();
        await ReflowAsync(scope);
    }

    internal async Task ReflowAsync(IReadOnlySet<Guid>? scope = null, CancellationToken token = default)
    {
        if (!CanReadSource || !CanManagePages || Canvas.IsEditingSelection || Canvas.GestureActive) return;
        CommitPendingEdits();
        var pages = Document.Pages.Where(p => scope?.Contains(p.Id) ?? (p.Id == Document.SelectedPageId)).ToArray();
        var selection = Document.SelectedTexts.ToArray();
        var documentId = Document.DocumentId;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        void Cancel() => cancellation.Cancel();
        _fitCancellation = cancellation;
        Document.Changed += Cancel;
        var changed = 0;
        var skipped = 0;
        var failed = 0;
        RefreshDocument();
        try
        {
            for (var i = 0; i < pages.Length; i++)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                var page = pages[i];
                var targets = scope is null ? selection : page.Texts.ToArray();
                if (targets.Length == 0) continue;
                StatusText.Text = $"กำลังจัดไทยตามบอลลูน · หน้า {i + 1}/{pages.Length} · กดหยุดเพื่อยกเลิก";
                var revision = Document.Revision;
                var reference = PageTranslation.Reference(Document.Pages, Document.Story, page.Id, _applicationPreferences.Google.Language);
                Dictionary<Guid, BalloonPlacement> layouts;
                try
                {
                    layouts = await AutomaticLettering.ReflowAsync(page, targets,
                        McpLettering.ProtectedWords(reference, null), cancellation.Token, Document.DialogueContext);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or InvalidDataException)
                {
                    failed++;
                    continue;
                }
                cancellation.Token.ThrowIfCancellationRequested();
                if (_closed || Document.DocumentId != documentId || Document.Revision != revision ||
                    !CanManagePages || Canvas.IsEditingSelection || Canvas.GestureActive ||
                    !ReferenceEquals(page, Document.Pages.FirstOrDefault(p => p.Id == page.Id)))
                    throw new OperationCanceledException();
                skipped += targets.Length - layouts.Count;
                var count = targets.Count(t => layouts.TryGetValue(t.Id, out var layout) && layout.Apply(t) != t);
                if (count == 0) continue;
                Document.Changed -= Cancel;
                try
                {
                    if (Document.TryApplyWorkflowFit(page.Id, targets, new Dictionary<Guid, double>(), layouts: layouts))
                        changed += count;
                    else failed++;
                }
                finally { Document.Changed += Cancel; }
            }
            Notify(ToastActivity.Fit, failed > 0 ? ToastKind.Warning : changed > 0 ? ToastKind.Success : ToastKind.Information,
                $"จัดไทยตามบอลลูนแล้ว {changed} กรอบ", $"ข้าม {skipped} กรอบ · ไม่สำเร็จ {failed} หน้า",
                "ใช้กับข้อความไทยกึ่งกลางที่ไม่ขึ้นบรรทัดเองและมีพื้นที่ปลอดภัย · Ctrl+Z ย้อนทีละหน้า");
        }
        catch (OperationCanceledException)
        {
            if (!_closed && Document.DocumentId == documentId)
                Notify(ToastActivity.Fit, ToastKind.Stopped, $"หยุดจัดไทยแล้ว · จัดไป {changed} กรอบ", "Ctrl+Z ย้อนทีละหน้า");
        }
        catch (Exception)
        {
            if (!_closed && Document.DocumentId == documentId)
                Notify(ToastActivity.Fit, ToastKind.Error, $"จัดไทยไม่สำเร็จ · จัดไป {changed} กรอบ",
                    "ตรวจแบบอักษรและกรอบที่เหลือก่อนลองอีกครั้ง", "Ctrl+Z ย้อนทีละหน้า");
        }
        finally
        {
            Document.Changed -= Cancel;
            _fitCancellation = null;
            if (!_closed) { StatusText.Text = ""; RefreshDocument(); }
        }
    }
}
