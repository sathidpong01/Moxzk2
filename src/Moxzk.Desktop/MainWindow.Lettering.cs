using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private void RefreshLayerCommands()
    {
        var index = Document.SelectedText is { } text && Document.SelectedPage is { } page ? page.Texts.IndexOf(text) : -1;
        var ready = CanManagePages && !Canvas.IsEditingSelection && !Document.HasMultipleTexts && Document.SelectedRegion is null && index >= 0;
        BringForwardButton.IsEnabled = BringToFrontButton.IsEnabled = ready && index < Document.SelectedPage!.Texts.Length - 1;
        SendBackwardButton.IsEnabled = SendToBackButton.IsEnabled = ready && index > 0;
    }

    private void ArrangeTextClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEnabled: true } button || !CanManagePages || Canvas.IsEditingSelection ||
            Document.HasMultipleTexts || Document.SelectedRegion is not null || Document.SelectedText is not { } text || Document.SelectedPage is not { } page) return;
        CommitPendingEdits();
        var index = page.Texts.IndexOf(text);
        var next = button == BringToFrontButton ? page.Texts.Length - 1 : button == SendToBackButton ? 0
            : index + (button == BringForwardButton ? 1 : -1);
        Document.MoveText(text.Id, next);
        ObjectPicker.ScrollIntoView(ObjectPicker.SelectedItem!);
        ObjectPicker.Focus();
        StatusText.Text = "จัดชั้นข้อความแล้ว · แถวข้อความด้านบนอยู่ด้านหน้า · Ctrl+Z เพื่อเลิกทำ";
    }

    private void LayerListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.A && e.KeyModifiers == KeyModifiers.Control)
        {
            Canvas.EndInteraction();
            Canvas.RegionMode = false;
            Document.SelectTexts(Document.SelectedPage?.Texts.Select(t => t.Id) ?? []);
            e.Handled = true;
            return;
        }
        if (e.Key is not (Key.Up or Key.Down) ||
            e.KeyModifiers != KeyModifiers.Alt && e.KeyModifiers != (KeyModifiers.Alt | KeyModifiers.Shift)) return;
        var end = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var button = e.Key == Key.Up ? (end ? BringToFrontButton : BringForwardButton) : (end ? SendToBackButton : SendBackwardButton);
        ArrangeTextClicked(button, e);
        e.Handled = true;
    }

    private bool ApplyPageTranslation(PageTranslationTarget target, PageTranslationReply reply, TranslationReference reference,
        string language, bool collectMemory, out bool overflows)
    {
        overflows = false;
        if (!Document.IsCurrentPageTranslation(target, reference.Owner.Accumulate)) return false;
        var page = Document.Pages.First(p => p.Id == target.PageId);
        var prepared = new List<PreparedTranslation>();
        foreach (var output in reply.Translations)
        {
            var frame = target.Frames.FirstOrDefault(f => f.Id == output.Id && f.Translate);
            if (frame is null) return false;
            var existing = page.Texts.FirstOrDefault(t => t.Id == frame.Target.TextId);
            TextObject lettering; double? size = null;
            if (existing is null && page.Regions.FirstOrDefault(r => r.Id == frame.Target.RegionId) is { } region)
            {
                lettering = new TextObject(Guid.Empty, region.X, region.Y, region.Width, region.Height,
                    Text: output.Text, FontSize: TextObject.InitialFontSize(page.PixelWidth));
                size = TextFitting.FontSizeToFit(lettering) ?? TextFitting.MinimumAutomaticFontSize;
                lettering = lettering with { FontSize = size.Value };
            }
            else if (existing is not null) lettering = existing with { Text = output.Text };
            else return false;
            overflows |= TextFitting.Overflows(lettering);
            prepared.Add(new(frame.Target, output.Text, size));
        }
        return Document.TryApplyPageTranslation(target, prepared, reference, language, reply.Memory, collectMemory);
    }

    private void ApplyTypographyClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEnabled: true } button || !CanManagePages || Canvas.IsEditingSelection ||
            Document.HasMultipleTexts || Document.SelectedText is null) return;
        CommitPendingEdits();
        var wholeProject = button == ApplyStyleProjectButton;
        var changed = Document.ApplySelectedTypography(wholeProject);
        StatusText.Text = changed == 0 ? "ทุกข้อความในขอบเขตนี้ใช้รูปแบบเดียวกันแล้ว"
            : $"ใช้รูปแบบกับ {changed} กรอบ{(wholeProject ? "ในโปรเจกต์" : "ในหน้านี้")}แล้ว · ตรวจข้อความล้นก่อนส่งออก · Ctrl+Z ย้อนทั้งชุด";
    }

    private void FitTextClicked(object? sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        if (Document.HasMultipleTexts || Document.SelectedText is not { } text) return;
        var size = TextFitting.FontSizeToFit(text);
        if (size is null)
        {
            StatusText.Text = "กรอบยังเล็กเกินไป · ขยายกรอบคำแปลหรือปรับระยะบรรทัด แล้วกดจัดข้อความให้พอดีอีกครั้ง";
            return;
        }
        Document.UpdateText(text with { FontSize = size.Value });
        StatusText.Text = "จัดข้อความให้พอดีกรอบแล้ว · กรอบต้นฉบับไม่เปลี่ยน · Ctrl+Z เพื่อเลิกทำ";
    }
}
