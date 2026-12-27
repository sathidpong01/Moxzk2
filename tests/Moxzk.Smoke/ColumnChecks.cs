using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using static Moxzk.Desktop.Ocr.OneOcrNative;

namespace Moxzk.Smoke;

internal static class ColumnChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static void Replay()
    {
        static DetectedLine Line(int x, string text, int width = 40, float score = .95f) =>
            new(x, new Bounds { X1 = x, X2 = x + width, X3 = x + width, X4 = x, Y3 = 130, Y4 = 130 }, text, [score]);
        var a = Line(100, "あ…");
        var b = Line(50, "椅子使う?");
        var c = Line(0, "ハっだけど");
        var d = Line(-50, "どうぞ");
        var kept = b.Text + "\n" + c.Text;
        Check(ColumnAlternative([c, a, b], kept) == "あ…\n" + kept &&
            ColumnAlternative([b, d, c, a], kept) == "あ…\n" + kept + "\nどうぞ", "Lost outer column");
        Check(ColumnAlternative([a, b, c], "椅子使う?\nハコだけど") == null &&
            ColumnAlternative([a, b, c], "あ…\nハっだけど") == null &&
            ColumnAlternative([a, b, c], kept + "\nどうぞ") == null &&
            ColumnAlternative([Line(100, "エ ?", score: .21f), b, c], kept) == null &&
            ColumnAlternative([Line(100, "かな", 14), b, c], kept) == null &&
            ColumnAlternative([Line(60, "かな"), b, c], kept) == null &&
            ColumnAlternative([a with { Confidences = null }, b, c], kept) == null &&
            ColumnAlternative([a with { Bounds = null }, b, c], kept) == null &&
            ColumnAlternative([Line(100, "THE"), Line(50, "CAT"), Line(0, "SAT")], "CAT\nSAT") == null,
            "Reconstructed uncertain, overlapping, small or corrected text");
        var top = Line(100, "ハ") with { Bounds = new Bounds { X1 = 100, X2 = 140, X3 = 140, X4 = 100, Y3 = 34, Y4 = 34 } };
        var bottom = top with { Bounds = new Bounds { X1 = 102, X2 = 142, X3 = 142, X4 = 102, Y1 = 42, Y2 = 42, Y3 = 76, Y4 = 76 } };
        Check(GroupVertical([b, a], b.Text + "\n" + a.Text) == a.Text + "\n" + b.Text &&
            GroupVertical([bottom, c, top, b], kept) == "ハハ\n" + kept &&
            GroupVertical([bottom, top], "ハ\nハ") == "ハハ", "Incorrect vertical order or split column");
        Check(GroupVertical([top, top], "ハ\nハ") == null &&
            GroupVertical([b, a], "椅子使う!\nあ…") == null &&
            GroupVertical([b, a with { Confidences = [.2f] }], b.Text + "\n" + a.Text) == null &&
            GroupVertical([b, Line(60, "かな")], b.Text + "\nかな") == null &&
            GroupVertical([Line(100, "あ", 12), b], b.Text + "\nあ") == null &&
            GroupVertical([top, bottom], "ハッ") == null, "Unsafe regrouping");
        var blank = new OneOcr.Result("", null, null, null);
        var latin = new OneOcr.Result("HUH3!", .6f, .8f, .4f);
        Check(OneOcrRetry.Select(TextRegionKind.Balloon, 89, 44, blank) == OneOcrRetry.Mode.Thin &&
              OneOcrRetry.Select(TextRegionKind.Balloon, 89, 44, latin with { AverageConfidence = .99f }) == null &&
              OneOcrRetry.Select(TextRegionKind.Balloon, 1000, 900, blank) == null &&
              OneOcrRetry.Select(TextRegionKind.FreeText, 89, 44, blank) == null &&
              !OneOcrRetry.Offer(OneOcrRetry.Mode.Thin, blank, latin) &&
              !OneOcrRetry.Offer(OneOcrRetry.Mode.Thin, latin, latin with { Text = "OTHER?!", AverageConfidence = .98f }) &&
              OneOcrRetry.Offer(OneOcrRetry.Mode.Thin, latin, latin with { Text = "HUH ?!", AverageConfidence = .74f }),
              "Unsafe retry choice");
        Console.WriteLine("PASS: OneOCR outer columns and suppression of ambiguous results.");
    }

    internal static void Live(string root, bool retry = false, bool grouping = false)
    {
        Replay();
        Directory.CreateDirectory(root);
        var recipe = WorkflowRecipe.ReadOnly with { Reader = ReadingEngine.OneOcr };
        var store = new TranslationSettingsStore(Path.Combine(root, "settings"));
        UiPump.Wait(store.SaveApplicationAsync(new AppPreferences { Workflow = recipe }, null));
        using var client = new HttpClient(new Offline());
        var win = new MainWindow(store, new GoogleApiClient(client), Path.Combine(root, "recovery")) { Width = 1100, Height = 650 };
        win.Show();
        var doc = win.Document;
        void Shot(string name)
        {
            Dispatcher.UIThread.RunJobs();
            using var frame = win.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(root, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        void Click(string name) => win.FindControl<Button>(name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            using var input = File.OpenRead(grouping ? "tests/fixtures/Image Japan/12_12.webp" : retry ? "tests/fixtures/Image English/11.png" : "tests/fixtures/Image Japan/10_10.webp");
            using var import = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(input.Name), input));
            win.AddImages([import]);
            doc.UpdateWorkflow(recipe);
            var page = doc.SelectedPage!;
            var region = grouping ? new SourceRegion(Guid.NewGuid(), 355, 1704, 128, 253) { Kind = TextRegionKind.Balloon } : retry ? new SourceRegion(Guid.NewGuid(), 683, 400, 89, 44) { Kind = TextRegionKind.Balloon } : new SourceRegion(Guid.NewGuid(), 901, 1568, 163, 247) { Kind = TextRegionKind.Balloon };
            Check(doc.TryAddDetectedRegions(new(doc.DocumentId, page), [region]), "Missing test region");
            doc.SelectRegion(region.Id);
            var edit = win.FindControl<TextBox>("OcrReviewText")!;
            var button = win.FindControl<Button>("OcrColumnsButton")!;
            UiPump.Wait(win.ReadSelectedAsync());
            Shot("original");
            var before = edit.Text ?? "";
            Check(button.IsEffectivelyVisible && button.IsEnabled && (retry ? before.Length == 0 : !before.Contains("あ…")), "Missing suggestion");
            Click("OcrColumnsButton");
            Shot("expanded");
            var after = edit.Text!;
            Check((grouping ? before == "全然いいよ\nえー" && after == "えー\n全然いいよ" : retry ? after.Replace(" ", "") == "HUH?!" : after == "あ…\n" + before) && doc.SelectedRegion!.Source == "", "Preview changed accepted source");
            Click("OcrColumnsButton");
            Check((edit.Text ?? "") == before, "Could not revert draft");
            edit.Text = "manual";
            Click("OcrColumnsButton");
            Check(edit.Text == "manual", "Overwrote manual correction");
            Click("CancelOcrReviewButton");
            UiPump.Wait(win.ReadPagesAsync(new HashSet<Guid> { page.Id }));
            Check(button.IsVisible && (edit.Text ?? "") == before, "Batch suggestion missing");
            Click("OcrColumnsButton");
            Click("ApplyOcrButton");
            Check(doc.SelectedPage!.Regions.Single().Source == after, "Batch did not accept the chosen draft");
            Click("CancelOcrReviewButton");
            doc.Undo();
            Check(doc.SelectedPage!.Regions.Single().Source == "", "Undo did not restore source");
            UiPump.Wait(win.StartAutomationAsync(new HashSet<Guid> { page.Id }, recipe with { Read = StepPolicy.Automatic }, inWorkspace: true));
            var note = win.AutomationRun!.Notes.Single(n => n.Candidate == after);
            Check(doc.SelectedPage!.Regions.Single().Source == before && doc.IsCurrentOcrTarget(note.Target!), "Auto overwrote text or note stale");
            doc.SelectRegion(region.Id);
            doc.UpdateSource("manual");
            Check(!doc.TryApplyOcr(note.Target!, after), "Applied stale alternative");
            var guided = new MainWindow(store, new GoogleApiClient(client), Path.Combine(root, "review-recovery"));
            guided.Show();
            try
            {
                guided.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page with { Regions = [region] }))]);
                guided.Document.UpdateWorkflow(recipe);
                UiPump.Wait(guided.StartAutomationAsync(new HashSet<Guid> { page.Id }, recipe, inWorkspace: true));
                UiPump.Until(() => guided.GetVisualDescendants().OfType<Button>().Any(b => b.Name == "WorkflowColumnsButton"));
                var toggle = guided.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "WorkflowColumnsButton");
                var draft = guided.AutomationSurface.ReviewBody.Children.OfType<TextBox>().Single();
                Check(toggle.IsVisible && toggle.IsEnabled && (draft.Text ?? "") == before, "Guided choice unavailable");
                toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Dispatcher.UIThread.RunJobs();
                Check(draft.Text == after && guided.Document.SelectedPage!.Regions.Single().Source == "", "Guided draft applied early");
                using var frame = guided.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(root, "guided.png"), PngBitmapEncoderOptions.Default);
                var file = Path.Combine(root, "review.moxzk");
                UiPump.Wait(guided.SaveProjectToAsync(file));
                UiPump.Wait(guided.OpenProjectFromAsync(file));
                var saved = guided.AutomationDraftCache!.ReadPayload(guided.AutomationRun!.Jobs.Single().DraftHash).Readings.Single();
                Check(saved.Text == after && saved.Columns?.Original == before && saved.Columns.Alternative == after, "Guided draft lost on reopen");
                UiPump.Wait(guided.ContinueGuidedWorkflowAsync());
                Check(guided.Document.SelectedPage!.Regions.Single().Source == after, "Guided confirmation lost alternative");
            }
            finally
            {
                guided.Document.MarkSaved(guided.Document.CaptureSnapshot());
                guided.Close();
            }
            Console.WriteLine("PASS: OneOCR live preview, revert, edit, cancel, batch acceptance, Undo, automatic note and stale protection.");
        }
        finally
        {
            doc.MarkSaved(doc.CaptureSnapshot());
            win.Close();
            OneOcr.Stop();
        }
    }

    private sealed class Offline : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Unexpected cloud request");
    }
}
