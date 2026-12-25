using System.Net;
using System.Diagnostics;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class StoryCarryoverChecks
{
    private sealed class LiveHandler : DelegatingHandler
    {
        public List<string> Requests { get; } = [];
        public List<object> Replies { get; } = [];
        public LiveHandler() : base(new HttpClientHandler { AllowAutoRedirect = false }) { }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (Requests.Count >= 7) throw new InvalidOperationException("Live fixture exceeded its seven-request bound.");
            var body = await request.Content!.ReadAsStringAsync(token); Requests.Add(body);
            Console.WriteLine($"LIVE: requesting page {Requests.Count}/7, {CloudFixture.Frames(body).Length} dialogue frames.");
            var response = await base.SendAsync(request, token);
            if (response.IsSuccessStatusCode)
            {
                await response.Content.LoadIntoBufferAsync(1024 * 1024, token);
                using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
                Replies.Add(new { status = json.RootElement.GetProperty("status").GetString(),
                    steps = json.RootElement.TryGetProperty("steps", out var steps) ? steps.Clone() : (JsonElement?)null });
            }
            else Replies.Add(new { status = (int)response.StatusCode });
            return response;
        }
    }

    public static void Live(string artifacts, string imageDirectory)
    {
        Directory.CreateDirectory(artifacts);
        var store = new TranslationSettingsStore();
        var preferences = store.Load();
        if (string.IsNullOrWhiteSpace(store.ReadKey())) throw new InvalidOperationException("No existing cloud credential is available for the live fixture.");
        var dialogue = new[]
        {
            new[] { "Ugh...", "I drank too much..." },
            new[] { "Hey, are you okay?", "Eh?", "A muscular and beefy tiger guy...", "Huh...", "What...", "My consciousness..." },
            new[] { "This place is...", "A love hotel...?" },
            new[] { "Oh", "Are you awake?", "It was quite a struggle getting you all the way here.", "Have you sobered up yet?", "I got drunk, passed out, and woke up in a love hotel...", "Did I get taken here?!" },
            new[] { "Hey!", "Are you listening?", "Whoa", "Whoa", "Whoa", "Are you scared?", "I was feeling really unwell, so I took my time to take in...", "That stings.", "Thank you, for helping me." },
            new[] { "Yeah, that's fine.", "It looked pretty dangerous.", "I mean...", "I just can't leave you alone there.", "A cutie like you..." },
            new[] { "This turn of events...", "Just so you know.", "I'm not doing this for free.", "You know that by now, right?" }
        };
        using var handler = new LiveHandler(); using var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var window = new MainWindow(store, new GoogleApiClient(http));
        void Wait(Task task)
        {
            var timer = Stopwatch.StartNew();
            while (!task.IsCompleted)
            {
                Dispatcher.UIThread.RunJobs();
                if (timer.Elapsed > TimeSpan.FromMinutes(10)) throw new TimeoutException("Live story fixture exceeded its time bound.");
                Thread.Sleep(2);
            }
            task.GetAwaiter().GetResult(); Dispatcher.UIThread.RunJobs();
        }
        try
        {
            window.Show();
            var savedProject = Path.Combine(artifacts, "live-story.moxzk");
            if (File.Exists(savedProject)) Wait(window.OpenProjectFromAsync(savedProject));
            else for (var i = 0; i < dialogue.Length; i++)
            {
                var name = $"{i + 3:00}.webp";
                using var input = File.OpenRead(Path.Combine(imageDirectory, name));
                var image = UiPump.Wait(ImageImport.ReadAsync(name, input));
                window.AddImages([image]);
                foreach (var source in dialogue[i])
                {
                    window.Document.AddRegion(50, 50, 900, 250);
                    window.Document.UpdateSource(source);
                }
            }
            Wait(window.TranslatePagesAsync(window.Document.Pages.Select(p => p.Id).ToHashSet()));
            File.WriteAllText(Path.Combine(artifacts, "requests.json"), JsonSerializer.Serialize(handler.Requests.Select(body => JsonDocument.Parse(body).RootElement.Clone())));
            File.WriteAllText(Path.Combine(artifacts, "replies.json"), JsonSerializer.Serialize(handler.Replies));
            File.WriteAllText(Path.Combine(artifacts, "memory.json"), JsonSerializer.Serialize(window.Document.Story.Memories));
            Wait(window.SaveProjectToAsync(savedProject));
            foreach (var page in window.Document.Pages)
            {
                var memory = window.Document.Story.Memories.FirstOrDefault(m => m.PageId == page.Id);
                Console.WriteLine($"LIVE {page.Name}: translated {page.Texts.Length}/{page.Regions.Length}; summary: {memory?.Summary ?? "not returned"}");
            }
            var complete = window.Document.Pages.All(p => p.Texts.Length == p.Regions.Length) && window.Document.Story.Memories.Length == 7;
            Console.WriteLine($"LIVE model={preferences.Model}; requests={handler.Requests.Count}; complete={complete}.");
            if (!complete) throw new InvalidOperationException("Live page/context contract was incomplete; inspect the fixture report without retrying automatically.");
        }
        finally
        {
            window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); Dispatcher.UIThread.RunJobs();
        }
    }

    private sealed class Handler : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var body = await request.Content!.ReadAsStringAsync(token); Requests.Add(body);
            var source = CloudFixture.Frames(body)[0].GetProperty("source").GetString()!;
            var fact = source.Contains("drank", StringComparison.Ordinal) ? "A character drank too much."
                : source.Contains("muscular", StringComparison.Ordinal) ? "A muscular tiger approaches; the character starts losing consciousness."
                : "They are now in a love hotel.";
            return CloudFixture.Reply(body, _ => "คำแปล", fact);
        }
    }

    public static void Run(string? artifacts)
    {
        using var bitmap = new SKBitmap(900, 1200); bitmap.Erase(SKColors.White);
        using var png = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        var sources = new[] { "Ugh... I drank too much...", "A muscular and beefy tiger guy... My consciousness...", "This place is... A love hotel...?" };
        var pages = sources.Select((source, i) => new PageDocument(Guid.NewGuid(), $"0{i + 3}.webp", png.ToArray(), 900, 1200, [])
            { Regions = [new(Guid.NewGuid(), 50, 50, 600, 250, source)] }).ToArray();
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-carryover-" + Guid.NewGuid().ToString("N"));
        var store = new TranslationSettingsStore(directory);
        UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "th"), "isolated-carryover"));
        using var handler = new Handler(); using var http = new HttpClient(handler);
        var window = new MainWindow(store, new GoogleApiClient(http));
        try
        {
            window.Show(); window.AddImages(pages.Select(p => UiPump.Wait(ImageImport.DecodeAsync(p))).ToArray());
            UiPump.Wait(window.TranslatePagesAsync(pages.Select(p => p.Id).ToHashSet()));
            var failures = new List<string>();
            var third = PageTranslation.Reference(window.Document.Pages, window.Document.Story, pages[2].Id, "th");
            if (!third.Summary.Contains("drank too much", StringComparison.Ordinal) || !third.Summary.Contains("muscular tiger", StringComparison.Ordinal))
                failures.Add("The later page forgot stored earlier-page facts when the model summarized only its current page.");
            var before = window.Document.Story;
            window.Document.SelectPage(pages[2].Id);
            window.FindControl<Button>("StoryTab")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
            if ((window.FindControl<ComboBox>("MemoryPagePicker")!.SelectedItem as MemoryPageEntry)?.PageId != pages[2].Id)
                failures.Add("Opening Story on a later page kept displaying the first page's summary.");
            var picker = window.FindControl<ComboBox>("MemoryPagePicker")!;
            var memoryText = window.FindControl<TextBox>("AutomaticMemoryText")!;
            var storyPane = window.FindControl<ScrollViewer>("StoryPane")!;
            var notes = window.FindControl<TextBox>("StoryNotes")!;
            var beforeEntries = picker.ItemsSource;
            storyPane.RaiseEvent(new FocusChangedEventArgs(Control.LostFocusEvent));
            Dispatcher.UIThread.RunJobs();
            if (!ReferenceEquals(picker.ItemsSource, beforeEntries))
                failures.Add("LostFocus on StoryPane replaced MemoryPagePicker.ItemsSource without an edit.");
            picker.SelectedItem = picker.Items.OfType<MemoryPageEntry>().First(e => e.PageId == pages[0].Id);
            Dispatcher.UIThread.RunJobs();
            storyPane.RaiseEvent(new FocusChangedEventArgs(Control.LostFocusEvent));
            Dispatcher.UIThread.RunJobs();
            notes.Focus();
            memoryText.Focus();
            Dispatcher.UIThread.RunJobs();
            if ((picker.SelectedItem as MemoryPageEntry)?.PageId != pages[0].Id)
                failures.Add("MemoryPagePicker reverted selection after LostFocus inside StoryPane.");
            if (memoryText.Text!.Contains("muscular tiger", StringComparison.Ordinal))
                failures.Add("Switching MemoryPagePicker to page 1 did not update AutomaticMemoryText.");
            if (window.FindControl<Button>("CorrectMemoryButton") is { } button)
            {
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
                if (window.Document.Story.Memories.Length != before.Memories.Length)
                    failures.Add("The apparent confirmation action removed automatic memory and broke its automatic use.");
            }
            foreach (var failure in failures) Console.WriteLine("FAIL: " + failure);
            if (failures.Count > 0) throw new InvalidOperationException("Story carryover reproduction failed: " + failures.Count);
            if (artifacts is not null)
            {
                Directory.CreateDirectory(artifacts);
                using var frame = window.CaptureRenderedFrame()!;
                frame.Save(Path.Combine(artifacts, "automatic-context-no-confirmation.png"), PngBitmapEncoderOptions.Default);
            }
            window.Document.UpdateStory(window.Document.Story with { Memories = [] });
            if (!window.FindControl<TextBox>("AutomaticMemoryText")!.Text!.Contains("drank too much", StringComparison.Ordinal))
                throw new InvalidOperationException("Existing earlier source was hidden when no AI summary was stored.");
            Console.WriteLine("PASS: prior-page facts survive page-local model summaries, and no confirmation action removes automatic memory.");
        }
        finally
        {
            window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); store.DeleteKey();
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) ||
                !Path.GetFileName(directory).StartsWith("moxzk-carryover-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe fixture cleanup.");
            Directory.Delete(directory, true);
        }
    }
}
