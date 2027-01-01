using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Settings;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class GuidedWorkspaceChecks
{
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    private sealed class Handler : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++; var body = await request.Content!.ReadAsStringAsync(token);
            return CloudFixture.Reply(body, _ => "พร้อมแล้ว");
        }
    }
    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!;
        Check(button.IsEffectivelyEnabled, "Disabled guided command: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
    }
    private static void Frame(Window window, string directory, string name)
    {
        Dispatcher.UIThread.RunJobs(); using var frame = window.CaptureRenderedFrame() ?? throw new InvalidOperationException("Missing guided render.");
        frame.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
        CloneLayoutChecks.SaveGeometry(window, directory, name);
    }
    private static void CheckWorkspaceNavigation(MainWindow window, Button primary, PageCanvas canvas)
    {
        var pages = window.FindControl<ListBox>("PageList")!;
        Check(pages.Focus(), "Page navigator could not receive keyboard focus.");
        void PressF6(RawInputModifiers modifiers)
        {
            window.KeyPressQwerty(PhysicalKey.F6, modifiers);
            window.KeyReleaseQwerty(PhysicalKey.F6, modifiers);
            Dispatcher.UIThread.RunJobs();
        }
        PressF6(RawInputModifiers.None);
        Check(primary.IsFocused, "F6 did not jump from the page navigator to the main workflow action.");
        PressF6(RawInputModifiers.None);
        Check(canvas.IsFocused, "F6 did not jump from the workflow to the Canvas.");
        PressF6(RawInputModifiers.None);
        Check(window.FindControl<Button>("PropertiesTab")!.IsFocused, "F6 did not jump to the Inspector.");
        PressF6(RawInputModifiers.Shift);
        Check(canvas.IsFocused, "Shift+F6 did not reverse the workspace focus order.");
    }

    public static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var store = new TranslationSettingsStore(Path.Combine(directory, "isolated-settings"));
        var recipe = new WorkflowRecipe { Detect = StepPolicy.Review, Read = StepPolicy.Review, Reader = ReadingEngine.Google };
        UiPump.Wait(store.SaveApplicationAsync(new AppPreferences { Google = new("gemini-3.8-flash", "th", "low"), Workflow = recipe }, null));
        using var handler = new Handler(); using var http = new HttpClient(handler);
        var window = new MainWindow(store, new GoogleApiClient(http), Path.Combine(directory, "recovery")) { Width = 1440, Height = 900 };
        window.Show();
        try
        {
            var primaryAction = window.FindControl<Button>("GuidedPrimary")!;
            var options = window.FindControl<Button>("GuidedOptions")!;
            var singleStep = window.FindControl<Button>("GuidedSingleStep")!;
            var stepMenu = (MenuFlyout)singleStep.Flyout!;
            var canvasZone = window.FindControl<Border>("CanvasZone")!;
            var artwork = window.FindControl<Grid>("CanvasWorkspace")!;
            double Edge(Control control, double x) => control.TranslatePoint(new Point(x, 0), canvasZone)!.Value.X;
            window.Width = 1100;
            window.Height = 650;
            Dispatcher.UIThread.RunJobs();
            Check(!primaryAction.IsVisible && !options.IsVisible && !singleStep.IsVisible && window.FindControl<Button>("EmptyImportButton")!.IsVisible &&
                !window.FindControl<StackPanel>("InspectorControls")!.IsVisible &&
                string.IsNullOrEmpty(window.FindControl<TextBlock>("FileSaveState")!.Text),
                "An empty workspace exposed a workflow command or idle file status.");
            var emptyArtwork = artwork.TranslatePoint(default, canvasZone);
            Frame(window, directory, "00-empty-compact");

            foreach (var file in HardTestFixtures.Sample())
            {
                using var stream = File.OpenRead(file);
                window.AddImages([UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(file), stream))]);
            }
            window.Document.SelectPage(window.Document.Pages[0].Id);
            Dispatcher.UIThread.RunJobs();
            var initialScope = window.FindControl<ComboBox>("GuidedScope")!;
            initialScope.SelectedIndex = 1;
            Check(primaryAction.Content is "ตั้งค่า Google", "Missing key presented a normal Start action.");
            Frame(window, directory, "00-prerequisite");
            Click(window, "GuidedPrimary");
            Check(window.SettingsSurface.IsVisible && handler.Calls == 0 && window.AutomationRun is null,
                "Opening the Google prerequisite started work or sent a request.");
            window.FindControl<TextBox>("CloudKeyInput")!.Text = "isolated-guided-ux";
            Click(window, "SaveCloudSettingsButton");
            UiPump.Until(() => !window.SettingsSurface.IsVisible);
            Check(initialScope.SelectedIndex == 1 && handler.Calls == 0 && window.AutomationRun is null,
                "Saving the prerequisite changed scope or started a run.");
            initialScope.SelectedIndex = 0;
            Check(primaryAction is { IsVisible: true, IsEnabled: true, Content: "เริ่มงาน 4 หน้า" },
                "The primary workflow action did not become Start after pages were added.");
            Check(options.IsVisible && singleStep.IsVisible && singleStep.IsEnabled && window.FindControl<Expander>("MoreToolsExpander") is null &&
                Math.Abs(canvasZone.Bounds.Width - Edge(options, options.Bounds.Width) - 12) < 1 &&
                Math.Abs(Edge(options, 0) - Edge(primaryAction, primaryAction.Bounds.Width) - 8) < 1 &&
                Math.Abs(Edge(primaryAction, 0) - Edge(singleStep, singleStep.Bounds.Width) - 8) < 1 &&
                artwork.TranslatePoint(default, canvasZone) == emptyArtwork,
                "Import or preflight moved the action row or the canvas.");
            var toast = ToastChecks.Host(window);
            window.UpdateLayout();
            var title = window.FindControl<Border>("WindowTitleBar")!;
            Check(toast.IsVisible && toast.Bounds.Height > 0 &&
                toast.TranslatePoint(new Point(toast.Bounds.Width / 2, 0), window) is { } toastCenter &&
                Math.Abs(toastCenter.X - window.ClientSize.Width / 2) < 1 &&
                toast.TranslatePoint(default, title) is { } toastOrigin &&
                Math.Abs(toastOrigin.Y - title.Bounds.Height - toast.Margin.Top) < 1 &&
                toast.TranslatePoint(default, artwork) is { Y: >= -6 and < 0 },
                "Workspace toast did not stay centered below the title bar.");
            Frame(window, directory, "01-ready-compact");
            var canvas = window.FindControl<PageCanvas>("Canvas")!;
            CheckWorkspaceNavigation(window, primaryAction, canvas);

            var columns = window.FindControl<Grid>("WorkspaceColumns")!.ColumnDefinitions;
            var (oldPagesWidth, oldInspectorWidth) = (columns[0].Width, columns[4].Width);
            columns[0].Width = new GridLength(300);
            columns[4].Width = new GridLength(480);
            var fittedScale = canvas.Scale;
            window.Width = 1000;
            window.Height = 560;
            window.UpdateLayout();
            var canvasWidth = canvasZone.Bounds.Width;
            Check(canvasWidth >= 300 && Edge(primaryAction, 0) >= 0 && Edge(options, options.Bounds.Width) <= canvasWidth &&
                singleStep.TranslatePoint(default, canvasZone)!.Value.Y > primaryAction.TranslatePoint(default, canvasZone)!.Value.Y &&
                canvas.Scale < fittedScale, "Wide panels clipped the compact toolbar or kept the old Fit scale.");
            Frame(window, directory, "01-ready-smallest");
            canvas.ZoomAt(canvas.Bounds.Center, 1.5);
            var manualScale = canvas.Scale;
            window.Width = 1440;
            window.Height = 900;
            columns[0].Width = oldPagesWidth;
            columns[4].Width = oldInspectorWidth;
            window.UpdateLayout();
            Check(canvas.Scale == manualScale, "Resizing discarded the manual zoom.");
            canvas.FitPage();
            Dispatcher.UIThread.RunJobs();
            var detected = new List<Guid>(); var readInputs = new List<(Guid Page, SourceRegion Region)>();
            window.AutomationPrepareOverride = async (job, page, token) =>
            {
                if (job.Step == WorkflowStep.Detect)
                {
                    detected.Add(page.Id);
                    return new() { Boxes = [new(675, 260, 185, 165, 1)], Included = [true], Regions = [new(Guid.NewGuid(), 675, 260, 185, 165)] };
                }
                if (job.Step == WorkflowStep.Read)
                {
                    var hash = await window.AutomationDraftCache!.PutAsync(page.Artwork.ToArray(), token);
                    foreach (var r in page.Regions) readInputs.Add((page.Id, r));
                    return new() { Readings = page.Regions.Select(r => new WorkflowReadDraft(new(window.Document.DocumentId, page.Id, r.Id, r.X, r.Y, r.Width, r.Height, r.Source), "Are you ready?", "readable", "en", hash)).ToArray() };
                }
                if (job.Step == WorkflowStep.Clean)
                {
                    var entries = new List<WorkflowCleanDraft>();
                    foreach (var r in page.Regions)
                    {
                        var width = (int)r.Width; var height = (int)r.Height;
                        using var bitmap = new SKBitmap(width, height); bitmap.Erase(SKColors.White);
                        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
                        var image = await window.AutomationDraftCache!.PutAsync(png.ToArray(), token);
                        var mask = await window.AutomationDraftCache.PutAsync(Enumerable.Repeat((byte)255, width * height).ToArray(), token);
                        entries.Add(new(r, (int)r.X, (int)r.Y, width, height, image, mask, image, image, Guid.NewGuid()));
                    }
                    return new() { Clean = entries.ToArray() };
                }
                return await window.PrepareAutomationStepAsync(job, page, token);
            };
            Check(window.FindControl<ComboBox>("GuidedScope")!.SelectedIndex == 0, "New workspace did not default to all pages.");
            Check(window.FindControl<StackPanel>("TypographyControls")!.IsVisible, "Typography is hidden before text work.");
            Frame(window, directory, "01-ready");
            Click(window, "GuidedPrimary");
            UiPump.Until(() => window.AutomationRun is { InWorkspace: true } run && run.Jobs.Count(j => j.WorkspaceReview) == 4);
            Check(detected.Count == 4 && readInputs.Count == 0 && handler.Calls == 0, "Detect did not stop the entire chapter before reading/translation.");
            Check(window.AutomationRun!.Next() is null && !window.AutomationRun.Complete && !window.AutomationSurface.IsVisible, "Inline detection lost its review barrier or opened a report window.");
            Check(!window.FindControl<Button>("GuidedCustomize")!.IsEnabled && !window.FindControl<Button>("RunAllButton")!.IsEnabled, "Active recipe could be replaced through an alternate entry.");
            Check(!window.FindControl<Button>("ImportButton")!.IsEnabled && !window.FindControl<Button>("AddPagesButton")!.IsEnabled &&
                !window.FindControl<Button>("InsertPagesButton")!.IsEnabled, "Image import was enabled during the main flow.");
            Check(window.Document.Pages.All(p => p.Regions.Length == 1), "Detected boxes were not editable on the real canvas.");
            Check(primaryAction.Content is "ยืนยันแล้วอ่านต่อ" &&
                window.FindControl<Button>("GuidedReviewPage")!.Content is "ยืนยันหน้านี้",
                "Detection review did not distinguish the next real stage from single-page confirmation.");
            Frame(window, directory, "02-detection-review");

            var firstPageId = window.Document.Pages[0].Id;
            window.Document.SelectPage(firstPageId); var original = window.Document.SelectedPage!.Regions[0]; window.Document.SelectRegion(original.Id);
            Dispatcher.UIThread.RunJobs();
            var start = canvas.PageToScreen(new(original.X + 50, original.Y + 50));
            var from = canvas.TranslatePoint(start, window)!.Value;
            var to = canvas.TranslatePoint(start + new Vector(-20 * canvas.Scale, 15 * canvas.Scale), window)!.Value;
            window.MouseMove(from); window.MouseDown(from, MouseButton.Left); window.MouseMove(to); window.MouseUp(to, MouseButton.Left); Dispatcher.UIThread.RunJobs();
            var edited = window.Document.SelectedPage!.Regions[0];
            Check(Math.Abs(edited.X - (original.X - 20)) < .1 && Math.Abs(edited.Y - (original.Y + 15)) < .1, "Headless pointer drag did not edit live source geometry.");
            window.Document.Undo(); Check(window.Document.SelectedPage!.Regions[0] == original, "Region drag did not own Undo."); window.Document.Redo();
            window.Document.SelectPage(window.Document.Pages[1].Id); window.Document.SelectPage(firstPageId);
            Check(window.Document.SelectedPage!.Regions[0] == edited, "Page navigation lost edited regions.");

            var path = Path.Combine(directory, "review-regions.moxzk");
            UiPump.Wait(window.SaveProjectToAsync(path)); UiPump.Wait(window.OpenProjectFromAsync(path));
            Check(window.AutomationRun is { InWorkspace: true, Complete: false } && window.AutomationRun.Jobs.Count(j => j.WorkspaceReview) == 4 && handler.Calls == 0,
                "Saved editable detection did not restore without network calls.");
            Check(window.Document.Pages[0].Regions[0] == edited, "Restore replaced manual geometry.");
            UiPump.Wait(window.ContinueGuidedWorkflowAsync());
            UiPump.Until(() => window.AutomationSurface.ReviewBody.Children.OfType<TextBox>().Any());
            Check(detected.Count == 4 && readInputs.Any(r => r.Page == firstPageId && r.Region == edited), "Continue redetected or read stale geometry.");
            Check(window.Document.Pages.All(p => p.Regions[0].Source.Length == 0) && handler.Calls == 0, "Read review applied sources or translated before confirmation.");
            Check(window.FindControl<ScrollViewer>("GuidedDraftScroll")!.IsVisible && !window.AutomationSurface.IsVisible, "Read review is not in the workspace.");
            Check(primaryAction.Content is "ยืนยันแล้วแปลต่อ", "Reading review did not name its next stage.");
            Frame(window, directory, "03-reading-review");
            var editor = window.AutomationSurface.ReviewBody.Children.OfType<TextBox>().Single(); editor.Text = "OWNER SOURCE";
            UiPump.Wait(window.SaveProjectToAsync(path)); UiPump.Wait(window.OpenProjectFromAsync(path));
            Check(handler.Calls == 0, "Opening a source-review project sent a request.");
            UiPump.Wait(window.ContinueGuidedWorkflowAsync());
            Check(window.AutomationRun!.Complete && handler.Calls == 4, "Confirmed reading did not complete the real translation protocol across all pages.");
            Check(window.Document.Pages[0].Regions[0].Source == "OWNER SOURCE" && window.Document.Pages[0].Regions[0].X == edited.X, "Continuation lost owner source or geometry.");
            Check(window.Document.Pages.All(p => p.Texts.Length == 1 && p.Patches.Length == 1), "Automatic Clean/lettering did not reach every page.");
            Check(!canvas.RegionMode && window.Document.SelectedText is not null, "Completed translation remained in source-region editing mode.");
            Frame(window, directory, "04-translated");
            window.Width = 1100; window.Height = 650; Dispatcher.UIThread.RunJobs();
            var primary = window.FindControl<Button>("GuidedPrimary")!;
            var point = primary.TranslatePoint(default, window)!.Value;
            Check(point.X >= 0 && point.X + primary.Bounds.Width <= 1100 && primary.Bounds.Height > 0, "Main action was clipped at minimum size.");
            Frame(window, directory, "05-compact");

            // The ordinary setup is compact. Page scope and individual policies come into view on demand.
            var before = handler.Calls;
            var previousRecipe = window.Document.Workflow;
            var scope = window.FindControl<ComboBox>("GuidedScope")!;
            options.Flyout!.ShowAt(options);
            Dispatcher.UIThread.RunJobs();
            Click(window, "GuidedCustomize");
            var setup = window.AutomationSurface;
            var pageOptions = setup.FindControl<StackPanel>("PageOptions")!;
            var stepOptions = setup.FindControl<Grid>("StepOptions")!;
            var processingOptions = setup.FindControl<StackPanel>("ProcessingOptions")!;
            var reviewSummary = setup.FindControl<TextBlock>("SetupReview")!;
            var apply = setup.FindControl<Button>("StartRunButton")!;
            Check(!pageOptions.IsVisible && stepOptions.IsVisible && !processingOptions.IsVisible &&
                setup.SelectedPages.Length == 4 && setup.ClientSize.Width == 680,
                "Setup did not present the step controls with the existing page scope.");
            var detectPolicy = setup.FindControl<ComboBox>("DetectPolicy")!;
            var readPolicy = setup.FindControl<ComboBox>("ReadPolicy")!;
            detectPolicy.SelectedIndex = readPolicy.SelectedIndex = (int)StepPolicy.Automatic;
            Check(!reviewSummary.IsVisible, "Automatic stages reported a review stop.");
            Frame(setup, directory, "06-setup-overview");
            detectPolicy.SelectedIndex = (int)StepPolicy.Review;
            Check(reviewSummary.Text!.Contains("ตรวจกรอบ") && setup.Recipe.Detect == StepPolicy.Review &&
                setup.Recipe.Read == StepPolicy.Automatic, "Detect Review did not report the single Canvas stop.");
            readPolicy.SelectedIndex = (int)StepPolicy.Review;
            Check(reviewSummary.Text!.Contains("อ่านต้นฉบับ"), "The summary did not reflect a manual stage change.");
            Frame(setup, directory, "07-setup-steps");
            foreach (var name in new[] { "DetectPolicy", "ReadPolicy", "TranslatePolicy", "CleanPolicy", "FitPolicy" })
                setup.FindControl<ComboBox>(name)!.SelectedIndex = (int)StepPolicy.Skip;
            Check(!apply.IsEnabled, "Setup allowed applying a workflow with every stage skipped.");
            foreach (var dialog in new Window[] { window.SettingsSurface, setup })
            {
                Check(!dialog.ShowInTaskbar && !dialog.CanMinimize && !dialog.CanMaximize,
                    $"{dialog.GetType().Name} should stay out of the taskbar and disallow minimize/maximize.");
                var titleBar = dialog.FindControl<Moxzk.Desktop.Views.DialogTitleBar>("TitleBar")!;
                Check(titleBar.FindControl<Button>("CloseDialog") is not null &&
                    titleBar.FindControl<Button>("MinimizeDialog") is null &&
                    titleBar.FindControl<Button>("MaximizeDialog") is null,
                    $"{dialog.GetType().Name} title bar should expose only CloseDialog.");
            }
            setup.FindControl<Moxzk.Desktop.Views.DialogTitleBar>("TitleBar")!.FindControl<Button>("CloseDialog")!
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!setup.IsVisible && window.Document.Workflow == previousRecipe, "Cancel changed the active recipe.");

            scope.SelectedIndex = 3;
            UiPump.Until(() => setup.IsVisible);
            Check(pageOptions.IsVisible && !stepOptions.IsVisible && setup.SelectedPages.Length == 0 && !apply.IsEnabled && scope.SelectedIndex == 0,
                "The page picker did not keep the previous scope until selection.");
            setup.FindControl<Button>("CloseButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(scope.SelectedIndex == 0 && !setup.IsVisible, "Cancelling the page picker changed the active scope.");

            scope.SelectedIndex = 3;
            var pages = setup.FindControl<ListBox>("PagesInput")!;
            pages.SelectedItems = pages.Items.Cast<object>().Take(2).ToList();
            Check(apply is { IsEnabled: true, Content: "ใช้หน้าที่เลือก" } && !setup.FindControl<Button>("EditProcessingOptions")!.IsVisible,
                "Choosing pages tried to change stage settings.");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiPump.Until(() => !setup.IsVisible);
            Check(scope.SelectedIndex == 2 && handler.Calls == before && window.Document.Workflow == previousRecipe,
                "A page-only selection changed the recipe or started work.");
            Click(window, "GuidedCustomize");
            setup.FindControl<Button>("EditPageSelection")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(pageOptions.IsVisible && setup.SelectedPages.Length == 2, "Setup did not load the selected scope.");
            setup.FindControl<Button>("EditPageSelection")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!pageOptions.IsVisible && stepOptions.IsVisible && setup.SelectedPages.Length == 2,
                "Returning to stages lost the selected pages.");
            var advanced = setup.FindControl<Button>("EditProcessingOptions")!;
            setup.UpdateLayout();
            var size = setup.ClientSize;
            var buttonBounds = advanced.Bounds;
            var footerPosition = apply.TranslatePoint(default, setup);
            advanced.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            setup.UpdateLayout();
            var last = setup.FindControl<CheckBox>("ReplaceInput")!;
            Check(processingOptions.IsVisible && !stepOptions.IsVisible && !pageOptions.IsVisible &&
                size == setup.ClientSize && advanced.Bounds == buttonBounds && apply.TranslatePoint(default, setup) == footerPosition &&
                last.TranslatePoint(new Point(0, last.Bounds.Height), setup)!.Value.Y <= footerPosition!.Value.Y,
                "Advanced options changed the shell geometry or clipped controls at the bottom.");
            setup.FindControl<ComboBox>("TraversalInput")!.SelectedIndex = (int)WorkflowTraversal.ByPage;
            detectPolicy.SelectedIndex = (int)StepPolicy.Review;
            foreach (var name in new[] { "ReadPolicy", "TranslatePolicy", "CleanPolicy", "FitPolicy" })
                setup.FindControl<ComboBox>(name)!.SelectedIndex = (int)StepPolicy.Skip;
            Check(apply.IsEnabled && setup.SelectedPages.Length == 2 &&
                setup.Recipe.Traversal == WorkflowTraversal.ByPage, "Changing stages discarded the selected pages or traversal choice.");
            Frame(setup, directory, "08-setup-selected-pages");
            var footer = apply.TranslatePoint(default, setup)!.Value;
            Check(footer.Y + apply.Bounds.Height <= setup.ClientSize.Height && apply.Bounds.Height > 0,
                "Apply was clipped when setup sections expanded.");
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiPump.Until(() => !setup.IsVisible);
            Check(handler.Calls == before && window.Document.Workflow?.Translate == StepPolicy.Skip, "Applying a recipe started a request or lost independent policies.");
            Check(window.Document.Workflow?.Reader == ReadingEngine.Google, "Changing stages replaced the configured reading engine.");
            Check(scope.SelectedIndex == 2, "Applying selected pages did not set the workspace scope.");
            // Use the actual pinned local detector on the same four fixture pixels.
            window.AutomationPrepareOverride = null;
            window.Document.LoadProject(window.Document.Pages.Select(p => p with { Regions = [], Texts = [], Patches = [] }).ToImmutableArray());
            UiPump.Wait(window.StartAutomationAsync(window.Document.Pages.Select(p => p.Id).ToHashSet(), WorkflowRecipe.DetectOnly, inWorkspace: true));
            Check(window.AutomationRun!.Jobs.Count(j => j.WorkspaceReview) == 4 && window.Document.Pages.All(p => p.Regions.Length > 0) && handler.Calls == before,
                "Actual hard-test detection did not stop in the workspace without cloud work.");
            foreach (var page in window.Document.Pages) Console.WriteLine($"Real Detect · {page.Name}: {page.Regions.Length} editable candidates (not a precision/recall score).");
            Frame(window, directory, "06-real-detection");
            window.AutomationPrepareOverride = (_, _, _) => Task.FromException<WorkflowPayload?>(new Moxzk.Desktop.Ocr.OcrException("Expected reading failure"));
            UiPump.Wait(window.StartAutomationAsync(window.Document.Pages.Select(p => p.Id).ToHashSet(), WorkflowRecipe.ReadOnly with { Read = StepPolicy.Automatic, Reader = ReadingEngine.Google }, inWorkspace: true));
            var noteButton = window.FindControl<Button>("GuidedOpenNotes")!;
            var notes = (ListBox)((Flyout)noteButton.Flyout!).Content!;
            Check(noteButton.IsVisible && notes.ItemCount == 4 &&
                primary.IsVisible && primary.IsEnabled && primary.Content is "ทำต่อ 4 หน้า",
                "Failed guided work hid its error in final review or its explicit retry.");
            notes.SelectedIndex = 0;
            Check(window.FindControl<TextBlock>("GuidedReviewHint")!.Text!.Contains("Expected reading failure", StringComparison.Ordinal),
                "Selecting a failed page did not expose its error.");
            window.AutomationPrepareOverride = (_, page, _) => Task.FromResult<WorkflowPayload?>(new()
            { Readings = page.Regions.Select(r => new WorkflowReadDraft(new(window.Document.DocumentId, page.Id, r.Id, r.X, r.Y, r.Width, r.Height, r.Source), "HELLO", "readable", "en", "")).ToArray() });
            Click(window, "GuidedPrimary"); UiPump.Until(() => window.AutomationRun!.Complete && singleStep.IsEnabled);
            Check(window.Document.Pages.All(p => p.Regions.All(r => r.Source == "HELLO")), "The primary Retry did not recover unfinished pages.");

            var fullRecipe = new WorkflowRecipe { Detect = StepPolicy.Review };
            var fixturePages = window.Document.Pages.Select(page => page with { Regions = [], Texts = [], Patches = [] }).ToImmutableArray();
            window.Document.LoadProject(fixturePages);
            window.Document.UpdateWorkflow(fullRecipe);
            var first = fixturePages[0];
            window.Document.SelectPage(first.Id);
            window.Document.AddRegion(0, 0, 24, 24);
            var manualRegion = window.Document.SelectedRegion!;
            window.AutomationPrepareOverride = null;
            WorkflowRun RunOneStep(string name)
            {
                var previous = window.AutomationRun;
                Check(singleStep.IsEnabled, "Single-step menu is not available.");
                stepMenu.Items.OfType<MenuItem>().Single(item => Equals(item.Tag, name)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                UiPump.Until(() => window.AutomationRun is { Complete: true } run && !ReferenceEquals(previous, run) && singleStep.IsEnabled);
                return window.AutomationRun!;
            }
            var topStepItems = stepMenu.Items.OfType<MenuItem>().ToArray();
            Check(topStepItems.Select(item => item.Name).SequenceEqual(
                ["GuidedSingleScope", "GuidedSingleDetect", "GuidedSingleRead", "GuidedSingleTranslate", "GuidedSingleClean", "GuidedSingleFit", "GuidedSingleMoreMenu"]),
                "Single-step menu top level did not keep the 5 standard steps in order plus the touch-up submenu.");
            var moreMenuItems = topStepItems.Last().Items.OfType<MenuItem>().ToArray();
            Check(moreMenuItems.Select(item => item.Name).SequenceEqual(
                ["GuidedMissingClean", "GuidedReflow", "GuidedSingleAssistantPolish"]),
                "Single-step touch-up submenu did not contain the expected secondary commands.");
            Check(Equals(moreMenuItems.Single(item => item.Name == "GuidedReflow").Header, "จัดวางไทยตามบอลลูนใหม่"),
                "Reflow menu item duplicated the scope text.");
            scope.SelectedIndex = 1;
            var localRun = RunOneStep("Detect");
            Check(localRun.SingleStep && localRun.Jobs is [{ Step: WorkflowStep.Detect, PageId: var id }] && id == first.Id &&
                window.Document.Pages[0].Regions.Contains(manualRegion) && window.Document.Pages[0].Regions.Length > 1 &&
                window.Document.Pages.Skip(1).All(page => page.Regions.IsEmpty) && canvas.RegionMode &&
                !window.FindControl<StackPanel>("GuidedReviewPanel")!.IsVisible && handler.Calls == before,
                "The current-page command did not immediately add only new frames without Google or review.");
            var count = window.Document.Pages[0].Regions.Length;
            window.Document.Undo();
            Check(window.Document.Pages[0].Regions.SequenceEqual([manualRegion]), "Undo did not retain the manual frame.");
            window.Document.Redo();
            Check(window.Document.Pages[0].Regions.Length == count, "Redo did not restore the detected frames.");

            scope.SelectedIndex = 3;
            pages.SelectedItems = pages.Items.Cast<object>().Skip(1).Take(2).ToList();
            apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiPump.Until(() => !setup.IsVisible);
            var subset = RunOneStep("Detect");
            Check(subset.Pages.SequenceEqual(fixturePages.Skip(1).Take(2).Select(page => page.Id)) &&
                window.Document.Pages.Skip(1).Take(2).All(page => !page.Regions.IsEmpty) && window.Document.Pages[3].Regions.IsEmpty,
                "The selected-page command ran outside its captured scope.");
            scope.SelectedIndex = 0;
            var all = RunOneStep("Detect");
            Check(all.Pages.SequenceEqual(fixturePages.Select(page => page.Id)) && window.Document.Pages.All(page => !page.Regions.IsEmpty) &&
                window.Document.Pages[0].Regions.Length == count && window.Document.Workflow == fullRecipe && handler.Calls == before &&
                primaryAction.Content is "เริ่มงาน 4 หน้า", "Chapter detection duplicated work or replaced the full workflow.");
            Frame(window, directory, "09-single-step-applied");
            scope.SelectedIndex = 1;
            window.AutomationPrepareOverride = (job, page, _) => Task.FromResult<WorkflowPayload?>(job.Step == WorkflowStep.Read ? new()
            {
                Readings = page.Regions.Where(r => r.Id == manualRegion.Id).Select(r => new WorkflowReadDraft(
                    new(window.Document.DocumentId, page.Id, r.Id, r.X, r.Y, r.Width, r.Height, r.Source), "HELLO", "readable", "en", "")).ToArray()
            } : null);
            Check(RunOneStep("Read").Jobs is [{ Step: WorkflowStep.Read }] && handler.Calls == before &&
                window.Document.Pages[0].Regions.Single(r => r.Id == manualRegion.Id).Source == "HELLO" && window.Document.Pages[0].Texts.IsEmpty,
                "Reading started another stage or failed to publish the source.");
            window.AutomationPrepareOverride = null;
            Check(RunOneStep("Translate").Jobs is [{ Step: WorkflowStep.Translate }] && handler.Calls > before &&
                window.Document.Pages[0].Texts.Any(text => text.Text == "พร้อมแล้ว") && window.Document.Pages.All(page => page.Patches.IsEmpty),
                "Translation did not use the accepted source or started Clean.");
            var callsAfterTranslation = handler.Calls;
            window.AutomationPrepareOverride = (_, _, _) => Task.FromResult<WorkflowPayload?>(null);
            Check(RunOneStep("Clean").Jobs is [{ Step: WorkflowStep.Clean }] && RunOneStep("Fit").Jobs is [{ Step: WorkflowStep.Fit }] &&
                window.Document.Workflow == fullRecipe && handler.Calls == callsAfterTranslation,
                "Clean/Fit launched another stage, used Google, or changed the saved recipe.");
            Console.WriteLine("PASS: directly ran Detect on current, selected and whole-chapter scopes on four real pages. Preserved manual frames and workflow settings, verified undo/redo and no Google or modal review.");
            Console.WriteLine("PASS: guided workspace on four sample pages from the hard-test chapter; all-page detection barrier, actual headless region drag/Undo, save/reopen without calls, edited source/geometry continuation, inline reading, translation protocol, Clean/Fit, Apply without requests, and 1100x650 rendering. Local processors/cloud responses are controlled fixtures; no hardware or live Google acceptance.");
        }
        finally
        {
            store.DeleteKey(); window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close();
            UiPump.Until(() => !window.IsVisible);
        }
    }
}
