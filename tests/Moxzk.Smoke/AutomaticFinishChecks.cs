using System.Globalization;
using System.IO.Compression;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Cleaning;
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

    internal static void CheckSmallUnreadableCleanCandidates()
    {
        var mark = new SourceRegion(Guid.NewGuid(), 10, 10, 17, 11) { Kind = TextRegionKind.FreeText };
        var page = new PageDocument(Guid.NewGuid(), "mark.png", default, 400, 400, []) { Regions = [mark] };
        var recipe = WorkflowRecipe.FullAutomatic with { Translate = StepPolicy.Skip };
        var text = new TextObject(Guid.NewGuid(), 10, 10, 17, 11, Text: "แปลแล้ว");
        var aside = mark with { Kind = TextRegionKind.Aside, Source = "文字", TextId = text.Id };
        var old = page with { Regions = [aside], Texts = [text],
            Evidence = page.Evidence with { Read = page.Evidence.Read.Add(mark.Id, FrameWork.Geometry(mark)) } };
        var recover = new WorkflowRun { SingleStep = true, MissingCleanOnly = true, Recipe = recipe.ForSingleStep(WorkflowStep.Clean) };
        Check(MainWindow.CanClean(recover, old, aside) && !MainWindow.CanClean(recover, old, aside with { X = 11 }) &&
            !MainWindow.CanClean(recover, page, mark), "Missing Clean must distinguish classification from moved or untranslated text.");
        using var pixels = new SKBitmap(256, 256);
        pixels.Erase(SKColors.Transparent);
        pixels.SetPixel(26, 20, SKColors.White);
        using var png = pixels.Encode(SKEncodedImageFormat.Png, 100);
        var painted = old with { Paint = [new PaintTile(0, 0, png.ToArray())] };
        Check(LocalClean.HasBrushPaint(painted, aside, default) &&
            !LocalClean.HasBrushPaint(painted, aside with { X = 27 }, default), "Brush protection must use pixels within the frame.");
        var combined = new WorkflowRun { Recipe = recipe };
        foreach (var region in new[] { mark, mark with { Kind = TextRegionKind.Balloon },
            mark with { Kind = TextRegionKind.SoundEffect }, mark with { Height = 120 }, mark with { Source = "読める" } })
            Check(!MainWindow.CanClean(combined, page, region), "Automatic Clean erased unlettered artwork.");
        Check(combined.Notes.Single().RegionId == mark.Id, "Repeated skips created duplicate notes.");
        Check(MainWindow.CanClean(new() { Recipe = recipe with { Detect = StepPolicy.Skip, Read = StepPolicy.Skip } }, page, mark) &&
            MainWindow.CanClean(new() { Recipe = recipe with { Clean = StepPolicy.Review } }, page, mark),
            "The guard restricted deliberate Clean or Clean review.");
    }

    public static void Run(string directory)
    {
        CheckLetteringAppearance();
        CheckSmallUnreadableCleanCandidates();
        Directory.CreateDirectory(directory); var store = new TranslationSettingsStore(Path.Combine(directory, "settings"));
        UiPump.Wait(store.SaveApplicationAsync(new AppPreferences { Google = new("gemini-3.8-flash", "th", "low") }, "isolated-auto-finish-key"));
        using var handler = new Cloud(); using var http = new HttpClient(handler);
        var window = new MainWindow(store, new GoogleApiClient(http), Path.Combine(directory, "recovery")) { Width = 1440, Height = 900 }; window.Show();
        void Frame(string name)
        {
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
            CloneLayoutChecks.SaveGeometry(window, directory, name);
        }
        void Close() { window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); UiPump.Until(() => !window.IsVisible); }
        try
        {
            var progress = window.FindControl<ProgressBar>("GuidedProgress")!;
            var activity = window.FindControl<ProgressBar>("GuidedActivity")!;
            var status = window.FindControl<TextBlock>("GuidedStatus")!;
            foreach (var file in HardTestFixtures.Sample())
            { using var input = File.OpenRead(file); window.AddImages([UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(file), input))]); }
            var ids = window.Document.Pages.Select(p => p.Id).ToHashSet(); var visited = new List<(Guid, WorkflowStep)>();
            async Task<WorkflowPayload?> Prepare(WorkflowJob job, PageDocument page, CancellationToken token)
            {
                visited.Add((page.Id, job.Step));
                if (visited.Count <= 20)
                {
                    Check(progress.IsVisible && progress.Maximum == 20 && progress.Value == visited.Count - 1 &&
                        status.Text!.Contains(Moxzk.Desktop.Views.WorkflowWindow.Step(job.Step), StringComparison.Ordinal),
                        "Progress did not show the current stage and completed work.");
                    if (visited.Count == 13) { window.UpdateLayout(); Frame("processing-clean-compact"); }
                }
                Check(!window.FindControl<StackPanel>("GuidedReviewPanel")!.IsVisible, "Automatic run opened a middle review surface.");
                if (job.Step == WorkflowStep.Detect)
                    return new() { Boxes = [new(100, 100, 100, 100, 1), new(page.Id == ids.First() ? 120 : 300, 100, 100, 100, 1), new(500, 100, 100, 100, 1)], Included = [true, true, true],
                        Regions = [new(Guid.NewGuid(), 100, 100, 100, 100) { Kind = TextRegionKind.Balloon },
                            new(Guid.NewGuid(), page.Id == ids.First() ? 120 : 300, 100, 100, 100) { Kind = TextRegionKind.Aside },
                            new(Guid.NewGuid(), 500, 100, 100, 100)] };
                if (job.Step == WorkflowStep.Read)
                    return new() { Readings = page.Regions.Select((r, i) => new WorkflowReadDraft(new(window.Document.DocumentId, page.Id, r.Id, r.X, r.Y, r.Width, r.Height, r.Source), i == 0 ? "Hello" : i == 1 ? "おはよう" : "", i == 0 ? "readable" : i == 1 ? "unclear" : "empty", "Auto", "")).ToArray() };
                if (job.Step == WorkflowStep.Clean)
                {
                    if (page.Id == ids.Last())
                    {
                        job.Error = "บางกรอบไม่มีมาสก์ข้อความ";
                        return null;
                    }
                    var entries = new List<WorkflowCleanDraft>();
                    foreach (var region in page.Regions.Where(r => r.Source.Length > 0))
                    {
                        using var image = new SKBitmap(100, 100);
                        image.Erase(entries.Count == 0 ? SKColors.White : SKColors.LightGray);
                        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
                        var imageHash = await window.AutomationDraftCache!.PutAsync(png.ToArray(), token); var maskHash = await window.AutomationDraftCache.PutAsync(Enumerable.Repeat((byte)255, 10000).ToArray(), token);
                        entries.Add(new(region, (int)region.X, (int)region.Y, 100, 100, imageHash, maskHash, imageHash, imageHash, Guid.NewGuid()));
                    }
                    return new() { Clean = entries.ToArray() };
                }
                return await window.PrepareAutomationStepAsync(job, page, token);
            }
            window.AutomationPrepareOverride = Prepare;
            Button ButtonNamed(string name) => window.FindControl<Button>(name)!;
            void Click(string name) => ButtonNamed(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            bool ExportReady() => ButtonNamed("GuidedPrimary") is { IsVisible: true, IsEnabled: true, Content: "ส่งออกภาพ" };
            var toggle = window.FindControl<CheckBox>("GuidedDetectStop")!;
            Check(toggle.IsChecked == false, "Detection review is not opt-in for a fresh project.");
            window.Width = 1100; window.Height = 650; Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var primary = ButtonNamed("GuidedPrimary");
            CheckCompactPrimaryCaption(window, primary);
            var toolbar = window.FindControl<Grid>("GuidedTaskbar")!;
            var startPosition = primary.TranslatePoint(default, toolbar);
            var startSize = primary.Bounds.Size;
            window.AutomationPrepareOverride = async (_, _, token) => { await Task.Delay(Timeout.Infinite, token); return null; };
            Click("GuidedPrimary");
            Check(!activity.IsVisible, "Activity should wait before showing an indicator for short work.");
            UiPump.Until(() => primary is { Content: "พักงาน", IsEnabled: true });
            window.UpdateLayout();
            Check(primary.TranslatePoint(default, toolbar) == startPosition && primary.Bounds.Size == startSize,
                "Pause moved to a different slot from Start.");
            using (var motion = new CancellationTokenSource(TimeSpan.FromMilliseconds(450)))
                Dispatcher.UIThread.MainLoop(motion.Token);
            Check(activity.IsVisible && activity.ClipToBounds && activity.Bounds.Width is > 0 and <= 22 &&
                progress.IsVisible && progress.Value == 0 &&
                activity.IsIndeterminate == ClientAreaAnimation.Enabled,
                "While waiting, activity must follow Windows motion settings without advancing completed work.");
            Frame("waiting-with-activity");
            var pausedRun = window.AutomationRun;
            Click("GuidedPrimary");
            UiPump.Until(() => primary is { Content: "ทำต่อ 4 หน้า", IsEnabled: true });
            Check(!activity.IsVisible, "Activity remained visible after pausing.");
            window.AutomationPrepareOverride = Prepare;
            Click("GuidedPrimary");
            UiPump.Until(() => ButtonNamed("GuidedPrimary") is { IsEnabled: true, Content: "ตรวจหน้าที่เหลือ" });
            var run = window.AutomationRun!;
            window.UpdateLayout();
            Check(pausedRun is not null && run.Id == pausedRun.Id, "Resume replaced the paused run.");
            Check(primary.TranslatePoint(default, toolbar) == startPosition && primary.Bounds.Size == startSize,
                $"The primary action moved after completion: {startPosition}/{startSize} -> {primary.TranslatePoint(default, toolbar)}/{primary.Bounds.Size}.");
            Check(run.ReadyPageIds(window.Document.Pages).Count == 3 &&
                ((MenuFlyout)ButtonNamed("ExportButton").Flyout!).Items.OfType<MenuItem>()
                    .Any(item => item.Name == "ExportReadyMenuItem" && item.IsVisible),
                "Mixed readiness did not expose export of the three ready pages.");
            Check(window.FindControl<ListBox>("PageList")!.Items.OfType<PageListEntry>().Count(entry => entry.HasFinishedWork) == 3,
                "Only the pages that are ready should display the completion mark.");
            Check(run.ProcessingTime > TimeSpan.Zero && !progress.IsVisible &&
                status.Text!.Contains("พร้อมส่งออก 3 หน้า") && status.Text.Contains("รอตรวจ 1 หน้า") &&
                ToolTip.GetTip(status) is string timing && timing.Contains("เวลาประมวลผลสุทธิ"),
                "Finished workflow obscured mixed readiness or lost elapsed processing time.");
            Check(ToastChecks.Host(window).History.Any(message => message.Activity == ToastActivity.Workflow &&
                message.Title.StartsWith("จบรอบแล้ว")), "Completed workflow lost its notification activity.");
            Check(run.Complete && run.Jobs.All(j => j.State is WorkflowJobState.Applied or WorkflowJobState.Skipped) && visited.Count == 20, "Automatic five-stage chapter did not finish without review barriers.");
            Check(handler.Calls == 4 && window.Document.Pages.All(p => p.Texts.Length == 2 && p.Regions.Count(r => r.Source.Length == 0) == 1), "Uncertain/empty crop handling skipped translation or invented source.");
            Check(run.Notes.Count == 5 && run.Notes.All(n => !n.Reviewed && !n.Message.Contains("อ่านไม่มั่นใจ", StringComparison.Ordinal)) &&
                ButtonNamed("GuidedOpenNotes").IsVisible &&
                ((ListBox)((Flyout)ButtonNamed("GuidedOpenNotes").Flyout!).Content!).ItemCount == 1 &&
                !window.FindControl<StackPanel>("GuidedReviewPanel")!.IsVisible, "Final review lost concerns or interrupted the normal workspace.");
            var overlapping = window.Document.Pages.Single(p => p.Id == ids.First());
            Check(overlapping.Patches.Length == 2 && run.ReadyPageIds(window.Document.Pages).Contains(overlapping.Id) &&
                !run.Notes.Any(n => n.PageId == overlapping.Id && n.Step == WorkflowStep.Clean),
                "Overlapping masks blocked Clean or export of the page.");
            using (var image = UiPump.Wait(ImageImport.DecodeAsync(overlapping)))
            using (var output = new MemoryStream())
            {
                using var render = PageExport.Render(overlapping with { Texts = [] }, image.Image);
                render.Save(output, PngBitmapEncoderOptions.Default);
                using var pixels = SKBitmap.Decode(output.ToArray());
                Check(pixels.GetPixel(110, 110) == SKColors.White && pixels.GetPixel(130, 110) == SKColors.White &&
                    pixels.GetPixel(210, 110) == SKColors.LightGray, "Clean output lost exclusive or shared mask pixels.");
            }
            Frame("finished-with-review-notes"); window.Width = 1100; window.Height = 650; window.UpdateLayout(); Frame("finished-compact");
            var readyZip = Path.Combine(directory, "ready-pages.zip");
            File.WriteAllText(readyZip, "previous archive");
            window.ExportPickerOverride = folder => Task.FromResult<string?>(folder ? null : readyZip);
            window.FindControl<MenuItem>("ExportReadyMenuItem")!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            UiPump.Until(() => ButtonNamed("ExportButton").IsEnabled);
            window.ExportPickerOverride = null;
            var ready = run.ReadyPageIds(window.Document.Pages);
            using (var zip = ZipFile.OpenRead(readyZip))
                Check(zip.Entries.Select(entry => entry.Name[..4]).SequenceEqual(window.Document.Pages
                    .Select((page, i) => (page.Id, Number: i + 1)).Where(p => ready.Contains(p.Id)).Select(p => $"{p.Number:D4}")),
                    "Ready ZIP replacement lost the original page numbers or included an unfinished page.");
            Click("GuidedPrimary");
            UiPump.Until(() => window.FindControl<StackPanel>("GuidedReviewPanel")!.IsVisible);
            Check(window.AutomationRun == run && handler.Calls == 4 && !progress.IsVisible, "Review restarted work or sent requests.");
            var priorPage = window.Document.Pages[0];
            run.Note(priorPage.Id, priorPage.Regions[1].Id, WorkflowStep.Read, "อ่านไม่มั่นใจ · ตรวจต้นฉบับ / Check uncertain source");
            foreach (var region in priorPage.Regions)
                run.Note(priorPage.Id, region.Id, WorkflowStep.Read, "มีต้นฉบับเดิม · เทียบข้อความที่อ่านใหม่", "Compared source");
            var project = Path.Combine(directory, "auto-finished.moxzk"); UiPump.Wait(window.SaveProjectToAsync(project)); var calls = handler.Calls;
            Close(); window = new MainWindow(store, new GoogleApiClient(http), Path.Combine(directory, "recovery")) { Width = 1100, Height = 650 }; window.Show();
            window.AutomationPrepareOverride = Prepare;
            UiPump.Wait(window.OpenProjectFromAsync(project));
            var restored = window.AutomationRun!;
            Check(restored is { Complete: true } && restored.Notes.Count == 8 && handler.Calls == calls, "Opening completed work retained an obsolete confidence note, lost a useful note, or sent requests.");
            Check(restored.ProcessingTime == run.ProcessingTime, "Reopening the project lost the net processing time.");
            var notesButton = ButtonNamed("GuidedOpenNotes");
            var flyout = (Flyout)notesButton.Flyout!;
            flyout.ShowAt(notesButton);
            Dispatcher.UIThread.RunJobs();
            Frame("optional-review-popup");
            var picker = (ListBox)flyout.Content!;
            List<WorkflowNote> VisibleNotes() => restored.Notes.Where(n => !n.Reviewed && (n.Step != WorkflowStep.Read || n.Candidate.Length > 0)).ToList();
            var target = VisibleNotes().First(n => n.Candidate.Length > 0);
            window.Document.SelectPage(window.Document.Pages.Last().Id);
            var canvas = window.FindControl<PageCanvas>("Canvas")!;
            var previousScale = canvas.Scale;
            picker.SelectedIndex = VisibleNotes().IndexOf(target);
            Check(window.Document.SelectedPageId == target.PageId && window.Document.SelectedRegionId == target.RegionId &&
                window.FindControl<StackPanel>("GuidedReviewPanel")!.IsVisible && !flyout.IsOpen && canvas.Scale > previousScale,
                "Review popup did not navigate and zoom to the Canvas frame.");
            Frame("review-focused-on-canvas");
            var nextNote = VisibleNotes()[VisibleNotes().IndexOf(target) + 1];
            Click("GuidedNextNote");
            Check(window.Document.SelectedPageId == nextNote.PageId && window.Document.SelectedRegionId == nextNote.RegionId &&
                canvas.IsFocused, "Next review note did not restore context and focus on the Canvas.");
            Click("GuidedPreviousNote");
            Check(window.Document.SelectedPageId == target.PageId && window.Document.SelectedRegionId == target.RegionId,
                "Previous review note did not return to the original point.");
            window.Document.UpdateSource("Owner correction after finish"); Check(handler.Calls == calls, "Final review edit triggered cloud work.");
            window.FindControl<Button>("GuidedReviewPage")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiPump.Until(() => notesButton.IsEnabled && window.AutomationRun!.Notes.Count(n => n.Reviewed) == 1);
            Check(handler.Calls == calls && window.Document.Pages.Any(p => p.Regions.Any(r => r.Source == "Owner correction after finish")), "Mark reviewed discarded correction or restarted processing.");
            Frame("reopened-final-review");
            var skip = VisibleNotes().First(n => n.RegionId is not null);
            flyout.ShowAt(notesButton);
            picker.SelectedIndex = VisibleNotes().IndexOf(skip);
            Click("GuidedSkipNote");
            UiPump.Until(() => ButtonNamed("GuidedOpenNotes").IsEnabled && restored.Notes.Any(n => n.Id == skip.Id && n.Reviewed));
            Check(window.Document.Pages.Single(page => page.Id == skip.PageId).Regions.Any(r => r.Id == skip.RegionId),
                "Skipping a review removed its region.");
            var remove = VisibleNotes().First(n => n.RegionId is not null);
            flyout.ShowAt(notesButton);
            picker.SelectedIndex = VisibleNotes().IndexOf(remove);
            Click("GuidedDeleteNoteRegion");
            Check(!window.Document.SelectedPage!.Regions.Any(r => r.Id == remove.RegionId), "Deleting a review region left it on the Canvas.");
            window.Document.Undo();
            Check(window.Document.Pages.SelectMany(p => p.Regions).Any(r => r.Id == remove.RegionId), "Review deletion was not undoable.");

            var oldPage = window.Document.Pages.Single(p => p.Id == ids.Last());
            window.Document.RemovePage(oldPage.Id);
            var retained = window.Document.Pages;
            using (var sameImage = new MemoryStream(oldPage.Artwork.ToArray()))
                window.AddImages([UiPump.Wait(ImageImport.ReadAsync(oldPage.Name, sameImage))]);
            var newPage = window.Document.Pages.Last();
            Check(newPage.Id != oldPage.Id && ButtonNamed("ImportButton").IsEnabled && ButtonNamed("InsertPagesButton").IsEnabled &&
                ButtonNamed("GuidedPrimary").Content is "เริ่มงาน 1 หน้า", "Reimported page did not offer a new run.");
            Click("GuidedPrimary");
            UiPump.Until(ExportReady);
            Check(window.AutomationRun!.Pages.SequenceEqual([newPage.Id]) && visited.Skip(20).All(j => j.Item1 == newPage.Id) &&
                window.Document.Pages.Take(retained.Length).SequenceEqual(retained) && handler.Calls == calls + 1,
                "Starting a reimported page reprocessed finished pages or missed the new page.");

            Close();
            window = new MainWindow(store, new GoogleApiClient(http), Path.Combine(directory, "missing-clean"));
            window.Show();
            using (var image = new MemoryStream(oldPage.Artwork.ToArray()))
                window.AddImages([UiPump.Wait(ImageImport.ReadAsync(oldPage.Name, image))]);
            var callsBeforeClean = handler.Calls;
            var menu = (MenuFlyout)window.FindControl<Button>("GuidedSingleStep")!.Flyout!;
            var moreMenu = menu.Items.OfType<MenuItem>().Single(item => item.Name == "GuidedSingleMoreMenu");
            moreMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, "MissingClean"))
                .RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            UiPump.Until(() => window.AutomationRun is { Complete: true });
            Check(window.AutomationRun is { MissingCleanOnly: true } cleanRun &&
                cleanRun.Jobs.All(j => j.Step == WorkflowStep.Clean) && handler.Calls == callsBeforeClean &&
                window.Document.Pages.All(p => p.Patches.IsEmpty), "Missing Clean launched another stage or touched untranslated pages.");
            Console.WriteLine("PASS: hands-off completion, overlapping Clean masks and export pixels, mixed readiness, progress, optional review, Canvas correction, and a fresh run for a reimported image.");
        }
        finally { store.DeleteKey(); Close(); }
    }

    private static void CheckCompactPrimaryCaption(Window window, Button primary)
    {
        const string confirmation = "ยืนยันแล้วจัดข้อความต่อ";
        var startCaption = primary.Content;
        primary.Content = confirmation;
        window.UpdateLayout();
        var caption = primary.GetVisualDescendants().OfType<TextBlock>().Single(text => text.Text == confirmation);
        var typeface = new Typeface(caption.FontFamily, caption.FontStyle, caption.FontWeight, caption.FontStretch);
        var textWidth = new FormattedText(confirmation, CultureInfo.GetCultureInfo("th-TH"), caption.FlowDirection,
            typeface, caption.FontSize, caption.Foreground).Width;
        Check(caption.Bounds.Width + 0.5 >= textWidth, "The primary action clipped its detection confirmation caption.");
        primary.Content = startCaption;
        window.UpdateLayout();
    }

    private static void CheckLetteringAppearance()
    {
        using var image = new SKBitmap(320, 100);
        using (var canvas = new SKCanvas(image))
        using (var paint = new SKPaint { Color = SKColors.Black })
        {
            canvas.Clear(SKColors.White);
            canvas.DrawRect(0, 0, 100, 100, paint);
            canvas.DrawRect(240, 0, 80, 100, paint);
        }
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        var dark = new SourceRegion(Guid.NewGuid(), 20, 30, 60, 40) { Kind = TextRegionKind.Balloon, Balloon = new(0, 0, 100, 100) };
        var light = new SourceRegion(Guid.NewGuid(), 120, 30, 60, 40) { Kind = TextRegionKind.Balloon };
        var sound = new SourceRegion(Guid.NewGuid(), 210, 30, 60, 40) { Kind = TextRegionKind.FreeText };
        var retained = light with { Id = Guid.NewGuid(), TextId = Guid.NewGuid() };
        var page = new PageDocument(Guid.NewGuid(), "contrast.png", png.ToArray(), 320, 100, []) { Regions = [dark, light, sound, retained] };
        var styles = UiPump.Wait(AutomaticLettering.PrepareAsync(page,
            [new(dark.Id, "มืด"), new(light.Id, "สว่าง"), new(sound.Id, "โครม", TextRegionKind.SoundEffect), new(retained.Id, "เดิม")], default));
        Check(styles[dark.Id].Color == 0xFFFFFFFF && styles[dark.Id].OutlineWidth == 0 &&
            styles[light.Id].Color == 0xFF000000 && styles[light.Id].OutlineWidth == 0 &&
            styles[sound.Id] is { Color: 0xFF000000, OutlineColor: 0xFFFFFFFF, OutlineWidth: > 0, Bold: true } &&
            !styles.ContainsKey(retained.Id), "Automatic lettering lost background contrast, the white effect outline, or hand-set typography.");
    }
}
