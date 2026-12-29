using System.Diagnostics;
using System.Text.Json.Serialization;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Imaging;
using System.Runtime.CompilerServices;

namespace Moxzk.Desktop.Processing;

public enum WorkflowJobState { Waiting, Running, Review, Applied, Skipped, Failed }
public sealed record WorkflowNote(Guid Id, Guid PageId, Guid? RegionId, WorkflowStep Step, string Message,
    bool Reviewed = false, string Candidate = "", OcrTarget? Target = null, string? CleanStamp = null);
public sealed class WorkflowJob
{
    public Guid PageId { get; init; }
    public WorkflowStep Step { get; init; }
    public WorkflowJobState State { get; set; }
    public string Error { get; set; } = "";
    public string InputStamp { get; set; } = "";
    public string ArtworkStamp { get; set; } = "";
    public string OutputStamp { get; set; } = "";
    public string DraftHash { get; set; } = "";
    public bool WorkspaceReview { get; set; }
    public WorkflowJobTiming Timing { get; init; } = new();
    [JsonIgnore] public WorkflowPayload? Draft { get; set; }
}

public sealed class WorkflowJobTiming
{
    public TimeSpan Elapsed { get; set; }
    public TimeSpan Google { get; set; }
    public TimeSpan Crop { get; set; }
    public TimeSpan Mask { get; set; }
    public TimeSpan Clean { get; set; }
    public int FlatFills { get; set; }
    public int GpuCleans { get; set; }
    public int CpuCleans { get; set; }
    public int GpuFallbacks { get; set; }

    internal bool IsValid() => Valid(Elapsed) && Valid(Google) && Valid(Crop) && Valid(Mask) && Valid(Clean) &&
        FlatFills is >= 0 and <= 1_000_000 && GpuCleans is >= 0 and <= 1_000_000 &&
        CpuCleans is >= 0 and <= 1_000_000 && GpuFallbacks >= 0 && GpuFallbacks <= CpuCleans;
    private static bool Valid(TimeSpan value) => value >= TimeSpan.Zero && value <= TimeSpan.FromDays(365);
}

public sealed record OcrColumnChoice(string Original, string Alternative, bool Retry = false);
public sealed record WorkflowReadDraft(OcrTarget Target, string Text, string Status, string Language, string PreviewHash,
    bool Applied = false, bool Skipped = false, bool Edited = false)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OcrColumnChoice? Columns { get; init; }
}
public sealed record WorkflowCleanDraft(SourceRegion Region, int X, int Y, int Width, int Height,
    string ImageHash, string MaskHash, string PatchHash, string PreviewHash, Guid PatchId, bool Included = true, bool Residue = false, bool ReviewOutline = false);
public sealed record WorkflowPayload
{
    public bool Complete { get; init; } = true;
    public DetectedRegion[] Boxes { get; init; } = [];
    public SourceRegion[] Regions { get; init; } = [];
    public bool[] Included { get; init; } = [];
    public WorkflowReadDraft[] Readings { get; init; } = [];
    public PageTranslationTarget? TranslationTarget { get; init; }
    public PageTranslationReply? Translation { get; init; }
    public Dictionary<Guid, LetteringAppearance> LetteringAppearances { get; init; } = [];
    public TranslationReference? Reference { get; init; }
    public int NextChunk { get; init; }
    public bool MemoryComplete { get; init; } = true;
    public WorkflowCleanDraft[] Clean { get; init; } = [];
    internal Dictionary<Guid, int> VerticalShifts { get; init; } = [];
    internal PageDocument? FitPage { get; init; }
    public Dictionary<Guid, BalloonPlacement> BalloonLayouts { get; init; } = [];
    public string? FitGeometryStamp { get; init; }
    public bool TranslationEdited { get; init; }
    public TextObject[] FitTargets { get; init; } = [];
    public Dictionary<Guid, double> FontSizes { get; init; } = [];
    public SourceRegion[] MissingCandidates { get; init; } = [];
    public string[] Unlocated { get; init; } = [];
}

