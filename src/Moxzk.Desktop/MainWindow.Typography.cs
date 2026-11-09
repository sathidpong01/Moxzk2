using Avalonia.Controls;
using Avalonia.Media;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private void RefreshTypography()
    {
        var texts = Document.SelectedTexts.ToArray();
        T? Common<T>(Func<Editing.TextObject, T> read) where T : struct =>
            texts.Length > 0 && texts.All(t => EqualityComparer<T>.Default.Equals(read(t), read(texts[0]))) ? read(texts[0]) : null;
        var size = Common(t => t.FontSize);
        var spacing = Common(t => t.LineSpacing);
        var width = Common(t => t.OutlineWidth);
        var outlineColor = Common(t => t.OutlineColor);
        var color = Common(t => t.Color);
        var alignment = Common(t => t.Alignment);
        BoldButton.IsChecked = FloatingBoldButton.IsChecked = texts.Length == 0 ? false : Common(t => t.Bold);
        ItalicButton.IsChecked = FloatingItalicButton.IsChecked = texts.Length == 0 ? false : Common(t => t.Italic);
        UnderlineButton.IsChecked = FloatingUnderlineButton.IsChecked = texts.Length == 0 ? false : Common(t => t.Underline);
        OutlineButton.Classes.Set("active", width > 0);
        OutlineButton.Classes.Set("mixed", texts.Length > 1 && width is null);
        BlackOutlineButton.Classes.Set("active", outlineColor == 0xFF000000);
        WhiteOutlineButton.Classes.Set("active", outlineColor == 0xFFFFFFFF);
        BlackColorButton.Classes.Set("active", color == 0xFF000000);
        WhiteColorButton.Classes.Set("active", color == 0xFFFFFFFF);
        ColorButton.Classes.Set("mixed", texts.Length > 1 && color is null);
        ColorMixedMark.IsVisible = texts.Length > 1 && color is null;
        ColorSwatch.Background = color is { } value ? new SolidColorBrush(Color.FromUInt32(value)) : Brushes.Transparent;
        foreach (var button in new[] { Align0, Align1, Align2, FloatingAlign0, FloatingAlign1, FloatingAlign2 })
            button.IsChecked = alignment is not null && int.Parse(button.Tag!.ToString()!) == (int)alignment;
        OutlineWidthInput.Value = width is { } w ? (decimal)w : null;
        FontSizeInput.Value = size is { } s ? (decimal)s : null;
        LineSpacingInput.Value = spacing is { } l ? (decimal)l : null;
        var outlineRange = Math.Max(100, texts.Select(t => t.OutlineWidth).DefaultIfEmpty().Max());
        OutlineWidthSlider.Maximum = OutlineButton.Flyout?.IsOpen == true
            ? Math.Max(OutlineWidthSlider.Maximum, outlineRange) : outlineRange;
        OutlineWidthSlider.Value = width ?? Document.SelectedText?.OutlineWidth ?? 0;
        LineSpacingSlider.Value = spacing ?? Document.SelectedText?.LineSpacing ?? 120;
        OutlineWidthLabel.Text = width is null && texts.Length > 1 ? "ความหนา · หลายค่า / Mixed" : "ความหนาขอบด้านนอก (px)";
        LineSpacingLabel.Text = spacing is null && texts.Length > 1 ? "ระยะบรรทัด · หลายค่า / Mixed" : "ระยะบรรทัด";
        ToolTip.SetTip(SpacingButton, spacing is { } percent ? $"ระยะบรรทัด {percent:0.##}% / Line spacing" : "ระยะบรรทัด · หลายค่า / Mixed line spacing");
        TypographyHint.IsVisible = texts.Length > 1;
        var ids = texts.Select(t => t.Id).ToArray();
        if (!FontFamilyInput.IsKeyboardFocusWithin || !_fontTargets.SequenceEqual(ids))
        {
            var family = texts.Length > 0 && texts.All(t => t.FontFamily == texts[0].FontFamily) ? texts[0].FontFamily : null;
            if (family is not null && FontFamilyInput.ItemsSource is string[] fonts && !fonts.Contains(family))
                FontFamilyInput.ItemsSource = fonts.Append(family).ToArray();
            FontFamilyInput.SelectedItem = family;
            FontFamilyInput.Text = family ?? "";
            FontFamilyInput.PlaceholderText = texts.Length > 1 && family is null ? "หลายค่า / Mixed fonts" : "ค้นหาฟอนต์";
            _fontTargets = ids;
        }
    }
}
