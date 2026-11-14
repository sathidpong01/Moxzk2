using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Smoke;

internal sealed class ProcessingFixture : Control
{
    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.White, new Rect(0, 0, 900, 1200));
        var lines = new[] { "ARE YOU AWAKE?", "I AM AWAKE NOW.", "STAY AWAKE ROBIN!", "ARE YOU STILL AWAKE?" };
        for (var i = 0; i < lines.Length; i++)
        {
            var y = 90 + i * 270;
            context.DrawEllipse(Brushes.White, new Pen(Brushes.Black, 3), new Rect(80, y, 740, 210));
            var text = new FormattedText(lines[i], CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 38, Brushes.Black);
            context.DrawText(text, new Point((900 - text.Width) / 2, y + 80));
        }
    }

    public static void Prepare(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "processing.png");
        var fixture = new ProcessingFixture { Width = 900, Height = 1200 };
        fixture.Measure(new(900, 1200)); fixture.Arrange(new(0, 0, 900, 1200));
        using (var image = new RenderTargetBitmap(new PixelSize(900, 1200))) { image.Render(fixture); image.Save(path, PngBitmapEncoderOptions.Default); }
        UiPump.Wait(LocalDetection.EnsureModelAsync(CancellationToken.None));
        using var stream = File.OpenRead(path); using var page = UiPump.Wait(ImageImport.ReadAsync("processing.png", stream));
        var boxes = UiPump.Wait(LocalDetection.DetectAsync(page.Document));
        if (boxes.Length < 3) throw new InvalidOperationException("The generated processing fixture must contain several detected dialogue crops.");
        Console.WriteLine($"PASS: generated public processing fixture and verified {boxes.Length} local detector candidates.");
    }
}
