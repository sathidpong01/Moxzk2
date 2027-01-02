using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class ThaiLayoutChecks
{
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private const string Phrase = "ทดสอบการตัดคำภาษาไทย";
    private static readonly string[] Words = ["ทดสอบ", "การ", "ตัด", "คำ", "ภาษา", "ไทย"];

    private static TextLayout Native(string text, double size = 32, double width = double.PositiveInfinity) =>
        new(text, new Typeface("Segoe UI"), size, Brushes.Black, textWrapping: TextWrapping.Wrap, maxWidth: width, lineHeight: size * 1.2);

    public static void Run(string artifacts)
    {
        Directory.CreateDirectory(artifacts);
        using var measure = Native("ทดสอบก");
        var frame = new TextObject(Guid.NewGuid(), 50, 65, measure.Width + .1, 500, Text: Phrase, FontSize: 32, Alignment: ParagraphAlignment.Left);
        var prepared = ThaiLineBreaking.ForLayout(frame);
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 18362))
        {
            Check(prepared == Phrase, "Unsupported platforms must preserve native wrapping.");
            Console.WriteLine("SKIP: dictionary Thai wrapping needs Windows 10 1903+ system ICU.");
            return;
        }
        Check(prepared.Split('\n')[0] == Words[0], "The regression fixture did not wrap at a Thai word boundary: " + prepared);
        var dialogue = frame with { Text = "อืม...\nสักสองหรือสามเดือนก่อนมั้ง?", Width = 148 };
        var dialogueText = ThaiLineBreaking.ForLayout(dialogue);
        using (var layout = PageDrawing.CreateTextLayout(dialogue))
            Check(layout.TextLines.Any(line => dialogueText.AsSpan(line.FirstTextSourceIndex, line.Length).Contains("ก่อน", StringComparison.Ordinal)) &&
                dialogueText.Replace("\n", "") == dialogue.Text.Replace("\n", ""),
                "A joined sentence-final particle split ก่อน or changed the stored wording.");
        using (var narrowWord = PageDrawing.CreateTextLayout(dialogue with { Text = "ก่อน", Width = 8 }))
            Check(narrowWord.TextLines.Count == 1 && TextFitting.Overflows(dialogue with { Text = "ก่อน", Width = 8 }, narrowWord),
                "An over-wide Thai word should stay whole and report overflow.");
        foreach (var sample in new[] { "", "English words 0123", "中文 日本語 한글", "ตื่นอยู่หรือเปล่า?", "กว่าจะพาคุณมาถึงที่นี่ได้ ลำบากเอาเรื่องเหมือนกันนะ", "น้ำ กิ๊ง เก้าอี้ ภาษาไทย🙂Google 123", "ภาษาไทย\r\nEnglish\nคำใหม่", "ไทย\u200Bไทย\u00A0ไทย\u2060ไทย" })
        {
            var layoutText = ThaiLineBreaking.ForLayout(frame with { Text = sample });
            Check(ThaiLineBreaking.ForLayout(frame with { Text = layoutText }) == layoutText, "Preparing breaks twice added extra lines.");
            if (!sample.Any(c => c is >= '\u0E00' and <= '\u0E7F')) Check(ReferenceEquals(sample, layoutText), "Non-Thai text was rewritten.");
            var sourceElements = StringInfo.ParseCombiningCharacters(sample).ToHashSet(); var originalIndex = 0;
            foreach (var character in layoutText)
            {
                if (originalIndex < sample.Length && sample[originalIndex] == character) originalIndex++;
                else Check(character == '\n' && sourceElements.Contains(originalIndex), "A break separated a Unicode grapheme or changed original characters.");
            }
            Check(originalIndex == sample.Length, "Preparing line breaks lost source characters.");
        }
        Parallel.For(0, 24, _ => Check(ThaiLineBreaking.ForLayout(frame with { Text = new string(Phrase.ToCharArray()) }) == prepared, "Concurrent ICU iterators changed results."));

        var ends = Words.Select((_, i) => Words.Take(i + 1).Sum(word => word.Length)).ToHashSet();
        using var baseline = Native(Phrase, width: frame.Width);
        Check(!ends.Contains(baseline.TextLines[0].Length), "Native regression fixture no longer breaks inside a Thai word; revisit the fix.");
        foreach (var family in new[] { "Segoe UI", "MN Kha Ki" }.Where(name => FontManager.Current.SystemFonts.Any(font => font.Name == name)))
        foreach (var bold in new[] { false, true })
        foreach (var italic in new[] { false, true })
        foreach (var size in new[] { 20.0, 32.0 })
        {
            var styled = frame with { FontFamily = family, Bold = bold, Italic = italic, FontSize = size };
            var widest = Words.Max(word => { using var measuredWord = PageDrawing.CreateNativeLayout(styled, word, TextWrapping.NoWrap); return measuredWord.Width; });
            foreach (var width in new[] { widest + 2, widest * 1.5, widest * 2 })
            {
                var candidate = styled with { Width = width };
                var renderedText = ThaiLineBreaking.ForLayout(candidate);
                using var layout = PageDrawing.CreateTextLayout(candidate);
                foreach (var line in layout.TextLines)
                {
                    var originalEnd = renderedText[..(line.FirstTextSourceIndex + line.Length)].Count(c => c != '\n');
                    Check(ends.Contains(originalEnd), $"A fitting Thai word was split across lines: width={width}, size={size}, end={originalEnd}, font={family}, bold={bold}, italic={italic}.");
                }
            }
        }
        File.WriteAllText(Path.Combine(artifacts, "boundaries.json"), JsonSerializer.Serialize(new { original = Phrase, words = Words,
            nativeFirstLine = Phrase[..baseline.TextLines[0].Length], prepared }, new JsonSerializerOptions { WriteIndented = true }));
        var comparison = new Comparison(frame);
        comparison.Measure(new Size(640, 620)); comparison.Arrange(new Rect(0, 0, 640, 620));
        using (var bitmap = new RenderTargetBitmap(new PixelSize(640, 620)))
        { bitmap.Render(comparison); bitmap.Save(Path.Combine(artifacts, "thai-wrap-comparison.png"), PngBitmapEncoderOptions.Default); }

        using var white = new SKBitmap(720, 900); white.Erase(SKColors.White);
        using var encoded = white.Encode(SKEncodedImageFormat.Png, 100);
        var page = new PageDocument(Guid.NewGuid(), "Thai.png", encoded.ToArray(), 720, 900, []);
        CheckEditableBreaks(page, artifacts);
        using var artwork = UiPump.Wait(ImageImport.DecodeAsync(page));
        using var http = GoogleApiClient.CreateHttpClient();
        var window = new MainWindow(new TranslationSettingsStore(Path.Combine(artifacts, "isolated-settings")), new GoogleApiClient(http));
        try
        {
            window.Show(); window.AddImages([artwork]); var document = window.Document;
            document.AddText(50, 65); var text = document.SelectedText! with { Width = frame.Width, Height = 300, FontSize = 32, Text = Phrase, Source = "Original dialogue" };
            document.UpdateText(text); var before = document.CaptureSnapshot();
            Check(!TextFitting.Overflows(text), "The word-wrapped regression fixture should fit.");
            document.UpdateText(text with { Width = 80, Height = 80 });
            Check(document.SelectedText!.Text == Phrase, "Narrowing the frame rewrote Thai content.");
            if (TextFitting.FontSizeToFit(document.SelectedText) is not { } fitted)
                throw new InvalidOperationException("Narrow Thai text could not be fitted.");
            document.UpdateText(document.SelectedText with { FontSize = fitted });
            Check(!TextFitting.Overflows(document.SelectedText!), "Fit did not use the same dictionary layout as drawing.");
            document.Undo(); document.Undo();
            Check(document.SelectedText == text, "Undo did not restore the exact original Thai content/geometry.");
            document.Redo(); document.Redo(); document.Undo(); document.Undo();
            Check(document.SelectedText == text && document.Story == before.Story, "Redo or line preparation changed source/context.");
            var project = Path.Combine(artifacts, "thai-layout.moxzk"); UiPump.Wait(window.SaveProjectToAsync(project));
            var loaded = UiPump.Wait(ProjectFile.LoadAsync(project));
            Check(loaded.Pages[0].Texts[0] == text && !loaded.Pages[0].Texts[0].Text.Contains('\u200B'), "A display-only break leaked into the project.");
            var png = Path.Combine(artifacts, "thai-layout.png"); var zip = Path.Combine(artifacts, "thai-layout.zip");
            UiPump.Wait(PageExport.PngAsync(png, document.SelectedPage!, artwork.Image));
            UiPump.Wait(PageExport.ZipAsync(zip, document.Pages, new Dictionary<Guid, Bitmap> { [page.Id] = artwork.Image }));
            using var archive = ZipFile.OpenRead(zip); using var entry = archive.Entries.Single().Open(); using var bytes = new MemoryStream(); entry.CopyTo(bytes);
            Check(bytes.ToArray().SequenceEqual(File.ReadAllBytes(png)), "Thai PNG/ZIP use different word wrapping.");
        }
        finally { window.Document.MarkSaved(window.Document.CaptureSnapshot()); window.Close(); }
        CheckFallbackBaselineSpacing();
        Console.WriteLine("PASS: native Thai dictionary word wrapping, grapheme/manual-break preservation, fallback baseline spacing, concurrent preparation, shared Fit, Undo/Redo, unchanged source/project and PNG/ZIP.");
    }

    private static void CheckEditableBreaks(PageDocument page, string artifacts)
    {
        var sample = new TextObject(Guid.NewGuid(), 10, 10, 107, 300, Source: "Wait Ray", Text: "รอก่อน ซะหน่อย", FontSize: 55);
        var first = page with { Texts = [sample] };
        var second = page with { Id = Guid.NewGuid(), Texts = [sample with { Id = Guid.NewGuid(), Source = "Ray", Text = "" }] };
        var third = second with { Id = Guid.NewGuid(), Texts = [second.Texts[0] with { Id = Guid.NewGuid() }] };
        var doc = new EditorDocument();
        doc.LoadProject([first, second, third]);
        foreach (var p in doc.Pages.Take(2))
        {
            var reference = PageTranslation.Reference(doc.Pages, doc.Story, p.Id, "th");
            doc.UpdateStory(doc.Story with { Memories = [.. doc.Story.Memories, new(p.Id, PageTranslation.DialogueStamp(p),
                reference.PrefixStamp, reference.OwnerStamp, p == first ? "summary one" : "summary two", [new("Ray", "เรย์")])] });
        }
        TranslationReference Context() => PageTranslation.Reference(doc.Pages, doc.Story, third.Id, "th");
        var basis = Context();
        Check(basis.Summary.Contains("summary one") && basis.Summary.Contains("summary two") && basis.Terms.Length == 1, "Missing memory fixture.");
        var size = TextFitting.FontSizeToFit(first, sample)!.Value;
        Check(doc.TryApplyWorkflowFit(first.Id, [sample], new Dictionary<Guid, double> { [sample.Id] = size }), "Workflow Fit failed.");
        var fitted = doc.Pages[0].Texts.Single();
        Check(fitted.Text.Contains('\n') && ThaiLineBreaking.Unwrap(fitted.Text) == sample.Text, "Fit lost an original space.");
        var oldMemory = doc.Story.Memories[0] with { SourceStamp = PageTranslation.DialogueStamp(doc.Pages[0]) };
        var legacyStory = doc.Story with { Memories = [oldMemory] };
        Check(PageTranslation.Reference(doc.Pages, legacyStory, second.Id, "th").Summary.Contains("summary one"),
            "A legacy multiline summary was rejected.");
        Check(Context().PrefixStamp == basis.PrefixStamp && Context().Summary == basis.Summary && Context().Terms.Length == 1,
            "Fit invalidated current or downstream story memory.");
        Check(PageTranslation.SourceStamp(doc.Pages[0]) != PageTranslation.SourceStamp(first), "A pending translation ignored changed lines.");
        doc.Undo();
        Check(doc.Pages[0] == first && Context().PrefixStamp == basis.PrefixStamp, "Undo lost the pre-Fit context.");
        doc.Redo();
        var path = Path.Combine(artifacts, "fit-story.moxzk");
        UiPump.Wait(ProjectFile.SaveAsync(path, doc.CaptureSnapshot()));
        var saved = UiPump.Wait(ProjectFile.LoadAsync(path));
        doc.LoadProject(saved.Pages, saved.Story);
        Check(Context().PrefixStamp == basis.PrefixStamp, "Reopening lost the post-Fit context.");
        doc.SelectText(fitted.Id);
        doc.UpdateText(fitted with { Text = fitted.Text.Replace(" ", "") });
        Check(Context().Summary == "" && Context().Terms.Length == 0, "A real spacing edit reused stale memory.");

        foreach (var raw in new[] { "ตอนที่ 12", "อีก 3 วัน", "สวัสดี น้องชาย", "รอก่อน ซะหน่อย" })
        {
            var lines = ThaiLineBreaking.Insert(raw, [raw.IndexOf(' ') + 1]);
            var t = sample with { Text = lines, FontSize = 24, Width = 460, Height = 160, X = 20, Y = 20 };
            var region = new SourceRegion(Guid.NewGuid(), 20, 20, 460, 160, "scene", t.Id)
                { Kind = TextRegionKind.Balloon, Balloon = new(10, 10, 480, 180) };
            var linked = page with { Texts = [t], Regions = [region] };
            var placements = UiPump.Wait(AutomaticLettering.ReflowAsync(linked, [t], [], default));
            Check(placements.TryGetValue(t.Id, out var placement) && placement.Valid(linked, t) &&
                placement.Apply(t).Text == raw, $"Reflow changed spacing in {raw}.");
        }

        foreach (var (raw, width, repeatStart) in new[] { ("ลุงงง♡", 60, 2), ("ไปเลยยย", 57, 4), ("มากกกก", 74, 2) })
        {
            var t = sample with { Text = raw, Width = width, FontSize = 32 };
            Check(!ThaiLineBreaking.Boundaries(raw).Contains(repeatStart), $"Break before repeated letters in {raw}.");
            var adjusted = t with { FontSize = TextFitting.FontSizeToFit(t)!.Value };
            using var layout = PageDrawing.CreateTextLayout(adjusted);
            var actual = ThaiLineBreaking.Materialize(adjusted).Text;
            Check((layout.TextLines.Count == 1 && actual == raw) || (raw == "ไปเลยยย" && actual == "ไป\nเลยยย"),
                $"Split elongated word {raw} as {actual}.");
        }

        var legacy = sample with { Text = "เธอใช่มั้ย", Width = 200, FontSize = 32 };
        legacy = legacy with { Wrap = BalloonWrap.Create(legacy, [6]) };
        var oldFile = Path.Combine(artifacts, "legacy-phrase.moxzk");
        UiPump.Wait(ProjectFile.SaveAsync(oldFile, new(Guid.NewGuid(), 0, [page with { Texts = [legacy] }])));
        var restored = UiPump.Wait(ProjectFile.LoadAsync(oldFile)).Pages.Single().Texts.Single();
        Check(ThaiLineBreaking.ForLayout(restored) == "เธอใช่\nมั้ย" && ThaiLineBreaking.EditableText(restored) == "เธอใช่\nมั้ย",
            "A new dictionary rule replaced the saved line plan.");
        Check(ThaiLineBreaking.ForLayout(legacy with { Wrap = BalloonWrap.Create(legacy, [5]) }) == legacy.Text,
            "A legacy break inside a grapheme was accepted.");
    }

    private static void CheckFallbackBaselineSpacing()
    {
        var fonts = new[] { "Segoe UI", "Tahoma", "MN Kha Ki" }
            .Where(name => FontManager.Current.SystemFonts.Any(font => font.Name == name)).ToArray();
        foreach (var family in fonts)
        {
            var heartText = new TextObject(Guid.NewGuid(), 40, 40, 260, 470,
                Text: "รักแร้...♡\nกลิ่น\nเข้มข้น\nมาก♡", FontFamily: family, FontSize: 62, LineSpacing: 120, OutlineWidth: 3);
            using var layout = PageDrawing.CreateTextLayout(heartText);
            Check(layout.TextLines.Count == 4, $"Unexpected line count for {family}: {layout.TextLines.Count}.");
            var expectedStep = heartText.FontSize * heartText.LineSpacing / 100.0;
            var baselines = new List<double>(layout.TextLines.Count);
            var y = 0.0;
            foreach (var line in layout.TextLines)
            {
                baselines.Add(y + PageDrawing.LineBaselineShift(layout, line) + line.Baseline);
                y += line.Height;
            }
            for (var i = 1; i < baselines.Count; i++)
            {
                var delta = baselines[i] - baselines[i - 1];
                Check(Math.Abs(delta - expectedStep) <= 0.01,
                    $"Uneven baseline step for {family} line {i}->{i + 1}: {delta:F3} vs {expectedStep:F3}.");
            }
            var source = LetteringOutline.CaptureSource(layout);
            Check(source.Lines.Length == 4, $"Outline source line count mismatch for {family}: {source.Lines.Length}.");
            var primaryBaselines = new List<double>(4);
            foreach (var line in source.Lines)
            {
                var primaryRun = line.Runs.First(r => r.GlyphTypeface.FamilyName.Contains(family, StringComparison.OrdinalIgnoreCase) || r == line.Runs[0]);
                primaryBaselines.Add(primaryRun.Glyphs[0].Y);
            }
            for (var i = 1; i < primaryBaselines.Count; i++)
            {
                var delta = primaryBaselines[i] - primaryBaselines[i - 1];
                Check(Math.Abs(delta - expectedStep) <= 0.05,
                    $"Uneven outline baseline step for {family} line {i}->{i + 1}: {delta:F3} vs {expectedStep:F3}.");
            }
            if (family == "MN Kha Ki")
                Check(!TextFitting.Overflows(heartText, layout), $"MN Kha Ki heart sample overflowed unexpectedly.");
        }
    }

    private sealed class Comparison(TextObject text) : Control
    {
        public override void Render(DrawingContext context)
        {
            context.FillRectangle(Brushes.White, new Rect(Bounds.Size));
            using var before = Native(text.Text, text.FontSize, text.Width);
            using var after = PageDrawing.CreateTextLayout(text);
            using var leftLabel = Native("Before: native wrap", 20);
            using var rightLabel = Native("After: Thai dictionary", 20);
            leftLabel.Draw(context, new Point(25, 15)); rightLabel.Draw(context, new Point(335, 15));
            context.DrawRectangle(null, new Pen(Brushes.Gray), new Rect(25, 65, text.Width, 500));
            context.DrawRectangle(null, new Pen(Brushes.Gray), new Rect(335, 65, text.Width, 500));
            before.Draw(context, new Point(25, 65)); after.Draw(context, new Point(335, 65));
        }
    }
}
