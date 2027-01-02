using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop.Persistence;

public sealed partial class WorkflowCache : IDisposable
{
    private readonly string _root;
    private readonly string _directory;
    private readonly SemaphoreSlim _write = new(1, 1);
    private long _blobBytes = -1;
    public const long MaximumBytes = 1024L * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { IgnoreReadOnlyProperties = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectNullableAnnotations = true, MaxDepth = 64 };
    public WorkflowCache(string root, string projectPath)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(projectPath).ToUpperInvariant())));
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        _directory = Path.Combine(_root, key);
    }
    public async Task<string> PutAsync(byte[] bytes, CancellationToken token = default)
    {
        if (bytes.Length > 16 * 1024 * 1024) throw new InvalidDataException("ร่างงานอัตโนมัติใหญ่เกิน 16 MiB ต่อชิ้น");
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        await _write.WaitAsync(token).ConfigureAwait(false);
        try
        {
            EnsureSession();
            var path = Path.Combine(_directory, hash + ".blob");
            if (!File.Exists(path))
            {
                if (_blobBytes < 0) _blobBytes = Directory.EnumerateFiles(_directory, "*.blob").Sum(p => new FileInfo(p).Length);
                if (_blobBytes + bytes.Length > MaximumBytes) throw new InvalidDataException("พื้นที่ร่างงานอัตโนมัติครบ 1 GiB · บันทึก/รับงานก่อนเริ่มชุดใหม่");
                await AtomicFile.WriteAsync(path, (stream, ct) => stream.WriteAsync(bytes, ct).AsTask(), token).ConfigureAwait(false);
                _blobBytes += bytes.Length;
            }
        }
        finally { _write.Release(); }
        return hash;
    }
    public byte[] Read(string hash)
    {
        if (hash.Length != 64 || !hash.All(Uri.IsHexDigit)) throw new InvalidDataException("ข้อมูลร่างงานอัตโนมัติไม่ถูกต้อง");
        var path = Path.Combine(_directory, hash + ".blob");
        if (!File.Exists(path) || new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("ไม่พบร่างงานอัตโนมัติหรือร่างใหญ่เกินกำหนด");
        var bytes = File.ReadAllBytes(path);
        if (Convert.ToHexString(SHA256.HashData(bytes)) != hash) throw new InvalidDataException("ร่างงานอัตโนมัติเสียหาย · งานในโปรเจกต์ยังอยู่");
        return bytes;
    }
    public Task<string> SavePayloadAsync(WorkflowPayload payload, CancellationToken token = default) => PutAsync(JsonSerializer.SerializeToUtf8Bytes(payload, Json), token);
    private static void CheckData(bool valid, string message) { if (!valid) throw new InvalidDataException(message); }

    public WorkflowPayload ReadPayload(string hash)
    {
        var value = JsonSerializer.Deserialize<WorkflowPayload>(Read(hash), Json) ?? throw new InvalidDataException("อ่านร่างงานอัตโนมัติไม่ได้");
        CheckData(value.Boxes.Length <= 256 && value.Regions.Length == value.Boxes.Length && value.Included.Length == value.Boxes.Length &&
            value.Boxes.All(b => b is not null) && value.Regions.All(r => r is not null) && value.Readings.Length <= 4096 &&
            value.Readings.All(r => r is not null && r.Target is not null && r.Text.Length <= 20000 && r.Status is "readable" or "unclear" or "empty" && r.Language.Length <= 64 && ValidHash(r.PreviewHash)) &&
            value.Readings.All(r => r.Columns is null || (r.Columns is { Original.Length: <= 20000, Alternative.Length: > 0 and <= 20000 } &&
                (r.Columns.Retry || r.Columns.Original.Length > 0))) &&
            value.Readings.Select(r => r.Target.RegionId).Distinct().Count() == value.Readings.Length &&
            value.Clean.Length <= 128 && value.Clean.All(c => c is not null && c.Region is not null && c.Width is >= 1 and <= 1024 && c.Height is >= 1 and <= 1024 &&
                ValidHash(c.ImageHash) && ValidHash(c.MaskHash) && ValidHash(c.PatchHash) && ValidHash(c.PreviewHash)) &&
            value.NextChunk is >= 0 and <= 4096 && value.FitTargets.Length <= 4096 && value.FontSizes.Count <= 4096 &&
            value.BalloonLayouts is not null && value.BalloonLayouts.Count <= 4096 &&
            (value.BalloonLayouts.Count == 0 || (value.FitGeometryStamp is { Length: 64 } geometry && ValidHash(geometry))) &&
            value.BalloonLayouts.All(p => p.Key != Guid.Empty && p.Value is not null &&
                p.Value.Frame is { } bounds && bounds.X >= 0 && bounds.Y >= 0 && bounds.Width >= 1 && bounds.Height >= 1 &&
                double.IsFinite(bounds.X + bounds.Width + bounds.Y + bounds.Height) &&
                p.Value.FontSize is >= 12 and <= 999 && p.Value.Wrap?.Valid() != false &&
                (p.Value.WrappedText is null || p.Value.WrappedText.Length is > 0 and <= 512)) &&
            value.LetteringAppearances.Count <= 1000 && value.LetteringAppearances.All(p => p.Key != Guid.Empty && p.Value is not null &&
                (p.Value.AutomaticSize is not { } size || (p.Value.Frame is not null && double.IsFinite(size) && size is >= 12 and <= 999)) &&
                (p.Value.Wrap is not { } wrap || (p.Value.AutomaticSize is not null && wrap.Valid())) &&
                (p.Value.WrappedText is not { } wrappedText || (p.Value.AutomaticSize is not null && wrappedText.Length is > 0 and <= 512)) &&
                (p.Value.Frame is not { } f || (p.Value.GeometryStamp is { Length: 64 } stamp && ValidHash(stamp) &&
                    double.IsFinite(f.X + f.Width) && double.IsFinite(f.Y + f.Height) &&
                    f.X >= 0 && f.Y >= 0 && f.Width >= 1 && f.Height >= 1)) &&
                double.IsFinite(p.Value.OutlineWidth) && p.Value.OutlineWidth is >= 0 and <= 4) &&
            value.MissingCandidates.Length <= 64 && value.MissingCandidates.All(c => c is not null) && value.Unlocated.Length <= 32 && value.Unlocated.All(t => t is not null && t.Length <= 1000),
            "โครงสร้างร่างงานอัตโนมัติไม่ถูกต้อง");
        if (value.Readings.Any(r => r.Status == "unclear"))
            value = value with { Readings = value.Readings.Select(r => r.Status != "unclear" ? r :
                r with { Status = string.IsNullOrWhiteSpace(r.Text) ? "empty" : "readable" }).ToArray() };
        return value;
    }
    internal bool SameDirectory(WorkflowCache other) => string.Equals(_directory, other._directory, StringComparison.OrdinalIgnoreCase);

    public async Task CopyToAsync(WorkflowCache destination, CancellationToken token = default)
    {
        if (SameDirectory(destination) || !Directory.Exists(_directory)) return;
        foreach (var path in Directory.EnumerateFiles(_directory, "*.blob"))
        {
            token.ThrowIfCancellationRequested();
            var hash = Path.GetFileNameWithoutExtension(path);
            await destination.PutAsync(await Task.Run(() => Read(hash), token), token).ConfigureAwait(false);
        }
    }
    public async Task SaveAsync(WorkflowRun run, CancellationToken token = default)
    {
        // Capture before awaiting: a later UI edit cannot race an earlier serialized save.
        var bytes = JsonSerializer.SerializeToUtf8Bytes(run, Json);
        await _write.WaitAsync(token).ConfigureAwait(false);
        try { EnsureSession(); await AtomicFile.WriteAsync(Path.Combine(_directory, "run.json"), (s, ct) => s.WriteAsync(bytes, ct).AsTask(), token).ConfigureAwait(false); }
        finally { _write.Release(); }
    }
    public WorkflowRun? Load()
    {
        var path = Path.Combine(_directory, "run.json");
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new InvalidDataException("ข้อมูลงานใหญ่เกินกำหนด");
        var run = JsonSerializer.Deserialize<WorkflowRun>(File.ReadAllBytes(path), Json) ?? throw new InvalidDataException("อ่านข้อมูลงานไม่ได้");
        if (run.Version != 1 || run.Id == Guid.Empty || run.ProcessingTime < TimeSpan.Zero || run.ProcessingTime > TimeSpan.FromDays(36500) ||
            run.Pages.Length is < 1 or > 1000 || run.Pages.Distinct().Count() != run.Pages.Length ||
            run.Jobs.Count > 5000 || run.Jobs.Any(j => !run.Pages.Contains(j.PageId) || !Enum.IsDefined(j.Step) || !Enum.IsDefined(j.State) ||
                j.Timing is null || !j.Timing.IsValid()) ||
            run.CompletedPages.Count > 1000 || run.CompletedPages.Contains(Guid.Empty) ||
            run.Notes.Count > 100000 || run.Notes.Any(n => n.Id == Guid.Empty || (!run.Pages.Contains(n.PageId) && !run.CompletedPages.Contains(n.PageId)) || n.RegionId == Guid.Empty ||
                n.CleanStamp is { } stamp && (n.Step != WorkflowStep.Clean || n.RegionId is null || stamp.Length != 64 || !ValidHash(stamp)) ||
                !Enum.IsDefined(n.Step) || n.Message.Length > 20000 || n.Candidate.Length > 20000 ||
                n.Target is { } target && (target.PageId != n.PageId || target.RegionId != n.RegionId)))
            throw new InvalidDataException("โครงสร้างข้อมูลงานไม่ถูกต้อง");
        run.Settings.Validate(); run.Recipe.Validate(requireWork: true);
        if (run.SingleStep && (!run.InWorkspace || Enum.GetValues<WorkflowStep>().Count(s => run.Recipe.Policy(s) == StepPolicy.Automatic) != 1 ||
            Enum.GetValues<WorkflowStep>().Any(s => run.Recipe.Policy(s) == StepPolicy.Review)))
            throw new InvalidDataException("ขั้นตอนของงานเดี่ยวไม่ถูกต้อง");
        if (run.CredentialProfileId is { } profileId && profileId != Settings.GoogleApiProfile.Development.Id &&
            !run.Settings.GoogleProfiles.Any(p => p.Id == profileId))
            throw new InvalidDataException("โปรไฟล์ API ของรอบนี้ไม่ถูกต้อง");
        var expected = WorkflowRun.Create(Guid.Empty, run.Pages, run.Settings, run.Recipe).Jobs;
        if (run.Pages.Any(p => p == Guid.Empty) || run.Jobs.Count != expected.Count ||
            run.Jobs.Where((j, i) => j.PageId != expected[i].PageId || j.Step != expected[i].Step ||
                j.Error.Length > 20000 || !ValidHash(j.DraftHash) || !ValidHash(j.InputStamp) || !ValidHash(j.OutputStamp) || !ValidHash(j.ArtworkStamp)).Any() ||
            run.NewLetteringStamps is null || run.NewLetteringStamps.Any(p => p.Key == Guid.Empty ||
                p.Value is not { Length: 64 } || !ValidHash(p.Value) || !run.UpdatedTexts.Contains(p.Key)) ||
            run.Artwork.Count != run.Pages.Length || !run.InvalidPages.IsSubsetOf(run.Pages) || run.Pages.Any(p => !run.Artwork.TryGetValue(p, out var h) || h.Length != 64 || !ValidHash(h)))
            throw new InvalidDataException("ลำดับงานหรือรหัสร่างไม่ถูกต้อง");
        run.Notes.RemoveAll(n => n.Step == WorkflowStep.Read &&
            n.Message.StartsWith("อ่านไม่มั่นใจ · ตรวจต้นฉบับ", StringComparison.Ordinal));
        foreach (var job in run.Jobs.Where(j => j.State == WorkflowJobState.Running)) job.State = WorkflowJobState.Waiting;
        run.Stopped = true;
        return run;
    }
    private static bool ValidHash(string value) => value.Length == 0 || value.Length == 64 && value.All(Uri.IsHexDigit);
}
