using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Views;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class OneOcrChecks
{
    internal static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        Check(new WorkflowRecipe().Reader == ReadingEngine.Local &&
            JsonSerializer.Deserialize<WorkflowRecipe>("""{"Reader":1}""")?.Reader == ReadingEngine.Google,
            "The previous default or stored Google value changed.");
        var recipe = WorkflowRecipe.ReadOnly with { Reader = ReadingEngine.OneOcr };
        var settings = new AppPreferences { Workflow = recipe };
        var view = new SettingsWindow();
        try
        {
            view.LoadDraft(settings, directory);
            view.Show();
            view.FindControl<ListBox>("Categories")!.SelectedIndex = SettingsWindow.ImagesCategoryIndex;
            view.UpdateLayout();
            var select = view.FindControl<ComboBox>("ReadingEngineInput")!;
            Check(select.IsEffectivelyVisible && select.SelectedItem is ReadingEngineChoice { Engine: ReadingEngine.OneOcr } &&
                view.ReadDraft(settings.Google).Workflow.Reader == ReadingEngine.OneOcr,
                "Settings did not present and retain Windows OneOCR.");
            Check(select.Items.OfType<ReadingEngineChoice>().Select(choice => choice.Engine).SequenceEqual(
                [ReadingEngine.Local, ReadingEngine.Japanese, ReadingEngine.Chinese, ReadingEngine.English, ReadingEngine.OneOcr, ReadingEngine.Google]),
                "The reader selector did not present the five local modes followed by Google.");
            foreach (var engine in new[] { ReadingEngine.Japanese, ReadingEngine.Chinese, ReadingEngine.English })
            {
                select.SelectedItem = ReadingEngineChoice.For(engine);
                Check(view.ReadDraft(settings.Google).Workflow.Reader == engine, $"Settings lost the {engine} selection.");
            }
            using var screenshot = view.CaptureRenderedFrame()!;
            screenshot.Save(Path.Combine(directory, "settings-oneocr.png"), PngBitmapEncoderOptions.Default);
        }
        finally { view.Destroy(); }

        var store = new TranslationSettingsStore(Path.Combine(directory, "settings"));
        UiPump.Wait(store.SaveApplicationAsync(settings, null));
        using var handler = new RejectCloud();
        using var client = new HttpClient(handler);
        var window = new MainWindow(store, new GoogleApiClient(client), Path.Combine(directory, "recovery")) { Width = 1100, Height = 650 };
        window.Show();
        try
        {
            using var stream = File.OpenRead(HardTestFixtures.Page(1));
            using var import = UiPump.Wait(ImageImport.ReadAsync("english.png", stream));
            window.AddImages([import]);
            var page = window.Document.SelectedPage!;
            var (region, expected) = HardTestFixtures.Dialogue()[0];
            Check(window.Document.TryAddDetectedRegions(new(window.Document.DocumentId, page), [region]), "Could not add the source fixture.");
            window.Document.UpdateWorkflow(recipe);
            Check(window.FindControl<ComboBox>("GuidedReader")!.SelectedItem is ReadingEngineChoice { Engine: ReadingEngine.OneOcr },
                "The project reader did not appear in the workspace selector.");
            var projectPath = Path.Combine(directory, "oneocr.moxzk");
            UiPump.Wait(ProjectFile.SaveAsync(projectPath, window.Document.CaptureSnapshot()));
            Check(UiPump.Wait(ProjectFile.LoadAsync(projectPath)).Workflow?.Reader == ReadingEngine.OneOcr,
                "Project save and reopen lost the selected reader.");
            UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { page.Id }, recipe, inWorkspace: true));
            var job = window.AutomationRun!.Jobs.Single();
            Check(job.State == WorkflowJobState.Review, "The Windows reader did not enter the normal OCR review.");
            var result = window.AutomationDraftCache!.ReadPayload(job.DraftHash).Readings.Single();
            Check(result.Status == "readable" && Normalize(result.Text) == Normalize(expected) &&
                window.Document.SelectedPage!.Regions.Single().Source.Length == 0 && handler.Calls == 0,
                "OneOCR read the wrong text, bypassed review, or used a cloud request.");

            CheckVertical("Image Japan", "6.png", new(Guid.NewGuid(), 409, 373, 99, 170),
                "お高く止まって俺らのこと見下してんだろーな。");
            CheckVertical("Image Chinese", "04_3.webp", new(Guid.NewGuid(), 93, 450, 132, 171),
                "谢谢形象改造大成功");
            CheckReader("Image Japan", "6.png", new(Guid.NewGuid(), 409, 373, 99, 170),
                ReadingEngine.Japanese, "お高く止まって俺らのこと見下してんだろーな。", "Japanese");
            CheckReader("Image Chinese", "04_3.webp", new(Guid.NewGuid(), 93, 450, 132, 171),
                ReadingEngine.Chinese, "谢谢形象改造大成功", "Han");
            var (english, englishText) = HardTestFixtures.Dialogue()[1];
            CheckReader("Image English", "1.png", english, ReadingEngine.English, englishText, "Latin");
            CheckAutoOtherScript(oneOcr: true);

            using var blank = new SKBitmap(30, 30);
            blank.Erase(SKColors.White);
            Check(UiPump.Wait(OneOcr.ReadAsync(blank, default)).Length == 0, "OneOCR returned text from a small blank crop.");
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            try
            {
                UiPump.Wait(OneOcr.ReadAsync(blank, cancellation.Token));
                throw new InvalidOperationException("OneOCR ignored cancellation.");
            }
            catch (OperationCanceledException) { }
            OneOcr.Stop();
            CheckAutoOtherScript(oneOcr: false);
        }
        finally
        {
            window.Document.MarkSaved(window.Document.CaptureSnapshot());
            window.Close();
            OneOcr.Stop();
        }
        Console.WriteLine("PASS: reader selectors, project persistence, local review, three forced languages, OneOCR for other scripts, blank crops and cancellation.");
    }

    private static void CheckVertical(string folder, string filename, SourceRegion region, string expected)
        => CheckReader(folder, filename, region, ReadingEngine.OneOcr, expected, "");

    private static void CheckReader(string folder, string filename, SourceRegion region, ReadingEngine reader, string expected, string expectedScript)
    {
        var artwork = File.ReadAllBytes(Path.Combine("tests", "fixtures", folder, filename));
        using var bitmap = SKBitmap.Decode(artwork);
        var page = new PageDocument(Guid.NewGuid(), filename, artwork, bitmap.Width, bitmap.Height, []);
        var reading = UiPump.Wait(LocalOcr.ReadLocalAsync(page, region, reader, allowEmpty: true, default));
        Check(reading.Status == "readable" && Normalize(reading.Text) == Normalize(expected) && reading.Script == expectedScript,
            $"{reader} returned {reading.Script} [{reading.Text}] from {folder}/{filename}.");
    }

    private static void CheckAutoOtherScript(bool oneOcr)
    {
        const string expected = "เตรียมงานโรงเรียน";
        var text = new TextBlock { Text = expected, FontFamily = new("Leelawadee UI"), FontSize = 48, Foreground = Brushes.Black, Margin = new(25) };
        var window = new Window { Width = 700, Height = 150, Background = Brushes.White, Content = text };
        try
        {
            window.Show();
            window.UpdateLayout();
            using var frame = window.CaptureRenderedFrame()!;
            using var stream = new MemoryStream();
            frame.Save(stream, PngBitmapEncoderOptions.Default);
            var artwork = stream.ToArray();
            using var bitmap = SKBitmap.Decode(artwork);
            var page = new PageDocument(Guid.NewGuid(), "thai-ocr.png", artwork, bitmap.Width, bitmap.Height, []);
            var region = new SourceRegion(Guid.NewGuid(), 5, 5, bitmap.Width - 10, bitmap.Height - 10);
            var reading = UiPump.Wait(LocalOcr.ReadDraftAsync(page, region));
            var suffix = oneOcr ? " · OneOCR" : " · Auto";
            Check(reading.Text == expected && reading.Language.EndsWith(suffix, StringComparison.Ordinal),
                $"Auto did not use the expected Thai route: {reading.Language} [{reading.Text}].");
        }
        finally { window.Close(); }
    }

    private static string Normalize(string text) => string.Concat(text.Where(char.IsLetterOrDigit)).ToUpperInvariant();
    private static void Check(bool result, string message) { if (!result) throw new InvalidOperationException(message); }

    private sealed class RejectCloud : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("The local reader contacted Google.");
        }
    }
}
