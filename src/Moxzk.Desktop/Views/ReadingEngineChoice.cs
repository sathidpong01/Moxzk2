using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop.Views;

internal sealed record ReadingEngineChoice(ReadingEngine Engine, string Label)
{
    internal static IReadOnlyList<ReadingEngineChoice> All { get; } =
    [
        new(ReadingEngine.Local, "Auto · ตรวจภาษาอัตโนมัติ"),
        new(ReadingEngine.Japanese, "ญี่ปุ่น"),
        new(ReadingEngine.Chinese, "จีน"),
        new(ReadingEngine.English, "อังกฤษ"),
        new(ReadingEngine.OneOcr, "Windows OneOCR"),
        new(ReadingEngine.Google, "Google · อ่านภาพ")
    ];

    internal static ReadingEngineChoice For(ReadingEngine engine) => All.First(choice => choice.Engine == engine);
    public override string ToString() => Label;
}
