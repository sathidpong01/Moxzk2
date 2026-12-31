using System.Diagnostics;
using System.Reflection;
using System.Text;

namespace Moxzk.Desktop;

internal static class CrashLog
{
    private static readonly object Sync = new();
    internal static void Register()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Write(args.ExceptionObject as Exception, "UnhandledException");
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Write(args.Exception, "UnobservedTaskException");
            args.SetObserved();
        };
    }

    // Never serialize Message, Data, source paths or argument values. They can contain arbitrary credentials.
    internal static void Write(Exception? error, string kind, string? directory = null)
    {
        try
        {
            lock (Sync)
            {
                directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Moxzk", "Avalonia", "logs");
                Directory.CreateDirectory(directory);
                var now = DateTime.UtcNow;
                var version = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
                var text = new StringBuilder().AppendLine($"UTC {now:O}").AppendLine($"Moxzk {version} · {kind}");
                for (var depth = 0; error is not null && depth < 8; depth++, error = error.InnerException)
                {
                    text.AppendLine(error.GetType().FullName).AppendLine("Message [REDACTED]");
                    foreach (var frame in new StackTrace(error, false).GetFrames().Take(128))
                    {
                        var method = frame.GetMethod();
                        text.AppendLine($"   at {method?.DeclaringType?.FullName}.{method?.Name} +{frame.GetILOffset()}");
                    }
                }
                var path = Path.Combine(directory, $"crash-{now:yyyyMMdd-HHmmss-fffffff}-{Guid.NewGuid():N}.log");
                File.WriteAllText(path, text.ToString());
                foreach (var old in Directory.GetFiles(directory, "crash-*.log")
                    .OrderByDescending(File.GetLastWriteTimeUtc).ThenByDescending(Path.GetFileName).Skip(10))
                {
                    try { File.Delete(old); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        catch (Exception) { /* Logging must never mask the original failure. */ }
    }
}
