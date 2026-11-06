using Avalonia.Interactivity;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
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
