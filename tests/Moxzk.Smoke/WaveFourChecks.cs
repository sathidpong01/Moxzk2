using System.IO.Compression;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class WaveFourChecks
{
    private static void Check(bool value, string message)
    {
        if (!value) throw new InvalidOperationException(message);
    }

    public static void Run(string directory)
    {
        Directory.CreateDirectory(directory);
        using var image = new SKBitmap(640, 800);
        image.Erase(SKColors.White);
        using (var context = new SKCanvas(image))
        using (var paint = new SKPaint())
            for (var i = 0; i < 600; i++)
            {
                paint.Color = new SKColor((byte)(13*i), (byte)i, (byte)(5*i));
                context.DrawRect(i, 650, 1, 130, paint);
            }
        using var png = image.Encode(SKEncodedImageFormat.Png, 100);
        var text = new TextObject(Guid.NewGuid(), 50, 250, 460, 120, Text: "cat cat cat", Source: "cat");
        var other = text with { Id = Guid.NewGuid(), Y = 450, Text = "cat", Source = "" };
        var page = new PageDocument(Guid.NewGuid(), "A.png", png.ToArray(), 640, 800, [text, other])
        { Regions = [new(Guid.NewGuid(), 50, 450, 300, 100, "cat", other.Id)] };
        var second = page with { Name = "B.png", Id = Guid.NewGuid(), Texts = [other with { Id = Guid.NewGuid() }], Regions = [] };
        var window = new MainWindow { Width = 1100, Height = 650 };
        var doc = window.Document;
        T Find<T>(string name) where T : Control => window.FindControl<T>(name)!;
        void Click(string name)
        {
            var button = Find<Button>(name);
            Check(button.IsEffectivelyEnabled, $"Disabled {name}");
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        void Menu(string name)
        {
            Find<MenuItem>(name).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        void Press(Key key, RawInputModifiers modifiers = RawInputModifiers.None)
        {
            window.KeyPress(key, modifiers, PhysicalKey.None, null);
            window.KeyRelease(key, modifiers, PhysicalKey.None, null);
            Dispatcher.UIThread.RunJobs();
        }
        void Capture(string name)
        {
            Dispatcher.UIThread.RunJobs();
            using var rendered = window.CaptureRenderedFrame()!;
            rendered.Save(Path.Combine(directory, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        try
        {
            window.Show();
            window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page)), UiPump.Wait(ImageImport.DecodeAsync(second))]);
            doc.SelectPage(page.Id);
            Press(Key.H, RawInputModifiers.Control);
            var replacement = Find<TextBox>("SearchReplacement");
            Check(Find<Grid>("SearchPane").IsVisible && replacement.IsFocused, "Ctrl+H did not focus replacement.");
            var rows = Find<ListBox>("SearchResultsList");
            void Ready(int count) => UiPump.Until(() => rows.ItemCount == count && Find<Button>("SearchNextButton").IsEnabled);
            Find<TextBox>("SearchQuery").Text = "cat";
            replacement.Text = "dog";
            Ready(3);
            Press(Key.F3); Press(Key.F3); Press(Key.F3);
            Check(Find<TextBlock>("SearchHint").Text == "cat cat 【cat】", "Active preview did not follow the third match.");
            Check(rows.SelectedIndex == 0 && doc.SelectedTextId == text.Id, "F3 skipped a match in the first frame.");
            Press(Key.F3);
            Check(rows.SelectedIndex == 1, "F3 failed to change frame.");
            Press(Key.F3, RawInputModifiers.Shift);
            Press(Key.F3, RawInputModifiers.Shift);
            Click("ReplaceNextButton"); Ready(3);
            Check(doc.SelectedText!.Text == "cat dog cat", "Shift+F3 did not target the middle hit.");
            doc.Undo(); Ready(3);
            Find<ComboBox>("SearchFieldInput").SelectedIndex = (int)SearchField.Both;
            Ready(5);
            Find<ComboBox>("SearchScopeInput").SelectedIndex = 1;
            Ready(4);
            Check(rows.Items.OfType<TextMatch>().Sum(r => r.Occurrences) == 6, "Linked source counted twice.");
            rows.SelectedIndex = 1;
            Check(rows.SelectedItem is TextMatch { Field: SearchField.Source, IsRegion: false }, "Standalone source row missing.");
            Capture("wave4-search");
            Click("ReplaceOneButton"); Ready(3);
            Check(doc.SelectedPage!.Texts[0] == text with { Source = "dog" }, "ReplaceOne changed both fields.");
            doc.Undo(); Ready(4);
            rows.SelectedIndex = 2;
            Press(Key.F3);
            Click("ReplaceNextButton"); Ready(4);
            Check(doc.SelectedPage!.Texts[0] == text with { Text = "cat dog cat" }, "ReplaceNext targeted the wrong field.");
            doc.Undo(); Ready(4);
            Click("ReplaceAllButton");
            UiPump.Until(() => rows.ItemCount == 0 && doc.Pages[0].Texts[0].Text == "dog dog dog");
            Check(doc.Pages[0].Texts[0].Source == "dog" && doc.Pages[0].Regions[0].Source == "dog" &&
                  doc.Pages[0].Texts[1].Source == "" && doc.Pages[1] == second, "Scoped replace lost a field or modified another page.");
            doc.Undo(); Ready(4);
            doc.SelectPage(second.Id); Ready(1);
            Check(rows.Items.OfType<TextMatch>().Single().PageId == second.Id, "Current page results stale.");
            Press(Key.F3); Press(Key.F3, RawInputModifiers.Shift);
            Check(rows.SelectedIndex == 0, "Single result failed to wrap.");
            doc.SelectPage(page.Id);
            Click("StoryTab");
            var initial = new StoryBible([new("A", ["AA"])], "เมือง", [new("cat","แมว"),new("dog","หมา")]);
            doc.UpdateStory(new StoryContext("owner", "old → เดิม") { Bible = initial });
            var setting = Find<TextBox>("BibleSetting");
            setting.Text = "เมืองใหม่"; doc.EndEdit();
            Check(doc.Story.Bible!.SettingAndArcs == setting.Text && Find<TextBlock>("BibleBudget").Text!.Contains("4,000"),
                "Setting was not updated.");
            doc.Undo(); Check(doc.Story.Bible == initial && setting.Text == "เมือง", "Undo setting failed.");
            doc.Redo();
            Find<TextBox>("BibleName").Text = "อันนา";
            Find<TextBox>("BibleAliases").Text = "Ann\nAnna";
            Find<TextBox>("BibleGender").Text = "หญิง";
            Find<TextBox>("BibleSelfPronoun").Text = "เรา";
            Find<TextBox>("BibleAddressRules").Text = "เธอ";
            Find<TextBox>("BibleSpeechStyle").Text = "สุภาพ";
            Find<TextBox>("BiblePersonality").Text = "ใจดี";
            Click("BibleSaveCharacter");
            var character = new CharacterProfile("อันนา", ["Ann","Anna"], "หญิง","ใจดี","สุภาพ","เรา","เธอ");
            Check(doc.Story.Bible!.Characters.Single() == character, "Character fields did not round-trip.");
            doc.Undo(); Check(doc.Story.Bible!.Characters.Single().Name == "A", "Character Undo failed.");
            doc.Redo();
            UiPump.Reveal(Find<TextBox>("BibleSelfPronoun"));
            Capture("wave4-bible");
            Click("BibleNewCharacter");
            Find<TextBox>("BibleName").Text = "อันนา";
            Click("BibleSaveCharacter");
            Check(doc.Story.Bible!.Characters.Length == 1 && Find<TextBlock>("BibleCharacterError").IsVisible, "Duplicate character accepted.");
            Find<TextBox>("BibleName").Text = "Bob";
            Click("BibleSaveCharacter");
            Check(doc.Story.Bible!.Characters.Length == 2, "Adding character failed.");
            Click("BibleDeleteCharacter");
            Check(doc.Story.Bible!.Characters.Single() == character, "Delete removed wrong character.");
            doc.Undo(); Check(doc.Story.Bible!.Characters.Length == 2, "Delete character Undo failed."); doc.Redo();
            Click("BiblePromoteTerm");
            Check(doc.Story.Glossary == "old → เดิม\ncat → แมว" && doc.Story.Bible!.Glossary.Single().Source == "dog", "Glossary promotion failed.");
            doc.Undo(); Check(doc.Story.Bible!.Glossary.Length == 2 && doc.Story.Glossary == "old → เดิม", "Promotion was not atomic."); doc.Redo();
            Click("BibleDeleteTerm"); Check(doc.Story.Bible!.Glossary.IsEmpty, "Delete term failed.");
            doc.Undo();
            var saved = doc.Story;
            var longBible = new StoryBible([.. Enumerable.Range(0, 10).Select(i =>
                new CharacterProfile(i.ToString(), Personality: new string('ก', 239)))], new string('ค', 1600));
            doc.UpdateStory(saved with { Bible = longBible });
            Check(longBible.TotalLength == 4000 && setting.MaxLength == 1600, "Budget limit incorrect.");
            Find<TextBox>("BibleGender").Text = "หญิง";
            Click("BibleSaveCharacter");
            Check(doc.Story.Bible == longBible && Find<TextBlock>("BibleCharacterError").IsVisible,
                "Character exceeding total budget was accepted.");
            doc.Undo();
            doc.UpdateStory(saved with { Glossary = new string('x', StoryContext.FieldLimit) });
            Click("BiblePromoteTerm");
            Check(doc.Story.Bible == saved.Bible && Find<TextBlock>("BibleTermError").IsVisible,
                "Promotion into a full glossary lost the original term.");
            doc.Undo();
            Check(doc.Story == saved, "Invalid edits changed history.");
            var project = Path.Combine(directory, "wave4.mzk");
            UiPump.Wait(ProjectFile.SaveAsync(project, doc.CaptureSnapshot()));
            var read = UiPump.Wait(ProjectFile.LoadAsync(project)).Story;
            Check(read.Bible == saved.Bible && read.Glossary == saved.Glossary && read.Notes == "owner", "StoryBible save/reload failed.");
            var prompt = Find<Border>("ClosePrompt");
            Click("BibleClear"); Check(prompt.IsVisible, "No confirmation for Clear.");
            Click("KeepEditingButton"); UiPump.Until(() => !prompt.IsVisible);
            Check(doc.Story == saved, "Cancelled Clear edited the project.");
            Click("BibleClear"); Click("DiscardButton"); UiPump.Until(() => !prompt.IsVisible);
            Check(doc.Story == saved with { Bible = null }, "Clear touched owner content.");
            doc.Undo(); Check(doc.Story == saved, "Clear Undo failed.");
            doc.Redo(); Check(!doc.Story.HasBible, "Clear Redo failed.");
            doc.Undo();
            Click("PropertiesTab");
            ExportFiles(page, second, directory);
            Menu("ExportQualityMenuItem"); Check(prompt.IsVisible, "Quality prompt hidden.");
            Find<NumericUpDown>("ExportQualityInput").Value = 35;
            Click("DiscardButton"); UiPump.Until(() => !prompt.IsVisible);
            Check(Find<MenuItem>("ExportQualityMenuItem").Header!.ToString()!.Contains("35"), "Quality was not retained.");
            doc.SelectText(text.Id);
            doc.UpdateText(text with { Height = 1 });
            var snapshot = doc.CaptureSnapshot();
            var pickCount = 0;
            var jpeg = Path.Combine(directory, "override.jpg");
            window.ExportPickerOverride = folder => { pickCount++; return Task.FromResult<string?>(jpeg); };
            Menu("ExportCurrentMenuItem");
            Check(prompt.IsVisible && pickCount == 0 && Find<TextBlock>("ClosePromptMessage").Text!.Contains("กรอบคำแปลลำดับที่ 1"), "Overflow did not prompt before the picker.");
            Capture("wave4-overflow");
            Click("DiscardButton"); UiPump.Until(() => Find<Button>("ExportButton").IsEnabled && !prompt.IsVisible);
            Check(pickCount == 1 && File.Exists(jpeg) && doc.Revision == snapshot.Revision, "Override failed or edited the page.");
            using var artwork = new Bitmap(new MemoryStream(page.Artwork.ToArray()));
            var expected = Path.Combine(directory, "quality35.jpg");
            UiPump.Wait(PageExport.JpegAsync(expected, snapshot.Pages[0], artwork, 35, allowOverflow: true));
            Check(File.ReadAllBytes(jpeg).SequenceEqual(File.ReadAllBytes(expected)), "Quality setting was ignored.");
            Menu("ExportAllJpegMenuItem");
            Check(prompt.IsVisible && pickCount == 1, "Overflow override leaked to next export.");
            Click("KeepEditingButton"); UiPump.Until(() => !prompt.IsVisible && Find<Button>("ExportButton").IsEnabled);
            Check(doc.SelectedTextId == text.Id && pickCount == 1, "Jump opened a picker.");
            var folderPath = Directory.CreateDirectory(Path.Combine(directory, Guid.NewGuid().ToString("N"))).FullName;
            window.ExportPickerOverride = folder => Task.FromResult<string?>(folder ? folderPath : null);
            Menu("ExportFolderJpeg");
            Check(prompt.IsVisible, "Folder skipped overflow guard.");
            Click("DiscardButton"); UiPump.Until(() => !prompt.IsVisible && Find<Button>("ExportButton").IsEnabled);
            Check(File.ReadAllBytes(Path.Combine(folderPath, "0001.jpg")).SequenceEqual(File.ReadAllBytes(expected)), "Folder picker routing/quality failed.");
            doc.Undo();
            var revision = doc.Revision;
            void WaitForExport() => UiPump.Until(() => !prompt.IsVisible && Find<Button>("ExportButton").IsEnabled);
            foreach (var (menu, extension) in new[] { ("ExportFolderJpeg", ".jpg"), ("ExportFolderPng", ".png"), ("ExportFolderWebp", ".webp") })
            {
                var first = Path.Combine(folderPath, "0001" + extension);
                var next = Path.Combine(folderPath, "0002" + extension);
                var extra = Path.Combine(folderPath, "0003" + extension);
                File.WriteAllText(first, "original");
                File.Delete(next);
                File.WriteAllText(extra, "unrelated");
                void RequestOverwrite()
                {
                    Menu(menu);
                    UiPump.Until(() => prompt.IsVisible);
                    Check(Find<TextBlock>("ClosePromptTitle").Text == "เขียนทับไฟล์เดิม 1 ไฟล์?" &&
                        Find<TextBlock>("ClosePromptMessage").Text!.Contains(Path.GetFileName(first)) &&
                        Find<Button>("KeepEditingButton").IsFocused && Find<Button>("DiscardButton").Content?.ToString() == "เขียนทับ",
                        "Folder overwrite prompt did not identify the exact collision or focus Cancel.");
                }
                RequestOverwrite();
                if (extension == ".jpg") Capture("wave4-overwrite");
                Click("KeepEditingButton");
                WaitForExport();
                Check(File.ReadAllText(first) == "original" && !File.Exists(next), "Cancel changed folder contents.");
                RequestOverwrite();
                Click("DiscardButton");
                WaitForExport();
                using var one = SKBitmap.Decode(first);
                using var two = SKBitmap.Decode(next);
                Check(one is { Width: 640 } && two is { Width: 640 } && File.ReadAllText(extra) == "unrelated" &&
                    doc.Revision == revision && !Directory.EnumerateFiles(folderPath, ".moxzk-*").Any(),
                    "Overwrite did not publish the exact requested pages.");

                var single = Path.Combine(folderPath, "single" + extension);
                File.WriteAllText(single, "previous image");
                window.ExportPickerOverride = folder => Task.FromResult<string?>(folder ? folderPath : single);
                Menu("ExportCurrentMenuItem");
                WaitForExport();
                Check(File.ReadAllBytes(first).SequenceEqual(File.ReadAllBytes(single)), "Single image replacement differed from folder output.");
            }
            var archivePath = Path.Combine(folderPath, "existing.zip");
            File.WriteAllText(archivePath, "original");
            window.ExportPickerOverride = _ => Task.FromResult<string?>(null);
            Menu("ExportAllMenuItem");
            WaitForExport();
            Check(File.ReadAllText(archivePath) == "original", "Cancelled picker changed ZIP.");
            window.ExportPickerOverride = _ => Task.FromResult<string?>(archivePath);
            foreach (var (menu, extension) in new[] { ("ExportAllMenuItem", ".png"), ("ExportAllJpegMenuItem", ".jpg"), ("ExportAllWebpMenuItem", ".webp") })
            {
                Menu(menu);
                WaitForExport();
                using var zip = ZipFile.OpenRead(archivePath);
                Check(zip.Entries.Count == 2 && zip.Entries.All(entry => entry.Name.EndsWith(extension)), "Approved ZIP replacement failed.");
            }
            Console.WriteLine("PASS: Wave 4 occurrence navigation, both fields, page scope, StoryBible editing/limits/undo/project, export formats/quality/folders and overflow decisions.");
        }
        finally
        {
            doc.MarkSaved(doc.CaptureSnapshot());
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static void ExportFiles(PageDocument page, PageDocument second, string directory)
    {
        var root = Directory.CreateDirectory(Path.Combine(directory, Guid.NewGuid().ToString("N"))).FullName;
        using var artwork = new Bitmap(new MemoryStream(page.Artwork.ToArray()));
        var overflow = second with { Texts = [second.Texts[0] with { Height = 1 }] };
        var rejected = false;
        try { UiPump.Wait(PageExport.FolderAsync(root, [page,overflow])); }
        catch (InvalidOperationException) { rejected = true; }
        Check(rejected && !Directory.EnumerateFileSystemEntries(root).Any(), "Folder published partial pages on overflow.");
        foreach (var format in new[] { ExportImageFormat.Jpeg, ExportImageFormat.Webp, ExportImageFormat.Png })
        {
            var extension = format switch { ExportImageFormat.Jpeg => ".jpg", ExportImageFormat.Webp => ".webp", _ => ".png" };
            UiPump.Wait(PageExport.FolderAsync(root, [page, overflow], format, 100, allowOverflow: true));
            var first = Path.Combine(root, "0001" + extension);
            var high = File.ReadAllBytes(first);
            using var decoded = SKBitmap.Decode(Path.Combine(root, "0002" + extension));
            Check(decoded is { Width: 640, Height: 800 }, "Bad numbered page.");
            if (format == ExportImageFormat.Png) continue;
            var low = Path.Combine(root, "low" + extension);
            UiPump.Wait(format == ExportImageFormat.Webp ? PageExport.WebpAsync(low, page, artwork, 1) : PageExport.JpegAsync(low, page, artwork, 1));
            Check(!File.ReadAllBytes(low).SequenceEqual(high), "Quality extremes encoded identically.");
            var zip = Path.Combine(root, format + ".zip");
            UiPump.Wait(PageExport.ZipAsync(zip, [page,overflow], format: format, webpQuality: 1, allowOverflow: true));
            using var archive = ZipFile.OpenRead(zip);
            Check(archive.Entries.Count == 2 && archive.Entries[0].FullName == "0001-A" + extension, "ZIP name/order wrong.");
            using var stream = archive.Entries[0].Open();
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            Check(bytes.ToArray().SequenceEqual(File.ReadAllBytes(low)), "ZIP format or quality differed from single.");
        }
        var existing = Path.Combine(root, "0001.png");
        var original = File.ReadAllBytes(existing);
        rejected = false;
        try { UiPump.Wait(PageExport.FolderAsync(root, [second])); }
        catch (PageExport.ExportConflictException) { rejected = true; }
        Check(rejected && File.ReadAllBytes(existing).SequenceEqual(original), "Folder overwrote existing file.");
        var last = Path.Combine(root, "0002.png");
        File.WriteAllText(last, "old");
        using (File.Open(last, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            rejected = false;
            try { UiPump.Wait(PageExport.FolderAsync(root, [second, page], confirmOverwrite: names =>
                Task.FromResult(names.SequenceEqual(["0001.png", "0002.png"])))); }
            catch (IOException) { rejected = true; }
        }
        Check(rejected && File.ReadAllBytes(existing).SequenceEqual(original) && File.ReadAllText(last) == "old" &&
            !Directory.EnumerateFiles(root, ".moxzk-*").Any(), "Locked second page left a partial replacement.");
        File.Delete(last);
        rejected = false;
        try
        {
            UiPump.Wait(PageExport.FolderAsync(root, [second, page], confirmOverwrite: _ =>
            {
                File.WriteAllText(last, "arrived during confirmation");
                return Task.FromResult(true);
            }));
        }
        catch (PageExport.ExportConflictException) { rejected = true; }
        Check(rejected && File.ReadAllBytes(existing).SequenceEqual(original) && File.ReadAllText(last) == "arrived during confirmation",
            "A late collision was silently approved.");
    }
}