public sealed class WorkflowRun
{
    // Persisted in workflow drafts and used by RetryFailed. Localize at display time.
    public const string NoInputError = "ไม่มี input หรืองานพร้อมแล้ว / Nothing to process";
    public int Version { get; init; } = 1;
    public Guid Id { get; init; } = Guid.NewGuid();
    [JsonIgnore] public Guid DocumentId { get; set; }
    public Guid[] Pages { get; init; } = [];
    public Dictionary<Guid, string> Artwork { get; init; } = [];
    public AppPreferences Settings { get; init; } = new();
    public Guid? CredentialProfileId { get; init; }
    public WorkflowRecipe Recipe { get; init; } = new();
    public List<WorkflowJob> Jobs { get; init; } = [];
    public List<WorkflowNote> Notes { get; init; } = [];
    public void Note(Guid pageId, Guid? regionId, WorkflowStep step, string message, string candidate = "", OcrTarget? target = null)
    {
        if (!Notes.Any(n => n.PageId == pageId && n.RegionId == regionId && n.Step == step && n.Message == message))
            Notes.Add(new(Guid.NewGuid(), pageId, regionId, step, message, Candidate: candidate, Target: target));
    }
    internal void UpdateResidue(PageDocument page, SourceRegion region, bool remains, bool outline = false)
    {
        bool Same(WorkflowNote n) => n.PageId == page.Id && n.RegionId == region.Id && n.Step == WorkflowStep.Clean;
        var stamp = remains || outline ? CleanRevision(page, region) : null;
        Notes.RemoveAll(n => Same(n) && (n.CleanStamp != stamp && n.CleanStamp != null ||
            n.Message is CleanResidue.Empty or CleanResidue.Protected || remains && n.Message == FreeTextOutline.CheckMessage));
        if (stamp != null && !Notes.Any(n => Same(n) && n.CleanStamp == stamp))
            Notes.Add(new(Guid.NewGuid(), page.Id, region.Id, WorkflowStep.Clean,
                remains ? CleanResidue.Message : FreeTextOutline.CheckMessage, CleanStamp: stamp));
    }

