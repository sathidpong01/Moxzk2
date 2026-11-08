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
        var ready = CanManagePages && !Canvas.IsEditingSelection && Document.SelectedRegion is null && index >= 0;
        BringForwardButton.IsEnabled = BringToFrontButton.IsEnabled = ready && index < Document.SelectedPage!.Texts.Length - 1;
        SendBackwardButton.IsEnabled = SendToBackButton.IsEnabled = ready && index > 0;
    }

    private void ArrangeTextClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEnabled: true } button || !CanManagePages || Canvas.IsEditingSelection ||
            Document.SelectedRegion is not null || Document.SelectedText is not { } text || Document.SelectedPage is not { } page) return;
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
        if (e.Key is not (Key.Up or Key.Down) ||
            e.KeyModifiers != KeyModifiers.Alt && e.KeyModifiers != (KeyModifiers.Alt | KeyModifiers.Shift)) return;
        var end = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var button = e.Key == Key.Up ? (end ? BringToFrontButton : BringForwardButton) : (end ? SendToBackButton : SendBackwardButton);
        ArrangeTextClicked(button, e);
        e.Handled = true;
    }

    private bool ApplyTranslation(TranslationTarget target, string translation, out bool overflows)
    {
        overflows = false;
        if (!Document.IsCurrentTranslationTarget(target)) return false;
        var page = Document.Pages.First(p => p.Id == target.PageId);
        var existing = page.Texts.FirstOrDefault(t => t.Id == target.TextId);
        TextObject lettering;
        double? fontSize = null;
        if (existing is null && page.Regions.FirstOrDefault(r => r.Id == target.RegionId) is { } region)
        {
            lettering = new TextObject(Guid.Empty, region.X, region.Y, region.Width, region.Height,
                Text: translation, FontSize: TextObject.InitialFontSize(page.PixelWidth));
            fontSize = TextFitting.FontSizeToFit(lettering) ?? TextFitting.MinimumAutomaticFontSize;
            lettering = lettering with { FontSize = fontSize.Value };
        }
        else if (existing is not null) lettering = existing with { Text = translation };
        else return false;
        if (!Document.TryApplyTranslation(target, translation, fontSize)) return false;
        overflows = TextFitting.Overflows(lettering);
        return true;
    }

    private void FitTextClicked(object? sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        if (Document.SelectedText is not { } text) return;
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
