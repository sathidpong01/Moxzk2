using System.Reflection;
using System.Security.Cryptography;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Processing.Gpu;

internal enum ModelKind { Detect, Lama, AutoOcr, Nvidia }
internal enum ModelHealth { Ready, Missing, Partial, Damaged }
internal sealed record ModelStatus(ModelKind Kind, ModelHealth Health, long Bytes, int Verified, int Files);
internal sealed record ModelRequest(ModelKind? Model, bool FromFile);

internal static class ModelWork
{
    private const long LamaBytes = 206291843;
    private static readonly Type Ocr = DesktopType("Moxzk.Desktop.Ocr.AutoOcrModels");
    private static readonly Type Gpu = DesktopType("Moxzk.Desktop.Processing.Gpu.GpuAddon");
    private static readonly HttpClient Download = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(20) })
        { Timeout = TimeSpan.FromMinutes(15) };

    public static async Task<ModelStatus[]> RunAsync(bool install, ModelRequest request, string artwork, CancellationToken token)
    {
        if (!install)
        {
            if (request.Model is not null || request.FromFile) throw InvalidRequest();
            var statuses = new List<ModelStatus>();
            foreach (var model in Enum.GetValues<ModelKind>())
                statuses.Add(await InspectAsync(model, token));
            return statuses.ToArray();
        }

        if (request.Model is not { } kind || !Enum.IsDefined(kind) ||
            request.FromFile && kind is not (ModelKind.Detect or ModelKind.Lama))
            throw InvalidRequest();

        if (request.FromFile)
        {
            await using var input = File.OpenRead(artwork);
            await InstallOnnxAsync(kind, input, token);
        }
        else
        {
            var current = await InspectAsync(kind, token);
            if (current.Health == ModelHealth.Ready) return [current];
            switch (kind)
            {
                case ModelKind.Detect:
                case ModelKind.Lama:
                    using (var response = await Download.GetAsync(kind == ModelKind.Detect ? LocalDetection.ModelUrl :
                        LocalClean.ModelUrl, HttpCompletionOption.ResponseHeadersRead, token))
                    {
                        response.EnsureSuccessStatusCode();
                        await using var input = await response.Content.ReadAsStreamAsync(token);
                        await InstallOnnxAsync(kind, input, token);
                    }
                    break;
                case ModelKind.AutoOcr:
                    await Call<Task>(Ocr, "EnsureAllAsync", null, token);
                    break;
                case ModelKind.Nvidia:
                    var hardware = DesktopType("Moxzk.Desktop.Processing.Gpu.GpuHardware");
                    if (await Call<Task<GpuAdapter?>>(hardware, "FindAsync", token) is null)
                        throw new CleanException("ต้องมี NVIDIA ที่รองรับและไดรเวอร์รุ่นใหม่ · ใช้ CPU ต่อได้");
                    CleanGpu.Invalidate();
                    await Call<Task>(Gpu, "InstallAsync", null, token, null, null, null);
                    break;
            }
        }
        var result = await InspectAsync(kind, token);
        if (result.Health != ModelHealth.Ready)
            throw new CleanException("ตรวจชุดโมเดลหลังติดตั้งไม่ผ่าน · ตรวจไฟล์และลองอีกครั้ง");
        return [result];
    }

    private static Task InstallOnnxAsync(ModelKind kind, Stream input, CancellationToken token) =>
        kind == ModelKind.Detect ? LocalDetection.InstallModelAsync(input, token) : LocalClean.InstallModelAsync(input, null, token);

    private static async Task<ModelStatus> InspectAsync(ModelKind kind, CancellationToken token)
    {
        if (kind == ModelKind.Nvidia)
        {
            var bytes = (long)Gpu.GetProperty("DownloadBytes")!.GetValue(null)!;
            var directory = (string)Gpu.GetProperty("InstalledPath")!.GetValue(null)!;
            var ready = await Call<Task<bool>>(Gpu, "VerifyAsync", null, token);
            var health = ready ? ModelHealth.Ready : Directory.Exists(directory) ? ModelHealth.Damaged : ModelHealth.Missing;
            return new(kind, health, bytes, ready ? 1 : 0, 1);
        }

        var files = kind switch
        {
            ModelKind.Detect => [new ModelFile(LocalDetection.ModelPath, LocalDetection.ModelSize, LocalDetection.ModelHash)],
            ModelKind.Lama => [new ModelFile(LocalClean.ModelPath, LamaBytes, LocalClean.ModelHash)],
            _ => OcrFiles()
        };
        var verified = 0;
        var damaged = false;
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            if (!File.Exists(file.Path)) continue;
            await using var stream = File.OpenRead(file.Path);
            if (stream.Length == file.Bytes &&
                Convert.ToHexString(await SHA256.HashDataAsync(stream, token)).Equals(file.Hash, StringComparison.OrdinalIgnoreCase))
                verified++;
            else
                damaged = true;
        }
        return new(kind, damaged ? ModelHealth.Damaged : verified == files.Length ? ModelHealth.Ready :
            verified == 0 ? ModelHealth.Missing : ModelHealth.Partial, files.Sum(file => file.Bytes), verified, files.Length);
    }

    private static ModelFile[] OcrFiles()
    {
        var directory = (string)Ocr.GetProperty("DirectoryPath")!.GetValue(null)!;
        var assets = (Array)Ocr.GetField("Assets", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        return assets.Cast<object>().Select(asset =>
        {
            var type = asset.GetType();
            var filename = (string)type.GetProperty("File")!.GetValue(asset)!;
            return new ModelFile(Path.Combine(directory, filename), (long)type.GetProperty("Size")!.GetValue(asset)!,
                (string)type.GetProperty("Hash")!.GetValue(asset)!);
        }).ToArray();
    }

    private static CleanException InvalidRequest() => new("คำขอตรวจหรือติดตั้งโมเดลไม่ถูกต้อง");
    private static Type DesktopType(string name) => typeof(LocalClean).Assembly.GetType(name, throwOnError: true)!;
    private static T Call<T>(Type type, string method, params object?[] args) =>
        (T)type.GetMethod(method, BindingFlags.Static | BindingFlags.Public)!.Invoke(null, args)!;
    private sealed record ModelFile(string Path, long Bytes, string Hash);
}
