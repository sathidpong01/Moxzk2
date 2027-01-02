using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private CancellationTokenSource? _fitCancellation;
    private void RefreshFitState()
    {
        FitTextButton.IsEnabled = FloatingFitTextButton.IsEnabled = Document.SelectedText is not null &&
            _fitCancellation is null && CanManagePages && !Canvas.IsEditingSelection;
        ReflowButton.IsVisible = Document.SelectedPage is { } page && Document.SelectedTexts.Any(t =>
            page.Regions.Any(r => AutomaticLettering.CanArrange(r, t)));
        ReflowButton.IsEnabled = FitTextButton.IsEnabled && CanReadSource;
        var label = Document.HasMultipleTexts ? "ย่ออักษรแต่ละกรอบที่เลือกให้พอดี · เลิกทำได้ทั้งชุด"
            : "ย่ออักษรให้พอดีกรอบ · ไม่ต่ำกว่า 12 px อัตโนมัติ";
        foreach (var button in new[] { FitTextButton, FloatingFitTextButton })
        { ToolTip.SetTip(button, label); Avalonia.Automation.AutomationProperties.SetName(button, label); }
    }
    private void RefreshLayerCommands()
    {
        var page = Document.SelectedPage;
        var ids = Document.SelectedTexts.Select(t => t.Id).ToHashSet();
        var ready = CanManagePages && !Canvas.IsEditingSelection && Document.SelectedRegion is null && page is not null;
        BringForwardButton.IsEnabled = BringToFrontButton.IsEnabled = ready && LetteringLayers.CanMove(page!, ids, forward: true);
        SendBackwardButton.IsEnabled = SendToBackButton.IsEnabled = ready && LetteringLayers.CanMove(page!, ids, forward: false);
        var scope = Document.HasMultipleTexts ? $"ข้อความที่เลือก {ids.Count} กรอบ · คงลำดับภายในชุด · เลิกทำได้ทั้งชุด" : "ข้อความ";
        foreach (var (button, action) in new[] { (BringToFrontButton, "ไปหน้าสุด · Alt+Shift+↑"),
            (BringForwardButton, "ขึ้นหนึ่งชั้น · Alt+↑"), (SendBackwardButton, "ลงหนึ่งชั้น · Alt+↓"),
            (SendToBackButton, "ไปหลังสุด · Alt+Shift+↓") })
        {
            var label = $"{scope} · {action} · ในรายการชั้น";
            ToolTip.SetTip(button, label); Avalonia.Automation.AutomationProperties.SetName(button, label);
        }
    }

    private void ArrangeTextClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEnabled: true } button || !CanManagePages || Canvas.IsEditingSelection ||
            Document.SelectedRegion is not null || Document.SelectedText is null) return;
        CommitPendingEdits();
        var move = button == BringToFrontButton ? LayerMove.Front : button == SendToBackButton ? LayerMove.Back
            : button == BringForwardButton ? LayerMove.Forward : LayerMove.Backward;
        Document.ArrangeSelectedTexts(move);
        var primary = ObjectPicker.Items.OfType<TextListEntry>().FirstOrDefault(item => !item.IsRegion && item.Id == Document.SelectedTextId);
        if (primary is not null) ObjectPicker.ScrollIntoView(primary);
        ObjectPicker.Focus();
        StatusText.Text = "จัดชั้นข้อความที่เลือกแล้ว · คงลำดับภายในชุด · แถวบนอยู่ด้านหน้า · Ctrl+Z ย้อนทั้งชุด";
    }

    private void LayerListKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && e.KeyModifiers == KeyModifiers.None)
        {
            DeleteClicked(sender, e);
            e.Handled = true;
            return;
        }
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
        string language, bool collectMemory, string fontFamily, out bool overflows, bool fitNewLettering = true,
        IReadOnlyDictionary<Guid, LetteringAppearance>? appearances = null, bool preserveSceneText = false)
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
            TextObject lettering; double? size = null; LetteringAppearance? appearance = null;
            if (existing is null && page.Regions.FirstOrDefault(r => r.Id == frame.Target.RegionId) is { } region)
            {
                if (preserveSceneText && region.Kind == TextRegionKind.FreeText && output.Kind == TextRegionKind.BackgroundText)
                {
                    prepared.Add(new(frame.Target, output.Text, null, Kind: output.Kind, PreserveArtwork: true));
                    continue;
                }
                lettering = new TextObject(Guid.Empty, region.X, region.Y, region.Width, region.Height,
                    Text: output.Text, FontFamily: fontFamily, FontSize: TextObject.InitialFontSize(page.PixelWidth));
                if (appearances?.GetValueOrDefault(region.Id) is { } style)
                {
                    appearance = style;
                    lettering = style.Apply(lettering);
                }
                if (fitNewLettering)
                {
                    size = TextFitting.FontSizeToFit(lettering) ?? TextFitting.MinimumAutomaticFontSize;
                    lettering = lettering with { FontSize = size.Value };
                    var effectiveKind = output.Kind ?? region.Kind;
                    if (effectiveKind != TextRegionKind.BackgroundText)
                        lettering = AutomaticLettering.InitialAngle(page, region, lettering);
                    if (appearance?.AutomaticSize is null && !output.Text.Contains('\n') &&
                        effectiveKind != TextRegionKind.BackgroundText)
                        lettering = ThaiLineBreaking.Materialize(lettering);
                }
            }
            else if (existing is not null)
            {
                var nextText = ThaiLineBreaking.RetranslatedText(existing.Text, output.Text);
                lettering = existing with { Text = nextText, Wrap = null };
                if (fitNewLettering && !nextText.Contains('\n'))
                    lettering = ThaiLineBreaking.Materialize(lettering);
            }
            else return false;
            using var layout = PageDrawing.CreateTextLayout(lettering);
            var overflow = TextFitting.Overflows(page, lettering, layout);
            overflows |= overflow;
            TextObject? placed = existing is null && (lettering.Angle.HasValue || lettering.Text != output.Text) ? lettering : null;
            if (!overflow && appearance is { Frame: not null, AutomaticSize: null })
                placed = TextFitting.CenterInSafeFrame(lettering, layout);
            prepared.Add(new(frame.Target, lettering.Text, size, appearance, output.Kind) { NewLettering = placed, Speech = output.Speech });
        }
        return Document.TryApplyPageTranslation(target, prepared, reference, language, reply.Memory, collectMemory, fontFamily);
    }

    private void FrameShortcut(Key key)
    {
        var fromLayers = ObjectPicker.IsKeyboardFocusWithin;
        if (key is Key.C or Key.X)
            Document.CopyFrames(cut: key == Key.X);
        else if (Document.PasteFrames(duplicate: key == Key.D))
        {
            Canvas.SetPaintTool(PaintTool.None);
            Canvas.AddMode = Canvas.PanMode = false;
            Canvas.RegionMode = Document.SelectedRegionId != null || Document.HasRegionGroup;
        }
        if (fromLayers && ObjectPicker.IsEnabled) ObjectPicker.Focus();
        else Canvas.Focus();
    }

    private void CopyStyleClicked(object? sender, RoutedEventArgs e)
    {
        if (Document.HasMultipleTexts || Document.SelectedText is null) return;
        CommitPendingEdits();
        Document.CopyStyle();
        PasteStyleButton.IsEnabled = true;
        StatusText.Text = "คัดลอกรูปแบบแล้ว · เลือกกรอบข้อความเพื่อวางรูปแบบ";
    }

    private void PasteStyleClicked(object? sender, RoutedEventArgs e)
    {
        if (!CanManagePages || Canvas.IsEditingSelection || !Document.HasCopiedStyle) return;
        CommitPendingEdits();
        var count = Document.PasteStyle();
        StatusText.Text = count > 0 ? $"วางรูปแบบแล้ว {count} กรอบ · Ctrl+Z ย้อนทั้งชุด" : "กรอบที่เลือกใช้รูปแบบนี้อยู่แล้ว";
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

    private async void FitTextClicked(object? sender, RoutedEventArgs e) => await FitSelectedAsync();

    public async Task FitSelectedAsync()
    {
        if (_fitCancellation is not null || !CanManagePages || Canvas.IsEditingSelection) return;
        CommitPendingEdits();
        var selected = Document.SelectedTexts.ToArray();
        if (selected.Length == 0 || Document.SelectedPage is not { } fitPage) return;
        var snapshot = Document.CaptureSnapshot();
        using var cancellation = new CancellationTokenSource();
        _fitCancellation = cancellation;
        void CancelFit() => cancellation.Cancel();
        Document.Changed += CancelFit;
        RefreshDocument();
        StatusText.Text = $"กำลังย่ออักษรให้พอดี {selected.Length} กรอบ · กดหยุดเพื่อยกเลิก";
        try
        {
            var result = await Task.Run(() =>
            {
                var sizes = new Dictionary<Guid, double>();
                var failed = 0;
                foreach (var text in selected)
                {
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (TextFitting.FontSizeToFit(fitPage, text, cancellation.Token) is { } size) sizes.Add(text.Id, size);
                    else failed++;
                }
                return (Sizes: sizes, Failed: failed);
            }, cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (_closed) return;
            if (snapshot.DocumentId != Document.DocumentId || snapshot.Revision != Document.Revision || !CanManagePages || Canvas.IsEditingSelection)
            { StatusText.Text = ""; NotifyObsolete(Controls.ToastActivity.Fit, "ไม่ได้ใช้ผลย่ออักษร", "งานหรือการเลือกเปลี่ยนระหว่างย่ออักษร"); return; }
            Document.Changed -= CancelFit;
            var changed = Document.UpdateSelectedFontSizes(result.Sizes);
            StatusText.Text = "";
            if (result.Failed > 0)
                Notify(Controls.ToastActivity.Fit, Controls.ToastKind.Warning, $"ยังไม่พอดี {result.Failed} กรอบ",
                    $"ย่ออักษรแล้ว {changed} กรอบ", "เพิ่มความกว้าง/สูงในตำแหน่งและขนาด หรือปรับระยะบรรทัด กรอบที่ยังล้นเก็บขนาดอักษรเดิมไว้");
            else if (changed == 0) Notify(Controls.ToastActivity.Fit, Controls.ToastKind.Information, "ทุกกรอบพอดีแล้ว");
            else Notify(Controls.ToastActivity.Fit, Controls.ToastKind.Success, $"ย่ออักษรให้พอดี {changed} กรอบแล้ว", "Ctrl+Z ย้อนทั้งชุด");
        }
        catch (OperationCanceledException)
        {
            if (!_closed && snapshot.DocumentId == Document.DocumentId)
            {
                StatusText.Text = "";
                if (snapshot.Revision == Document.Revision)
                    Notify(Controls.ToastActivity.Fit, Controls.ToastKind.Stopped, "หยุดย่ออักษรแล้ว");
                else NotifyObsolete(Controls.ToastActivity.Fit, "ไม่ได้ใช้ผลย่ออักษร", "งานหรือการเลือกเปลี่ยนระหว่างย่ออักษร");
            }
        }
        catch (Exception)
        {
            if (!_closed)
            {
                StatusText.Text = "";
                Notify(Controls.ToastActivity.Fit, Controls.ToastKind.Error, "ย่ออักษรไม่สำเร็จ", "งานเดิมยังอยู่",
                    "ตรวจแบบอักษรและขนาดกรอบ แล้วลองอีกครั้ง");
            }
        }
        finally
        {
            Document.Changed -= CancelFit;
            _fitCancellation = null;
            if (!_closed) RefreshDocument();
        }
    }
}
