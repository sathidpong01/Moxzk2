using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class AutomaticFinishChecks
{
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private sealed class Cloud : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        { Calls++; return CloudFixture.Reply(await request.Content!.ReadAsStringAsync(token), _ => "คำแปลสำหรับตรวจหลังจบงาน"); }
    }
    public static void Run(string directory)
    {
        Directory.CreateDirectory(directory); var store = new TranslationSettingsStore(Path.Combine(directory, "settings"));
        var recipe = WorkflowRecipe.FullAutomatic;
        UiPump.Wait(store.SaveApplicationAsync(new AppPreferences { Google = new("gemini-3.8-flash", "th", "low"), Workflow = recipe }, "isolated-auto-finish-key"));
        using var handler = new Cloud(); using var http = new HttpClient(handler);
        var window = new MainWindow(store, new GoogleApiClient(http), Path.Combine(directory, "recovery")) { Width = 1440, Height = 900 }; window.Show();
        void Frame(string name)
        { using var frame = window.CaptureRenderedFrame()!; frame.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default); }
        void Close() { window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); UiPump.Until(() => !window.IsVisible); }
        try
        {
            foreach (var file in Directory.GetFiles("tests/fixtures/school-festival", "0*.png").Order())
            { using var input = File.OpenRead(file); window.AddImages([UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(file), input))]); }
            var ids = window.Document.Pages.Select(p => p.Id).ToHashSet(); var visited = new List<(Guid, WorkflowStep)>();
            window.AutomationPrepareOverride = async (job, page, token) =>
            {
                visited.Add((page.Id, job.Step));
                Check(!window.FindControl<StackPanel>("GuidedReviewPanel")!.IsVisible, "Automatic run opened a middle review surface.");
                if (job.Step == WorkflowStep.Detect)
                    return new() { Boxes = [new(100, 100, 100, 100, 1), new(page.Id == ids.First() ? 120 : 300, 100, 100, 100, 1), new(500, 100, 100, 100, 1)], Included = [true, true, true],
                        Regions = [new(Guid.NewGuid(), 100, 100, 100, 100), new(Guid.NewGuid(), page.Id == ids.First() ? 120 : 300, 100, 100, 100), new(Guid.NewGuid(), 500, 100, 100, 100)] };
                if (job.Step == WorkflowStep.Read)
                    return new() { Readings = page.Regions.Select((r, i) => new WorkflowReadDraft(new(window.Document.DocumentId, page.Id, r.Id, r.X, r.Y, r.Width, r.Height, r.Source), i == 0 ? "Hello" : i == 1 ? "おはよう" : "", i == 0 ? "readable" : i == 1 ? "unclear" : "empty", "Auto", "")).ToArray() };
                if (job.Step == WorkflowStep.Clean)
                {
                    var entries = new List<WorkflowCleanDraft>();
                    foreach (var region in page.Regions.Where(r => r.Source.Length > 0))
                    {
                        using var image = new SKBitmap(100, 100); image.Erase(SKColors.White); using var png = image.Encode(SKEncodedImageFormat.Png, 100);
                        var imageHash = await window.AutomationDraftCache!.PutAsync(png.ToArray(), token); var maskHash = await window.AutomationDraftCache.PutAsync(Enumerable.Repeat((byte)255, 10000).ToArray(), token);
                        entries.Add(new(region, (int)region.X, (int)region.Y, 100, 100, imageHash, maskHash, imageHash, imageHash, Guid.NewGuid()));
                    }
                    return new() { Clean = entries.ToArray() };
                }
                return await window.PrepareAutomationStepAsync(job, page, token);
            };
            UiPump.Wait(window.StartAutomationAsync(ids, recipe, inWorkspace: true));
            var run = window.AutomationRun!;
            Check(run.Complete && run.Jobs.All(j => j.State is WorkflowJobState.Applied or WorkflowJobState.Skipped) && visited.Count == 20, "Automatic five-stage chapter did not finish without review barriers.");
            Check(handler.Calls == 4 && window.Document.Pages.All(p => p.Texts.Length == 2 && p.Regions.Count(r => r.Source.Length == 0) == 1), "Uncertain/empty crop handling skipped translation or invented source.");
            Check(run.Notes.Count == 9 && run.Notes.All(n => !n.Reviewed) && window.FindControl<StackPanel>("GuidedReviewPanel")!.IsVisible, "Final review lost source/mask concerns.");
            Check(window.Document.Pages.Single(p => p.Id == ids.First()).Patches.Length == 0, "Overlapping masks were silently accepted.");
            Frame("finished-with-review-notes"); window.Width = 1100; window.Height = 650; window.UpdateLayout(); Frame("finished-compact");
            var project = Path.Combine(directory, "auto-finished.moxzk"); UiPump.Wait(window.SaveProjectToAsync(project)); var calls = handler.Calls;
            Close(); window = new MainWindow(store, new GoogleApiClient(http), Path.Combine(directory, "recovery")) { Width = 1100, Height = 650 }; window.Show();
            UiPump.Wait(window.OpenProjectFromAsync(project));
            Check(window.AutomationRun is { Complete: true } restored && restored.Notes.Count == 9 && handler.Calls == calls, "Opening completed work lost final review or sent requests.");
            var picker = window.FindControl<ComboBox>("GuidedNotePicker")!; picker.SelectedIndex = 0;
            window.Document.UpdateSource("Owner correction after finish"); Check(handler.Calls == calls, "Final review edit triggered cloud work.");
            window.FindControl<Button>("GuidedReviewPage")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiPump.Until(() => window.AutomationRun!.Notes.Count(n => n.Reviewed) == 1);
            Check(handler.Calls == calls && window.Document.Pages.Any(p => p.Regions.Any(r => r.Source == "Owner correction after finish")), "Mark reviewed discarded correction or restarted processing.");
            Frame("reopened-final-review");
            Console.WriteLine("PASS: 4-page/5-stage automatic completion, uncertain and empty sources, disjoint Clean safety, final-only review, persisted notes, corrections and no requests on reopen/review.");
        }
        finally { store.DeleteKey(); Close(); }
    }
}
