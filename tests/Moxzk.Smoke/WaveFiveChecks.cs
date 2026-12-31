using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Processing.Gpu;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Views;

namespace Moxzk.Smoke;

internal static class WaveFiveChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Models()
    {
        foreach (var valid in new[] { "gemini-2.5-pro", "gemini-2.5-flash", "gemini-2.5-flash-lite-preview-09-2025",
            "gemini-2.5-pro-exp-03-25", "gemini-3-flash-latest", "gemini-3-pro-exp", "gemini-flash-latest", "gemini-4-carbon" })
            Check(GoogleApiClient.ValidModel(valid), "Missing model " + valid);
        foreach (var invalid in new[] { "gemini-2.5-pro\n", "gemini-2.5-flash/..", @"gemini-3-pro\..\x", "../gemini-2.5-pro",
            "gemini-2.5-pro%2f", "gemini-2.5-pro\0", "gemini-2.5-flash-tts", "gemini-3-pro-image", "gemini-3-pro-exp--" })
            Check(!GoogleApiClient.ValidModel(invalid), "Unsafe or unsupported model");
        var preferred = new TranslationPreferences("gemini-2.5-pro", "th", "default");
        Check(ModelRouting.Route(TranslationModelRole.OcrTriageAndQa, preferred, "") is
            { Model: "gemini-2.5-pro", ThinkingLevel: "default" } &&
            ModelRouting.Route(TranslationModelRole.OcrTriageAndQa, preferred, "gemini-3-flash-exp").Model == "gemini-3-flash-exp" &&
            GoogleApiClient.ThinkingLevels("gemini-3-flash-latest").Contains("minimal") &&
            ModelRouting.Route(TranslationModelRole.OcrTriageAndQa).Model == ModelRouting.DefaultFastModel, "Reading model choice was overridden.");
    }

    internal static void Run(string? artifacts)
    {
        Models();
        var temporary = Directory.CreateTempSubdirectory("moxzk-storage-");
        string root = Path.Combine(temporary.FullName, "app");
        string FileOfSize(long bytes, params string[] parts)
        {
            var path = Path.Combine(root, Path.Combine(parts));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var file = File.Create(path);
            file.SetLength(bytes);
            return path;
        }
        string Draft(int days, bool pending = false)
        {
            var name = "unsaved-" + Guid.NewGuid().ToString("N");
            var path = FileOfSize(0, "workflows", name, "session.lock");
            FileOfSize(1024, "workflows", name, "run.json");
            if (pending) FileOfSize(0, "workflows", name, "save.pending");
            Directory.SetLastWriteTimeUtc(Path.GetDirectoryName(path)!, DateTime.UtcNow.AddDays(-days));
            return path;
        }
        var storage = new LocalStorage(root);
        using var http = new HttpClient();
        var store = new TranslationSettingsStore(root, _ => null, (_, _) => throw new InvalidOperationException("Unexpected credential write"));
        var probe = GpuAcceleration.HardwareProbe;
        GpuAcceleration.HardwareProbe = _ => Task.FromResult<GpuAdapter?>(null);
        var window = new MainWindow(store, new GoogleApiClient(http)) { Width = 1050, Height = 610 };
        var settings = window.SettingsSurface;
        Button ButtonNamed(string name) => settings.FindControl<Button>(name)!;
        void Click(Control surface, string name)
        {
            var button = surface.FindControl<Button>(name)!;
            Check(button.IsEffectivelyEnabled && button.IsEffectivelyVisible, "Unavailable " + name);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
        }
        void Capture(string name)
        {
            if (artifacts is null) return;
            Directory.CreateDirectory(artifacts);
            Dispatcher.UIThread.RunJobs();
            using var frame = settings.CaptureRenderedFrame()!;
            frame.Save(Path.Combine(artifacts, name + ".png"), PngBitmapEncoderOptions.Default);
        }
        try
        {
            var detector = FileOfSize(25_000_000, "models", Path.GetFileName(LocalDetection.ModelPath));
            var clean = FileOfSize(4_000_000, "models", Path.GetFileName(LocalClean.ModelPath));
            var ocr = FileOfSize(1_500_000, "models", "auto-ocr-v1", AutoOcrModels.Assets[0].File);
            var keep = FileOfSize(4096, "models", "auto-ocr-v1", "owner.txt");
            var gpu = FileOfSize(100_000, "gpu", GpuAddon.Version, GpuAddon.Packages[0].Files[0]);
            var old = Draft(10);
            var recent = Draft(1);
            var pending = Draft(10, true);
            var live = Draft(10);
            using var lease = File.Open(live, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
            var saved = FileOfSize(2048, "workflows", new string('a', 64), "run.json");
            var recovery = FileOfSize(1000, "recovery", "original.moxzk");
            Check(storage.Size(StorageItem.Workflows) == 6144 && storage.Size(StorageItem.AutoOcr) == 1_500_000 &&
                storage.Size(StorageItem.Detector) == 25_000_000, "Incorrect usage accounting.");
            foreach (var path in new[] { "..", "../app-other", @"..\outside", temporary.FullName })
            {
                try { LocalStorage.Child(root, path); throw new InvalidOperationException("Path escaped storage root."); }
                catch (IOException) { }
            }
            var link = Path.Combine(root, "models", "auto-ocr-v1", AutoOcrModels.Assets[1].File);
            try { File.CreateSymbolicLink(link, recovery); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { Console.WriteLine("SKIP: creating file symlinks unavailable."); }
            if (File.Exists(link))
            {
                try { UiPump.Wait(storage.RemoveAsync(StorageItem.AutoOcr)); throw new InvalidOperationException("Linked model was accepted."); }
                catch (IOException) { }
                Check(File.Exists(ocr) && File.Exists(recovery), "Partial deletion before link rejection.");
                File.Delete(link);
            }
            window.Show();
            Click(window, "AppSettingsButton");
            settings.Categories.SelectedIndex = SettingsWindow.LocalCategoryIndex;
            UiPump.Until(() => ButtonNamed("DeleteDetector").IsEnabled);
            string[] actions = ["DeleteDetector", "DeleteClean", "DeleteAutoOcr", "DeleteGpu", "ClearWorkflowCache"];
            Check(actions.All(n => ButtonNamed(n).IsEnabled), "Installed files were not removable.");
            Capture("models");
            Click(settings, "DeleteDetector");
            Check(File.Exists(detector), "Initial click removed model.");
            Capture("confirmation");
            Click(settings, "CancelStorage");
            Check(File.Exists(detector), "Cancelled deletion lost a file.");
            Click(settings, "DeleteDetector");
            settings.SetProcessing(true);
            Check(actions.All(n => !ButtonNamed(n).IsEnabled) && !ButtonNamed("ConfirmStorage").IsEffectivelyVisible,
                "Processing allowed storage removal.");
            settings.SetProcessing(false);
            void Remove(string button, string file)
            {
                Click(settings, button);
                Check(File.Exists(file), "Missing confirmation " + button);
                Click(settings, "ConfirmStorage");
                UiPump.Until(() => !File.Exists(file) && settings.Categories.IsEnabled &&
                    settings.FindControl<TextBlock>("DetectorSize")!.Text != "กำลังคำนวณ…");
            }
            Remove("DeleteDetector", detector);
            Check(!ButtonNamed("DeleteDetector").IsEnabled && File.Exists(clean), "Sibling model lost or button still enabled.");
            Remove("DeleteClean", clean);
            Remove("DeleteAutoOcr", ocr);
            settings.Categories.SelectedIndex = SettingsWindow.GpuCategoryIndex;
            Capture("gpu");
            Remove("DeleteGpu", gpu);
            settings.Categories.SelectedIndex = SettingsWindow.FilesCategoryIndex;
            Capture("files");
            Remove("ClearWorkflowCache", old);
            Check(new[] { recent, pending, live, saved, recovery, keep }.All(File.Exists), "Protected files removed.");
            Click(window, "CancelCloudSettingsButton");
            Console.WriteLine("PASS: Wave 5 model validation/routing, installed sizes, removal confirmation, processing guard, contained model/GPU deletion and selective workflow sweep.");
        }
        finally
        {
            GpuAcceleration.HardwareProbe = probe;
            window.Close();
            UiPump.Until(() => !window.IsVisible);
            temporary.Delete(true);
        }
    }
}
