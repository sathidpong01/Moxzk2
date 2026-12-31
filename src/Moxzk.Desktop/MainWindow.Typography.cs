using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Moxzk.Desktop.Imaging;
using CanvasPanel = Avalonia.Controls.Canvas;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private string FontSizeHint(Editing.TextObject[] texts)
    {
        const string hint = "ขนาดตัวอักษร · ↑↓ · หมุนล้อเมื่อโฟกัส";
        if (texts.Length != 1 || Document.SourceOfSelection is not { Speech: { } annotation } region ||
            annotation.Current(region, texts[0]) is not { } cue) return hint;
        var delivery = cue.Delivery switch
        {
            "whisper" => "กระซิบ", "soft" => "พูดเบา", "emphasis" => "เน้นคำ", "raised" => "ขึ้นเสียง",
            "shout" => "ตะโกน", "scream" => "กรีดร้อง", "trembling" => "เสียงสั่น", "weak" => "เสียงอ่อนแรง",
            "thought" => "คิดในใจ", _ => "ปกติ"
        };
        var emotion = cue.Emotion switch
        {
            "neutral" => "ปกติ", "happy" => "ดีใจ", "angry" => "โกรธ", "sad" => "เศร้า", "fear" => "กลัว",
            "surprise" => "ตกใจ", "embarrassed" => "เขินอาย", "playful" => "หยอกล้อ", "serious" => "จริงจัง",
            "desperate" => "สิ้นหวัง", _ => "ไม่ระบุ"
        };
        var confidence = cue.Confidence switch { "high" => "สูง", "medium" => "ปานกลาง", _ => "ต่ำ" };
        return $"{hint}\nAI ประเมินว่า{delivery} · อารมณ์{emotion}\nความเข้ม {cue.Intensity}/5 · ความมั่นใจ{confidence}";
    }

    private void RefreshTypography()
    {
        var texts = Document.SelectedTexts.ToArray();
        var hint = FontSizeHint(texts);
        ToolTip.SetTip(FontSizeInput, hint);
        ToolTip.SetTip(FloatingFontSizeInput, hint);
        var ids = texts.Select(t => t.Id).ToArray();
        var sameTargets = _fontTargets.SequenceEqual(ids);
        T? Common<T>(Func<Editing.TextObject, T> read) where T : struct =>
            texts.Length > 0 && texts.All(t => EqualityComparer<T>.Default.Equals(read(t), read(texts[0]))) ? read(texts[0]) : null;
        var size = Canvas.LetteringResizePreview?.FontSize ?? Common(t => t.FontSize);
        var spacing = Common(t => t.LineSpacing);
        var width = Common(t => t.OutlineWidth);
        var alignment = Common(t => t.Alignment);
        BoldButton.IsChecked = FloatingBoldButton.IsChecked = texts.Length == 0 ? false : Common(t => t.Bold);
        ItalicButton.IsChecked = FloatingItalicButton.IsChecked = texts.Length == 0 ? false : Common(t => t.Italic);
        UnderlineButton.IsChecked = FloatingUnderlineButton.IsChecked = texts.Length == 0 ? false : Common(t => t.Underline);
        RefreshTypographyColors(texts);
        foreach (var button in new[] { Align0, Align1, Align2, FloatingAlign0, FloatingAlign1, FloatingAlign2 })
            button.IsChecked = alignment is not null && int.Parse(button.Tag!.ToString()!) == (int)alignment;
        OutlineWidthInput.Value = width is { } w ? (decimal)w : null;
        FontSizeInput.Value = FloatingFontSizeInput.Value = size is { } s ? (decimal)s : null;
        LineSpacingInput.Value = spacing is { } l ? (decimal)l : null;
        var outlineRange = Math.Max(100, texts.Select(t => t.OutlineWidth).DefaultIfEmpty().Max());
        OutlineWidthSlider.Maximum = sameTargets
            ? Math.Max(OutlineWidthSlider.Maximum, outlineRange) : outlineRange;
        OutlineWidthSlider.Value = width ?? Document.SelectedText?.OutlineWidth ?? 0;
        LineSpacingSlider.Value = spacing ?? Document.SelectedText?.LineSpacing ?? 120;
        TypographyHint.IsVisible = texts.Length > 1;
        var family = texts.Length > 0 && texts.All(t => t.FontFamily == texts[0].FontFamily) ? texts[0].FontFamily : null;
        foreach (var input in new[] { FontFamilyInput, FloatingFontFamilyInput })
        {
            if (input.IsKeyboardFocusWithin && sameTargets && (family == _displayedFontFamily || input.Text == family))
                continue;
            if (!sameTargets || family != _displayedFontFamily) input.IsDropDownOpen = false;
            if (family is not null && input.ItemsSource is string[] fonts && !fonts.Contains(family))
                input.ItemsSource = fonts.Append(family).ToArray();
            input.SelectedItem = family;
            input.Text = family ?? "";
            input.PlaceholderText = texts.Length > 1 && family is null ? "หลายค่า" : "ค้นหาฟอนต์";
        }
        _fontTargets = ids;
        _displayedFontFamily = family;
    }

    private void UpdateFloatingToolbar()
    {
        const double edge = 8;
        const double gap = 8;
        var viewport = CanvasWorkspace.Bounds.Size;
        if (Canvas.RegionMode || Canvas.AddMode || Canvas.PaintMode != PaintTool.None || Canvas.IsPopupColorSampling ||
            viewport.Width <= 2 * edge || viewport.Height <= 2 * edge ||
            Canvas.SelectedLetteringOnScreen() is not { } frame || !new Rect(viewport).Intersects(frame))
        {
            FloatingFontFamilyInput.IsDropDownOpen = false;
            FloatingToolbar.IsVisible = false;
            return;
        }

        FloatingToolbar.IsVisible = true;
        FloatingToolbar.IsHitTestVisible = !Canvas.IsPanActive;
        FloatingToolbar.MaxWidth = viewport.Width - 2 * edge;
        FloatingToolbar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = FloatingToolbar.DesiredSize;
        var visibleFrame = frame.Intersect(new Rect(viewport));
        var x = Math.Clamp(visibleFrame.Center.X - size.Width / 2, edge, Math.Max(edge, viewport.Width - edge - size.Width));
        // Leave space for the single-frame rotation handle.
        var above = frame.Top - size.Height - (Document.HasMultipleTexts ? gap : 32);
        var below = frame.Bottom + gap;
        var zoomBarClearance = ZoomBar.IsVisible ? 56 : edge;
        var maxY = Math.Max(edge, viewport.Height - zoomBarClearance - size.Height);
        var y = Math.Clamp(above >= edge ? above : below, edge, maxY);
        CanvasPanel.SetLeft(FloatingToolbar, x);
        CanvasPanel.SetTop(FloatingToolbar, y);
    }
}
