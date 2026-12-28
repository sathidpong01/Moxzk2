using System.IO.Compression;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;

namespace Moxzk.Smoke;

internal static class SourceChangeChecks
{
    private sealed class LocalReply : HttpMessageHandler
    {
        internal int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            return CloudFixture.Reply(await request.Content!.ReadAsStringAsync(token), _ => "เจ้าบ้า!");
        }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static void Run(string folder)
    {
        Directory.CreateDirectory(folder);
        using var input = File.OpenRead("tests/fixtures/Image Japan/26_26.webp");
        using var imported = UiPump.Wait(ImageImport.ReadAsync("26_26.webp", input));
        var r = new SourceRegion(Guid.NewGuid(), 606, 1706, 152, 104, "アホ") { Kind = TextRegionKind.FreeText };
        var page = imported.Document with { Regions = [r] };
        var store = new TranslationSettingsStore(Path.Combine(folder, "settings"));
        UiPump.Wait(store.SaveApplicationAsync(new AppPreferences { Google = new("gemini-3.8-flash", "th", "low") }, "test-only"));
        using var handler = new LocalReply();
        using var http = new HttpClient(handler);
        var window = new MainWindow(store, new GoogleApiClient(http), Path.Combine(folder, "recovery")) { Width = 1440, Height = 900 };
        window.Show();
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
        var doc = window.Document;
        var canvas = window.FindControl<PageCanvas>("Canvas")!;
        var panel = window.FindControl<StackPanel>("TranslationChangedPanel")!;
        var prompt = window.FindControl<Border>("ClosePrompt")!;
        void Click(string name)
        {
            var b = window.FindControl<Button>(name)!;
            Check(b.IsEffectivelyEnabled && b.IsVisible, "Unavailable " + name);
            b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        void Frame(string name)
        {
            Dispatcher.UIThread.RunJobs();
            using var frame = window.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        doc.SelectRegion(r.Id);
        Check(doc.TryApplyTranslation(doc.CaptureTranslationTarget()!, "เจ้าบ้า"), "Initial translation");
        var styled = doc.SelectedText! with { X = 815, Y = 1710, FontSize = 30, Color = 0xff654324, OutlineWidth = 2 };
        doc.UpdateText(styled);
        Check(!panel.IsVisible, "Style or geometry triggered a warning");
        doc.MarkSaved(doc.CaptureSnapshot());
        canvas.Reveal(new(606, 1706, 380, 104), true);
        Frame("before");
        window.FindControl<TextBox>("SourceText")!.Text = "アホ！";
        doc.EndEdit();
        Check(panel.IsVisible && doc.SelectedText == styled, "Source change lost lettering or warning");
        Frame("changed");
        doc.Undo();
        Check(!panel.IsVisible && doc.SelectedSource == "アホ" && !doc.IsDirty, "Undo source");
        Frame("undo");
        doc.Redo();
        Check(panel.IsVisible, "Redo source");
        Click("RetranslateFrameButton");
        Check(prompt.IsVisible, "Missing overwrite confirmation");
        Frame("confirm");
        Click("KeepEditingButton");
        UiPump.Until(() => !prompt.IsVisible);
        Check(panel.IsVisible && handler.Calls == 0 && doc.SelectedText == styled, "Cancel sent or applied translation");
        Click("KeepTranslationButton");
        Check(!panel.IsVisible && doc.SelectedText == styled, "Keep translation");
        doc.Undo();
        Check(panel.IsVisible, "Undo keep");
        doc.DeleteSelection();
        Check(doc.SelectedText?.Source == "アホ！" && doc.SelectedTranslationChanged, "Unlink lost source history");
        doc.Undo();
        Check(doc.SelectedRegionId == r.Id && panel.IsVisible, "Undo unlink");
        doc.UpdateSource("");
        Check(panel.IsVisible && !window.FindControl<Button>("KeepTranslationButton")!.IsEnabled && doc.SelectedText == styled, "Deleted source");
        doc.Undo();
        var late = doc.CaptureTranslationTarget()!;
        doc.UpdateText(styled with { Text = "แก้มือ" });
        Check(!panel.IsVisible && !doc.TryApplyTranslation(late, "ทับงาน"), "Late translation");
        doc.Undo();
        var path = Path.Combine(folder, "changed.moxzk");
        UiPump.Wait(window.SaveProjectToAsync(path));
        UiPump.Wait(window.OpenProjectFromAsync(path));
        doc.SelectRegion(r.Id);
        Check(panel.IsVisible && doc.SelectedText == styled && handler.Calls == 0, "Reopen changed");
        var session = RecoverySession.Create(Path.Combine(folder, "checkpoint"), "test");
        try
        {
            UiPump.Wait(session.SaveAsync(doc.CaptureSnapshot()));
            var recovered = UiPump.Wait(ProjectFile.LoadAsync(session.CheckpointPath));
            var copy = new EditorDocument();
            copy.LoadProject(recovered.Pages, recovered.Story, recovered: true);
            copy.SelectRegion(r.Id);
            Check(copy.SelectedTranslationChanged && copy.IsDirty, "Recovery lost warning");
        }
        finally { UiPump.Wait(session.DisposeAsync().AsTask()); }
        Click("RetranslateFrameButton");
        Click("DiscardButton");
        UiPump.Until(() => !panel.IsVisible && handler.Calls == 1);
        Check(doc.SelectedText == (styled with { Text = "เจ้าบ้า!" }), "Replacing changed style");
        doc.Undo();
        Check(panel.IsVisible && doc.SelectedText == styled, "Undo replacement");
        doc.MarkSaved(doc.CaptureSnapshot());
        window.Close();

        var old = page with { Regions = [r with { TextId = styled.Id }], Texts = [styled] };
        var legacy = new EditorDocument();
        legacy.LoadProject([old]);
        var oldFile = Path.Combine(folder, "legacy.mzk");
        UiPump.Wait(ProjectFile.SaveAsync(oldFile, legacy.CaptureSnapshot()));
        legacy.LoadProject(UiPump.Wait(ProjectFile.LoadAsync(oldFile)).Pages);
        legacy.SelectRegion(r.Id);
        Check(!legacy.SelectedTranslationChanged, "Legacy warned on open");
        Check(legacy.TryApplyOcr(legacy.CaptureOcrTarget()!, "アホ？") && legacy.SelectedTranslationChanged, "OCR source");
        legacy.Undo();
        Check(legacy.TryApplyOcrBatch([(legacy.CaptureOcrTarget()!, "アホ？")]) && legacy.SelectedTranslationChanged, "Batch source");
        legacy.Undo();
        Check(legacy.TryApplyTextReplacement(TextSearch.PrepareReplacement(legacy.CaptureSnapshot(), "ホ", "ホ ", SearchField.Source, true)) &&
            legacy.SelectedTranslationChanged, "Search missed trailing space");
        legacy.UpdateSource("アホ");
        Check(!legacy.SelectedTranslationChanged, "Restoring original");
        legacy.DeleteSelection();
        legacy.UpdateSource("ア\r\nホ");
        legacy.KeepTranslation();
        legacy.UpdateSource("ア\nホ");
        Check(!legacy.SelectedTranslationChanged, "CRLF vs LF");
        legacy.UpdateSource("ア\nホ。");
        Check(legacy.SelectedTranslationChanged, "Standalone punctuation");
        legacy.UpdateStory(legacy.Story with { Bible = new StoryBible(SettingAndArcs: "เมือง") });
        var mixed = Path.Combine(folder, "mixed.mzk");
        UiPump.Wait(ProjectFile.SaveAsync(mixed, legacy.CaptureSnapshot()));
        var combo = UiPump.Wait(ProjectFile.LoadAsync(mixed));
        Check(combo.Story.Bible?.SettingAndArcs == "เมือง" && combo.Pages.Single().TranslationSources.Count == 1, "Mixed Bible");
        var bad = Path.Combine(folder, "invalid.mzk");
        File.Copy(path, bad, true);
        using (var zip = ZipFile.Open(bad, ZipArchiveMode.Update))
        {
            var entry = zip.GetEntry("project.json")!;
            JsonNode root;
            using (var reader = new StreamReader(entry.Open())) root = JsonNode.Parse(reader.ReadToEnd())!;
            root["pages"]![0]!["translationSources"]![styled.Id.ToString()] = "invalid";
            entry.Delete();
            using var writer = new StreamWriter(zip.CreateEntry("project.json").Open());
            writer.Write(root.ToJsonString());
        }
        try { UiPump.Wait(ProjectFile.LoadAsync(bad)); throw new Exception("Invalid evidence accepted"); }
        catch (InvalidDataException) { }
        Console.WriteLine("PASS Japanese source, Undo/Redo, confirmation/cancel, local reply, stale result, legacy, OCR commands, search, unlink, recovery, Bible and malformed evidence.");
    }
}
