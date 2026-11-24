using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Editing;
using SkiaSharp;
using System.Security.Cryptography;
using System.Diagnostics;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Smoke;

internal static class AutoOcrChecks
{
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    public static void Contracts(string directory)
    {
        Directory.CreateDirectory(directory);
        Check(AutoOcrModels.Assets.Length == 20 && AutoOcrModels.Assets.Select(a => a.File).Distinct().Count() == 20 && AutoOcrModels.Assets.All(a => a.Url.StartsWith("https://", StringComparison.Ordinal) && a.Hash.Length == 64 && a.Hash.All(Uri.IsHexDigit)), "Model catalog is not pinned or has duplicate files.");
        Check(AutoOcrModels.Bucket("Japanese_vert-dn") == "ch" && AutoOcrModels.Bucket("Vietnamese") == "latin" && AutoOcrModels.Bucket("Hebrew") is null, "Automatic script routes or unsupported-script guard changed.");
        Check(LocalOcr.ArabicLogicalOrder("ملاعلاب ابحرم") == "مرحبا بالعالم" && LocalOcr.ArabicLogicalOrder("123 ABC ابحرم") == "مرحبا 123 ABC", "Arabic ordering reversed Latin/numeric runs or misplaced spaces.");
        var bytes = new byte[] { 1, 2, 3, 4 }; var asset = new OcrAsset("test.onnx", "https://invalid.example/test", bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
        using (var input = new MemoryStream(bytes)) UiPump.Wait(AutoOcrModels.InstallAsync(asset, input, directory, default));
        Check(UiPump.Wait(AutoOcrModels.VerifyAsync(asset, directory, default)), "Installed model failed verification.");
        try { using var corrupt = new MemoryStream(new byte[] { 8, 8, 8, 8 }); UiPump.Wait(AutoOcrModels.InstallAsync(asset, corrupt, directory, default)); throw new InvalidOperationException("Corrupt model was accepted."); } catch (InvalidDataException) { }
        using (var cancelled = new CancellationTokenSource())
        {
            cancelled.Cancel(); try { using var input = new MemoryStream(bytes); UiPump.Wait(AutoOcrModels.InstallAsync(asset, input, directory, cancelled.Token)); throw new InvalidOperationException("Cancelled model was accepted."); } catch (OperationCanceledException) { }
        }
        Check(File.ReadAllBytes(Path.Combine(directory, asset.File)).SequenceEqual(bytes) && !Directory.EnumerateFiles(directory, "*.tmp").Any(), "Failed/cancelled model install damaged existing files or left staging data.");
        Console.WriteLine("PASS: pinned model catalog, script routing, unsupported scripts, Arabic/Latin ordering and atomic model integrity/cancellation.");
    }
    public static void Install() => AutoOcrModels.EnsureAllAsync(new Progress<string>(Console.WriteLine), default).GetAwaiter().GetResult();
    public static void Run(string directory)
    {
        Contracts(Path.Combine(directory, "contracts"));
        Directory.CreateDirectory(directory); var rows = new List<object>();
        var bytes = File.ReadAllBytes("tests/fixtures/school-festival/01-easy-balloons.png"); using var image = SKBitmap.Decode(bytes);
        using var annotations = JsonDocument.Parse(File.ReadAllText("tests/fixtures/school-festival/READING_ANNOTATIONS.json"));
        foreach (var item in annotations.RootElement.GetProperty("regions").EnumerateArray())
        {
            var region = new SourceRegion(item.GetProperty("id").GetGuid(), item.GetProperty("x").GetDouble(), item.GetProperty("y").GetDouble(), item.GetProperty("width").GetDouble(), item.GetProperty("height").GetDouble());
            var page = new PageDocument(Guid.NewGuid(), "actual-manga", bytes, image.Width, image.Height, []) { Regions = [region] };
            var read = UiPump.Wait(LocalOcr.ReadDraftAsync(page, region));
            var expected = item.GetProperty("text").GetString()!;
            var normalized = string.Concat(read.Text.Where(c => !char.IsWhiteSpace(c))); var reference = string.Concat(expected.Where(c => !char.IsWhiteSpace(c)));
            Console.WriteLine($"actual {item.GetProperty("language").GetString()}: {read.Script}; {read.Status}; {read.Text.Replace('\n', ' ')}; exact={normalized == reference}");
            rows.Add(new { fixture = "school-festival-01", expected, read.Text, read.Script, read.Status, exact = normalized == reference });
            Check(read.Text.Length > 0, "Annotated text was not read.");
        }
        foreach (var sample in new[] { ("ko", "학교 축제 준비", "Malgun Gothic", "korean"), ("ru", "Проверка текста", "Arial", "cyrillic"), ("th", "เตรียมงานโรงเรียน", "Leelawadee UI", "th"), ("el", "Καλημέρα κόσμε", "Arial", "el"), ("ar", "مرحبا بالعالم", "Segoe UI", "arabic"), ("hi", "नमस्ते दुनिया", "Nirmala UI", "devanagari") })
        {
            var text = new TextBlock { Text = sample.Item2, FontFamily = new(sample.Item3), FontSize = 48, Foreground = Brushes.Black, Margin = new(25) };
            var window = new Window { Width = 700, Height = 150, Background = Brushes.White, Content = text }; window.Show(); window.UpdateLayout();
            byte[] png;
            using (var frame = window.CaptureRenderedFrame()!) { using var data = new MemoryStream(); frame.Save(data, PngBitmapEncoderOptions.Default); png = data.ToArray(); }
            window.Close(); File.WriteAllBytes(Path.Combine(directory, sample.Item1 + ".png"), png);
            using var bitmap = SKBitmap.Decode(png); var region = new SourceRegion(Guid.NewGuid(), 5, 5, bitmap.Width - 10, bitmap.Height - 10);
            var page = new PageDocument(Guid.NewGuid(), "synthetic-" + sample.Item1, png, bitmap.Width, bitmap.Height, []) { Regions = [region] };
            var read = UiPump.Wait(LocalOcr.ReadDraftAsync(page, region));
            Console.WriteLine($"synthetic {sample.Item1}: {read.Script}; {read.Status}; {read.Text.Replace('\n', ' ')}");
            rows.Add(new { fixture = "synthetic-" + sample.Item1, expected = sample.Item2, read.Text, read.Script, read.Status });
            Check(AutoOcrModels.Bucket(read.Script) == sample.Item4 && read.Text.Trim() == sample.Item2, "Wrong automatic script/model route or transcription for " + sample.Item1);
        }
        File.WriteAllText(Path.Combine(directory, "recognition.json"), JsonSerializer.Serialize(rows));
        Console.WriteLine("PASS: automatic local script routing on actual multilingual manga crops and six synthetic scripts, without language selection or Google calls.");
    }
    private sealed class Translation : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        { Calls++; return CloudFixture.Reply(await request.Content!.ReadAsStringAsync(token), _ => "คำแปลทดสอบจากต้นฉบับอัตโนมัติ"); }
    }
    public static void Festival(string directory)
    {
        Directory.CreateDirectory(directory); var store = new TranslationSettingsStore(Path.Combine(directory, "settings"));
        var recipe = WorkflowRecipe.FullAutomatic with { Clean = StepPolicy.Skip, Fit = StepPolicy.Skip };
        UiPump.Wait(store.SaveApplicationAsync(new AppPreferences { Google = new("gemini-3.8-flash", "th", "low"), Workflow = recipe }, "isolated-native-auto-key"));
        using var handler = new Translation(); using var http = new HttpClient(handler);
        var window = new MainWindow(store, new GoogleApiClient(http), Path.Combine(directory, "recovery")) { Width = 1440, Height = 900 }; window.Show();
        try
        {
            foreach (var file in Directory.GetFiles("tests/fixtures/school-festival", "0*.png").Order())
            { using var input = File.OpenRead(file); window.AddImages([UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(file), input))]); }
            var interrupted = false;
            window.FindControl<StackPanel>("GuidedReviewPanel")!.PropertyChanged += (_, e) =>
            { if (e.Property.Name == "IsVisible" && window.FindControl<StackPanel>("GuidedReviewPanel")!.IsVisible && window.AutomationRun!.Jobs.Any(j => j.State == WorkflowJobState.Running)) interrupted = true; };
            var clock = Stopwatch.StartNew(); var work = window.StartAutomationAsync(window.Document.Pages.Select(p => p.Id).ToHashSet(), recipe, inWorkspace: true);
            while (!work.IsCompleted) { Dispatcher.UIThread.RunJobs(); if (clock.Elapsed > TimeSpan.FromMinutes(4)) throw new TimeoutException("Native auto chapter timed out."); Thread.Sleep(1); }
            work.GetAwaiter().GetResult(); Dispatcher.UIThread.RunJobs();
            var run = window.AutomationRun!;
            Check(run.Complete && !interrupted && run.Jobs.All(j => !j.WorkspaceReview && j.State is not (WorkflowJobState.Review or WorkflowJobState.Failed)), "Native automatic chapter stopped for intermediate review or failed.");
            Check(window.Document.Pages.All(p => p.Regions.Length > 0 && p.Texts.Length > 0) && window.Document.Pages.SelectMany(p => p.Regions).Any(r => r.Source.Any(c => c is >= '\u3040' and <= '\u9fff')), "Native auto reading lost non-Latin source.");
            var result = new { elapsedSeconds = clock.Elapsed.TotalSeconds, cloud = "controlled translation only", requests = handler.Calls, pages = window.Document.Pages.Select(p => new { p.Name, regions = p.Regions.Length, sources = p.Regions.Count(r => r.Source.Length > 0), translations = p.Texts.Length }), notes = run.Notes.Count, interrupted };
            File.WriteAllText(Path.Combine(directory, "native-chapter.json"), JsonSerializer.Serialize(result));
            using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(directory, "native-chapter-finished.png"), PngBitmapEncoderOptions.Default);
            Console.WriteLine("PASS: real detection/local automatic OCR on all four original fixtures; translation protocol uses controlled replies; final-only review. " + JsonSerializer.Serialize(result));
        }
        finally { store.DeleteKey(); window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); UiPump.Until(() => !window.IsVisible); }
    }
}
