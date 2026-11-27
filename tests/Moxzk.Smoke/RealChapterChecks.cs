using System.Diagnostics;
using System.Text.Json;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Processing.Gpu;
using Moxzk.Desktop.Translation;

namespace Moxzk.Smoke;

internal static class RealChapterChecks
{
    private sealed record CloudCall(string Operation, int Status, double Seconds);

    private sealed class TraceHttp : DelegatingHandler
    {
        internal List<CloudCall> Completed { get; } = [];

        internal TraceHttp() : base(new HttpClientHandler { AllowAutoRedirect = false }) { }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var started = Stopwatch.GetTimestamp();
            var response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var operation = request.Method == HttpMethod.Get ? "list-models" : "interactions";
            lock (Completed) Completed.Add(new(operation, (int)response.StatusCode, Stopwatch.GetElapsedTime(started).TotalSeconds));
            return response;
        }
    }

    internal static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        var files = HardTestFixtures.Chapter();
        if (files.Any(path => !File.Exists(path))) throw new FileNotFoundException("The hard-test chapter needs the original files 1.png through 31.png.");

        // Load the same saved profile and credential as the app. This command never writes credentials or preferences.
        var store = new TranslationSettingsStore();
        var settings = store.LoadApplication();
        var key = store.ReadKey();
        if (string.IsNullOrWhiteSpace(key)) throw new InvalidOperationException("The active Moxzk profile has no Google API key.");
        if (string.IsNullOrWhiteSpace(settings.Google.Model)) throw new InvalidOperationException("The active Moxzk configuration has no translation model.");
        using var transport = new TraceHttp();
        using var http = new HttpClient(transport) { Timeout = Timeout.InfiniteTimeSpan };
        var cloud = new GoogleApiClient(http);
        var models = Wait(cloud.ListModelsAsync(key, default));
        if (!models.Contains(settings.Google.Model)) throw new InvalidOperationException("Google did not list the configured translation model for this key.");

        var recipe = settings.Workflow with
        {
            Detect = StepPolicy.Automatic, Read = StepPolicy.Automatic, Translate = StepPolicy.Automatic,
            Clean = StepPolicy.Automatic, Fit = StepPolicy.Automatic
        };
        var window = new MainWindow(store, cloud) { Width = 1440, Height = 900 };
        var installedHost = Path.GetFullPath(Path.Combine("artifacts", "build", "latest", "Moxzk.Desktop.exe"));
        if (File.Exists(installedHost)) GpuAcceleration.HostOverride = installedHost;
        var originals = new List<ImportedPage>();
        var preparationSeconds = new Dictionary<WorkflowStep, double>();
        try
        {
            window.Show();
            if (settings.GpuEnabled) Wait(GpuAcceleration.RefreshAsync());
            foreach (var file in files)
            {
                using var stream = File.OpenRead(file);
                originals.Add(Wait(ImageImport.ReadAsync(Path.GetFileName(file), stream)));
            }
            window.AddImages(originals);
            var ordinal = window.Document.Pages.Select((page, index) => (page.Id, Number: index + 1)).ToDictionary(p => p.Id, p => p.Number);
            if (ordinal.Count != HardTestFixtures.PageCount ||
                !window.Document.Pages.Select(p => p.Name).SequenceEqual(files.Select(Path.GetFileName)))
                throw new InvalidOperationException("The chapter did not import in original page order.");
            Console.WriteLine($"Starting {ordinal.Count} pages with {settings.Google.Model} ({settings.Google.Language}), reader={recipe.Reader}, traversal={recipe.Traversal}, GPU ready={GpuAcceleration.Enabled}.");
            window.AutomationPrepareOverride = async (job, page, token) =>
            {
                Console.WriteLine($"{job.Step} {ordinal[page.Id]}/{ordinal.Count}");
                var work = Stopwatch.GetTimestamp();
                try { return await window.PrepareAutomationStepAsync(job, page, token); }
                finally { preparationSeconds[job.Step] = preparationSeconds.GetValueOrDefault(job.Step) + Stopwatch.GetElapsedTime(work).TotalSeconds; }
            };
            var wall = Stopwatch.StartNew();
            Wait(window.StartAutomationAsync(ordinal.Keys.ToHashSet(), recipe, inWorkspace: true));
            wall.Stop();
            var run = window.AutomationRun ?? throw new InvalidOperationException("The chapter run did not start.");
            var pages = window.Document.Pages;
            var project = Path.Combine(directory, "chapter.moxzk");
            var projectSaved = Wait(window.SaveProjectToAsync(project));
            var artwork = originals.ToDictionary(page => page.Document.Id, page => page.Image);
            var overflow = TextFitting.FirstOverflow(pages);
            var zipExported = false;
            if (overflow is null)
            {
                Wait(PageExport.ZipAsync(Path.Combine(directory, "chapter.zip"), pages, artwork));
                zipExported = true;
            }
            foreach (var index in new[] { 0, 9, 19, 30 })
            {
                var page = pages[index];
                using var preview = PageExport.Render(page, artwork[page.Id]);
                preview.Save(Path.Combine(directory, $"preview-{index + 1:D2}.png"), PngBitmapEncoderOptions.Default);
            }
            using (var preview = window.CaptureRenderedFrame()!)
                preview.Save(Path.Combine(directory, "workspace.png"), PngBitmapEncoderOptions.Default);

            var report = new
            {
                CreatedUtc = DateTimeOffset.UtcNow,
                settings.Google.Model, settings.Google.Language, Reader = recipe.Reader.ToString(), Images = recipe.Images.ToString(),
                Traversal = recipe.Traversal.ToString(), GpuConfigured = settings.GpuEnabled, GpuReady = GpuAcceleration.Enabled,
                run.Complete, run.Stopped, run.ProcessingTime, WallSeconds = wall.Elapsed.TotalSeconds,
                PreparationSeconds = preparationSeconds, ProjectSaved = projectSaved,
                ZipExported = zipExported, FirstOverflowPage = overflow?.Page.Name,
                Cloud = transport.Completed,
                Pages = pages.Select(p => new { Number = ordinal[p.Id], p.Name, p.PixelWidth, p.PixelHeight,
                    Regions = p.Regions.Length, Read = p.Regions.Count(r => !string.IsNullOrWhiteSpace(r.Source)),
                    Translated = p.Texts.Count(t => !string.IsNullOrWhiteSpace(t.Text)), CleanPatches = p.Patches.Length }),
                Jobs = run.Jobs.Select(j => new { Page = ordinal[j.PageId], Step = j.Step.ToString(), State = j.State.ToString(), j.Error, j.Timing }),
                Notes = run.Notes.Select(n => new { Page = ordinal[n.PageId], n.RegionId, Step = n.Step.ToString(), n.Message })
            };
            File.WriteAllText(Path.Combine(directory, "report.json"), JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"Finished {pages.Length} pages in {wall.Elapsed}. {run.Jobs.Count(j => j.State == WorkflowJobState.Failed)} failed jobs. Project saved={projectSaved}; ZIP exported={zipExported}.");
        }
        finally
        {
            GpuAcceleration.SetPreference(false);
            GpuAcceleration.HostOverride = null;
            if (window.Document.Pages.IsEmpty)
                foreach (var page in originals) page.Dispose();
            window.Document.MarkSaved(window.Document.CaptureSnapshot());
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static void Wait(Task operation)
    {
        while (!operation.IsCompleted)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(10);
        }
        operation.GetAwaiter().GetResult();
        Dispatcher.UIThread.RunJobs();
    }

    private static T Wait<T>(Task<T> operation)
    {
        Wait((Task)operation);
        return operation.GetAwaiter().GetResult();
    }
}
