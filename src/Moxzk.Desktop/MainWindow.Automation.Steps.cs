using System.Collections.Immutable;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    internal async Task<WorkflowPayload?> PrepareAutomationStepAsync(WorkflowJob job, PageDocument page, CancellationToken token)
    {
        switch (job.Step)
        {
            case WorkflowStep.Detect:
                if (_automationRun!.InWorkspace && !page.Regions.IsEmpty) return null;
                await LocalDetection.EnsureModelAsync(token);
                var boxes = await LocalDetection.DetectAsync(page, token);
                return boxes.IsEmpty ? null : new() { Boxes = boxes.ToArray(), Included = boxes.Select(_ => true).ToArray(),
                    Regions = boxes.Select(b => new SourceRegion(Guid.NewGuid(), b.X, b.Y, b.Width, b.Height)).ToArray() };
            case WorkflowStep.Read: return await PrepareAutomationReadAsync(job, page, token);
            case WorkflowStep.Translate: return await PrepareAutomationTranslationAsync(job, page, token);
            case WorkflowStep.Clean: return await PrepareAutomationCleanAsync(job, page, token);
            default:
                var targets = page.Texts.Where(t => _automationRun!.Recipe.Translate == StepPolicy.Skip || _automationRun.UpdatedTexts.Contains(t.Id)).ToArray();
                if (targets.Length == 0) return null;
                var sizes = await Task.Run(() =>
                {
                    var result = new Dictionary<Guid, double>();
                    foreach (var text in targets) { token.ThrowIfCancellationRequested(); if (TextFitting.FontSizeToFit(text) is { } size && size < text.FontSize) result.Add(text.Id, size); }
                    return result;
                }, token);
                return sizes.Count == 0 ? null : new() { FitTargets = targets, FontSizes = sizes };
        }
    }
    private async Task<WorkflowPayload?> PrepareAutomationReadAsync(WorkflowJob job, PageDocument page, CancellationToken token)
    {
        var run = _automationRun!; var settings = run.Settings;
        var regions = page.Regions.Where(r => run.CompareSource || string.IsNullOrWhiteSpace(r.Source)).ToArray();
        if (regions.Length == 0) return null;
        var readings = job.Draft?.Readings.Where(r => Document.IsCurrentOcrTarget(r.Target with { DocumentId = Document.DocumentId })).ToList() ?? [];
        var remaining = regions.Where(r => !readings.Any(v => v.Target.RegionId == r.Id)).ToArray();
        if (run.Recipe.Reader == ReadingEngine.Local)
        {
            foreach (var region in remaining)
            {
                token.ThrowIfCancellationRequested();
                OcrSuggestion result;
                try { result = await LocalOcr.ReadDraftAsync(page, region, token); }
                catch (OcrException ex) when (run.Recipe.Read == StepPolicy.Automatic)
                {
                    run.Note(page.Id, region.Id, WorkflowStep.Read, ex.Message);
                    readings.Add(new(new(Document.DocumentId, page.Id, region.Id, region.X, region.Y, region.Width, region.Height, region.Source), "", "unclear", "und", ""));
                    await SaveAutomationDraftAsync(job, new() { Complete = false, Readings = readings.ToArray() }, token);
                    continue;
                }
                var preview = await _automationCache!.PutAsync(result.Preview, token);
                readings.Add(new(new(Document.DocumentId, page.Id, region.Id, region.X, region.Y, region.Width, region.Height, region.Source), result.Text,
                    result.Status, result.Language, preview));
                await SaveAutomationDraftAsync(job, new() { Complete = false, Readings = readings.ToArray() }, token);
            }
        }
        else
        {
            var key = _translationStore.ReadKey() ?? throw new TranslationException("ยังไม่มี Google key");
            foreach (var group in remaining.Chunk(settings.CropsPerRequest))
            {
                token.ThrowIfCancellationRequested();
                foreach (var prepared in await GoogleImageInput.GroupsAsync(page, group, run.Recipe.ReadOverview, settings.CropsPerRequest, settings.ImageRequestMiB, token))
                {
                    var result = await _cloud.ReadRegionsAsync(key, settings.EffectiveReadingModel, prepared.Regions, prepared.Visual, settings.ReadingThinking, token, TimeSpan.FromSeconds(settings.RequestTimeoutSeconds));
                    foreach (var region in prepared.Regions)
                    {
                        var reading = result.Single(r => r.RegionId == region.Id);
                        var preview = await _automationCache!.PutAsync(prepared.Visual.Parts.First(p => p.RegionId == region.Id).Png, token);
                        readings.Add(new(new(Document.DocumentId, page.Id, region.Id, region.X, region.Y, region.Width, region.Height, region.Source),
                            reading.Text, reading.Status, reading.Language, preview));
                    }
                    await SaveAutomationDraftAsync(job, new() { Complete = false, Readings = readings.ToArray() }, token);
                }
            }
        }
        return new() { Readings = readings.ToArray() };
    }

    private static SourceRegion[] TranslationVisualRegions(PageDocument page, IEnumerable<DialogueFrame> frames) => frames.Where(f => f.Translate).Select(f =>
    {
        if (page.Regions.FirstOrDefault(r => r.Id == f.Target.RegionId) is { } region) return region with { Id = f.Id };
        var text = page.Texts.First(t => t.Id == f.Target.TextId);
        return new SourceRegion(f.Id, text.X, text.Y, text.Width, text.Height, f.Source);
    }).ToArray();
    private static ImmutableArray<ImmutableArray<DialogueFrame>> TranslationChunks(ImmutableArray<DialogueFrame> frames, bool images, int crops)
    {
        var baseChunks = PageTranslation.Chunks(frames);
        if (!images) return baseChunks;
        return [.. baseChunks.SelectMany(chunk => chunk.Where(f => f.Translate).Chunk(crops).Select(group =>
        {
            var ids = group.Select(f => f.Id).ToHashSet();
            return chunk.Select(f => f with { Translate = f.Translate && ids.Contains(f.Id) }).ToImmutableArray();
        }))];
    }
    private static async Task<ImmutableArray<ImmutableArray<DialogueFrame>>> PrepareTranslationChunksAsync(PageDocument page,
        ImmutableArray<DialogueFrame> frames, Settings.AppPreferences settings, ImageInputMode mode, CancellationToken token)
    {
        var chunks = TranslationChunks(frames, mode != ImageInputMode.None, settings.CropsPerRequest);
        if (mode == ImageInputMode.None) return chunks;
        var result = ImmutableArray.CreateBuilder<ImmutableArray<DialogueFrame>>();
        foreach (var chunk in chunks)
            foreach (var group in await GoogleImageInput.GroupsAsync(page, TranslationVisualRegions(page, chunk), mode == ImageInputMode.CropsAndPage,
                settings.CropsPerRequest, settings.ImageRequestMiB, token))
            {
                var ids = group.Regions.Select(r => r.Id).ToHashSet();
                result.Add([.. chunk.Select(f => f with { Translate = f.Translate && ids.Contains(f.Id) })]);
            }
        return result.ToImmutable();
    }
    private async Task<WorkflowPayload?> PrepareAutomationTranslationAsync(WorkflowJob job, PageDocument page, CancellationToken token)
    {
        var run = _automationRun!; var settings = run.Settings;
        var target = PageTranslation.Capture(Document.DocumentId, Document.Pages, page.Id, replaceExisting: run.ReplaceTranslations);
        if (!target.Frames.Any(f => f.Translate)) return null;
        run.Guidance ??= Document.Story with { Memories = [] };
        if (run.Guidance.Notes != Document.Story.Notes || run.Guidance.Glossary != Document.Story.Glossary || run.Guidance.Accumulate != Document.Story.Accumulate)
            throw new TranslationException("บริบทเจ้าของเปลี่ยน · เริ่ม workflow ใหม่สำหรับงานที่เหลือ / Story guidance changed.");
        var reference = PageTranslation.Reference(Document.Pages, run.Guidance with { Memories = Document.Story.Memories }, page.Id, settings.Google.Language);
        var previous = job.Draft;
        var outputs = previous?.Translation?.Translations.ToList() ?? [];
        var memory = previous?.Translation?.Memory; var warnings = previous?.Translation?.Warning ?? "";
        var memoryComplete = previous?.MemoryComplete ?? true;
        var chunks = await PrepareTranslationChunksAsync(page, target.Frames, settings, run.Recipe.Images, token);
        var key = _translationStore.ReadKey() ?? throw new TranslationException("ยังไม่มี Google key");
        for (var index = previous?.NextChunk ?? 0; index < chunks.Length; index++)
        {
            token.ThrowIfCancellationRequested(); var chunk = chunks[index];
            var effective = memory is null ? reference : reference with { Summary = PageTranslation.Summaries([reference.Summary, memory.Summary]), Terms = memory.Terms };
            var visual = run.Recipe.Images == ImageInputMode.None ? null : await GoogleImageInput.PrepareAsync(page, TranslationVisualRegions(page, chunk),
                run.Recipe.Images == ImageInputMode.CropsAndPage, settings.ImageRequestMiB, token);
            var reply = await _cloud.TranslateAsync(key, settings.Google.Model, chunk, settings.Google.Language, effective, run.Guidance.Accumulate,
                settings.Google.ThinkingLevel, token, visual, TimeSpan.FromSeconds(settings.RequestTimeoutSeconds));
            if (outputs.Sum(o => (long)o.Text.Length) + reply.Translations.Sum(o => (long)o.Text.Length) > PageTranslation.PageOutputCharacters)
                throw new TranslationException("ผลแปลหนึ่งหน้าใหญ่เกินกำหนด");
            outputs.AddRange(reply.Translations);
            if (reply.Memory is { } next) memory = next with { Summary = PageTranslation.Summaries([memory?.Summary ?? "", next.Summary], 2000) };
            else if (run.Guidance.Accumulate) memoryComplete = false;
            if (reply.Warning.Length > 0) warnings = reply.Warning;
            await SaveAutomationDraftAsync(job, new() { Complete = false, MemoryComplete = memoryComplete, TranslationTarget = target, Reference = reference, NextChunk = index + 1,
                Translation = new([.. outputs], memory, warnings) }, token);
        }
        return new() { MemoryComplete = memoryComplete, TranslationTarget = target, Reference = reference, NextChunk = chunks.Length, Translation = new([.. outputs], memoryComplete ? memory : null, warnings) };
    }

    private async Task<WorkflowPayload?> PrepareAutomationCleanAsync(WorkflowJob job, PageDocument page, CancellationToken token)
    {
        var run = _automationRun!;
        var regions = page.Regions.Where(r => run.Recipe.Translate == StepPolicy.Skip ||
            !string.IsNullOrWhiteSpace(r.Source) && page.Texts.Any(t => t.Id == r.TextId && !string.IsNullOrWhiteSpace(t.Text))).ToArray();
        if (regions.Length == 0) return null;
        if (page.Patches.Length + regions.Length > 128) throw new CleanException("หน้านี้จะเกิน 128 patches · แบ่งงานหรือเอา patch ที่ไม่ใช้แล้วออกก่อน / Page patch limit exceeded.");
        await LocalClean.EnsureModelAsync(null, token);
        var entries = job.Draft?.Clean.ToList() ?? [];
        foreach (var region in regions.Where(r => !entries.Any(e => e.Region.Id == r.Id)))
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var area = await LocalClean.PrepareAsync(page, region, token);
                var mask = await CleanMaskSuggestion.CreateAsync(area, region, token);
                if (!mask.Any(b => b != 0))
                {
                    job.Error = "บางกรอบไม่มี mask ที่อ่านได้ / Empty masks skipped";
                    if (run.Recipe.Clean == StepPolicy.Automatic) run.Note(page.Id, region.Id, job.Step, "ยังลบข้อความไม่ได้ · เก็บภาพเดิม / No mask; original retained");
                    continue;
                }
                var result = await LocalClean.GenerateAsync(area, mask, token);
                entries.Add(new(region, area.X, area.Y, area.Width, area.Height, await _automationCache!.PutAsync(area.Image, token),
                    await _automationCache.PutAsync(mask, token), await _automationCache.PutAsync(result.Patch.Image.ToArray(), token),
                    await _automationCache.PutAsync(result.Preview, token), result.Patch.Id));
                await SaveAutomationDraftAsync(job, new() { Complete = false, Clean = entries.ToArray() }, token);
            }
            catch (CleanException ex) when (run.Recipe.Clean == StepPolicy.Automatic)
            { run.Note(page.Id, region.Id, job.Step, ex.Message); }
        }
        return entries.Count == 0 ? null : new() { Clean = entries.ToArray() };
    }

    private bool ApplyAutomationDraft(WorkflowJob job, WorkflowPayload payload)
    {
        var run = _automationRun!; var page = Document.Pages.FirstOrDefault(p => p.Id == job.PageId);
        if (page is null || run.DocumentId != Document.DocumentId || _removedAutomationPages.Contains(page.Id) ||
            ArtworkHash(page) != job.ArtworkStamp || job.Step != WorkflowStep.Read && AutomationStamp(job.Step, page) != job.InputStamp)
        { job.State = WorkflowJobState.Skipped; job.Error = "Input เปลี่ยน · เก็บงานที่แก้ไว้ / Inputs changed"; return false; }
        _applyingAutomation = true;
        try
        {
            bool applied;
            switch (job.Step)
            {
                case WorkflowStep.Detect:
                    var regions = payload.Regions.Where((_, i) => payload.Included.ElementAtOrDefault(i)).ToImmutableArray();
                    if (page.Regions.Length + regions.Length > 1000) { job.Error = "หน้านี้จะเกิน 1,000 กรอบ · ลดกรอบที่เลือก / Page region limit exceeded"; return false; }
                    applied = regions.IsEmpty || Document.TryAddDetectedRegions(new(Document.DocumentId, page), regions);
                    break;
                case WorkflowStep.Read:
                    var readable = payload.Readings.Where(r => !r.Applied && !r.Skipped && !string.IsNullOrWhiteSpace(r.Text) &&
                        !(run.Recipe.Read == StepPolicy.Automatic && run.CompareSource && !string.IsNullOrWhiteSpace(r.Target.Source)) &&
                        Document.IsCurrentOcrTarget(r.Target with { DocumentId = Document.DocumentId })).ToArray();
                    applied = readable.Length == 0 || Document.TryApplyOcrBatch(readable.Select(r => (r.Target with { DocumentId = Document.DocumentId }, r.Text)).ToArray());
                    break;
                case WorkflowStep.Translate:
                    if (payload.TranslationTarget is not { } captured || payload.Translation is not { } reply || payload.Reference is not { } reference) return false;
                    var target = captured with { DocumentId = Document.DocumentId, Frames = [.. captured.Frames.Select(f => f with { Target = f.Target with { DocumentId = Document.DocumentId } })] };
                    applied = ApplyPageTranslation(target, reply, reference, run.Settings.Google.Language, true, out var overflows, false);
                    if (applied)
                    {
                        var current = Document.Pages.First(p => p.Id == page.Id);
                        foreach (var frame in target.Frames.Where(f => f.Translate))
                        {
                            var id = frame.Target.RegionId is { } regionId ? current.Regions.First(r => r.Id == regionId).TextId : frame.Target.TextId;
                            if (id is { } textId) run.UpdatedTexts.Add(textId);
                        }
                        if (overflows) job.Error = "ข้อความยังล้น · Fit ก่อน export / Overflow remains";
                    }
                    break;
                case WorkflowStep.Clean:
                    var clean = payload.Clean.Where(c => c.Included).ToArray();
                    if (clean.Any(c => c.PatchHash.Length != 64)) { job.Error = "mask เปลี่ยน · สร้างตัวอย่างใหม่ก่อนรับ / Regenerate previews"; return false; }
                    var patches = clean.Select(c => (new CleanTarget(Document.DocumentId, page, c.Region),
                        new CleanPatch(c.PatchId, c.X, c.Y, c.Width, c.Height, _automationCache!.Read(c.PatchHash)))).ToArray();
                    applied = patches.Length == 0 || Document.TryApplyCleanBatch(patches);
                    break;
                default: applied = Document.TryApplyWorkflowFit(page.Id, payload.FitTargets, payload.FontSizes); break;
            }
            job.State = applied ? WorkflowJobState.Applied : WorkflowJobState.Skipped;
            if (!applied) job.Error = "ผลไม่ตรงกับข้อมูลปัจจุบัน / Stale result";
            job.OutputStamp = AutomationStamp(job.Step, Document.Pages.First(p => p.Id == page.Id));
            return applied;
        }
        finally { _applyingAutomation = false; }
    }
    private bool WorkflowMasksDisjoint(IReadOnlyList<WorkflowCleanDraft> entries, CancellationToken token = default)
    {
        var masks = entries.Select(e => _automationCache!.Read(e.MaskHash)).ToArray();
        if (entries.Where((e, i) => e.Width < 1 || e.Height < 1 || (long)e.Width * e.Height != masks[i].Length).Any())
            throw new InvalidDataException("ร่าง mask มีขนาดไม่ตรงกับภาพ");
        for (var a = 0; a < entries.Count; a++)
        for (var b = a + 1; b < entries.Count; b++)
        {
            var aa = entries[a]; var bb = entries[b];
            for (var y = Math.Max(aa.Y, bb.Y); y < Math.Min(aa.Y + aa.Height, bb.Y + bb.Height); y++)
            {
            token.ThrowIfCancellationRequested();
            for (var x = Math.Max(aa.X, bb.X); x < Math.Min(aa.X + aa.Width, bb.X + bb.Width); x++)
                if (masks[a][(y - aa.Y) * aa.Width + x - aa.X] != 0 && masks[b][(y - bb.Y) * bb.Width + x - bb.X] != 0) return false;
            }
        }
        return true;
    }
}
