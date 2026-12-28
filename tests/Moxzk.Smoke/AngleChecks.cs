using Moxzk.Desktop.Detection;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Mcp;
using System.Text.Json;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;

namespace Moxzk.Smoke;

internal static class AngleChecks
{
    static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    internal static void Run(string folder)
    {
        Directory.CreateDirectory(folder);
        var bytes = File.ReadAllBytes("tests/fixtures/Image Japan/11_11.webp");
        foreach (var invalid in new byte[][] { [], [1,2,3], bytes[..(bytes.Length/2)] })
        {
            using var bad = new MemoryStream(invalid);
            try { using var unexpected = UiPump.Wait(ImageImport.ReadAsync("same.webp", bad)); }
            catch (Exception e) when (e is ArgumentException or InvalidDataException) { continue; }
            throw new Exception("Bad import accepted");
        }
        using var input = new MemoryStream(bytes);
        try { using var cancelled = UiPump.Wait(ImageImport.ReadAsync("same.webp", input, new(true))); throw new Exception("Cancel ignored"); }
        catch (OperationCanceledException) { }
        input.Position = 0;
        using var imported = UiPump.Wait(ImageImport.ReadAsync("same.webp", input));
        using var second = File.OpenRead("tests/fixtures/Image Japan/17_17.webp");
        using var duplicate = UiPump.Wait(ImageImport.ReadAsync("same.webp", second));
        Check(imported.Document.Id != duplicate.Document.Id, "Same name identity");
        var r = new SourceRegion(Guid.NewGuid(), 834, 923, 360, 110, "テスト")
        {
            Kind = TextRegionKind.FreeText,
            TextShape = new(new(834,943),new(1189,923),new(1194,1013),new(840,1033))
        };
        var sign = r with { X=679, Y=1734, Width=146, Height=71,
            TextShape = new(new(679,1744),new(821,1734),new(825,1795),new(683,1805)) };
        Check(LineAngle.Suggest(sign) == -4 && LineAngle.Suggest(r) == -3.2, "Slope");
        Check(LineAngle.Suggest(r with { Width=172, Height=288 }) == null &&
            LineAngle.Suggest(r with { TextShape=new(new(606,1706),new(758,1706),new(758,1810),new(606,1810)) }) == null &&
            LineAngle.Suggest(r with { Kind=TextRegionKind.Balloon }) == null, "Unexpected suggestion");
        var page = imported.Document with { Regions = [r] };
        var thai = new TextObject(Guid.Empty, r.X, r.Y, r.Width, r.Height, Text: "ทดสอบ", FontSize: 26);
        var auto = AutomaticLettering.InitialAngle(page, r, thai);
        Check(auto.Angle == -3.2 && !TextFitting.Overflows(page, auto), "New Thai lettering slope");
        Check(AutomaticLettering.InitialAngle(page, r, thai with { Angle = 0 }).Angle == 0 &&
            AutomaticLettering.InitialAngle(page, r with { TextId = Guid.NewGuid() }, thai) == thai &&
            AutomaticLettering.InitialAngle(page, r, thai with { Width = 1 }).Angle == null &&
            AutomaticLettering.InitialAngle(page with { Regions = [r, r with { Id = Guid.NewGuid() }] }, r, thai) == thai,
            "Manual angle, existing lettering, overflow or neighbor changed");
        using var http = new HttpClient();
        var window = new MainWindow(new TranslationSettingsStore(Path.Combine(folder, "settings")),
            new GoogleApiClient(http), Path.Combine(folder, "recovery")) { Width=1440, Height=900 };
        window.Show();
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
        var doc = window.Document;
        var canvas = window.FindControl<PageCanvas>("Canvas")!;
        var bridge = new McpWorkspaceBridge(window);
        var documentId = doc.DocumentId;
        var pageId = page.Id;
        var packet = UiPump.Wait(bridge.HandleAsync(new("get_page_translation_packet",
            JsonSerializer.SerializeToElement(new { documentId, pageId }))));
        Check(packet.Ok, packet.Error ?? "MCP packet");
        var sourceStamp = JsonSerializer.Deserialize<JsonElement>(packet.Content!.Single(c => c.Type == "text").Text!)
            .GetProperty("sourceStamp").GetString();
        var applied = UiPump.Wait(bridge.HandleAsync(new("apply_page_translation",
            JsonSerializer.SerializeToElement(new { documentId, pageId, sourceStamp,
                translations = new[] { new { id = r.Id, text = "ทดสอบ" } } }))));
        Check(applied.Ok, applied.Error ?? "MCP application");
        Check(doc.SelectedPage!.Texts.Single().Angle == -3.2, "MCP initial angle");
        doc.Undo();
        Check(doc.SelectedPage!.Texts.IsEmpty, "Undo initial angle with translation");
        doc.SelectRegion(r.Id);
        Check(doc.TryApplyTranslation(doc.CaptureTranslationTarget()!, "ผู้รู้\nอยู่ที่นี่"), "Translation");
        var text = doc.SelectedText! with { Y=1050, FontSize=28, Underline=true, OutlineWidth=3 };
        doc.SelectText(text.Id);
        doc.UpdateText(text);
        doc.EndEdit();
        canvas.Reveal(new(780,880,470,350), true);
        void Frame(string name)
        {
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(folder, name+".png"), PngBitmapEncoderOptions.Default);
        }
        Frame("horizontal");
        var geometry = window.FindControl<Button>("GeometryButton")!;
        geometry.Flyout!.ShowAt(geometry);
        Frame("tools");
        var suggest = window.FindControl<Button>("DetectedAngleButton")!;
        Check(suggest.IsVisible, "Missing suggestion");
        suggest.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        geometry.Flyout.Hide();
        Check(doc.SelectedText!.Angle == -3.2, "Apply slope");
        Frame("suggested");
        doc.Undo();
        Check(doc.SelectedText == text, "Undo slope");
        foreach (var degrees in new[] { -45, -15, 15, 45, 0 })
        {
            if (degrees == 0) window.FindControl<Button>("HorizontalText")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            else window.FindControl<Slider>("AngleSlider")!.Value = degrees;
            doc.EndEdit();
            var rotated = doc.SelectedText!;
            Check(rotated.Angle == degrees, "Slider angle");
            var point = rotated.Rotation().Transform(new(rotated.X+5, rotated.Y+5));
            Check(canvas.LetteringAt(canvas.PageToScreen(point))?.Id == text.Id, "Rotated hit");
            Check(!TextFitting.Overflows(doc.SelectedPage!, rotated), "Unexpected overflow");
            using var png = PageExport.Render(doc.SelectedPage!, imported.Image);
            png.Save(Path.Combine(folder, $"export{degrees}.png"), PngBitmapEncoderOptions.Default);
            Frame($"canvas{degrees}");
            doc.Undo();
            Check(doc.SelectedText == text, "Undo angle");
            if (degrees == 0) break;
            doc.Redo();
            var file = Path.Combine(folder, "rotation.moxzk");
            UiPump.Wait(ProjectFile.SaveAsync(file, doc.CaptureSnapshot()));
            Check(UiPump.Wait(ProjectFile.LoadAsync(file)).Pages.Single().Texts.Single().Angle == degrees, "Reload");
            doc.Undo();
        }
        doc.MarkSaved(doc.CaptureSnapshot());
        window.Close();
        Console.WriteLine("PASS Japanese imports, angle suggestions, Thai rotation, hit, Undo/Redo, export and reload");
    }
}