    // Restore replaces the immutable patch bytes while preserving its ID.
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<CleanPatch, string> PatchHashes = new();
    internal static string CleanRevision(PageDocument page, SourceRegion r) => PageTranslation.Hash(new
    {
        r.X, r.Y, r.Width, r.Height,
        Layers = page.Patches.Where(p => p.X < r.X + r.Width && p.X + p.Width > r.X &&
                p.Y < r.Y + r.Height && p.Y + p.Height > r.Y)
            .Select(p => new { p.Id, p.X, p.Y, p.Width, p.Height,
                Digest = PatchHashes.GetValue(p, static patch =>
                    Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(patch.Image.Span))) })
    });

    public Dictionary<Guid, string> NewLetteringStamps { get; init; } = [];
    public HashSet<Guid> UpdatedTexts { get; init; } = [];
    public HashSet<Guid> CompletedPages { get; init; } = [];
    public HashSet<Guid> InvalidPages { get; init; } = [];
    public bool Stopped { get; set; }
    public bool Ended { get; set; }
    public bool ReplaceTranslations { get; init; }
    public bool CompareSource { get; init; }
    public bool InWorkspace { get; init; }
    public bool MissingCleanOnly { get; init; }
    public bool SingleStep { get; init; }
    public bool McpStep { get; init; }
    public TimeSpan? ProcessingTime { get; set; }
    public StoryContext? Guidance { get; set; }
    public bool Complete => Jobs.All(j => !j.WorkspaceReview && j.State is WorkflowJobState.Applied or WorkflowJobState.Skipped);

    // Readiness is refreshed on every workspace update. Layout once per immutable page.
    private static readonly ConditionalWeakTable<PageDocument, OverflowCheck> OverflowChecks = new();
    private sealed record OverflowCheck(bool Blocked);

    internal HashSet<Guid> ReadyPageIds(IEnumerable<PageDocument> pages)
    {
        var jobsByPage = Jobs.ToLookup(job => job.PageId);
        var unread = Notes.Where(n => !n.Reviewed && n.Step == WorkflowStep.Read && n.RegionId.HasValue && n.Candidate.Length == 0)
            .ToLookup(n => n.PageId, n => n.RegionId!.Value);
        var ready = new HashSet<Guid>();
        foreach (var page in pages)
        {
            if (InvalidPages.Contains(page.Id)) continue;
            if (!SingleStep && jobsByPage.Contains(page.Id))
            {
                if (Recipe.Translate == StepPolicy.Skip || jobsByPage[page.Id].Any(job => !CanExportStep(job))) continue;
            }
            else if (!CompletedPages.Contains(page.Id)) continue;

            if (PageTranslation.Frames(Guid.Empty, page).Any(frame => frame.Translate)) continue;
            if (!page.Texts.Any(text => !string.IsNullOrWhiteSpace(text.Text)) &&
                page.Regions.Any(region => region.Kind != TextRegionKind.BackgroundText &&
                    string.IsNullOrWhiteSpace(region.Source) && unread[page.Id].Contains(region.Id))) continue;
            if (OverflowChecks.GetValue(page, static p => new(p.Texts.Any(t => TextFitting.Overflows(p, t)))).Blocked) continue;
            ready.Add(page.Id);
        }
        return ready;
    }

    internal bool CanExportStep(WorkflowJob job) => !job.WorkspaceReview &&
        (job.State == WorkflowJobState.Applied || job.State == WorkflowJobState.Skipped &&
            (job.Error is ("" or NoInputError or "เจ้าของไม่ใช้ผล") ||
                Notes.Any(n => n.PageId == job.PageId && n.Step == job.Step && n.Message == job.Error && n.Reviewed)));

    public static WorkflowRun Create(Guid documentId, Guid[] pages, AppPreferences settings, WorkflowRecipe recipe,
        bool replace = false, bool compare = false, bool inWorkspace = false, Guid? credentialProfileId = null, bool singleStep = false, bool mcpStep = false, bool missingCleanOnly = false)
    {
        recipe.Validate(requireWork: true); settings.Validate();
        if (pages.Length is < 1 or > 1000 || pages.Any(p => p == Guid.Empty) || pages.Distinct().Count() != pages.Length)
            throw new InvalidDataException("ขอบเขตหน้าของงานอัตโนมัติไม่ถูกต้อง");
        var jobs = recipe.Traversal == WorkflowTraversal.ByStage
            ? Enum.GetValues<WorkflowStep>().SelectMany(s => pages.Select(p => (Page: p, Step: s)))
            : pages.SelectMany(p => Enum.GetValues<WorkflowStep>().Select(s => (Page: p, Step: s)));
        return new() { DocumentId = documentId, Pages = pages, Settings = settings, Recipe = recipe, CredentialProfileId = credentialProfileId,
            ReplaceTranslations = replace, CompareSource = compare, InWorkspace = inWorkspace, SingleStep = singleStep, McpStep = mcpStep, MissingCleanOnly = missingCleanOnly,
            Jobs = jobs.Where(j => recipe.Policy(j.Step) != StepPolicy.Skip).Select(j => new WorkflowJob { PageId = j.Page, Step = j.Step }).ToList() };
    }
    public WorkflowJob? Next()
    {
        WorkflowStep? barrier = null;
        foreach (var job in Jobs)
        {
            if (barrier is { } step && job.Step != step) return null;
            if (job.State == WorkflowJobState.Review || job.WorkspaceReview)
            {
                if (Recipe.Traversal == WorkflowTraversal.ByPage || job.Step == WorkflowStep.Translate) return null;
                barrier = job.Step;
            }
            else if (job.State == WorkflowJobState.Waiting) return job;
        }
        return null;
    }
    public void RetryFailed()
    {
        var failed = Jobs.Where(j => j.State == WorkflowJobState.Failed).ToArray();
        // Old runs could skip later stages after a local reading failure. Requeue
        // only those no-input skips; owner-declined or stale results stay skipped.
        foreach (var job in Jobs.Where(j => j.State == WorkflowJobState.Skipped && j.Error == NoInputError && failed.Any(f => f.PageId == j.PageId && f.Step < j.Step)))
        { job.State = WorkflowJobState.Waiting; job.Error = ""; }
        foreach (var job in failed)
        {
            Notes.RemoveAll(n => n.PageId == job.PageId && n.Step == job.Step && n.RegionId is null && n.Message == job.Error);
            job.State = WorkflowJobState.Waiting; job.Error = "";
        }
        Stopped = false;
    }

    internal void QueueTranslationAfterSourceEdit(Guid pageId)
    {
        if (Ended || Jobs.FirstOrDefault(j => j.PageId == pageId && j.Step == WorkflowStep.Translate) is not
            { State: WorkflowJobState.Skipped, Error: NoInputError }) return;
        foreach (var job in Jobs.Where(j => j.PageId == pageId && j.Step >= WorkflowStep.Translate &&
            j.State == WorkflowJobState.Skipped && j.Error == NoInputError))
        {
            job.State = WorkflowJobState.Waiting;
            job.Error = "";
        }
        CompletedPages.Remove(pageId);
    }
}

public static class WorkflowRunner
{
    public static async Task AdvanceAsync(WorkflowRun run, Func<WorkflowJob, CancellationToken, Task<bool>> execute,
        Func<Task> checkpoint, CancellationToken token)
    {
        if (run.Ended) return;
        run.Stopped = false;
        while (!run.Stopped && !run.Ended && run.Next() is { } job)
        {
            token.ThrowIfCancellationRequested(); job.State = WorkflowJobState.Running;
            var started = Stopwatch.GetTimestamp();
            try { if (!await execute(job, token)) run.Stopped = true; }
            catch (OperationCanceledException) { if (job.State == WorkflowJobState.Running) job.State = WorkflowJobState.Waiting; run.Stopped = true; }
            finally
            {
                var elapsed = Stopwatch.GetElapsedTime(started);
                job.Timing.Elapsed += elapsed;
                run.ProcessingTime = (run.ProcessingTime ?? TimeSpan.Zero) + elapsed;
            }
            await checkpoint();
        }
    }
}
