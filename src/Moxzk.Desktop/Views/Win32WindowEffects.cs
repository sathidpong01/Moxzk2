using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Avalonia.Controls;
using Avalonia.Media;

namespace Moxzk.Desktop.Views;

internal static class Win32WindowEffects
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRound = 2;

    internal static readonly IBrush MicaShellBrush = new SolidColorBrush(Color.Parse("#CC1C1D21")).ToImmutable();

    internal static void Apply(Window window, Action<bool>? transparencyChanged = null)
    {
        if (!OperatingSystem.IsWindows()) return;
        window.TransparencyLevelHint =
        [
            WindowTransparencyLevel.Mica,
            WindowTransparencyLevel.AcrylicBlur,
            WindowTransparencyLevel.None
        ];
        window.Opened += (_, _) =>
        {
            if (OperatingSystem.IsWindows()) ApplyNativeAttributes(window);
        };
        if (transparencyChanged is not null)
        {
            void Update() => transparencyChanged(IsTranslucent(window));
            window.PropertyChanged += (_, change) =>
            {
                if (change.Property == TopLevel.ActualTransparencyLevelProperty) Update();
            };
            window.Opened += (_, _) => Update();
        }
    }

    internal static bool IsTranslucent(Window window) =>
        window.ActualTransparencyLevel == WindowTransparencyLevel.Mica ||
        window.ActualTransparencyLevel == WindowTransparencyLevel.AcrylicBlur;

    [SupportedOSPlatform("windows")]
    private static void ApplyNativeAttributes(Window window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        if (window.TryGetPlatformHandle() is not { HandleDescriptor: "HWND", Handle: var hwnd } || hwnd == 0) return;
        var dark = 1;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        var round = DwmwcpRound;
        _ = DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref round, sizeof(int));
    }

    [SupportedOSPlatform("windows")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("dwmapi.dll", PreserveSig = true)]
    private static extern int DwmSetWindowAttribute(nint hwnd, int dwAttribute, ref int pvAttribute, int cbAttribute);
}
