using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class LetteringChecks
{
    private const string Thai = "กว่าจะพาคุณมาถึงที่นี่ได้ ลำบากเอาเรื่องเหมือนกันนะ";
    private static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    private static void RejectOverflow(Action action)
    { try { action(); } catch (InvalidOperationException ex) when (ex.Message.Contains("ล้นกรอบ", StringComparison.Ordinal)) { return; } throw new InvalidOperationException("Clipped export was accepted."); }
    private static byte[] Png(Bitmap bitmap)
    { using var data = new MemoryStream(); bitmap.Save(data, PngBitmapEncoderOptions.Default); return data.ToArray(); }
    private sealed class Handler : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public bool Whisper { get; set; }
        public TaskCompletionSource? Hold { get; set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            if (Hold is { } pending) await pending.Task.WaitAsync(token);
            if (Whisper)
            {
                var body = await request.Content!.ReadAsStringAsync(token);
                var id = CloudFixture.Frames(body).Single(f => f.GetProperty("translate").GetBoolean()).GetProperty("id").GetString();
                return CloudFixture.Raw(JsonSerializer.Serialize(new { translations = new[] { new
                    { id, text = "เงียบก่อน", delivery = "whisper", emotion = "angry", intensity = 5, confidence = "high" } } }));
            }
            return await CloudFixture.AdaptAsync(request, CloudFixture.TextReply(Thai));
        }
    }

    private static TranslationSettingsStore MockSettings(string directory, Dictionary<string, string?>? credentials = null)
    {
        var keys = credentials ?? new Dictionary<string, string?>();
        return new(directory, target => keys.GetValueOrDefault(target), (target, key) => keys[target] = key);
    }

    public static void Run(string? artifacts)
    {
        var directory = Path.Combine(Path.GetTempPath(), "moxzk-lettering-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var store = MockSettings(directory);
        try
        {
            using var source = new SKBitmap(720, 900); source.Erase(SKColors.White);
            using var image = source.Encode(SKEncodedImageFormat.Png, 100);
            var region = new SourceRegion(Guid.NewGuid(), 40, 50, 160, 110, "accepted source");
            var page = new PageDocument(Guid.NewGuid(), "Thai.png", image.ToArray(), 720, 900, []) { Regions = [region] };
            var original = new TextObject(Guid.NewGuid(), 40, 50, 160, 110, Text: Thai, FontSize: 64);
            var linked = page with { Texts = [original], Regions = [region with { TextId = original.Id }] };
            var reference = PageTranslation.Reference([linked], new(), page.Id, "th");
            var memory = new PageMemory(page.Id, PageTranslation.DialogueStamp(linked), reference.PrefixStamp,
                reference.OwnerStamp, "", [new("journey", "ลำบากเอาเรื่อง")]);
            var story = new StoryContext { Memories = [memory] };
            Check(PageTranslation.Reference([linked], story, page.Id, "th", forLayout: true).Terms.Length == 1 &&
                PageTranslation.Reference([linked], story, page.Id, "th").Terms.IsEmpty &&
                PageTranslation.Reference([linked], story with { Notes = "changed" }, page.Id, "th", forLayout: true).Terms.IsEmpty,
                "Reflow dropped a current term, used stale memory or leaked local terms into the translation prompt.");
            Check(TextFitting.Overflows(original), "Thai clipping regression fixture does not overflow.");
            var font = TextFitting.FontSizeToFit(original);
            Check(font is >= 12 and < 64 && !TextFitting.Overflows(original with { FontSize = font.Value }), "Long Thai output was not fitted to its frame.");
            Check(TextFitting.Overflows(original with { FontSize = font!.Value + 1 }), "Fit left an unnecessarily small font.");
            Check(TextFitting.FontSizeToFit(original with { Width = 5, Height = 5 }) is null, "Fit silently shrank unreadable text below the automatic minimum.");
            var small = original with { Text = "น้ำ", FontSize = 9, Width = 160, Height = 110 };
            Check(TextFitting.FontSizeToFit(small) == 9 && TextFitting.FontSizeToFit(small with { Text = "" }) == 9 &&
                !TextFitting.Overflows(small with { Text = "\n\n\n", Height = 1 }), "Fit enlarged existing small text or treated blank content as clipped lettering.");
            var model = new EditorDocument(); model.LoadProject([page]); model.SelectRegion(region.Id);
            try { model.TryApplyTranslation(model.CaptureTranslationTarget()!, Thai, double.NaN); throw new InvalidOperationException("Invalid prepared font accepted."); }
            catch (ArgumentOutOfRangeException) { }
            Check(!model.IsDirty, "Invalid prepared font created a history edit.");
            using var artwork = UiPump.Wait(ImageImport.DecodeAsync(page));
            foreach (var alignment in Enum.GetValues<ParagraphAlignment>())
            foreach (var bold in new[] { false, true })
            foreach (var spacing in new[] { 50.0, 120, 180 })
            foreach (var phrase in new[] { Thai, "ตื่นอยู่ไหม?", "น้ำ กิ๊ง ผู้ใหญ่\nแล้วตื่นมาที่นี่ได้ยังไง?!", "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789" })
            {
                var candidate = original with { Text = phrase, Bold = bold, Italic = alignment != ParagraphAlignment.Left,
                    Underline = spacing != 120, Alignment = alignment, LineSpacing = spacing,
                    OutlineWidth = spacing == 120 ? 0 : 2.5, OutlineColor = 0xFF993333 };
                var size = TextFitting.FontSizeToFit(candidate);
                Check(size is not null, $"Representative Thai/Latin text could not fit: {alignment}, bold={bold}, italic={candidate.Italic}, underline={candidate.Underline}, spacing={spacing}: {phrase}");
                var fitted = candidate with { FontSize = size!.Value };
                var fittedPage = page with { Texts = [fitted] };
                using var clipped = PageExport.Render(fittedPage, artwork.Image);
                using var complete = Unclipped(fittedPage, artwork.Image);
                if (!Png(clipped).SequenceEqual(Png(complete)))
                {
                    if (artifacts is not null) { Directory.CreateDirectory(artifacts); clipped.Save(Path.Combine(artifacts, "fit-clipped.png"), PngBitmapEncoderOptions.Default); complete.Save(Path.Combine(artifacts, "fit-unclipped.png"), PngBitmapEncoderOptions.Default); }
                    using var measured = FullText.Layout(fitted);
                    using var before = SKBitmap.Decode(Png(complete)); using var after = SKBitmap.Decode(Png(clipped));
                    var changes = new List<(int X, int Y)>();
                    for (var y = 0; y < before.Height; y++) for (var x = 0; x < before.Width; x++) if (before.GetPixel(x, y) != after.GetPixel(x, y)) changes.Add((x, y));
                    throw new InvalidOperationException($"Fitted {alignment}/{bold} size={size} glyphs clipped at {changes.Min(p => p.X)},{changes.Min(p => p.Y)}..{changes.Max(p => p.X)},{changes.Max(p => p.Y)}; width={measured.Width}, height={measured.Height}, extent={measured.Extent}, leading={measured.OverhangLeading}, trailing={measured.OverhangTrailing}, after={measured.OverhangAfter}: {phrase}");
                }
            }
            var fittedText = original with { FontSize = font.Value };
            var good = page with { Texts = [fittedText] };
            var bad = page with { Id = Guid.NewGuid(), Texts = [original], Regions = [] };
            var png = Path.Combine(directory, "preserve.png"); var zip = Path.Combine(directory, "preserve.zip");
            File.WriteAllBytes(png, [1, 2, 3]); File.WriteAllBytes(zip, [4, 5, 6]);
            RejectOverflow(() => UiPump.Wait(PageExport.PngAsync(png, bad, artwork.Image)));
            RejectOverflow(() => UiPump.Wait(PageExport.ZipAsync(zip, [good, bad], new Dictionary<Guid, Bitmap> { [good.Id] = artwork.Image, [bad.Id] = artwork.Image })));
            Check(File.ReadAllBytes(png).SequenceEqual(new byte[] { 1, 2, 3 }) && File.ReadAllBytes(zip).SequenceEqual(new byte[] { 4, 5, 6 }) && Directory.GetFiles(directory, "*.tmp").Length == 0,
                "Overflow rejection replaced an existing export or left a temporary file.");
            UiPump.Wait(PageExport.PngAsync(png, good, artwork.Image));
            UiPump.Wait(PageExport.ZipAsync(zip, [good], new Dictionary<Guid, Bitmap> { [good.Id] = artwork.Image }));
            using (var archive = ZipFile.OpenRead(zip))
            using (var input = archive.Entries.Single().Open())
            using (var data = new MemoryStream())
            { input.CopyTo(data); Check(data.ToArray().SequenceEqual(File.ReadAllBytes(png)), "Fitted PNG/ZIP pixels disagree."); }
            var project = Path.Combine(directory, "font.moxzk"); UiPump.Wait(ProjectFile.SaveAsync(project, new(Guid.NewGuid(), 0, [good])));
            Check(UiPump.Wait(ProjectFile.LoadAsync(project)).Pages[0].Texts.Single() == fittedText, "Fitted typography did not survive project roundtrip.");

            UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "th"), "isolated-fit-secret"));
            using var handler = new Handler(); using var http = new HttpClient(handler);
            var window = new MainWindow(store, new GoogleApiClient(http)); window.Show();
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
            window.Document.SelectRegion(region.Id); var crop = window.Document.SelectedRegion!;
            UiPump.Wait(window.TranslateSelectedAsync());
            var translated = window.Document.SelectedText!;
            Check(!TextFitting.Overflows(translated) && translated.FontSize < TextObject.InitialFontSize(page.PixelWidth) && window.Document.SourceOfSelection == crop with { TextId = translated.Id },
                "Selected translation was not fitted or changed its OCR crop.");
            window.Document.Undo(); Check(window.Document.SelectedPage!.Texts.IsEmpty, "Auto-fit and translation were separate Undo steps.");
            window.Document.Redo(); Check(window.Document.SelectedText == translated, "Redo changed fitted geometry/font.");
            var calls = handler.Calls;
            window.Document.SelectText(translated.Id); window.Document.UpdateText(translated with { FontSize = 64 });
            UiPump.Wait(window.TranslateSelectedAsync());
            Check(window.Document.SelectedText!.FontSize == 64, "Retranslation silently changed user typography.");
            window.Document.MarkSaved(window.Document.CaptureSnapshot());
            JumpToOverflow(window, "ExportCurrentMenuItem");
            Check(ToastChecks.Host(window).History[0].Title.Contains("ยังส่งออกไม่ได้") && window.Document.SelectedTextId == translated.Id && !window.Document.IsDirty,
                "Export did not reveal overflow before opening the native picker, or changed saved content.");
            Frame(window, artifacts, "lettering-overflow");
            Click(window, "FitTextButton");
            Check(!window.FindControl<PageCanvas>("Canvas")!.SelectedTextOverflows && window.Document.SelectedRegionId is null && window.Document.SourceOfSelection == crop with { TextId = translated.Id },
                "Manual Fit did not resolve overflow independently of source crop.");
            var fittedAgain = window.Document.SelectedText!;
            window.Document.Undo(); Check(window.Document.SelectedText!.FontSize == 64, "Fit was not one Undo step.");
            window.Document.Redo(); Check(window.Document.SelectedText == fittedAgain && handler.Calls == calls + 1, "Fit Undo/Redo sent a translation request.");
            var second = page with { Id = Guid.NewGuid(), Regions = [region with { Id = Guid.NewGuid() }] };
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(second))]);
            UiPump.Wait(window.TranslatePagesAsync(new HashSet<Guid> { second.Id }));
            Check(window.Document.SelectedPage!.Texts.Length == 1 && !TextFitting.Overflows(window.Document.SelectedPage.Texts[0]), "Batch translation bypassed initial text fitting.");
            window.Document.SelectPage(page.Id);
            var tiny = fittedAgain with { Width = 5, Height = 5 };
            window.Document.SelectText(tiny.Id); window.Document.UpdateText(tiny);
            Click(window, "FitTextButton"); Check(window.Document.SelectedText == tiny, "A failed Fit changed user geometry/type size.");
            window.Document.Undo(); window.Document.SelectPage(second.Id);
            window.Document.SelectText(window.Document.SelectedPage!.Texts[0].Id);
            window.Document.UpdateText(window.Document.SelectedText! with { FontSize = 64 });
            window.Document.SelectPage(page.Id);
            JumpToOverflow(window, "ExportAllMenuItem");
            Check(window.Document.SelectedPageId == second.Id && window.FindControl<PageCanvas>("Canvas")!.SelectedTextOverflows, "All-page export did not find off-page overflow.");
            Click(window, "FitTextButton"); ToastChecks.Host(window).ClearVisible(); Frame(window, artifacts, "lettering-fitted");
            window.Width = 1100; window.Height = 650; Dispatcher.UIThread.RunJobs(); window.FindControl<PageCanvas>("Canvas")!.FitPage(); Frame(window, artifacts, "lettering-fitted-compact");
            foreach (var name in new[] { "FitTextButton", "FloatingFitTextButton" })
            {
                var button = window.FindControl<Button>(name)!;
                Check(ToolTip.GetTip(button) is not null && !string.IsNullOrWhiteSpace(ControlAutomationPeer.CreatePeerForElement(button)?.GetName()), "Fit command lacks an accessible name.");
            }
            var impossible = page with { Id = Guid.NewGuid(), Regions = [region with { Id = Guid.NewGuid(), Width = 5, Height = 5 }] };
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(impossible))]);
            UiPump.Wait(window.TranslatePagesAsync(new HashSet<Guid> { impossible.Id }));
            Check(window.Document.SelectedText is null && window.Document.SelectedPage!.Texts.Single() is { FontSize: 12, Text: Thai } &&
                TextFitting.Overflows(window.Document.SelectedPage.Texts.Single()) && !window.FindControl<Button>("RetryButton")!.IsEnabled,
                "An impossibly small crop lost translated content, went below the automatic floor, or incorrectly queued an API retry.");
            Click(window, "ReportButton");
            Check(window.FindControl<ListBox>("BatchReportList")!.Items.OfType<string>().Single().Contains("ข้อความยังล้นกรอบ", StringComparison.Ordinal), "Queue report hid an unresolved layout warning.");
            Click(window, "BatchCloseButton");
            CheckBalloonFrames(window, directory, artifacts, handler);
            window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close();
            WarningVisibility(page, artifacts);
            ResizeLettering(store, handler, http, directory, artifacts);
            DefaultFontPreference(page, Path.Combine(directory, "default-font"), artifacts);
            CheckFullAutoLayoutRegressions();
            Console.WriteLine("PASS: Thai/Latin actual glyph parity after fit, minimum size, selected/batch initial fitting, explicit Fit and Undo, retained source/manual style, project roundtrip, overflow-safe PNG/ZIP and export scope navigation.");
        }
        finally
        {
            store.DeleteKey();
            if (Path.GetDirectoryName(Path.GetFullPath(directory)) != Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) ||
                !Path.GetFileName(directory).StartsWith("moxzk-lettering-", StringComparison.Ordinal)) throw new InvalidOperationException("Unsafe lettering cleanup.");
            Directory.Delete(directory, true);
        }
    }

    internal static void CompareDialogue(string path, string folder, bool emphasis, bool simulate)
    {
        Directory.CreateDirectory(folder);
        var project = UiPump.Wait(ProjectFile.LoadAsync(path));
        if (simulate)
            project = project with { Pages = [.. project.Pages.Select(p => p with
            {
                Texts = [.. p.Texts.Select(t => p.Regions.Any(r => r.TextId == t.Id && r.Kind == TextRegionKind.Balloon)
                    ? t with { Text = t.Text.Replace("\r", "").Replace("\n", ""), Wrap = null } : t)]
            })] };
        var scale = AutomaticLettering.MeasureProject(new(project.Pages, project.Dialogue),
            McpLettering.ProtectedWords(PageTranslation.Reference(project.Pages, project.Story, project.Pages[0].Id, "th"), null), default);
        var rows = new List<object>();
        var number = 0;
        foreach (var page in project.Pages)
        {
            number++;
            var words = McpLettering.ProtectedWords(PageTranslation.Reference(project.Pages, project.Story, page.Id, "th"), null);
            var targets = page.Texts.ToArray();
            var before = AutomaticLettering.ArrangePage(page, targets, words, default, emphasis ? scale : null);
            var after = emphasis ? UiPump.Wait(AutomaticLettering.ReflowAsync(page, targets, words, default, new(project.Pages, scale))) :
                AutomaticLettering.ArrangePage(page, targets, words, default, scale);
            using var original = SKBitmap.Decode(page.Artwork.ToArray());
            var cues = emphasis ? SourceEmphasis.Analyze(new(project.Pages, scale), page, original, default) : [];
            if (emphasis)
            {
                using var png = original.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(Path.Combine(folder, $"{number}-source.png"), png.ToArray());
            }
            Check(before.Keys.ToHashSet().SetEquals(after.Keys), "Comparison targets changed.");
            using var decoded = UiPump.Wait(ImageImport.DecodeAsync(page));
            foreach (var (label, map) in new[] { ("before", before), ("after", after) })
            {
                var result = page with { Texts = [.. targets.Select(t => map.TryGetValue(t.Id, out var v) ? v.Apply(t) : t)] };
                Check(result.Texts.Where(t => map.ContainsKey(t.Id)).All(t => !TextFitting.Overflows(t)), "Comparison overflow.");
                using var rendered = PageExport.Render(result, decoded.Image);
                File.WriteAllBytes(Path.Combine(folder, $"{number}-{label}.png"), Png(rendered));
            }
            rows.Add(new { number, page.Name, page.PixelWidth, page.PixelHeight,
                frames = before.Select(k => new { before = k.Value.FontSize, after = after[k.Key].FontSize,
                    cue = cues.GetValueOrDefault(page.Regions.First(r => r.TextId == k.Key).Id),
                    frame = k.Value.Frame,
                    normal = DialogueScale.IsDialogue(targets.First(t => t.Id == k.Key)) }).ToArray() });
        }
        File.WriteAllText(Path.Combine(folder, "sizes.json"), JsonSerializer.Serialize(new { scale, rows }));
    }

    private static void CheckSourceEmphasis()
    {
        using var image = new SKBitmap(240, 240);
        using var canvas = new SKCanvas(image);
        using var ink = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Stroke, StrokeWidth = 2 };
        canvas.Clear(SKColors.White);
        canvas.DrawCircle(120, 120, 104, ink);
        var region = new SourceRegion(Guid.NewGuid(), 94, 84, 51, 72, "日本語\n山田君")
            { Kind = TextRegionKind.Balloon, Balloon = new(14, 14, 212, 212) };
        foreach (var x in new[] { 96, 122 })
        foreach (var y in new[] { 86, 110, 134 })
            canvas.DrawRect(x, y, 16, 16, ink);
        var plain = SourceEmphasis.Measure(image, region, default);
        foreach (var y in new[] { 86, 96, 106, 116, 126, 136 })
            canvas.DrawRect(145, y, 5, 5, ink);
        var ruby = SourceEmphasis.Measure(image, region with { Width = 60 }, default);
        Check(plain is { Vertical: true, Edge: BalloonEdge.Smooth } && ruby is { Vertical: true } && plain.Size == ruby.Size,
            $"Vertical glyph size changed with ruby: {plain} / {ruby}");
        canvas.Clear(SKColors.White);
        Check(SourceEmphasis.Measure(image, region, default) == null, "Blank artwork gave an emphasis cue.");
        foreach (var y in new[] { 96, 122 })
        foreach (var x in new[] { 86, 110, 134 })
            canvas.DrawRect(x, y, 16, 16, ink);
        var horizontal = region with { X = 84, Y = 94, Width = 72, Height = 51, Source = "中国語\n山田君" };
        Check(SourceEmphasis.Measure(image, horizontal, default) is { Vertical: false } &&
            SourceEmphasis.Measure(image, horizontal with { Source = "ABC\nDEF" }, default) is { Vertical: false },
            "Horizontal source mistaken for columns.");
        canvas.Clear(SKColors.White);
        using var path = new SKPath();
        for (var i = 0; i < 24; i++)
        {
            var radius = i % 2 == 0 ? 104 : 70;
            var point = new SKPoint(120 + (float)(radius * Math.Cos(i * Math.Tau / 24)),
                120 + (float)(radius * Math.Sin(i * Math.Tau / 24)));
            if (i == 0) path.MoveTo(point); else path.LineTo(point);
        }
        path.Close();
        canvas.DrawPath(path, ink);
        Check(SourceEmphasis.Outline(image, region, default) == BalloonEdge.Burst, "Burst outline missed.");
        var loud = new SourceInk("CJK", true, .04, .15, BalloonEdge.Burst);
        var shout = new SpeechCue("fear", "shout", 5, "high");
        var strong = SourceEmphasis.Estimate(loud, .03, .14, false, "待て！");
        Check(SourceEmphasis.ShouldBold(strong, shout) && !SourceEmphasis.ShouldBold(null, shout) &&
            !SourceEmphasis.ShouldBold(strong, shout with { Confidence = "medium" }), "Uncorroborated automatic bold.");
        Check(SourceEmphasis.Combine(strong, shout) > strong.Factor &&
            SourceEmphasis.Combine(strong, shout with { Delivery = "whisper" }) == strong.Factor &&
            SourceEmphasis.Combine(null, shout with { Confidence = "low" }) == 1 &&
            SourceEmphasis.Combine(null, shout with { Delivery = "normal", Emotion = "angry" }) == 1 &&
            SourceEmphasis.Combine(null, shout) > SourceEmphasis.Combine(null, shout with { Confidence = "medium" }),
            "Delivery ignored visual conflict, confidence or vocal intensity.");
        Check(SourceEmphasis.Estimate(loud, .03, .14, false, "待て！").Factor > 1 &&
            SourceEmphasis.Estimate(loud, .04, .15, true, "待て！").Factor == 1 &&
            SourceEmphasis.Estimate(loud with { Size = .02, Edge = BalloonEdge.Smooth }, .03, .15, false, "嗯…").Factor < 1 &&
            SourceEmphasis.Estimate(loud, .01, .15, false, "待て！").Factor == 1, "Unreliable source emphasis.");
        Check(SourceEmphasis.Estimate(loud with { Edge = BalloonEdge.Broken }, .04, .15, false, "Wait...").Factor < 1 &&
            SourceEmphasis.Estimate(loud with { Edge = BalloonEdge.Smooth }, .04, .15, false, "Wait!").Factor == 1,
            "Punctuation must be supported by source artwork.");
    }

    private static void CheckDialogueSizes(string directory)
    {
        using var image = new SKBitmap(900, 2000);
        using var canvas = new SKCanvas(image);
        using var ink = new SKPaint { Color = SKColors.White };
        canvas.Clear(SKColors.DarkGray);
        string[] lines = [Thai, Thai, "สวัสดี", "ระวัง!"];
        var regions = lines.Select((_, i) =>
        {
            var y = 250 + i * 500;
            var radius = i < 2 ? 125 : 165;
            canvas.DrawOval(300, y, radius, radius, ink);
            return new SourceRegion(Guid.NewGuid(), 280, y - 65, 40, 130, "原文")
                { Kind = TextRegionKind.Balloon, Balloon = new(300 - radius, y - radius, radius * 2, radius * 2) };
        }).ToArray();
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        var page = new PageDocument(Guid.NewGuid(), "dialogue.png", png.ToArray(), 900, 2000, []) { Regions = [.. regions] };
        var translations = regions.Select((r, i) => new TranslatedFrame(r.Id, lines[i])).ToArray();
        var styles = UiPump.Wait(AutomaticLettering.PrepareAsync(page, translations, default));
        var single = UiPump.Wait(AutomaticLettering.PrepareAsync(page, [translations[2]], default));
        var texts = regions.Select((r, i) => styles[r.Id].Apply(new(Guid.NewGuid(), r.X, r.Y, r.Width, r.Height,
            Text: lines[i]))).ToArray();
        Check(texts[0].FontSize < texts[2].FontSize && texts[2].FontSize < single[regions[2].Id].AutomaticSize &&
            texts[3].FontSize > texts[2].FontSize && texts.All(t => !TextFitting.Overflows(t)),
            $"Unexpected dialogue sizes {string.Join(",", regions.Select(r => styles[r.Id].AutomaticSize))}.");
        var linked = page with { Texts = [.. texts], Regions = [.. regions.Select((r, i) => r with { TextId = texts[i].Id })] };
        var again = UiPump.Wait(AutomaticLettering.ReflowAsync(linked, texts, [], default));
        Check(texts.All(t => again[t.Id].Apply(t) == t), "Reflow changed balanced dialogue.");
        var sameWords = UiPump.Wait(AutomaticLettering.PrepareAsync(page,
            translations.Select(t => t with { Text = "สวัสดี" }).ToArray(), default));
        Check(sameWords[regions[0].Id].AutomaticSize == sameWords[regions[1].Id].AutomaticSize &&
            sameWords[regions[2].Id].AutomaticSize > sameWords[regions[0].Id].AutomaticSize &&
            sameWords[regions[2].Id].AutomaticSize > single[regions[2].Id].AutomaticSize,
            "Larger balloons should grow identical dialogue beyond the single-frame cap.");

        var other = page with { Id = Guid.NewGuid(), Regions = [.. regions.Select(r => r with { Id = Guid.NewGuid() })] };
        var doc = new EditorDocument();
        doc.LoadProject([linked, other]);
        var scale = AutomaticLettering.MeasureProject(doc.DialogueContext, [], default)!;
        Check(scale.Valid && scale.PageSize(1000, 1) == scale.Font * 1000 * .95 &&
            scale.PageSize(1000, 999) == scale.Font * 1000 * 1.05 &&
            scale.PageSize(1000, 30) * 2 == scale.PageSize(2000, 60), "Dialogue base drifted with resolution.");
        var balanced = UiPump.Wait(AutomaticLettering.ReflowAsync(linked, texts, [], default, doc.DialogueContext));
        Check(doc.TryApplyWorkflowFit(linked.Id, texts, new Dictionary<Guid, double>(), layouts: balanced) &&
            doc.Dialogue == scale && doc.IsDirty, "Project scale not installed with reflow.");
        doc.Undo();
        Check(doc.Dialogue is null && !doc.IsDirty, "Undo left the project scale behind.");
        doc.Redo();
        var path = Path.Combine(directory, "dialogue.mzk");
        UiPump.Wait(ProjectFile.SaveAsync(path, doc.CaptureSnapshot()));
        var saved = UiPump.Wait(ProjectFile.LoadAsync(path));
        Check(saved.Dialogue == scale, "Project scale lost on save.");
        doc.LoadProject(saved.Pages, dialogue: saved.Dialogue);
        var repeated = UiPump.Wait(AutomaticLettering.ReflowAsync(doc.Pages[0], doc.Pages[0].Texts, [], default, doc.DialogueContext));
        Check(doc.Pages[0].Texts.All(t => repeated[t.Id].Apply(t) == t), "Reopened dialogue drifted.");
        var fresh = UiPump.Wait(AutomaticLettering.PrepareAsync(other, other.Regions.Select((r, i) =>
            new TranslatedFrame(r.Id, lines[i])).ToArray(), default, context: doc.DialogueContext));
        Check(fresh.Values.All(v => v.Dialogue == scale) && fresh[other.Regions[2].Id].AutomaticSize == balanced[texts[2].Id].FontSize,
            "Fresh translation and reflow used different project scales.");
    }

    private static void CheckBalloonFrames(MainWindow window, string directory, string? artifacts, Handler handler)
    {
        CheckDialogueSizes(directory);
        CheckSourceEmphasis();
        using var image = new SKBitmap(600, 500);
        using (var canvas = new SKCanvas(image))
        using (var ink = new SKPaint { Color = SKColors.White })
        {
            canvas.Clear(SKColors.DarkGray);
            canvas.DrawOval(300, 250, 200, 180, ink);
            ink.Color = SKColors.Black;
            for (var y = 150; y < 350; y += 38) canvas.DrawRect(288, y, 24, 18, ink);
        }
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        var source = new SourceRegion(Guid.NewGuid(), 280, 140, 40, 225, "縦書き")
            { Kind = TextRegionKind.Balloon, Balloon = new(100, 70, 400, 360) };
        using var clean = new SKBitmap(40, 225);
        clean.Erase(SKColors.White);
        using var patch = clean.Encode(SKEncodedImageFormat.Png, 100);
        var page = new PageDocument(Guid.NewGuid(), "vertical.png", png.ToArray(), 600, 500, [])
        {
            Regions = [source], Patches = [new(Guid.NewGuid(), 280, 140, 40, 225, patch.ToArray())]
        };
        var fixedSize = UiPump.Wait(AutomaticLettering.PrepareAsync(page, [new(source.Id, Thai)], default, autoSize: false))[source.Id];
        var frame = fixedSize.Frame ?? throw new InvalidOperationException("Missing flood-filled oval.");
        Check(fixedSize.AutomaticSize is null && fixedSize.Wrap is null, "Skipped Fit adjusted typography.");
        var styles = UiPump.Wait(AutomaticLettering.PrepareAsync(page, [new(source.Id, Thai)], default));
        var style = styles[source.Id];
        Check(style.AutomaticSize > TextObject.InitialFontSize(page.PixelWidth) && style.Wrap is null &&
            style.WrappedText is { } wrappedText && wrappedText.Contains('\n') && ThaiLineBreaking.SameWording(wrappedText, Thai),
            "Roomy oval did not grow the font or materialize Thai lines.");
        var auto = style.Apply(new(Guid.NewGuid(), 0, 0, 40, 225, Text: Thai, FontSize: 20));
        var display = ThaiLineBreaking.ForLayout(auto, out var breaks, out _);
        Check(auto.Text.Contains('\n') && auto.Wrap is null && display == auto.Text &&
            breaks.Length == 0 && ThaiLineBreaking.SameWording(auto.Text, Thai) && !TextFitting.Overflows(auto),
            "Materialized Thai lines changed content or overflowed.");
        var mask = BalloonSafeArea.Analyze(image, page, source, style.OutlineWidth, default)!;
        using (var layout = PageDrawing.CreateTextLayout(auto))
        {
            var y = auto.Y + TextFitting.DrawingOffset(auto, layout).Y;
            foreach (var row in layout.TextLines)
            {
                Check(row.Width <= mask.WidthAt(y, y + row.Height) + .01, "Lettering escaped the curved boundary.");
                y += row.Height;
            }
        }
        var legacyBreak = ThaiLineBreaking.Boundaries(Thai).First(b => b > 0 && b < Thai.Length);
        var legacyBase = auto with { Text = Thai, Wrap = null };
        var legacyWrap = BalloonWrap.Create(legacyBase, [legacyBreak]);
        var legacyText = legacyBase with { Wrap = legacyWrap };
        Check(!legacyWrap.Matches(legacyText with { Width = legacyText.Width - 2 }) &&
            !legacyWrap.Matches(legacyText with { Text = "เปลี่ยนข้อความ" }) && legacyWrap.Matches(legacyText with { X = 1 }) &&
            ThaiLineBreaking.ForLayout(legacyText) == ThaiLineBreaking.Insert(Thai, [legacyBreak]),
            "Legacy BalloonWrap compatibility or move handling failed.");
        var legacyPath = Path.Combine(directory, "legacy-wrap.moxzk");
        UiPump.Wait(ProjectFile.SaveAsync(legacyPath, new(Guid.NewGuid(), 0, [page with { Texts = [legacyText], Regions = [] }])));
        Check(UiPump.Wait(ProjectFile.LoadAsync(legacyPath)).Pages.Single().Texts.Single().Wrap == legacyWrap,
            "Legacy BalloonWrap did not survive project roundtrip.");
        var manualLines = UiPump.Wait(AutomaticLettering.PrepareAsync(page, [new(source.Id, "บรรทัดแรก\nบรรทัดใหม่")], default));
        Check(manualLines[source.Id].Wrap is null && manualLines[source.Id].WrappedText is null, "Hard line breaks were replaced.");
        Check(frame.Width > 260 && frame.Height > 150, "Vertical OCR crop still restricts Thai lettering.");
        foreach (var x in new[] { frame.X, frame.X + frame.Width })
        foreach (var y in new[] { frame.Y, frame.Y + frame.Height })
            Check(Math.Pow((x - 300) / 200, 2) + Math.Pow((y - 250) / 180, 2) < .95, "Unsafe corner in oval.");
        using var cache = new WorkflowCache(directory, Path.Combine(directory, "vertical.moxzk"));
        var hash = UiPump.Wait(cache.SavePayloadAsync(new() { LetteringAppearances = styles }));
        Check(cache.ReadPayload(hash).LetteringAppearances[source.Id] == styles[source.Id], "Draft lost its safe area.");
        var stale = new EditorDocument();
        stale.LoadProject([page]);
        var target = PageTranslation.Capture(stale.DocumentId, stale.Pages, page.Id);
        var reference = PageTranslation.Reference(stale.Pages, stale.Story, page.Id, "th");
        stale.SelectRegion(source.Id);
        stale.UpdateRegion(source with { X = source.X + 5 });
        Check(!stale.TryApplyPageTranslation(target, [new(target.Frames.Single().Target, Thai, null, styles[source.Id])],
            reference, "th", null, false) && stale.Pages.Single().Texts.IsEmpty, "Stale safe area applied after a crop move.");
        var blocked = page with { Texts = [new(Guid.NewGuid(), 285, 100, 30, 300)] };
        Check(BalloonSafeArea.Find(image, blocked, source, 0, default) is null, "Frame crossed existing lettering.");
        var mcp = McpLettering.Place(page, source, fixedSize.Apply(new(Guid.NewGuid(), source.X, source.Y,
            source.Width, source.Height, Text: Thai)), source.Kind, [], default, frame);
        Check(frame.Contains(mcp.X, mcp.Y, mcp.X + mcp.Width, mcp.Y + mcp.Height) && mcp.Width > source.Width,
            "MCP placement escaped the safe area or reverted to OCR width.");
        var left = source with { X = 210 };
        var right = source with { Id = Guid.NewGuid(), X = 350 };
        var pair = page with { Regions = [left, right] };
        Check(BalloonSafeArea.Find(image, pair, left, 2, default) is { } a &&
            BalloonSafeArea.Find(image, pair, right, 2, default) is { } b && a.X + a.Width < b.X,
            "Two speakers share the same lettering area.");
        using var twinCanvas = new SKBitmap(500, 600);
        twinCanvas.Erase(SKColors.White);
        var upper = new SourceRegion(Guid.NewGuid(), 200, 100, 124, 221, "这个发型很适合你")
            { Kind = TextRegionKind.Balloon, Balloon = new(160, 60, 211, 330) };
        var lower = new SourceRegion(Guid.NewGuid(), 75, 250, 159, 320, "另外虽然没啥关系")
            { Kind = TextRegionKind.Balloon, Balloon = new(25, 240, 249, 350) };
        var twinTexts = new[]
        {
            new TextObject(Guid.NewGuid(), upper.X, upper.Y, upper.Width, upper.Height, Text: "ทรงผมนี้เข้ากับนายมากนะ", FontSize: 46),
            new TextObject(Guid.NewGuid(), lower.X, lower.Y, lower.Width, lower.Height, Text: "แล้วก็ ฉันมีเรื่องอยากคุยด้วยหน่อยนะ", FontSize: 37)
        };
        var twinPage = page with
        {
            PixelWidth = 500, PixelHeight = 600,
            Artwork = twinCanvas.Encode(SKEncodedImageFormat.Png, 100).ToArray(),
            Regions = [upper with { TextId = twinTexts[0].Id }, lower with { TextId = twinTexts[1].Id }],
            Texts = [.. twinTexts]
        };
        var twinLayouts = UiPump.Wait(AutomaticLettering.ReflowAsync(twinPage, twinTexts, [], default));
        var fittedTwinTexts = twinTexts.Select(t => twinLayouts.TryGetValue(t.Id, out var l) ? l.Apply(t) : t).ToArray();
        Check(twinLayouts.Count == 2 && McpLettering.Collisions(twinPage with { Texts = [.. fittedTwinTexts] }, default).Length == 0,
            $"Overlapping double balloons collided or failed reflow: layouts={twinLayouts.Count}.");
        Check(BalloonSafeArea.Find(image, page, source with { Kind = TextRegionKind.FreeText }, 0, default) is null &&
            BalloonSafeArea.Find(image, page, source with { Balloon = null }, 0, default) is null,
            "Unbounded lettering expanded into the artwork.");
        var doc = window.Document;
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
        doc.SelectRegion(source.Id);
        handler.Whisper = true;
        UiPump.Wait(window.TranslateSelectedAsync());
        handler.Whisper = false;
        var whispered = doc.SelectedText!;
        var speechRegion = doc.SelectedPage!.Regions.Single();
        Check(speechRegion.Speech?.Current(speechRegion, whispered) is { Delivery: "whisper", Emotion: "angry" } &&
            whispered.FontSize < 30 && !TextFitting.Overflows(whispered), "Google whisper lost or angry speech enlarged.");
        doc.SelectText(whispered.Id);
        var spinner = window.FindControl<NumericUpDown>("FontSizeInput")!;
        Check(ToolTip.GetTip(spinner)?.ToString()?.Contains("กระซิบ") == true, "Missing delivery tooltip.");
        if (artifacts != null)
        {
            Dispatcher.UIThread.RunJobs();
            window.MouseMove(spinner.TranslatePoint(new Point(8, 8), window)!.Value);
            ToolTip.SetIsOpen(spinner, true);
            try
            {
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                UiPump.Wait(Task.Delay(350)); // Capture after the default tooltip fade.
                Frame(window, artifacts, "speech-whisper");
            }
            finally { ToolTip.SetIsOpen(spinner, false); }
        }
        var speechPath = Path.Combine(directory, "speech.mzk");
        UiPump.Wait(ProjectFile.SaveAsync(speechPath, doc.CaptureSnapshot()));
        var restored = UiPump.Wait(ProjectFile.LoadAsync(speechPath)).Pages.Single(p => p.Id == page.Id);
        var reflow = UiPump.Wait(AutomaticLettering.ReflowAsync(restored, restored.Texts, [], default));
        Check(restored.Regions.Single().Speech == speechRegion.Speech && reflow[whispered.Id].Apply(whispered) == whispered,
            "Saved speech changed after reflow.");
        doc.UpdateText(whispered with { Text = "เปลี่ยนคำแปล" });
        Check(ToolTip.GetTip(spinner)?.ToString()?.Contains("กระซิบ") == false, "Stale AI delivery after editing.");
        UiPump.Wait(ProjectFile.SaveAsync(speechPath, doc.CaptureSnapshot()));
        Check(UiPump.Wait(ProjectFile.LoadAsync(speechPath)).Pages.Single(p => p.Id == page.Id).Regions.Single().Speech == null,
            "Stale delivery persisted.");
        doc.Undo();
        Check(speechRegion.Speech!.Current(speechRegion with { Source = "changed" }, whispered) == null &&
            speechRegion.Speech.Current(speechRegion, doc.SelectedText!) != null, "Stale source accepted or Undo lost speech.");
        doc.Undo();
        doc.Redo();
        Check(doc.SelectedPage!.Regions.Single().Speech == speechRegion.Speech, "Redo lost speech.");
        doc.Undo();
        doc.SelectRegion(source.Id);
        UiPump.Wait(window.TranslateSelectedAsync());
        var placed = doc.SelectedText!;
        Check(placed.Width > source.Width && placed.Wrap is null && placed.Text.Contains('\n') &&
            ThaiLineBreaking.SameWording(placed.Text, Thai) && placed.FontSize > 20 && !TextFitting.Overflows(placed) &&
            doc.SelectedPage!.Regions.Single() == source with { TextId = placed.Id }, "Fit, frame and OCR crop disagree.");
        doc.SelectText(placed.Id);
        Dispatcher.UIThread.RunJobs();
        var translationBox = window.FindControl<TextBox>("TranslationText")!;
        Check(translationBox.Text == placed.Text && translationBox.Text.Contains('\n'),
            "Inspector Thai text area did not show materialized line breaks.");
        var editedLines = placed.Text.Split('\n');
        editedLines[^1] = "อีกครั้ง";
        var editedText = string.Join('\n', editedLines);
        doc.UpdateText(placed with { Text = editedText });
        Check(doc.SelectedText!.Text == editedText && doc.SelectedText.Text.Count(c => c == '\n') == placed.Text.Count(c => c == '\n'),
            "Editing one line lost the other manual newline breaks.");
        doc.Undo();
        Check(doc.SelectedText == placed, "Undo after line edit did not restore original materialized text.");
        var missingSpace = placed with { Text = placed.Text.Replace(" ", "") };
        doc.UpdateText(missingSpace);
        UiPump.Wait(window.TranslateSelectedAsync());
        Check(ThaiLineBreaking.Unwrap(doc.SelectedText!.Text) == Thai, "Retranslation ignored a spacing correction.");
        doc.Undo();
        Check(doc.SelectedText == missingSpace, "Undo lost the original spacing.");
        doc.Undo();
        Check(doc.SelectedText == placed, "Undo lost the original line plan.");
        Frame(window, artifacts, "lettering-balloon");
        var originalSize = new Size(window.Width, window.Height);
        window.Width = 1920; window.Height = 1080;
        ToastChecks.Host(window).ClearVisible();
        Frame(window, artifacts, "lettering-balloon-desktop");
        window.Width = originalSize.Width; window.Height = originalSize.Height;
        doc.Undo();
        Check(doc.SelectedPage!.Texts.IsEmpty && doc.SelectedPage.Regions.Single() == source, "Undo changed source.");
        doc.Redo();
        var file = Path.Combine(directory, "balloon.moxzk");
        UiPump.Wait(ProjectFile.SaveAsync(file, new(Guid.NewGuid(), 0, [doc.SelectedPage!])));
        var saved = UiPump.Wait(ProjectFile.LoadAsync(file)).Pages.Single();
        Check(saved.Texts.Single() == placed && saved.Regions.Single() == source with { TextId = placed.Id },
            "Project roundtrip changed the lettering or OCR geometry.");
        Check(ThaiLineBreaking.ForLayout(saved.Texts.Single()) == ThaiLineBreaking.ForLayout(placed) &&
            saved.Texts.Single().Text == placed.Text && ThaiLineBreaking.SameWording(saved.Texts.Single().Text, Thai),
            "Reopened materialized breaks no longer match the Canvas.");
        using (var decoded = UiPump.Wait(ImageImport.DecodeAsync(saved)))
        using (var before = PageExport.Render(doc.SelectedPage!, decoded.Image))
        using (var after = PageExport.Render(saved, decoded.Image))
            Check(Png(before).SequenceEqual(Png(after)), "Thai layout changed on export after reopening.");
        doc.SelectText(placed.Id);
        var manual = placed with { X = 120, Width = 255 };
        doc.UpdateText(manual);
        UiPump.Wait(window.TranslateSelectedAsync());
        Check(doc.SelectedText == manual, "Retranslation replaced manual geometry.");
        Check(window.FindControl<Button>("ReflowButton")! is { IsVisible: true, IsEnabled: true }, "Reflow unavailable.");
        Click(window, "ReflowButton");
        UiPump.Until(() => window.FindControl<Button>("ReflowButton")!.IsEnabled);
        Check(doc.SelectedText == placed, "Explicit reflow did not restore the original layout.");
        var revision = doc.Revision;
        UiPump.Wait(window.ReflowAsync());
        Check(doc.Revision == revision, "Reflow grew the text again or added an empty Undo.");
        doc.Undo();
        Check(doc.SelectedText == manual, "Reflow Undo lost manual placement.");
        UiPump.Wait(window.ReflowAsync(new HashSet<Guid> { page.Id }, new CancellationToken(true)));
        Check(doc.SelectedText == manual, "Cancelled reflow changed lettering.");
        Check(AutomaticLettering.CanArrange(doc.SelectedPage!.Regions.Single(), manual with { Text = "คำแรก\nคำต่อไป" }),
            "Multi-line Thai balloon should remain eligible for explicit reflow.");
        var batch = page with { Id = Guid.NewGuid(), Regions = [source with { Id = Guid.NewGuid() }] };
        var guided = page with { Id = Guid.NewGuid(), Regions = [source with { Id = Guid.NewGuid() }] };
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(batch)), UiPump.Wait(ImageImport.DecodeAsync(guided))]);
        UiPump.Wait(window.TranslatePagesAsync(new HashSet<Guid> { batch.Id }));
        UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { guided.Id }, WorkflowRecipe.TranslateOnly, inWorkspace: true));
        foreach (var id in new[] { batch.Id, guided.Id })
        {
            var updated = doc.Pages.Single(p => p.Id == id);
            Check(updated.Regions.Single().Width == source.Width && updated.Texts.Single().Wrap is null &&
                updated.Texts.Single().Text.Contains('\n') && ThaiLineBreaking.SameWording(updated.Texts.Single().Text, Thai) &&
                updated.Texts.Single().Width == placed.Width,
                "Batch or automatic translation lost the separate lettering frame or materialized lines.");
        }
        UiPump.Wait(window.ReflowAsync(new HashSet<Guid> { page.Id }));
        Check(doc.Pages.First(p => p.Id == page.Id).Texts.Single() == placed, "Scoped reflow missed a non-current page.");
        var review = page with { Id = Guid.NewGuid(), Regions = [source with { Id = Guid.NewGuid() }] };
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(review))]);
        UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { review.Id }, WorkflowRecipe.TranslateOnly with { Fit = StepPolicy.Review }));
        var surface = window.AutomationSurface;
        Check(doc.SelectedPage!.Texts.Single().Wrap is null && !doc.SelectedPage.Texts.Single().Text.Contains('\n') &&
            window.AutomationRun!.Jobs.Last().State == WorkflowJobState.Review,
            "Fit Review applied new balloon lettering early.");
        Dispatcher.UIThread.RunJobs();
        Check(surface.ReviewBody.Children.OfType<TextBlock>().Any(b => b.Text?.Contains("จัดไทยตามบอลลูน") == true),
            $"Fit Review proposal missing ({surface.SelectedJobIndex}, {window.AutomationRun!.NewLetteringStamps.Count}).");
        surface.FindControl<Button>("AcceptDraftButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UiPump.Until(() => window.AutomationRun!.Jobs.Last().State == WorkflowJobState.Applied);
        Check(doc.SelectedPage!.Texts.Single().Wrap is null && doc.SelectedPage.Texts.Single().Text == placed.Text,
            "Fit Review lost materialized Thai line breaks.");
        var edited = page with { Id = Guid.NewGuid(), Regions = [source with { Id = Guid.NewGuid() }] };
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(edited))]);
        UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { edited.Id }, WorkflowRecipe.TranslateOnly with { Translate = StepPolicy.Review }));
        surface.FindControl<ListBox>("JobsInput")!.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        const string revised = "ฉันไม่คิดเลยว่านายจะกลับมาที่นี่อีกครั้ง";
        surface.ReviewBody.Children.OfType<TextBox>().Single().Text = revised;
        surface.FindControl<Button>("AcceptDraftButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UiPump.Until(() => window.AutomationRun!.Jobs.First().State == WorkflowJobState.Applied);
        var accepted = doc.Pages.Single(p => p.Id == edited.Id).Texts.Single();
        Check(ThaiLineBreaking.SameWording(accepted.Text, revised) && accepted.Wrap is null && accepted.Text.Contains('\n'),
            "Edited translation did not materialize updated line breaks.");
        surface.Hide();
        var linked = manual with { Id = Guid.NewGuid(), Color = 0xFF103050 };
        var other = new TextObject(Guid.NewGuid(), 1, 1, 50, 40, Text: "ไทย");
        var mixed = page with { Id = Guid.NewGuid(), Texts = [linked, other],
            Regions = [source with { Id = Guid.NewGuid(), TextId = linked.Id }] };
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(mixed))]);
        doc.SelectTexts([linked.Id, other.Id]);
        UiPump.Wait(window.ReflowAsync());
        Check(doc.SelectedPage!.Texts[0] == placed with { Id = linked.Id, Color = linked.Color } &&
            doc.SelectedPage.Texts[1] == other, "Group reflow changed style or unlinked text.");
        doc.Undo();
        Check(doc.HasMultipleTexts && doc.SelectedPage!.Texts.SequenceEqual(mixed.Texts), "Group reflow lost selection or Undo.");
        var legacySingle = placed with { Id = Guid.NewGuid(), Text = Thai, Wrap = null };
        var legacyBreaks = ThaiLineBreaking.Boundaries(Thai);
        var legacySplit = legacyBreaks[legacyBreaks.Length / 2];
        var legacyWrapped = legacySingle with { Wrap = BalloonWrap.Create(legacySingle, [legacySplit]) };
        var legacyPage = page with { Id = Guid.NewGuid(), Texts = [legacyWrapped], Regions = [] };
        doc.LoadProject([legacyPage]);
        doc.MarkSaved(doc.CaptureSnapshot());
        doc.SelectText(legacyWrapped.Id);
        Dispatcher.UIThread.RunJobs();
        Check(!doc.IsDirty && translationBox.Text == ThaiLineBreaking.Insert(Thai, [legacySplit]) &&
            translationBox.Text.Contains('\n'),
            "Selecting a legacy BalloonWrap frame dirtied the project or failed to show multi-line breaks in TranslationText.");
        var legacyLines = translationBox.Text!.Split('\n');
        legacyLines[^1] += "นะ";
        var legacyEdited = string.Join('\n', legacyLines);
        translationBox.Focus();
        translationBox.Text = legacyEdited;
        Dispatcher.UIThread.RunJobs();
        Check(doc.IsDirty && doc.SelectedText!.Wrap is null && doc.SelectedText.Text == legacyEdited,
            "Editing one word of a legacy BalloonWrap frame in TranslationText lost the remaining line breaks.");
        doc.Undo();
        Dispatcher.UIThread.RunJobs();
        Check(!doc.IsDirty && doc.SelectedText == legacyWrapped &&
            translationBox.Text == ThaiLineBreaking.Insert(Thai, [legacySplit]),
            "Undo after editing legacy BalloonWrap frame in TranslationText did not restore original state and multi-line display.");
        Console.WriteLine("PASS: FloodFill, shared balloons, neighbours, stale drafts, OCR ownership, selected/batch/automatic/MCP placement and manual edits.");
    }

    private static void ResizeLettering(TranslationSettingsStore store, Handler handler, HttpClient http, string directory, string? artifacts)
    {
        var fixture = HardTestFixtures.Page(1);
        using var input = File.OpenRead(fixture);
        using var imported = UiPump.Wait(ImageImport.ReadAsync(Path.GetFileName(fixture), input));
        var text = new TextObject(Guid.NewGuid(), 160, 140, 400, 400, Text: "ว้าว\nน้ำ กิ๊ง", FontSize: 100,
            Source: "Accepted source", OutlineWidth: 2, OutlineColor: 0xFFFFFFFF);
        var page = imported.Document with { Texts = [text] };
        var other = page with { Id = Guid.NewGuid(), Name = "Second.png", Texts = [] };
        var window = new MainWindow(store, new GoogleApiClient(http)) { Width = 1260, Height = 820 };
        var doc = window.Document;
        try
        {
            window.Show(); window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page)), UiPump.Wait(ImageImport.DecodeAsync(other))]);
            doc.SelectPage(page.Id); doc.SelectText(text.Id);
            var canvas = window.FindControl<PageCanvas>("Canvas")!;
            var inspectorSize = window.FindControl<NumericUpDown>("FontSizeInput")!;
            var floatingSize = window.FindControl<NumericUpDown>("FloatingFontSizeInput")!;
            var selectionHint = window.FindControl<TextBlock>("SelectionHint")!;
            var selectionName = window.FindControl<TextBlock>("SelectedObjectName")!;
            Point At(double width, double height) => canvas.TranslatePoint(canvas.PageToScreen(new(text.X + width, text.Y + height)), window)!.Value;
            void Start()
            {
                var current = doc.SelectedText!;
                var corner = At(current.Width, current.Height);
                window.MouseMove(corner); window.MouseDown(corner, MouseButton.Left); Dispatcher.UIThread.RunJobs();
                Check(canvas.IsResizingLettering, "The lettering resize handle did not capture the pointer.");
            }
            void Move(double width, double height) { window.MouseMove(At(width, height), RawInputModifiers.LeftMouseButton); Dispatcher.UIThread.RunJobs(); }
            void Release(double width, double height) { window.MouseUp(At(width, height), MouseButton.Left); Dispatcher.UIThread.RunJobs(); }
            static bool Near(double actual, double expected) => Math.Abs(actual - expected) < .001;
            bool PreviewSize(double expected) => Near((double)inspectorSize.Value!.Value, expected) && inspectorSize.Value == floatingSize.Value;

            Dispatcher.UIThread.RunJobs();
            canvas.ZoomAt(canvas.PageToScreen(new(text.X + text.Width / 2, text.Y + text.Height / 2)), 1.7);
            doc.MarkSaved(doc.CaptureSnapshot());
            var revision = doc.Revision;
            var history = doc.CaptureEditHistory().Position;
            Frame(window, artifacts, "lettering-resize-before");
            Start(); Move(200, 400);
            Check(doc.SelectedText == text && doc.Revision == revision && !doc.IsDirty &&
                canvas.LetteringResizePreview is { } horizontal && Near(horizontal.Width, 200) && Near(horizontal.Height, 400) && PreviewSize(100 / Math.Sqrt(2)),
                "Horizontal resize did not preview font scaling without modifying the project.");
            Move(400, 200);
            Check(canvas.LetteringResizePreview is { } vertical && Near(vertical.Width, 400) && Near(vertical.Height, 200) && PreviewSize(100 / Math.Sqrt(2)),
                "Vertical resize failed to scale independently of the previous pointer position.");
            Move(200, 200); Frame(window, artifacts, "lettering-resize-preview");
            Check(PreviewSize(50) && !canvas.SelectedTextOverflows, "Proportional resize did not scale text with its frame.");
            Release(200, 200);
            var scaled = doc.SelectedText!;
            var resizeHistory = doc.CaptureEditHistory();
            Check(scaled == text with { Width = scaled.Width, Height = scaled.Height, FontSize = scaled.FontSize } &&
                Near(scaled.Width, 200) && Near(scaled.Height, 200) && Near(scaled.FontSize, 50) &&
                doc.Revision == revision + 1 && resizeHistory.Position == history + 1 && resizeHistory.NewestFirst[0].Action.Kind == EditKind.ResizeText,
                "Resize did not commit geometry and typography as one history entry.");
            doc.Undo(); Check(doc.SelectedText == text && !doc.IsDirty, "Resize Undo lost the original font or frame.");
            doc.Redo(); Check(doc.SelectedText == scaled && doc.IsDirty, "Resize Redo lost the resized font or frame.");
            doc.Undo();

            Start(); Move(8, 8); Frame(window, artifacts, "lettering-resize-overflow");
            Check(canvas.LetteringResizePreview is { Width: 24, Height: 24, FontSize: 12 } && PreviewSize(12) &&
                canvas.SelectedTextOverflows && selectionHint.Text!.Contains("ข้อความล้นกรอบ", StringComparison.Ordinal) &&
                selectionName.Text!.StartsWith("ล้นกรอบ", StringComparison.Ordinal),
                "The resize floor or live overflow feedback failed.");
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            window.KeyRelease(Key.Escape, RawInputModifiers.None, PhysicalKey.None, null);
            Release(8, 8);
            Check(doc.SelectedText == text && !canvas.IsEditingSelection && !canvas.SelectedTextOverflows && PreviewSize(100) &&
                !doc.IsDirty && doc.CanRedo, "Escape did not discard the preview, restore controls and keep Redo.");
            Start(); Move(200, 200); canvas.EndInteraction(); Release(200, 200);
            Check(doc.SelectedText == text && !doc.IsDirty, "Ending capture saved a resize preview.");
            Start(); Move(200, 200); doc.SelectPage(other.Id); Release(200, 200);
            Check(!canvas.IsEditingSelection && doc.Pages.First(p => p.Id == page.Id).Texts.Single() == text, "Resize leaked across pages.");
            doc.SelectPage(page.Id); doc.SelectText(text.Id);
            Start(); Move(500, 400); Move(400, 400); Release(400, 400);
            Check(doc.SelectedText == text && !doc.IsDirty && doc.CanRedo, "Returning to the starting corner left resize drift or history.");

            Start(); Move(8, 8); Release(8, 8);
            var tiny = doc.SelectedText!;
            var outputPage = doc.SelectedPage!;
            var project = Path.Combine(directory, "resized.moxzk");
            Check(UiPump.Wait(window.SaveProjectToAsync(project)) && UiPump.Wait(ProjectFile.LoadAsync(project)).Pages[0].Texts.Single() == tiny,
                "The overflowing resize could not be saved and reopened.");
            var png = Path.Combine(directory, "resized.png"); var zip = Path.Combine(directory, "resized.zip");
            var bitmaps = new Dictionary<Guid, Bitmap> { [page.Id] = imported.Image };
            RejectOverflow(() => UiPump.Wait(PageExport.PngAsync(png, outputPage, imported.Image)));
            RejectOverflow(() => UiPump.Wait(PageExport.ZipAsync(zip, [outputPage], bitmaps)));
            doc.Undo();
            Start(); Move(200, 200); Release(200, 200);
            UiPump.Wait(PageExport.PngAsync(png, doc.SelectedPage!, imported.Image));
            UiPump.Wait(PageExport.ZipAsync(zip, [doc.SelectedPage!], bitmaps));
            using (var archive = ZipFile.OpenRead(zip))
            using (var entry = archive.Entries.Single().Open())
            using (var bytes = new MemoryStream())
            { entry.CopyTo(bytes); Check(bytes.ToArray().SequenceEqual(File.ReadAllBytes(png)), "PNG and ZIP disagree after resizing lettering."); }
            doc.Undo();
            window.FindControl<NumericUpDown>("BoxWidth")!.Value = 380;
            doc.EndEdit();
            Check(doc.SelectedText == text with { Width = 380 }, "Geometry Width changed the lettering font.");
            doc.Undo();
            var existingSmall = text with { Width = 10, Height = 60, FontSize = 9 };
            doc.UpdateText(existingSmall);
            Start(); Move(10, 30); Release(10, 30);
            Check(doc.SelectedText is { Width: 10, FontSize: 9 } small && Near(small.Height, 30),
                "Resizing a legacy small box increased its existing font or the untouched width.");
            doc.Undo(); doc.Undo();

            var enteredFit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finishFit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            window.AutomationPrepareOverride = async (_, current, token) =>
            {
                enteredFit.SetResult();
                await finishFit.Task.WaitAsync(token);
                return new() { FitTargets = current.Texts.ToArray(), FontSizes = new() { [text.Id] = 18 } };
            };
            var fit = window.StartAutomationAsync(new HashSet<Guid> { page.Id }, WorkflowRecipe.DetectOnly with
            { Detect = StepPolicy.Skip, Fit = StepPolicy.Automatic });
            UiPump.Wait(enteredFit.Task);
            Start(); Move(200, 200); finishFit.SetResult();
            UiPump.Until(() => window.AutomationRun!.Jobs.Single().DraftHash.Length > 0 || fit.IsCompleted);
            Check(!fit.IsCompleted && doc.SelectedText == text && canvas.IsResizingLettering, "Queued Fit applied while the same frame was being dragged.");
            Release(200, 200); UiPump.Wait(fit);
            Check(doc.SelectedText == scaled, "Queued Fit overwrote the manually resized frame.");

            doc.UpdateWorkflow(new WorkflowRecipe { Images = ImageInputMode.Page });
            foreach (var linked in new[] { false, true })
            {
                var current = doc.SelectedText!;
                if (linked)
                {
                    var linkedText = scaled with { Id = Guid.NewGuid(), Source = "" };
                    var linkedPage = doc.SelectedPage! with
                    { Texts = [linkedText], Regions = [new(Guid.NewGuid(), 120, 120, 350, 350, "Accepted source", linkedText.Id)] };
                    window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(linkedPage with { Id = Guid.NewGuid() }))]);
                    doc.SelectText(linkedText.Id);
                    current = linkedText;
                }
                var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                handler.Hold = pending;
                var calls = handler.Calls;
                var translating = window.TranslateSelectedAsync();
                UiPump.Until(() => handler.Calls > calls || translating.IsCompleted);
                Check(handler.Calls == calls + 1, "The held image translation request did not start.");
                Start(); Move(300, 300); pending.SetResult();
                UiPump.Until(() => window.FindControl<TextBlock>("TranslationStatus")!.Text!.Contains("รอให้ปล่อยกรอบ", StringComparison.Ordinal) || translating.IsCompleted);
                Check(!translating.IsCompleted && doc.SelectedText == current, "Image translation applied before the resize was committed.");
                Release(300, 300); UiPump.Wait(translating);
                var after = doc.SelectedText!;
                Check(Near(after.Width, 300) && Near(after.Height, 300) && Near(after.FontSize, 75) &&
                    after.Text == (linked ? Thai : current.Text), "Image translation did not honor the committed frame and its crop ownership.");
            }
        }
        finally
        {
            handler.Hold = null;
            doc.MarkSaved(doc.CaptureSnapshot()); window.Close(); UiPump.Until(() => !window.IsVisible);
        }
        Console.WriteLine("PASS: corner resize preview, font floor and overflow, atomic Undo/Redo, geometry override, save/export, and pending Fit/image translation ownership.");
    }

    private static void DefaultFontPreference(PageDocument page, string directory, string? artifacts)
    {
        Directory.CreateDirectory(directory);
        var credentials = new Dictionary<string, string?>();
        var store = MockSettings(directory, credentials);
        File.WriteAllText(store.SettingsPath, "{\"Version\":1}");
        Check(store.LoadApplication().DefaultFontFamily == TextObject.DefaultFontFamily, "Old settings lost the built-in default font.");
        using var handler = new Handler(); using var http = new HttpClient(handler);
        var window = new MainWindow(store, new GoogleApiClient(http)) { Width = 1100, Height = 650 };
        static void Press(Window target, Key key)
        {
            target.KeyPress(key, RawInputModifiers.None, PhysicalKey.None, null);
            target.KeyRelease(key, RawInputModifiers.None, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
        }
        FontPicker OpenFontSetting()
        {
            Click(window, "AppSettingsButton");
            var settings = window.SettingsSurface;
            settings.Width = settings.MinWidth; settings.Height = settings.MinHeight;
            settings.FindControl<ListBox>("Categories")!.SelectedIndex = Moxzk.Desktop.Views.SettingsWindow.WorkflowCategoryIndex;
            Dispatcher.UIThread.RunJobs();
            var picker = settings.FindControl<FontPicker>("DefaultFontInput")!;
            Check(picker.IsEffectivelyVisible && picker.Bounds.Width > 0, "The default font field was not available in compact Work settings.");
            var timeout = settings.FindControl<NumericUpDown>("RequestTimeout")!;
            var save = window.FindControl<Button>("SaveCloudSettingsButton")!;
            Check(timeout.TranslatePoint(new Point(0, timeout.Bounds.Height), settings)!.Value.Y <= save.TranslatePoint(default, settings)!.Value.Y,
                "The font picker pushed the existing timeout setting below the compact footer.");
            return picker;
        }
        void CloseWindow()
        {
            if (!window.IsVisible) return;
            window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); UiPump.Until(() => !window.IsVisible);
        }

        try
        {
            window.Show(); window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
            var doc = window.Document;
            var canvas = window.FindControl<PageCanvas>("Canvas")!;
            canvas.Focus(); Press(window, Key.T); Press(window, Key.Enter);
            var old = doc.SelectedText!;
            var revision = doc.Revision;
            Check(old.FontFamily == TextObject.DefaultFontFamily, "New lettering did not use the built-in default on first use.");

            var picker = OpenFontSetting();
            var editor = picker.GetVisualDescendants().OfType<TextBox>().Single();
            Check(editor.Focus(), "The default font search could not take keyboard focus.");
            editor.SelectAll(); window.SettingsSurface.KeyTextInput("Tahoma"); Dispatcher.UIThread.RunJobs();
            Press(window.SettingsSurface, Key.Down); Press(window.SettingsSurface, Key.Enter);
            var chosen = picker.SelectedItem as string;
            Check(chosen == "Tahoma", "The default font search did not select the installed family.");
            Frame(window.SettingsSurface, artifacts, "default-lettering-font-settings");
            Click(window, "SaveCloudSettingsButton"); UiPump.Until(() => !window.SettingsSurface.IsVisible);
            Check(store.LoadApplication().DefaultFontFamily == chosen && store.ReadKey() is null &&
                doc.Revision == revision && doc.SelectedText == old, "Saving a font needed Google or modified existing lettering.");

            picker = OpenFontSetting(); Check(picker.Text == chosen, "Settings did not reopen on the saved font.");
            picker.SelectedItem = TextObject.DefaultFontFamily;
            Click(window, "CancelCloudSettingsButton"); UiPump.Until(() => !window.SettingsSurface.IsVisible);
            Check(store.LoadApplication().DefaultFontFamily == chosen, "Cancel saved the font draft.");

            canvas.Focus(); Press(window, Key.T);
            var point = canvas.TranslatePoint(canvas.PageToScreen(new Point(330, 430)), window)!.Value;
            window.MouseMove(point); window.MouseDown(point, MouseButton.Left); window.MouseUp(point, MouseButton.Left); Dispatcher.UIThread.RunJobs();
            Check(doc.SelectedText is { } placed && placed.Id != old.Id && placed.FontFamily == chosen,
                "Pointer placement did not use the newly saved font.");
            var savedPage = doc.SelectedPage!;
            CloseWindow();

            UiPump.Wait(store.SaveAsync(new("gemini-4-hydrogen", "th"), "isolated-default-font-secret"));
            window = new MainWindow(MockSettings(directory, credentials), new GoogleApiClient(http)) { Width = 1100, Height = 650 };
            var batchPage = page with { Id = Guid.NewGuid(), Regions = [page.Regions[0] with { Id = Guid.NewGuid() }] };
            var workflowPage = page with { Id = Guid.NewGuid(), Regions = [page.Regions[0] with { Id = Guid.NewGuid() }] };
            window.Show(); window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(savedPage)), UiPump.Wait(ImageImport.DecodeAsync(batchPage)),
                UiPump.Wait(ImageImport.DecodeAsync(workflowPage))]);
            doc = window.Document; doc.SelectPage(page.Id);
            canvas = window.FindControl<PageCanvas>("Canvas")!;
            canvas.Focus(); Press(window, Key.T); Press(window, Key.Enter);
            Check(doc.SelectedText!.FontFamily == chosen && doc.SelectedPage!.Texts.First() == old,
                "Restarted keyboard placement lost the saved default or modified old lettering.");

            doc.SelectRegion(page.Regions[0].Id);
            UiPump.Wait(window.TranslateSelectedAsync());
            var translated = doc.SelectedText!;
            Check(translated.FontFamily == chosen && !TextFitting.Overflows(translated), "Selected translation fitted or created lettering with the wrong font.");
            doc.SelectText(translated.Id); doc.UpdateText(translated with { Text = "edited", FontFamily = TextObject.DefaultFontFamily });
            UiPump.Wait(window.TranslateSelectedAsync());
            Check(doc.SelectedText is { FontFamily: TextObject.DefaultFontFamily } retranslated &&
                retranslated.Text.Contains('\n') && ThaiLineBreaking.SameWording(retranslated.Text, Thai),
                "Retranslation reset the existing font or lost materialized line breaks.");
            UiPump.Wait(window.TranslatePagesAsync(new HashSet<Guid> { batchPage.Id }));
            UiPump.Wait(window.StartAutomationAsync(new HashSet<Guid> { workflowPage.Id },
                WorkflowRecipe.TranslateOnly with { Fit = StepPolicy.Skip }, inWorkspace: true));
            Check(doc.Pages.First(p => p.Id == batchPage.Id).Texts.Single().FontFamily == chosen &&
                doc.Pages.First(p => p.Id == workflowPage.Id).Texts.Single().FontFamily == chosen &&
                window.AutomationRun!.Settings.DefaultFontFamily == chosen,
                "Batch or guided translation did not use the default font captured for the run.");
        }
        finally { CloseWindow(); store.DeleteKey(); }
        Console.WriteLine("PASS: searchable default font settings, offline save/cancel, old settings/restart, pointer and keyboard placement, selected/batch/guided translation, and preserved existing fonts.");
    }

    private static void WarningVisibility(PageDocument page, string? artifacts)
    {
        var good = new TextObject(Guid.NewGuid(), 40, 100, 160, 110, Text: "พอดี", FontSize: 18);
        var bad = new TextObject(Guid.NewGuid(), 300, 300, 160, 110, Text: Thai, FontSize: 64);
        var crop = new SourceRegion(Guid.NewGuid(), 300, 300, 160, 110, "accepted source", bad.Id);
        page = page with { Texts = [good, bad], Regions = [crop] };
        var window = new MainWindow(); window.Show();
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
        var doc = window.Document; var canvas = window.FindControl<PageCanvas>("Canvas")!;
        doc.MarkSaved(doc.CaptureSnapshot()); var revision = doc.Revision;
        int RedPixels()
        {
            Dispatcher.UIThread.RunJobs(); using var frame = window.CaptureRenderedFrame()!;
            using var pixels = SKBitmap.Decode(Png(frame));
            var a = canvas.TranslatePoint(canvas.PageToScreen(new Point(bad.X, bad.Y)), window)!.Value;
            var b = canvas.TranslatePoint(canvas.PageToScreen(new Point(bad.X + bad.Width, bad.Y + bad.Height)), window)!.Value;
            var count = 0;
            for (var y = Math.Max(0, (int)a.Y - 3); y <= Math.Min(pixels.Height - 1, (int)Math.Ceiling(b.Y) + 3); y++)
            for (var x = Math.Max(0, (int)a.X - 3); x <= Math.Min(pixels.Width - 1, (int)Math.Ceiling(b.X) + 3); x++)
            { var color = pixels.GetPixel(x, y); if (color.Red > 220 && color.Green < 120 && color.Blue < 80) count++; }
            return count;
        }
        doc.SelectText(good.Id);
        Check(RedPixels() > 20, "An overflowing unselected frame has no warning while editing another text.");
        doc.SelectText(null); Check(RedPixels() > 20, "Deselecting hid the overflow warning.");
        Frame(window, artifacts, "lettering-overflow-unselected");
        doc.SelectRegion(crop.Id); Check(RedPixels() > 20, "Selecting a linked source crop hid the lettering warning.");
        Check(doc.Revision == revision && !doc.IsDirty, "Persistent warnings or selection changed document content.");
        doc.SelectText(good.Id);
        JumpToOverflow(window, "ExportCurrentMenuItem");
        var message = ToastChecks.Host(window).History[0].Summary!;
        Check(message.Contains("กรอบคำแปลลำดับที่ 2", StringComparison.Ordinal) && !message.Contains("2 กรอบ", StringComparison.Ordinal) &&
            doc.SelectedTextId == bad.Id && TextFitting.FirstOverflow([doc.SelectedPage!])?.Text.Id == bad.Id,
            "Export confused the second text's ordinal with the number of overflowing frames.");
        Check(doc.SelectedPage!.Texts.Count(TextFitting.Overflows) == 1, "The ordinal regression fixture has more than one overflowing frame.");
        Click(window, "FitTextButton"); doc.SelectText(good.Id);
        Check(RedPixels() == 0, "Fitting an unselected warning did not remove it.");
        doc.Undo(); doc.SelectText(null); Check(RedPixels() > 20, "Undo did not restore the persistent warning.");
        doc.Redo(); doc.SelectText(null); Check(RedPixels() == 0, "Redo did not clear the warning.");
        using (var artwork = UiPump.Wait(ImageImport.DecodeAsync(doc.SelectedPage!)))
        using (var exported = PageExport.Render(artwork.Document, artwork.Image))
        using (var pixels = SKBitmap.Decode(Png(exported)))
        {
            var red = false;
            for (var y = 0; y < pixels.Height && !red; y++) for (var x = 0; x < pixels.Width; x++)
            { var color = pixels.GetPixel(x, y); if (color.Red > 220 && color.Green < 120 && color.Blue < 80) { red = true; break; } }
            Check(!red, "Editor overflow overlays leaked into the page renderer.");
        }
        doc.MarkSaved(doc.CaptureSnapshot()); window.Close();
        Console.WriteLine("PASS: persistent unselected/source-linked overflow warnings, fit/Undo/Redo updates, unchanged document state, export ordinal wording and overlay exclusion.");
    }

    private static void CheckFullAutoLayoutRegressions()
    {
        using var white = new SKBitmap(1000, 1200);
        white.Erase(SKColors.White);
        using var whitePng = white.Encode(SKEncodedImageFormat.Png, 100);
        var page = new PageDocument(Guid.NewGuid(), "full-auto-layout.png", whitePng.ToArray(), 1000, 1200, []);

        // (a) "เอ๊ะ? ไม่สู้กันแล้วเหรอ?" in a 107x201 balloon must not orphan "เหรอ?".
        var orphanRegion = new SourceRegion(Guid.NewGuid(), 100, 100, 107, 201, "诶？不打了吗？")
            { Kind = TextRegionKind.Balloon, Balloon = new(80, 80, 147, 241) };
        var fonts = new List<string> { "Tahoma" };
        if (FontManager.Current.SystemFonts.Any(f => f.Name == TextObject.DefaultFontFamily) && TextObject.DefaultFontFamily != "Tahoma")
            fonts.Add(TextObject.DefaultFontFamily);
        if (FontManager.Current.SystemFonts.Any(f => f.Name == "MN Kha Ki") && !fonts.Contains("MN Kha Ki"))
            fonts.Add("MN Kha Ki");
        foreach (var font in fonts)
        {
            var initial = new TextObject(Guid.NewGuid(), orphanRegion.X, orphanRegion.Y, orphanRegion.Width, orphanRegion.Height,
                Text: "เอ๊ะ? ไม่สู้กันแล้วเหรอ?", FontFamily: font, FontSize: 33);
            var safe = BalloonSafeArea.Analyze(white, page with { Regions = [orphanRegion] }, orphanRegion, 0, default)
                ?? throw new InvalidOperationException($"Missing balloon safe area for font {font}.");
            var arranged = ThaiBalloonLayout.Arrange(safe, initial, ["เหรอ"], default)
                ?? throw new InvalidOperationException($"ThaiBalloonLayout returned null for font {font}.");
            var arrangedLines = ThaiLineBreaking.ForLayout(arranged);
            Check(!McpLettering.Awkward(arranged) && !TextFitting.Overflows(arranged) &&
                !arrangedLines.EndsWith("\nเหรอ?", StringComparison.Ordinal),
                $"Balloon orphan regression for {font}: size={arranged.FontSize}, lines={arrangedLines.Replace("\n", " | ")}");
        }

        // (a2) Exact 25-12-69-2.mzk page 14 a39f1fa2 case: "เอ๋? ไม่สู้แล้วเหรอ?" in 107x201 balloon 149x246.
        foreach (var font in fonts)
        {
            var initial = new TextObject(Guid.NewGuid(), orphanRegion.X, orphanRegion.Y, orphanRegion.Width, orphanRegion.Height,
                Text: "เอ๋? ไม่สู้แล้วเหรอ?", FontFamily: font, FontSize: 33);
            var safe = BalloonSafeArea.Analyze(white, page with { Regions = [orphanRegion] }, orphanRegion, 0, default)
                ?? throw new InvalidOperationException($"Missing balloon safe area for font {font}.");
            var arranged = ThaiBalloonLayout.Arrange(safe, initial, ["เหรอ"], default)
                ?? throw new InvalidOperationException($"ThaiBalloonLayout returned null for font {font}.");
            var arrangedLines = ThaiLineBreaking.ForLayout(arranged);
            Check(!McpLettering.Awkward(arranged) && !TextFitting.Overflows(arranged),
                $"Balloon a39f1fa2 orphan regression for {font}: size={arranged.FontSize}, lines={arrangedLines.Replace("\n", " | ")}");
        }

        // (a3) Untitled.mzk regressions: attached ♡, elongated chars, and orphan particle with ♡.
        foreach (var font in fonts)
        {
            var thankRegion = new SourceRegion(Guid.NewGuid(), 100, 100, 180, 180, "ありがとう")
                { Kind = TextRegionKind.Balloon, Balloon = new(80, 80, 220, 220) };
            var thankText = new TextObject(Guid.NewGuid(), thankRegion.X, thankRegion.Y, thankRegion.Width, thankRegion.Height,
                Text: "ขอบคุณครับ♡", FontFamily: font, FontSize: 48);
            Check(!ThaiLineBreaking.ForLayout(thankText).Contains("\n♡", StringComparison.Ordinal) &&
                !ThaiLineBreaking.Boundaries("ขอบคุณครับ♡").Contains("ขอบคุณครับ".Length),
                $"Attached heart split onto its own line for {font}: {ThaiLineBreaking.ForLayout(thankText)}");

            var elongated = "ลุงงง♡";
            var elongatedBreaks = ThaiLineBreaking.Boundaries(elongated);
            Check(!elongatedBreaks.Contains(3) && !elongatedBreaks.Contains(4) && !elongatedBreaks.Contains(5),
                $"Elongated Thai word split for {font}: {string.Join(',', elongatedBreaks)}");

            var shyRegion = new SourceRegion(Guid.NewGuid(), 100, 100, 140, 210, "レニ恥ずかしい")
                { Kind = TextRegionKind.Balloon, Balloon = new(80, 80, 180, 250) };
            var shyInput = new TextObject(Guid.NewGuid(), shyRegion.X, shyRegion.Y, shyRegion.Width, shyRegion.Height,
                Text: "เรนิ อายนะ♡", FontFamily: font, FontSize: 42);
            var shySafe = BalloonSafeArea.Analyze(white, page with { Regions = [shyRegion] }, shyRegion, 0, default)
                ?? throw new InvalidOperationException($"Missing balloon safe area for {font}.");
            if (ThaiBalloonLayout.Arrange(shySafe, shyInput, [], default) is { } shyArranged)
            {
                Check(!McpLettering.Awkward(shyArranged) && !shyArranged.Text.EndsWith("\nนะ♡", StringComparison.Ordinal),
                    $"Orphan particle with heart for {font}: {shyArranged.Text.Replace("\n", " | ")}");
            }
        }

        // (b) Aside orphan-break regressions: "หยุดนะ!!" (92x193) and "แค่เป่ายิ้งฉุบเนี่ยนะ" (228x813).
        var asideCases = new[]
        {
            (Text: "หยุดนะ!!", Width: 92.0, Height: 193.0, Outline: 2.0),
            (Text: "แค่เป่ายิ้งฉุบเนี่ยนะ", Width: 228.0, Height: 813.0, Outline: 2.5)
        };
        foreach (var font in fonts)
        foreach (var item in asideCases)
        {
            var aside = new SourceRegion(Guid.NewGuid(), 120, 120, item.Width, item.Height, "旁白")
                { Kind = TextRegionKind.Aside };
            var input = new TextObject(Guid.NewGuid(), aside.X, aside.Y, aside.Width, aside.Height,
                Text: item.Text, FontFamily: font, FontSize: TextObject.InitialFontSize(page.PixelWidth),
                OutlineWidth: item.Outline, OutlineColor: 0xFFFFFFFF);
            var placed = McpLettering.Place(page with { Regions = [aside] }, aside, input, aside.Kind, [], default);
            var placedLines = ThaiLineBreaking.ForLayout(placed);
            Check(!McpLettering.Awkward(placed) && !TextFitting.Overflows(placed) && placed.OutlineWidth == item.Outline,
                $"Aside orphan regression for {font} '{item.Text}' ({item.Width}x{item.Height}): bold={placed.Bold}, size={placed.FontSize}, lines={placedLines.Replace("\n", " | ")}, overflow={TextFitting.Overflows(placed)}");
            if (item.Width >= 228)
                Check(placed.Bold, $"Large Aside lost Bold emphasis for {font} '{item.Text}'.");
        }

        // (c) Aside collision shift (tracked shifts safely; manual or blocked stays put).
        var shiftRegion = new SourceRegion(Guid.NewGuid(), 100, 100, 180, 320, "旁白") { Kind = TextRegionKind.Aside };
        var asideText = McpLettering.Place(page with { Regions = [shiftRegion] }, shiftRegion,
            new TextObject(Guid.NewGuid(), shiftRegion.X, shiftRegion.Y, shiftRegion.Width, shiftRegion.Height,
                Text: "ไม่นะ", FontSize: 40),
            shiftRegion.Kind, [], default);
        using var lineArt = new SKBitmap(1000, 1200);
        lineArt.Erase(SKColors.White);
        int lineMidY;
        using (var layout = PageDrawing.CreateTextLayout(asideText))
        {
            lineMidY = (int)Math.Round(asideText.Y + TextFitting.DrawingOffset(asideText, layout).Y + layout.Height / 2);
            for (int x = 130; x < 240; x++)
                for (int dy = -1; dy <= 1; dy++)
                    lineArt.SetPixel(x, lineMidY + dy, SKColors.Black);
        }
        var shiftPage = page with
        {
            Regions = [shiftRegion with { TextId = asideText.Id }],
            Texts = [asideText],
            Patches = [new(Guid.NewGuid(), 4, 4, 372, 512, new byte[] { 1 })]
        };
        var untracked = ArtworkFit.Inspect(shiftPage, lineArt, true, default);
        Check(untracked.Shifts.Count == 0 && untracked.Issues.Any(i => i.Type == "artworkCollision"),
            "Untracked Aside shifted unexpectedly or missed artworkCollision.");
        ArtworkFit.Track(asideText);
        var shifted = ArtworkFit.Inspect(shiftPage, lineArt, true, default);
        Check(shifted.Shifts.TryGetValue(asideText.Id, out var dyShift) && dyShift != 0 &&
            !shifted.Issues.Any(i => i.Type == "artworkCollision"),
            $"Tracked Aside failed to shift clear of line: shifts={shifted.Shifts.Count}, issues={string.Join(",", shifted.Issues.Select(i => i.Type))}");
        var movedAside = asideText with { Y = asideText.Y + dyShift, Height = asideText.Height - dyShift };
        Check(movedAside.Y >= shiftRegion.Y && movedAside.Y + movedAside.Height <= shiftRegion.Y + shiftRegion.Height &&
            !TextFitting.Overflows(movedAside) && !McpLettering.Awkward(movedAside),
            $"Shifted Aside violated region bounds, overflowed, or became awkward: {movedAside}");
        // Verify blocking boxes prevent shift into collision.
        var blockerUp = new TextObject(Guid.NewGuid(), shiftRegion.X, shiftRegion.Y, shiftRegion.Width, Math.Max(10, lineMidY - shiftRegion.Y - 10), Text: "บน");
        var blockerDown = new TextObject(Guid.NewGuid(), shiftRegion.X, lineMidY + 10, shiftRegion.Width, Math.Max(10, shiftRegion.Y + shiftRegion.Height - lineMidY - 10), Text: "ล่าง");
        var blocked = ArtworkFit.Inspect(shiftPage with { Texts = [asideText, blockerUp, blockerDown] }, lineArt, true, default);
        Check(!blocked.Shifts.ContainsKey(asideText.Id), "Tracked Aside shifted into an adjacent text box.");

        // (d) AdjacentInk border/hair vs detached vertical CJK column discrimination.
        var narrow = new SourceRegion(Guid.NewGuid(), 200, 150, 60, 180, "也是第一次自己做发型")
            { Kind = TextRegionKind.Aside };
        Check(ArtworkFit.NarrowColumn(narrow), "Fixture region must qualify as NarrowColumn.");
        var narrowText = new TextObject(Guid.NewGuid(), narrow.X, narrow.Y, narrow.Width, narrow.Height, Text: "ทรงผมนี้", FontSize: 20);
        var narrowPage = page with
        {
            Regions = [narrow with { TextId = narrowText.Id }],
            Texts = [narrowText],
            Patches = [new(Guid.NewGuid(), 104, 54, 252, 372, new byte[] { 1 })]
        };
        using var borderBitmap = new SKBitmap(1000, 1200);
        borderBitmap.Erase(SKColors.White);
        // Continuous vertical panel border running outside [top-4..bottom+4] on the right side.
        for (int y = 100; y < 400; y++)
            for (int x = 270; x < 274; x++)
                borderBitmap.SetPixel(x, y, SKColors.Black);
        var borderIssues = ArtworkFit.Inspect(narrowPage, borderBitmap, false, default).Issues;
        Check(!borderIssues.Any(i => i.Type == "incompleteTextBounds"),
            "Continuous vertical panel border triggered false-positive incompleteTextBounds.");

        // Diagonal hair stroke entering from above top-4 and ending inside region height.
        using var hairBitmap = new SKBitmap(1000, 1200);
        hairBitmap.Erase(SKColors.White);
        for (int step = 0; step < 190; step++)
        {
            int y = 120 + step;
            int x = 270 + step / 15;
            for (int dx = 0; dx < 4; dx++)
                hairBitmap.SetPixel(x + dx, y, SKColors.Black);
        }
        var hairIssues = ArtworkFit.Inspect(narrowPage, hairBitmap, false, default).Issues;
        Check(!hairIssues.Any(i => i.Type == "incompleteTextBounds"),
            "Character hair contour extending outside vertical span triggered false-positive incompleteTextBounds.");

        // Detached vertical CJK column strictly inside [top..bottom] alongside the panel border.
        using var columnBitmap = borderBitmap.Copy();
        foreach (var gy in new[] { 165, 225, 285 })
            for (int y = gy; y < gy + 24; y++)
                for (int x = 170; x < 176; x++)
                    columnBitmap.SetPixel(x, y, SKColors.Black);
        var columnIssues = ArtworkFit.Inspect(narrowPage, columnBitmap, false, default).Issues;
        Check(columnIssues.Any(i => i.Type == "incompleteTextBounds"),
            "Detached adjacent vertical CJK column was missed when a border was also present.");

        // (e) Exact 25-12-69-2.mzk page 15 Aside-to-Aside collision regression (60438c05 vs 36f99eae, 8px gap, outline=4).
        var asideLeft = new SourceRegion(Guid.NewGuid(), 422, 1683, 92, 193, "住手啊!!") { Kind = TextRegionKind.Aside };
        var asideRight = new SourceRegion(Guid.NewGuid(), 522, 1668, 129, 228, "我不知道你在说什么") { Kind = TextRegionKind.Aside };
        var asidePage = page with { Regions = [asideLeft, asideRight] };
        foreach (var font in fonts)
        {
            var leftText = McpLettering.Place(asidePage, asideLeft,
                new TextObject(Guid.NewGuid(), asideLeft.X, asideLeft.Y, asideLeft.Width, asideLeft.Height,
                    Text: "หยุดนะ!!", FontFamily: font, FontSize: 39, OutlineWidth: 4, OutlineColor: 0xFFFFFFFF),
                asideLeft.Kind, [], default);
            var rightText = McpLettering.Place(asidePage, asideRight,
                new TextObject(Guid.NewGuid(), asideRight.X, asideRight.Y, asideRight.Width, asideRight.Height,
                    Text: "ไม่รู้เรื่องที่แกพูดเลย", FontFamily: font, FontSize: 46.6, OutlineWidth: 4, OutlineColor: 0xFFFFFFFF),
                asideRight.Kind, [], default);
            var collisionCheckPage = asidePage with
            {
                Regions = [asideLeft with { TextId = leftText.Id }, asideRight with { TextId = rightText.Id }],
                Texts = [leftText, rightText]
            };
            Check(McpLettering.Collisions(collisionCheckPage, default).Length == 0 &&
                !TextFitting.Overflows(leftText) && !TextFitting.Overflows(rightText),
                $"Adjacent Aside collision regression for {font}: left=({leftText.X:F1},{leftText.Width:F1}) right=({rightText.X:F1},{rightText.Width:F1})");
        }

        // Fixture-independent honorific protection: ProtectedTerm + attached Thai honorific stays unsplit.
        var expanded = McpLettering.ExpandProtectedTerms("ก่อนฮานากิคุงและซากุระจังจะมาถึง", ["ฮานากิ", "ซากุระ"]);
        Check(expanded.Contains("ฮานากิคุง", StringComparer.Ordinal) && expanded.Contains("ซากุระจัง", StringComparer.Ordinal),
            "ExpandProtectedTerms failed to attach Thai honorific suffixes.");
        var splitSample = new TextObject(Guid.NewGuid(), 0, 0, 140, 200, Text: "ก่อนฮานากิ\nคุงจะมา", FontSize: 28);
        Check(McpLettering.SplitsTerm(splitSample, ["ฮานากิ"]), "SplitsTerm missed a broken name+honorific.");
        Check(McpLettering.SplitsTerm(splitSample with { Text = "ฮานากิ\u2028คุง" }, ["ฮานากิ"]),
            "Unicode line separator hid a split honorific.");
        var intactSample = splitSample with { Text = "ก่อน\nฮานากิคุง\nจะมา" };
        Check(!McpLettering.SplitsTerm(intactSample, ["ฮานากิ"]), "SplitsTerm falsely flagged an intact name+honorific.");
        // Multi-line Thai balloon remains eligible for explicit Reflow while preserving wording.
        var manualText = new TextObject(Guid.NewGuid(), 20, 20, 200, 120, Text: "บรรทัดแรก\nบรรทัดสอง", FontSize: 24);
        var manualRegion = new SourceRegion(Guid.NewGuid(), 20, 20, 200, 120, "原文", manualText.Id)
            { Kind = TextRegionKind.Balloon, Balloon = new BalloonBounds(10, 10, 220, 140) };
        using var manualBmp = new SKBitmap(240, 160); manualBmp.Erase(SKColors.White);
        using var manualPng = manualBmp.Encode(SKEncodedImageFormat.Png, 100);
        var manualPage = new PageDocument(Guid.NewGuid(), "manual.png", manualPng.ToArray(), 240, 160, [])
            { Regions = [manualRegion], Texts = [manualText] };
        Check(AutomaticLettering.CanArrange(manualRegion, manualText),
            "Multi-line Thai balloon should remain eligible for explicit reflow.");
        var reflowedManual = UiPump.Wait(AutomaticLettering.ReflowAsync(manualPage, [manualText], ["ฮานากิ"], default));
        Check(reflowedManual.TryGetValue(manualText.Id, out var manualPlacement) &&
            ThaiLineBreaking.SameWording(manualPlacement.Apply(manualText).Text, manualText.Text) &&
            manualPlacement.Wrap is null,
            "Reflow lost wording or re-introduced display-only Wrap on a multi-line Thai balloon.");

        Console.WriteLine("PASS: full-auto balloon orphan fix, Aside orphan balancing, Aside collision shifts, Aside-to-Aside clearance, and AdjacentInk border-vs-text discrimination.");
    }

    private sealed class FullText(PageDocument page, Bitmap artwork) : Control
    {
        public static TextLayout Layout(TextObject text) => new(ThaiLineBreaking.ForLayout(text), new Typeface(text.FontFamily,
            style: text.Italic ? FontStyle.Italic : FontStyle.Normal, weight: text.Bold ? FontWeight.Bold : FontWeight.Normal), text.FontSize,
            new SolidColorBrush(Color.FromUInt32(text.Color)), textAlignment: (TextAlignment)text.Alignment, textWrapping: TextWrapping.Wrap,
            textDecorations: text.Underline ? TextDecorations.Underline : null,
            maxWidth: text.Width, lineHeight: text.FontSize * text.LineSpacing / 100);
        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
            context.DrawImage(artwork, new Rect(artwork.Size), new Rect(0, 0, page.PixelWidth, page.PixelHeight));
            foreach (var text in page.Texts)
            {
                using var layout = Layout(text);
                PageDrawing.DrawText(context, text, layout, new Point(text.X, text.Y) + TextFitting.DrawingOffset(text, layout), new Rect(Bounds.Size));
            }
        }
    }
    private static RenderTargetBitmap Unclipped(PageDocument page, Bitmap artwork)
    {
        var control = new FullText(page, artwork) { Width = page.PixelWidth, Height = page.PixelHeight };
        control.Measure(new Size(page.PixelWidth, page.PixelHeight)); control.Arrange(new Rect(0, 0, page.PixelWidth, page.PixelHeight));
        var bitmap = new RenderTargetBitmap(new PixelSize(page.PixelWidth, page.PixelHeight)); bitmap.Render(control); return bitmap;
    }
    private static void JumpToOverflow(MainWindow window, string menu)
    {
        window.FindControl<MenuItem>(menu)!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var prompt = window.FindControl<Border>("ClosePrompt")!;
        Check(prompt.IsVisible && window.FindControl<Button>("KeepEditingButton")!.Content is "ไปยังกรอบที่ล้น",
            "Export did not offer a choice before the picker.");
        Click(window, "KeepEditingButton");
        UiPump.Until(() => !prompt.IsVisible && window.FindControl<Button>("ExportButton")!.IsEnabled);
    }

    private static void Click(MainWindow window, string name)
    {
        var button = window.FindControl<Button>(name)!; Check(button.IsEffectivelyEnabled, "Disabled fit action: " + name);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Dispatcher.UIThread.RunJobs();
        if (name is "FitTextButton" or "FloatingFitTextButton") UiPump.Until(() => button.IsEnabled);
    }
    private static void Frame(Window window, string? directory, string name)
    {
        if (directory is null) return; Directory.CreateDirectory(directory); Dispatcher.UIThread.RunJobs();
        using var image = window.CaptureRenderedFrame()!; image.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
    }
}
