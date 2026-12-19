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
using System.Text;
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
        Check(AutoOcrModels.Assets.Length == 24 && AutoOcrModels.Assets.Select(a => a.File).Distinct().Count() == AutoOcrModels.Assets.Length && AutoOcrModels.Assets.All(a => a.Url.StartsWith("https://", StringComparison.Ordinal) && a.Hash.Length == 64 && a.Hash.All(Uri.IsHexDigit)), "Model catalog is not pinned or has duplicate files.");
        Check(AutoOcrModels.ForBucket("ja").Length == 4, "Manga OCR must have an encoder, two decoder stages and vocabulary.");
        Check(AutoOcrModels.Bucket("Japanese_vert-dn") == "ch" && AutoOcrModels.Bucket("Vietnamese") == "latin" && AutoOcrModels.Bucket("Hebrew") is null, "Automatic script routes or unsupported-script guard changed.");
        Check(LocalOcr.ArabicLogicalOrder("ملاعلاب ابحرم") == "مرحبا بالعالم" && LocalOcr.ArabicLogicalOrder("123 ABC ابحرم") == "مرحبا 123 ABC", "Arabic ordering reversed Latin/numeric runs or misplaced spaces.");
        Check(!LocalOcr.IsUsableOutsideText("ت", new("Arabic", "arabic"), .95f) &&
            !LocalOcr.IsUsableOutsideText("ا\n****", new("Arabic", "arabic"), .85f) &&
            LocalOcr.IsUsableOutsideText("مرحبا بالعالم", new("Arabic", "arabic"), .95f) &&
            LocalOcr.IsUsableOutsideText("พื้นที่", new("Thai", "th"), .95f) &&
            LocalOcr.IsUsableOutsideText("วิ่ง!", new("Thai", "th"), .92f),
            "FreeText script plausibility filter broke Arabic noise rejection or valid Arabic/Thai text.");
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

    public static void JapaneseFixture(string directory)
    {
        Check(AutoOcrModels.ClassifierInstalled && AutoOcrModels.JapaneseInstalled, "Prepare the automatic OCR models before running the Japanese fixture.");
        Directory.CreateDirectory(directory);
        // Source-pixel rectangles from detector output, with dialogue transcribed from the original fixture.
        (int Page, int X, int Y, int Width, int Height, string Text)[] samples =
        [
            (1, 271, 55, 44, 92, "うわもう買ったん!?"),
            (1, 394, 73, 66, 109, "昨日帰ってからコンビニ行ったら置いてあった!"),
            (1, 247, 252, 79, 104, "住んでるとこ峠の先だもんなー"),
            (1, 90, 593, 64, 111, "3000人のうち俺たち中学2年生は"),
            (2, 125, 497, 39, 62, "行ってきまーす。"),
            (3, 52, 528, 82, 134, "おはようございます。"),
            (4, 321, 549, 41, 76, "よくバスで寝れるなー。"),
            (5, 57, 181, 42, 106, "ありがとうございました。"),
            (5, 305, 588, 42, 111, "え、あんちゃん?"),
            (6, 282, 58, 28, 86, "すごいよな!"),
            (6, 409, 373, 99, 170, "お高く止まって俺らのこと見下してんだろーな。"),
            (6, 85, 631, 28, 52, "あー..."),
            (7, 289, 98, 59, 98, "しゅんぺーも見た!?"),
            (8, 258, 507, 85, 144, "いつ見ても勉強してんなー。"),
            (9, 286, 101, 47, 64, "別に無いか..."),
            (10, 371, 41, 105, 246, "自販機無くなってる!!"),
            (11, 366, 277, 82, 113, "学校から遠い分早起きしないといけないとか"),
            (11, 82, 398, 98, 141, "学校近くの奴らはまだ寝てんだろうなー。")
        ];
        var results = new List<object>();
        var mismatches = new List<int>();
        foreach (var group in samples.GroupBy(sample => sample.Page))
        {
            var path = Path.Combine("tests", "fixtures", "Image Japan", $"{group.Key}.png");
            var bytes = File.ReadAllBytes(path);
            using var bitmap = SKBitmap.Decode(bytes);
            var page = new PageDocument(Guid.NewGuid(), Path.GetFileName(path), bytes, bitmap.Width, bitmap.Height, []);
            foreach (var sample in group)
            {
                var region = new SourceRegion(Guid.NewGuid(), sample.X, sample.Y, sample.Width, sample.Height)
                    { Kind = group.Key == 3 || (group.Key == 5 && sample.X == 305) ? TextRegionKind.Unknown : TextRegionKind.Balloon };
                var read = UiPump.Wait(LocalOcr.ReadDraftAsync(page, region));
                var exact = read.Status == "readable" && read.Script.StartsWith("Japanese", StringComparison.Ordinal) && read.Text == sample.Text;
                if (!exact) mismatches.Add(group.Key);
                results.Add(new { sample.Page, sample.X, sample.Y, Expected = sample.Text, read.Text, read.Script, Exact = exact });
            }
        }
        File.WriteAllText(Path.Combine(directory, "japanese-recognition.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
        Check(mismatches.Count == 0, $"Japanese transcriptions differed on pages {string.Join(", ", mismatches)}.");
        Console.WriteLine($"PASS: {samples.Length} annotated Japanese crops, including multi-column reading order and ambiguous script routing.");
    }

    public static void ChineseFixture(string directory)
    {
        Check(AutoOcrModels.ClassifierInstalled && AutoOcrModels.JapaneseInstalled &&
            AutoOcrModels.ForBucket("ch").All(asset => File.Exists(Path.Combine(AutoOcrModels.DirectoryPath, asset.File))),
            "Prepare the automatic OCR models before running the Chinese fixture.");
        Directory.CreateDirectory(directory);
        // Source-pixel rectangles from detector output. Compare letters and numbers
        // while allowing the recognizer to vary punctuation and full-width forms.
        (string File, int X, int Y, int Width, int Height, TextRegionKind Kind, string Expected)[] samples =
        [
            ("03_2", 617, 156, 123, 174, TextRegionKind.Balloon, "哇哦"),
            ("03_2", 727, 786, 118, 226, TextRegionKind.Balloon, "第一次剪得这么短"),
            ("03_2", 202, 1182, 192, 317, TextRegionKind.Balloon, "要是剪个头发就突然变得超级受欢迎可咋办"),
            ("04_3", 314, 156, 142, 179, TextRegionKind.Balloon, "丸山你剪头发啦不错嘛"),
            ("04_3", 161, 202, 75, 198, TextRegionKind.Balloon, "很适合你哦"),
            ("05_4", 1082, 777, 295, 681, TextRegionKind.FreeText, "好可爱"),
            ("06_5", 597, 1501, 115, 228, TextRegionKind.Balloon, "等等"),
            ("07_6", 469, 1255, 86, 122, TextRegionKind.Balloon, "嗯"),
            ("08_7", 370, 692, 136, 222, TextRegionKind.Balloon, "四边好可怜"),
            ("09_8", 25, 156, 339, 712, TextRegionKind.FreeText, "好可爱"),
            ("11_10", 990, 1458, 73, 103, TextRegionKind.Balloon, "嗯"),
            ("11_10", 164, 1544, 65, 151, TextRegionKind.Balloon, "哦"),
            ("12_11", 1137, 294, 80, 122, TextRegionKind.Balloon, "那么"),
            ("12_11", 240, 667, 81, 148, TextRegionKind.Balloon, "我"),
            ("12_11", 1034, 942, 140, 167, TextRegionKind.FreeText, "话说回来现在流行单挑吗"),
            ("20_19", 787, 134, 118, 390, TextRegionKind.Balloon, "丸山"),
            ("20_19", 1121, 683, 140, 259, TextRegionKind.Balloon, "对不起没想到你会就这样闯进来"),
            ("31_img_002", 930, 843, 171, 348, TextRegionKind.Balloon, "啊那要不要去卡拉OK"),
            ("27_26", 116, 144, 92, 49, TextRegionKind.FreeText, "后记"),
            ("27_26", 116, 310, 305, 43, TextRegionKind.FreeText, "这个标题代表着")
        ];
        var results = new List<object>();
        var mismatches = new List<string>();
        foreach (var group in samples.GroupBy(sample => sample.File))
        {
            var path = Path.Combine("tests", "fixtures", "Image Chinese", group.Key + ".webp");
            var bytes = File.ReadAllBytes(path);
            using var bitmap = SKBitmap.Decode(bytes);
            var page = new PageDocument(Guid.NewGuid(), Path.GetFileName(path), bytes, bitmap.Width, bitmap.Height, []);
            foreach (var sample in group)
            {
                var region = new SourceRegion(Guid.NewGuid(), sample.X, sample.Y, sample.Width, sample.Height) { Kind = sample.Kind };
                var read = UiPump.Wait(LocalOcr.ReadDraftAsync(page, region));
                var exact = read.Status == "readable" && Normalize(read.Text) == Normalize(sample.Expected);
                if (!exact) mismatches.Add($"{page.Name} at {sample.X},{sample.Y}");
                results.Add(new { page.Name, sample.X, sample.Y, sample.Expected, read.Text, read.Script, Exact = exact });
            }
        }
        File.WriteAllText(Path.Combine(directory, "chinese-recognition.json"), JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true }));
        Check(mismatches.Count == 0, $"Chinese transcriptions differed in {string.Join(", ", mismatches)}.");

        // Uncleaned Japanese SFX / speedline crops on Chinese pages must not emit garbled Arabic/Latin/digits.
        (string File, int X, int Y, int Width, int Height)[] suppressedNoise =
        [
            ("03_2", 1223, 694, 134, 356),
            ("05_4", 113, 786, 139, 151),
            ("06_5", 400, 0, 46, 166),
            ("06_5", 988, 160, 68, 99),
            ("08_7", 629, 1509, 50, 90),
            ("10_9", 361, 1418, 60, 117),
            ("11_10", 1078, 50, 131, 167),
            ("11_10", 1103, 1726, 176, 117)
        ];
        foreach (var group in suppressedNoise.GroupBy(item => item.File))
        {
            var path = Path.Combine("tests", "fixtures", "Image Chinese", group.Key + ".webp");
            var bytes = File.ReadAllBytes(path);
            using var bitmap = SKBitmap.Decode(bytes);
            var page = new PageDocument(Guid.NewGuid(), Path.GetFileName(path), bytes, bitmap.Width, bitmap.Height, []);
            foreach (var item in group)
            {
                var region = new SourceRegion(Guid.NewGuid(), item.X, item.Y, item.Width, item.Height) { Kind = TextRegionKind.FreeText };
                var read = UiPump.Wait(LocalOcr.ReadDraftAsync(page, region));
                Check(read.Status == "empty", $"Uncleaned SFX/speedline noise produced garbled text in {page.Name} at {item.X},{item.Y}: '{read.Text}' ({read.Script}).");
                if (OperatingSystem.IsWindows())
                {
                    var oneRead = UiPump.Wait(LocalOcr.ReadLocalAsync(page, region, ReadingEngine.OneOcr, allowEmpty: true, default));
                    Check(oneRead.Status == "empty", $"OneOCR emitted SFX/speedline noise in {page.Name} at {item.X},{item.Y}: '{oneRead.Text}'.");
                }
            }
        }

        // OneOCR live-workflow Chinese vertical/dialogue regression checks.
        if (OperatingSystem.IsWindows())
        {
            (string File, int X, int Y, int Width, int Height, TextRegionKind Kind, string Expected)[] oneOcrSamples =
            [
                ("04_3", 277, 701, 135, 226, TextRegionKind.Balloon, "为什么因为你们三个总是在一起啊"),
                ("05_4", 1082, 777, 295, 681, TextRegionKind.FreeText, "好可爱"),
                ("09_8", 25, 156, 339, 712, TextRegionKind.FreeText, "好可爱"),
                ("11_10", 164, 1544, 65, 151, TextRegionKind.Balloon, "哦"),
                ("12_11", 1034, 942, 140, 167, TextRegionKind.FreeText, "话说回来现在流行单挑吗")
            ];
            foreach (var group in oneOcrSamples.GroupBy(item => item.File))
            {
                var path = Path.Combine("tests", "fixtures", "Image Chinese", group.Key + ".webp");
                var bytes = File.ReadAllBytes(path);
                using var bitmap = SKBitmap.Decode(bytes);
                var page = new PageDocument(Guid.NewGuid(), Path.GetFileName(path), bytes, bitmap.Width, bitmap.Height, []);
                foreach (var item in group)
                {
                    var region = new SourceRegion(Guid.NewGuid(), item.X, item.Y, item.Width, item.Height) { Kind = item.Kind };
                    var read = UiPump.Wait(LocalOcr.ReadLocalAsync(page, region, ReadingEngine.OneOcr, allowEmpty: true, default));
                    Check(read.Status == "readable" && Normalize(read.Text) == Normalize(item.Expected),
                        $"OneOCR Chinese regression in {page.Name} at {item.X},{item.Y}: expected '{item.Expected}', got '{read.Text}'.");
                }
            }
        }
        Console.WriteLine($"PASS: {samples.Length} annotated Chinese crops (including tilted vertical FreeText and short balloons) plus {suppressedNoise.Length} suppressed SFX/speedline noise crops (Auto + OneOCR).");

        static string Normalize(string value) => string.Concat(value.Normalize(NormalizationForm.FormKC).Where(char.IsLetterOrDigit));
    }

    public static void Run(string directory)
    {
        Contracts(Path.Combine(directory, "contracts"));
        Directory.CreateDirectory(directory); var rows = new List<object>();
        var bytes = File.ReadAllBytes(HardTestFixtures.Page(1)); using var image = SKBitmap.Decode(bytes);
        foreach (var (region, expected) in HardTestFixtures.Dialogue())
        {
            var page = new PageDocument(Guid.NewGuid(), "actual-manga", bytes, image.Width, image.Height, []) { Regions = [region] };
            var read = UiPump.Wait(LocalOcr.ReadDraftAsync(page, region));
            var normalized = string.Concat(read.Text.Where(c => !char.IsWhiteSpace(c))); var reference = string.Concat(expected.Where(c => !char.IsWhiteSpace(c)));
            Console.WriteLine($"hard-test page 1: {read.Script}; {read.Status}; {read.Text.Replace('\n', ' ')}; exact={normalized == reference}");
            rows.Add(new { fixture = "hard-test-1", expected, read.Text, read.Script, read.Status, exact = normalized == reference });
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
        Console.WriteLine("PASS: automatic local script routing on annotated chapter dialogue and six synthetic scripts, without language selection or Google calls.");
    }
    private sealed class Translation : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        { Calls++; return CloudFixture.Reply(await request.Content!.ReadAsStringAsync(token), _ => "คำแปลทดสอบจากต้นฉบับอัตโนมัติ"); }
    }
    public static void HardTestSample(string directory)
    {
        Directory.CreateDirectory(directory); var store = new TranslationSettingsStore(Path.Combine(directory, "settings"));
        var recipe = WorkflowRecipe.FullAutomatic with { Clean = StepPolicy.Skip, Fit = StepPolicy.Skip };
        UiPump.Wait(store.SaveApplicationAsync(new AppPreferences { Google = new("gemini-3.8-flash", "th", "low"), Workflow = recipe }, "isolated-native-auto-key"));
        using var handler = new Translation(); using var http = new HttpClient(handler);
        var window = new MainWindow(store, new GoogleApiClient(http), Path.Combine(directory, "recovery")) { Width = 1440, Height = 900 }; window.Show();
        try
        {
            foreach (var file in HardTestFixtures.Sample())
            { using var input = File.OpenRead(file); window.AddImages([UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(file), input))]); }
            var interrupted = false;
            window.FindControl<StackPanel>("GuidedReviewPanel")!.PropertyChanged += (_, e) =>
            { if (e.Property.Name == "IsVisible" && window.FindControl<StackPanel>("GuidedReviewPanel")!.IsVisible && window.AutomationRun!.Jobs.Any(j => j.State == WorkflowJobState.Running)) interrupted = true; };
            var clock = Stopwatch.StartNew(); var work = window.StartAutomationAsync(window.Document.Pages.Select(p => p.Id).ToHashSet(), recipe, inWorkspace: true);
            while (!work.IsCompleted) { Dispatcher.UIThread.RunJobs(); if (clock.Elapsed > TimeSpan.FromMinutes(4)) throw new TimeoutException("Native auto chapter timed out."); Thread.Sleep(1); }
            work.GetAwaiter().GetResult(); Dispatcher.UIThread.RunJobs();
            var run = window.AutomationRun!;
            Check(run.Complete && !interrupted && run.Jobs.All(j => !j.WorkspaceReview && j.State is not (WorkflowJobState.Review or WorkflowJobState.Failed)), "Native automatic chapter stopped for intermediate review or failed.");
            Check(window.Document.Pages.All(p => p.Regions.Length > 0 && p.Texts.Length > 0) && window.Document.Pages.SelectMany(p => p.Regions).Any(r => r.Source.Any(char.IsAsciiLetter)), "Native auto reading did not return English dialogue.");
            var result = new { elapsedSeconds = clock.Elapsed.TotalSeconds, cloud = "controlled translation only", requests = handler.Calls, pages = window.Document.Pages.Select(p => new { p.Name, regions = p.Regions.Length, sources = p.Regions.Count(r => r.Source.Length > 0), translations = p.Texts.Length }), notes = run.Notes.Count, interrupted };
            File.WriteAllText(Path.Combine(directory, "native-chapter.json"), JsonSerializer.Serialize(result));
            using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(directory, "native-chapter-finished.png"), PngBitmapEncoderOptions.Default);
            Console.WriteLine("PASS: real detection/local automatic OCR on four hard-test sample pages; translation protocol uses controlled replies; final-only review. " + JsonSerializer.Serialize(result));
        }
        finally { store.DeleteKey(); window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); UiPump.Until(() => !window.IsVisible); }
    }
}
