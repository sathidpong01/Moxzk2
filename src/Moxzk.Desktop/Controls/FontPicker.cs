using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace Moxzk.Desktop.Controls;

public sealed class FontPicker : AutoCompleteBox
{
    private TextBox? _editor;
    private bool _openingFontList;

    protected override Type StyleKeyOverride => typeof(AutoCompleteBox);

    public FontPicker()
    {
        TextFilter = (query, font) => _openingFontList ||
            font?.Contains(query ?? "", StringComparison.CurrentCultureIgnoreCase) == true;
        ItemTemplate = new FuncDataTemplate<string>((fontName, _) =>
        {
            var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
            var nameBlock = new TextBlock
            {
                Text = fontName ?? "",
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            var preview = new TextBlock
            {
                Text = "กข Aa",
                FontSize = 13,
                Opacity = 0.78,
                VerticalAlignment = VerticalAlignment.Center
            };
            if (!string.IsNullOrWhiteSpace(fontName))
            {
                try { preview.FontFamily = new FontFamily($"{fontName}, Segoe UI, Leelawadee UI"); }
                catch (ArgumentException) { }
            }
            Grid.SetColumn(preview, 1);
            grid.Children.Add(nameBlock);
            grid.Children.Add(preview);
            return grid;
        });
        AddHandler(PointerPressedEvent, SelectFontNameOnEntry, RoutingStrategies.Tunnel);
        AddHandler(Button.ClickEvent, ToggleFontList);
    }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);
        _editor = e.NameScope.Find<TextBox>("PART_TextBox");
    }

    private void SelectFontNameOnEntry(object? sender, PointerPressedEventArgs e)
    {
        if (_editor is not { IsFocused: false } editor || e.Source is not Visual source ||
            (source != editor && !editor.IsVisualAncestorOf(source)) ||
            InnerRightContent is Visual arrow && (source == arrow || arrow.IsVisualAncestorOf(source)) ||
            !e.GetCurrentPoint(editor).Properties.IsLeftButtonPressed ||
            e.KeyModifiers != KeyModifiers.None) return;

        // The TextBox would otherwise move its caret after AutoCompleteBox selects the name.
        if (!editor.Focus(NavigationMethod.Pointer)) return;
        editor.SelectAll();
        e.Handled = true;
    }

    private void ToggleFontList(object? sender, RoutedEventArgs e)
    {
        if (e.Source != InnerRightContent) return;
        ToggleFontList();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && (e.Key == Key.F4 || e.Key == Key.Down && e.KeyModifiers == KeyModifiers.Alt))
        {
            ToggleFontList();
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    private void ToggleFontList()
    {
        if (IsDropDownOpen) { IsDropDownOpen = false; return; }
        _editor?.Focus();
        // With zero population delay, opening filters synchronously. Later typing uses the normal filter.
        _openingFontList = true;
        try { IsDropDownOpen = true; }
        finally { _openingFontList = false; }
    }
}
