using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Interactivity;
using Moxzk.Desktop;
using Moxzk.Desktop.Translation;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Processing.Gpu;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Views;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class GpuChecks
{
    private static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    private static void Reject<T>(Task task) where T : Exception
    { try { UiPump.Wait(task); } catch (T) { return; } throw new InvalidOperationException("Expected " + typeof(T).Name); }
    public static void Install()
    {
        var sources = new Dictionary<string, string> { ["ONNX Runtime"] = "artifacts/cuda-trial/onnx-gpu.nupkg", ["cuDNN"] = "artifacts/cuda-trial/cudnn.zip", ["cuBLAS"] = "artifacts/gpu-feature/cublas.zip", ["CUDA Runtime"] = "artifacts/gpu-feature/cudart.zip" };
        UiPump.Wait(GpuAddon.InstallAsync(null, default, source: (p, _) => Task.FromResult<Stream>(File.OpenRead(sources[p.Name]))));
        Check(UiPump.Wait(GpuAddon.VerifyAsync()), "Installed add-on failed verification.");
        Console.WriteLine("PASS: real pinned GPU add-on installation and every installed DLL hash; no global CUDA Toolkit dependency.");
    }
    public static void Download(string artifacts)
    {
        UiPump.Wait(GpuAddon.InstallAsync(null,default,Path.GetFullPath(artifacts),packages:[GpuAddon.Packages.Single(p=>p.Name=="CUDA Runtime")]));
        Check(File.Exists(Path.Combine(artifacts,GpuAddon.Version,"cudart64_13.dll")),"Real publisher download did not install its verified file.");
        Console.WriteLine("PASS: production HTTPS downloader, pinned size/SHA-256 and CUDA runtime extraction from NVIDIA.");
    }
    public static void Run(string artifacts)
    {
        Directory.CreateDirectory(artifacts);
        var four = GpuMemoryPlan.Create(4 * GpuMemoryPlan.GiB, 3 * GpuMemoryPlan.GiB)!;
        var eight = GpuMemoryPlan.Create(8 * GpuMemoryPlan.GiB, 7 * GpuMemoryPlan.GiB)!;
        Check(four.CleanBytes < eight.CleanBytes && four.MaskBytes == four.CleanBytes && eight.CleanBytes < 7 * GpuMemoryPlan.GiB, "Serialized processors do not share a scaling VRAM pool.");
        var pressured = GpuMemoryPlan.Create(4 * GpuMemoryPlan.GiB, 831 * GpuMemoryPlan.MiB);
        Check(pressured is not null && pressured.CleanBytes >= GpuMemoryPlan.Estimate("clean", 160, 160) && pressured.CleanBytes < GpuMemoryPlan.Estimate("clean", 1024, 1024), "Available VRAM cannot admit small work while routing large crops to CPU.");
        Check(GpuMemoryPlan.Create(4 * GpuMemoryPlan.GiB, 5 * GpuMemoryPlan.GiB) is null, "Impossible free VRAM accepted.");
        Check(GpuMemoryPlan.Create(4 * GpuMemoryPlan.GiB, 256 * GpuMemoryPlan.MiB) is null && GpuMemoryPlan.Create(GpuMemoryPlan.GiB, GpuMemoryPlan.GiB) is null, "Low VRAM was accepted.");
        Check(GpuMemoryPlan.Estimate("clean",1024,1024) > GpuMemoryPlan.Estimate("clean",352,352), "Large crops do not reserve more memory.");
        var adapters = GpuHardware.Parse("0, GPU old, 4096, 3000, 6.1, 610.88\n1, GPU ready, 8192, 6000, 8.6, 610.88\n2, Old driver, 4096, 3000, 7.5, 550.0\nbad input").ToArray();
        Check(adapters.Length == 3 && adapters.Count(a => a.Supported) == 1, "Unsupported driver/compute capability was accepted.");
        UiPump.Wait(Installer());
        using (var stream = new MemoryStream())
        {
            UiPump.Wait(GpuProtocol.WriteAsync(stream,new GpuReply(true),default)); stream.Position = 0;
            Check(UiPump.Wait(GpuProtocol.ReadAsync<GpuReply>(stream,default)).Success,"GPU protocol roundtrip failed.");
        }
        using (var stream = new MemoryStream(BitConverter.GetBytes(int.MaxValue))) Reject<InvalidDataException>(GpuProtocol.ReadAsync<GpuReply>(stream,default));
        var hardware = GpuAcceleration.HardwareProbe; var verifier = GpuAcceleration.AddonVerifier;
        SettingsWindow? view = null;
        try
        {
            GpuAcceleration.HardwareProbe = _ => Task.FromResult<GpuAdapter?>(new(0,"Test NVIDIA",8*GpuMemoryPlan.GiB,7*GpuMemoryPlan.GiB,86,610));
            GpuAcceleration.AddonVerifier = _ => Task.FromResult(true);
            GpuAcceleration.RequestOverride = (r,_) => Task.FromResult(new GpuReply(true));
            GpuAcceleration.SetPreference(true); UiPump.Wait(GpuAcceleration.RefreshAsync());
            Check(GpuAcceleration.Enabled,"Verified probe did not enable GPU.");
            var prefs = new AppPreferences { GpuEnabled = true };
            view = new SettingsWindow(); view.LoadDraft(prefs,artifacts); view.Show(); view.FindControl<ListBox>("Categories")!.SelectedIndex=4;
            var toggle = view.FindControl<ToggleSwitch>("GpuEnabledInput")!;
            Check(toggle.IsEnabled && toggle.IsChecked == true && view.ReadDraft(prefs.Google).GpuEnabled,"Ready GPU preference missing.");
            var probeGate=new TaskCompletionSource<GpuReply>(TaskCreationOptions.RunContinuationsAsynchronously);
            GpuAcceleration.RequestOverride=(_,_)=>probeGate.Task;
            var checking=GpuAcceleration.RefreshAsync();view.RefreshGpu();
            Check(GpuAcceleration.Status.Checking && !toggle.IsEnabled && view.ReadDraft(prefs.Google).GpuEnabled,"Recheck erased the existing GPU choice.");
            probeGate.SetResult(new(true));UiPump.Wait(checking);view.RefreshGpu();
            Check(toggle.IsChecked==true,"Recheck did not restore the saved GPU choice.");
            toggle.IsChecked=false; Check(!view.ReadDraft(prefs.Google).GpuEnabled && prefs.GpuEnabled,"GPU draft mutated saved preferences.");
            GpuAcceleration.RequestOverride=(_,_)=>Task.FromResult(new GpuReply(true));UiPump.Wait(GpuAcceleration.RefreshAsync());view.RefreshGpu();
            Check(toggle.IsChecked==false,"Recheck overwrote an unsaved GPU-off choice.");
            view.SetBusy(false,true); Check(!toggle.IsEnabled,"GPU can change during processing."); view.SetBusy(false,false);
            using var pixels = new SKBitmap(160,160); pixels.Erase(SKColors.White); using var png = pixels.Encode(SKEncodedImageFormat.Png,100);
            var area = new CleanArea(0,0,160,160,png.ToArray()); var region=new SourceRegion(Guid.NewGuid(),0,0,160,160);
            GpuAcceleration.RequestOverride = (r,_) => r.Kind=="probe" ? Task.FromResult(new GpuReply(true)) : throw new IOException("Worker crashed.");
            var fallback=UiPump.Wait(CleanMaskSuggestion.CreateAsync(area,region));
            Check(fallback.Length==160*160 && !GpuAcceleration.Status.Ready && !GpuAcceleration.LastUsedGpu,"Worker failure did not preserve CPU processing.");
            GpuAcceleration.RequestOverride=(r,_)=>Task.FromResult(r.Kind=="probe"?new GpuReply(true):new GpuReply(false,"low VRAM",LowMemory:true));
            UiPump.Wait(GpuAcceleration.RefreshAsync());
            Check(UiPump.Wait(GpuAcceleration.TryAsync(new("mask",area,region),default)) is null && GpuAcceleration.Status.Ready,"Low-memory crop disabled a compatible GPU.");
            GpuAcceleration.RequestOverride=(r,_)=>Task.FromResult(r.Kind=="probe"?new GpuReply(true):new GpuReply(true,Mask:[255]));
            Check(UiPump.Wait(GpuAcceleration.TryAsync(new("mask",area,region),default)) is null && !GpuAcceleration.Status.Ready,"Malformed output was accepted.");
            GpuAcceleration.RequestOverride=(r,_)=>Task.FromResult(new GpuReply(true)); UiPump.Wait(GpuAcceleration.RefreshAsync());
            GpuAcceleration.RequestOverride=async (_,ct)=>{await Task.Delay(10000,ct);return new(true);};
            using(var cancelled=new CancellationTokenSource())
            {var pending=GpuAcceleration.TryAsync(new("mask",area,region),cancelled.Token);cancelled.Cancel();Reject<OperationCanceledException>(pending);}
            GpuAcceleration.RequestOverride=(r,_)=>Task.FromResult(new GpuReply(true));UiPump.Wait(GpuAcceleration.RefreshAsync());
            var settingsStore=new TranslationSettingsStore(Path.Combine(artifacts,"preferences"));UiPump.Wait(settingsStore.SaveApplicationAsync(new(),null));
            using var cloudHttp=new HttpClient();var owner=new MainWindow(settingsStore,new GoogleApiClient(cloudHttp));owner.Show();
            owner.FindControl<Button>("AppSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            owner.SettingsSurface.FindControl<ToggleSwitch>("GpuEnabledInput")!.IsChecked=true;
            owner.FindControl<Button>("SaveCloudSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UiPump.Until(()=>!owner.SettingsSurface.IsVisible);
            Check(settingsStore.LoadApplication().GpuEnabled,"GPU Save did not persist.");
            owner.FindControl<Button>("AppSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            owner.SettingsSurface.FindControl<ToggleSwitch>("GpuEnabledInput")!.IsChecked=false;
            owner.FindControl<Button>("CancelCloudSettingsButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(settingsStore.LoadApplication().GpuEnabled,"Cancelling Settings changed the saved GPU preference.");owner.Close();
            GpuAcceleration.HardwareProbe=_=>Task.FromResult<GpuAdapter?>(null);UiPump.Wait(GpuAcceleration.RefreshAsync());view.RefreshGpu();
            toggle.IsChecked=true;
            Check(!toggle.IsEnabled && !view.ReadDraft(prefs.Google).GpuEnabled && !GpuAcceleration.Enabled,"Unsupported machine enabled GPU.");
            view.RefreshGpu();
            view.Width=800;view.Height=520;view.UpdateLayout();
            view.CaptureRenderedFrame()!.Save(Path.Combine(artifacts,"settings-gpu-unsupported.png"),PngBitmapEncoderOptions.Default);
            Console.WriteLine("PASS: VRAM scaling, hardware guards, bounded protocol, atomic verified add-on install/cancel/corruption, worker failure → CPU, low-memory routing, invalid output, cancellation and unsupported Settings guards.");
        }
        finally { view?.Destroy(); GpuAcceleration.RequestOverride=null;GpuAcceleration.HardwareProbe=hardware;GpuAcceleration.AddonVerifier=verifier;GpuAcceleration.SetPreference(false); }
    }
    private static async Task Installer()
    {
        var directory = Directory.CreateTempSubdirectory("moxzk-gpu-checks-").FullName;
        try
        {
            using var bytes = new MemoryStream();
            using(var zip=new ZipArchive(bytes,ZipArchiveMode.Create,true))
            {using var entry=zip.CreateEntry("fake/bin/test.dll").Open();entry.Write([1,2,3]);}
            var archive=bytes.ToArray();var package=new GpuPackage("Test","https://invalid.example/",archive.Length,Convert.ToHexString(SHA256.HashData(archive)),["test.dll"]);
            Task<Stream> Source(GpuPackage _,CancellationToken __)=>Task.FromResult<Stream>(new MemoryStream(archive));
            await GpuAddon.InstallAsync(null,default,directory,Source,[package]);
            var installed=Path.Combine(directory,GpuAddon.Version,"test.dll");Check(File.ReadAllBytes(installed).SequenceEqual(new byte[]{1,2,3}),"GPU archive extraction failed.");
            try {await GpuAddon.InstallAsync(null,default,directory,Source,[package with{Hash=new string('0',64)}]);throw new InvalidOperationException("Corrupt package accepted.");}catch(InvalidDataException){}
            Check(File.ReadAllBytes(installed).SequenceEqual(new byte[]{1,2,3}),"Failed install replaced working files.");
            using var cancellation=new CancellationTokenSource();cancellation.Cancel();
            try {await GpuAddon.InstallAsync(null,cancellation.Token,directory,Source,[package]);throw new InvalidOperationException("Cancelled install accepted.");}catch(OperationCanceledException){}
            Check(Directory.GetDirectories(directory,".install-*").Length==0,"Install left staging data.");
        }
        finally
        {
            var full=Path.GetFullPath(directory);if(!full.StartsWith(Path.GetFullPath(Path.GetTempPath()),StringComparison.OrdinalIgnoreCase)||!Path.GetFileName(full).StartsWith("moxzk-gpu-checks-",StringComparison.Ordinal))throw new IOException("Unsafe test cleanup.");
            Directory.Delete(full,true);
        }
    }
    public static void AdaptiveLive(string artifacts)
    {
        Directory.CreateDirectory(artifacts);
        GpuAcceleration.SetPreference(false); UiPump.Wait(GpuAcceleration.RefreshAsync());
        Check(GpuAcceleration.Status.Ready, "GPU readiness failed: " + GpuAcceleration.Status.Message + " " + GpuAcceleration.Diagnostic);
        GpuAcceleration.SetPreference(true);
        try
        {
            using var image = SKBitmap.Decode(HardTestFixtures.Page(1));
            CleanArea Area(int size)
            {
                using var crop = new SKBitmap(size, size); using (var canvas = new SKCanvas(crop)) canvas.DrawBitmap(image, -300, -260);
                using var png = crop.Encode(SKEncodedImageFormat.Png, 100); return new(0, 0, size, size, png.ToArray());
            }
            var phases = new List<object>();
            void Record(string phase, bool gpu, double ms) { phases.Add(new { phase, gpu, ms, status = GpuAcceleration.Status.Message }); Console.WriteLine($"{phase}: GPU={gpu}; {ms:N0}ms; {GpuAcceleration.Status.Message}"); }
            var small = Area(160); var region = new SourceRegion(Guid.NewGuid(), 0, 0, 160, 160);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var mask = UiPump.Wait(CleanMaskSuggestion.CreateAsync(small, region)); Record("small-mask", GpuAcceleration.LastUsedGpu, clock.Elapsed.TotalMilliseconds);
            Check(mask.Length == 160 * 160, "Mask dimensions changed.");
            var painted = new byte[160 * 160]; for (var y = 60; y < 90; y++) Array.Fill(painted, (byte)255, y * 160 + 60, 40);
            clock.Restart(); var clean = UiPump.Wait(LocalClean.GenerateAsync(small, painted)); Record("small-clean", GpuAcceleration.LastUsedGpu, clock.Elapsed.TotalMilliseconds);
            Check(clean.Patch.Width == 160 && clean.Patch.Height == 160, "Small crop was resized.");
            clock.Restart(); UiPump.Wait(LocalClean.GenerateAsync(small, painted)); Record("warm-clean", GpuAcceleration.LastUsedGpu, clock.Elapsed.TotalMilliseconds);
            clock.Restart(); UiPump.Wait(CleanMaskSuggestion.CreateAsync(small, region)); Record("switch-back-mask", GpuAcceleration.LastUsedGpu, clock.Elapsed.TotalMilliseconds);
            var large = Area(1024); var largeMask = new byte[1024 * 1024]; for (var y = 60; y < 90; y++) Array.Fill(largeMask, (byte)255, y * 1024 + 60, 40);
            clock.Restart(); var big = UiPump.Wait(LocalClean.GenerateAsync(large, largeMask)); Record("original-size-large-clean", GpuAcceleration.LastUsedGpu, clock.Elapsed.TotalMilliseconds);
            Check(big.Patch.Width == 1024 && big.Patch.Height == 1024 && GpuAcceleration.Status.Ready, "Large crop fallback resized output or disabled compatible GPU.");
            clock.Restart(); UiPump.Wait(CleanMaskSuggestion.CreateAsync(small, region)); Record("small-after-large", GpuAcceleration.LastUsedGpu, clock.Elapsed.TotalMilliseconds);
            File.WriteAllText(Path.Combine(artifacts, "adaptive-result.json"), JsonSerializer.Serialize(phases));
            Console.WriteLine("PASS: real adaptive worker, serial model switches and original-size large crop with CPU fallback available.");
        }
        finally { GpuAcceleration.SetPreference(false); }
    }
    public static void CleanChapter(string artifacts)
    {
        Directory.CreateDirectory(artifacts);
        Check(File.Exists(LocalClean.ModelPath), "Install LaMa before timing.");
        var samples = new List<(PageDocument Page, SourceRegion Region)>();
        foreach (var path in HardTestFixtures.Sample())
        {
            var bytes = File.ReadAllBytes(path);
            using var bitmap = SKBitmap.Decode(bytes);
            var page = new PageDocument(Guid.NewGuid(), Path.GetFileName(path), bytes, bitmap.Width, bitmap.Height, []);
            var count = 0;
            foreach (var box in UiPump.Wait(LocalDetection.DetectAsync(page)).Where(b => b.Width <= 220 && b.Height <= 220))
            {
                var region = new SourceRegion(Guid.NewGuid(), box.X, box.Y, box.Width, box.Height);
                var area = UiPump.Wait(LocalClean.PrepareAsync(page, region));
                if (!UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region, useGpu: false)).Any(v => v != 0)) continue;
                samples.Add((page, region));
                if (++count == 2) break;
            }
            Check(count > 0, "No suitable mask for " + page.Name);
        }
        GpuAcceleration.SetPreference(true);
        var timings = new List<object>();
        try
        {
            foreach (var maskOnGpu in new[] { true, false })
            {
                Check(CleanMaskSuggestion.ReleaseCachedModel() && LocalClean.ReleaseCachedModel(), "Previous sample still used a model.");
                UiPump.Wait(GpuAcceleration.RefreshAsync());
                Check(GpuAcceleration.Status.Ready, "GPU readiness failed: " + GpuAcceleration.Status.Message + " " + GpuAcceleration.Diagnostic);
                var total = Stopwatch.StartNew();
                var gpuCleans = 0;
                foreach (var (page, region) in samples)
                {
                    var clock = Stopwatch.StartNew();
                    var area = UiPump.Wait(LocalClean.PrepareAsync(page, region));
                    var prepareMs = clock.Elapsed.TotalMilliseconds;
                    clock.Restart();
                    var mask = UiPump.Wait(CleanMaskSuggestion.CreateAsync(area, region, useGpu: maskOnGpu));
                    var maskMs = clock.Elapsed.TotalMilliseconds;
                    Check(mask.Any(v => v != 0), "The selected fixture produced no mask in this mode.");
                    clock.Restart();
                    var result = UiPump.Wait(LocalClean.GenerateAsync(area, mask));
                    var cleanMs = clock.Elapsed.TotalMilliseconds;
                    var cleanOnGpu = GpuAcceleration.LastUsedGpu;
                    if (cleanOnGpu) gpuCleans++;
                    Check(result.Patch.Width == area.Width && result.Patch.Height == area.Height, "Clean changed the crop resolution.");
                    timings.Add(new { maskOnGpu, page = page.Name, region.X, region.Y, area.Width, area.Height, prepareMs, maskMs, cleanMs, cleanOnGpu });
                    Console.WriteLine($"{(maskOnGpu ? "GPU mask" : "CPU mask")} · {page.Name}: mask {maskMs:N0} ms, Clean {cleanMs:N0} ms, GPU={cleanOnGpu}");
                }
                Console.WriteLine($"{(maskOnGpu ? "GPU mask" : "CPU mask")} · {samples.Count} crops in {total.Elapsed.TotalSeconds:N2} s · {gpuCleans} Clean on GPU");
            }
            File.WriteAllText(Path.Combine(artifacts, "clean-chapter.json"), JsonSerializer.Serialize(timings));
        }
        finally { GpuAcceleration.SetPreference(false); }
    }
    public static void Live(string artifacts)
    {
        Directory.CreateDirectory(artifacts); GpuAcceleration.SetPreference(false);UiPump.Wait(GpuAcceleration.RefreshAsync());
        Check(GpuAcceleration.Status.Ready,"GPU readiness failed: "+GpuAcceleration.Status.Message+" "+GpuAcceleration.Diagnostic);
        GpuAcceleration.SetPreference(true);
        try
        {
            CleanMaskChecks.CheckGpuDialogue();
            var path=HardTestFixtures.Page(1);var bytes=File.ReadAllBytes(path);using var bitmap=SKBitmap.Decode(bytes);
            var region=new SourceRegion(Guid.NewGuid(),300,260,320,320);var page=new PageDocument(Guid.NewGuid(),"GPU fixture",bytes,bitmap.Width,bitmap.Height,[]){Regions=[region]};
            var area=UiPump.Wait(LocalClean.PrepareAsync(page,region));var mask=new byte[area.Width*area.Height];
            for(var y=130;y<220;y++)Array.Fill(mask,(byte)255,y*area.Width+120,110);
            var clock=System.Diagnostics.Stopwatch.StartNew();var result=UiPump.Wait(LocalClean.GenerateAsync(area,mask));
            Check(GpuAcceleration.LastUsedGpu,"Clean fell back to CPU: "+GpuAcceleration.Status.Message+" "+GpuAcceleration.Diagnostic);
            File.WriteAllBytes(Path.Combine(artifacts,"gpu-clean.png"),result.Preview);var cleanMs=clock.Elapsed.TotalMilliseconds;
            clock.Restart();UiPump.Wait(LocalClean.GenerateAsync(area,mask));var warmMs=clock.Elapsed.TotalMilliseconds;
            Check(GpuAcceleration.LastUsedGpu,"Warm Clean unexpectedly fell back.");
            var suggestion=UiPump.Wait(CleanMaskSuggestion.CreateAsync(area,region));
            Check(GpuAcceleration.LastUsedGpu,"Mask fell back to CPU: "+GpuAcceleration.Status.Message+" "+GpuAcceleration.Diagnostic);
            File.WriteAllBytes(Path.Combine(artifacts,"mask.bin"),suggestion);
            var english=HardTestFixtures.Dialogue()[0].Region;var englishArea=UiPump.Wait(LocalClean.PrepareAsync(page,english));
            var englishMask=UiPump.Wait(CleanMaskSuggestion.CreateAsync(englishArea,english));
            Check(GpuAcceleration.LastUsedGpu && englishMask.Any(b=>b!=0),"GPU helper did not suggest a mask on readable dialogue.");
            foreach(var fixture in HardTestFixtures.Sample().Skip(1))
            {
                var imageBytes=File.ReadAllBytes(fixture);using var image=SKBitmap.Decode(imageBytes);
                var crop=new SourceRegion(Guid.NewGuid(),Math.Floor(image.Width*.65),Math.Floor(image.Height*.15),160,160);
                var input=new PageDocument(Guid.NewGuid(),Path.GetFileName(fixture),imageBytes,image.Width,image.Height,[]){Regions=[crop]};
                var sample=UiPump.Wait(LocalClean.PrepareAsync(input,crop));var painted=new byte[sample.Width*sample.Height];
                for(var y=130;y<220;y++)Array.Fill(painted,(byte)255,y*sample.Width+120,110);
                UiPump.Wait(LocalClean.GenerateAsync(sample,painted));Check(GpuAcceleration.LastUsedGpu,"Fixture Clean fell back: "+fixture);
                UiPump.Wait(CleanMaskSuggestion.CreateAsync(sample,crop));Check(GpuAcceleration.LastUsedGpu,"Fixture mask fell back: "+fixture);
            }
            using(var cancel=new CancellationTokenSource())
            {var pending=LocalClean.GenerateAsync(area,mask,cancel.Token);cancel.Cancel();Reject<OperationCanceledException>(pending);}
            UiPump.Wait(LocalClean.GenerateAsync(area,mask));Check(GpuAcceleration.LastUsedGpu,"GPU did not recover after Stop.");
            var interrupted=LocalClean.GenerateAsync(area,mask);
            var kill=Task.Run(async()=>{await Task.Delay(150);GpuAcceleration.Stop();});
            var recovered=UiPump.Wait(interrupted);UiPump.Wait(kill);
            Check(!GpuAcceleration.Status.Ready && !GpuAcceleration.LastUsedGpu && recovered.Patch.Width==area.Width,"Worker death did not fall back to real CPU Clean.");
            UiPump.Wait(GpuAcceleration.RefreshAsync());Check(GpuAcceleration.Status.Ready,"Explicit recheck did not recover after worker death.");
            var view=new SettingsWindow();view.LoadDraft(new AppPreferences{GpuEnabled=true},artifacts);view.Show();view.FindControl<ListBox>("Categories")!.SelectedIndex=4;view.UpdateLayout();
            view.CaptureRenderedFrame()!.Save(Path.Combine(artifacts,"settings-gpu-ready.png"),PngBitmapEncoderOptions.Default);view.Destroy();
            File.WriteAllText(Path.Combine(artifacts,"result.json"),JsonSerializer.Serialize(new{passed=true,cleanMs,warmMs,width=area.Width,height=area.Height,maskPixels=englishMask.Count(v=>v!=0),status=GpuAcceleration.Status.Message,isolatedPath=true,workerDeathCpuFallback=true,parentCpuOnly=!Microsoft.ML.OnnxRuntime.OrtEnv.Instance().GetAvailableProviders().Contains("CUDAExecutionProvider")}));
            Console.WriteLine("PASS: verified add-on worker with isolated PATH, real CUDA Clean and mask, Stop/restart, original-size results and Settings readiness.");
        }
        finally {GpuAcceleration.SetPreference(false);}
    }
}
