using Avalonia;

namespace Moxzk.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        CrashLog.Register();
        if (args is ["--gpu-worker", var runtime])
        { Environment.ExitCode = Processing.Gpu.GpuWorker.RunAsync(runtime).GetAwaiter().GetResult(); return; }
        if (args is ["--oneocr-worker", var oneOcrDirectory])
        { Environment.ExitCode = Ocr.OneOcr.RunWorkerAsync(oneOcrDirectory).GetAwaiter().GetResult(); return; }
        try
        {
            AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .LogToTrace()
                .StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            Processing.Gpu.GpuAcceleration.Stop();
            Ocr.LocalOcr.ReleaseResources();
            Detection.LocalDetection.ReleaseResources();
            Cleaning.LocalClean.ReleaseResources();
            Cleaning.CleanMaskSuggestion.ReleaseResources();
            Imaging.SkiaBuffers.ReleaseResources();
        }
    }
}
