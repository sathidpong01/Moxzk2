using System.Collections.Immutable;
using System.Diagnostics;
using System.Threading.Channels;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Ocr;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Processing.Gpu;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    internal async Task<WorkflowPayload?> PrepareAutomationStepAsync(WorkflowJob job, PageDocument page, CancellationToken token)
    {
        switch (job.Step)
        {
            case WorkflowStep.Detect:
                if (_automationRun is { InWorkspace: true, SingleStep: false } && !NeedsDetection(page)) return null;
                await LocalDetection.EnsureModelAsync(token);
                var boxes = await LocalDetection.DetectAsync(page, token);
                return boxes.IsEmpty ? null : new() { Boxes = boxes.ToArray(), Included = boxes.Select(_ => true).ToArray(),
                    Regions = boxes.Select(b => b.ToSourceRegion()).ToArray() };
            case WorkflowStep.Read: return await PrepareAutomationReadAsync(job, page, token);
            case WorkflowStep.Translate: return await PrepareAutomationTranslationAsync(job, page, token);
            case WorkflowStep.Clean: return await PrepareAutomationCleanAsync(job, page, token);
            default:
                var targets = page.Texts.Where(t => _automationRun!.InWorkspace && !_automationRun.SingleStep
                    ? FrameWork.CanFit(page, t) && (_automationRun.UpdatedTexts.Contains(t.Id) || FrameWork.FitState(page, t) == WorkState.Pending)
                    : _automationRun.Recipe.Translate == StepPolicy.Skip || _automationRun.UpdatedTexts.Contains(t.Id)).ToArray();
                if (targets.Length == 0) return null;
                var run = _automationRun!;
                Dictionary<Guid, BalloonPlacement> layouts = [];
                if (run.Recipe.Fit == StepPolicy.Review && run.NewLetteringStamps.Count > 0)
                {
                    var fresh = targets.Where(t => run.NewLetteringStamps.TryGetValue(t.Id, out var stamp) &&
                        PageTranslation.Hash(t) == stamp).ToArray();
                    layouts = await AutomaticLettering.ReflowAsync(page, fresh, Document.Story,
                        run.Settings.Google.Language, Document.DialogueContext, token);
                    foreach (var t in fresh)
                        if (layouts.TryGetValue(t.Id, out var layout) && layout.Apply(t) == t) layouts.Remove(t.Id);
                }
                var (sizes, shifts, issues) = await Task.Run(() => MeasureFit(page, targets, run.McpStep, token), token);
                foreach (var text in targets.Where(t => t.Angle.GetValueOrDefault() != 0 && !sizes.ContainsKey(t.Id) &&
                             TextFitting.Overflows(page, t)))
                    run.Note(page.Id, page.Regions.FirstOrDefault(r => r.TextId == text.Id)?.Id, job.Step,
                        "ข้อความเอียงอาจล้น · ตรวจขนาดและตำแหน่ง");
                foreach (var issue in issues.Where(i => i.Type is "possibleResidualInk" or "artworkCollision"))
                {
                    if (issue.Type == "possibleResidualInk" && run.Notes.Any(n => n.PageId == page.Id &&
                        n.RegionId == issue.RegionId && n.CleanStamp != null)) continue;
                    run.Note(page.Id, issue.RegionId, job.Step, issue.Type == "artworkCollision"
                        ? "ข้อความอาจชนเส้นภาพ · ตรวจตำแหน่ง" : "อาจมีเศษข้อความหลัง Clean · ตรวจภาพ");
                }
                foreach (var id in shifts.Keys) layouts.Remove(id);
                foreach (var id in layouts.Keys) sizes.Remove(id);
                return sizes.Count + shifts.Count + layouts.Count == 0 ? null : new()
                {
                    BalloonLayouts = layouts, FitGeometryStamp = layouts.Count > 0 ? PageTranslation.GeometryStamp(page) : null,
                    FitTargets = targets, FontSizes = sizes, VerticalShifts = shifts, FitPage = shifts.Count > 0 ? page : null
                };
        }
    }

    private static (Dictionary<Guid, double> Sizes, Dictionary<Guid, int> Shifts, List<ArtworkFit.Finding> Issues)
        MeasureFit(PageDocument page, TextObject[] targets, bool inspectArtwork, CancellationToken token)
    {
        var sizes = new Dictionary<Guid, double>();
        foreach (var text in targets)
        {
            token.ThrowIfCancellationRequested();
            if (TextFitting.FontSizeToFit(page, text, token) is { } size && size < text.FontSize)
                sizes[text.Id] = size;
        }
        if (!inspectArtwork || targets.Length == 0 || page.Patches.IsEmpty) return (sizes, [], []);
        using var clean = ArtworkFit.Composite(page, token);
        var review = ArtworkFit.Inspect(page, clean, true, token);
        var ids = targets.Select(t => t.Id).ToHashSet();
        foreach (var (id, size) in review.ReducedSizes)
            if (ids.Contains(id)) sizes[id] = size;
        return (sizes, review.Shifts.Where(pair => ids.Contains(pair.Key)).ToDictionary(), review.Issues);
    }

    private async Task<WorkflowPayload?> PrepareAutomationReadAsync(WorkflowJob job, PageDocument page, CancellationToken token)
    {
        var run = _automationRun!; var settings = run.Settings;
        var regions = page.Regions.Where(r => r.Kind != TextRegionKind.BackgroundText &&
            (run.CompareSource || (run.SingleStep ? string.IsNullOrWhiteSpace(r.Source) : FrameWork.NeedsRead(page, r)))).ToArray();
        if (regions.Length == 0) return null;
        var readings = job.Draft?.Readings.Where(r => Document.IsCurrentOcrTarget(r.Target with { DocumentId = Document.DocumentId })).ToList() ?? [];
        var remaining = regions.Where(r => !readings.Any(v => v.Target.RegionId == r.Id)).ToArray();
        if (run.Recipe.Reader != ReadingEngine.Google)
        {
            if (remaining.Length > 0)
            {
                if (run.Recipe.Reader == ReadingEngine.OneOcr)
                    await OneOcr.EnsureReadyAsync(token);
                var includePreview = !(run.McpStep && run.Recipe.Read == StepPolicy.Automatic);
                // Decode the page artwork once into a shared immutable SKImage and slice crops in RAM.
                using var pageImage = await Task.Run(() => SkiaBuffers.DecodeImage(
                    page.Artwork, page.PixelWidth, page.PixelHeight,
                    "ขนาดภาพไม่ตรงกับข้อมูลหน้านี้", "อ่านภาพต้นฉบับไม่ได้", msg => new OcrException(msg)), token);
                var sliced = new (SourceRegion Region, SKBitmap Crop, int Left, int Top)[remaining.Length];
                var rotatedJa = new List<SKBitmap>();
                try
                {
                    for (var i = 0; i < remaining.Length; i++)
                    {
                        token.ThrowIfCancellationRequested();
                        var region = remaining[i];
                        var crop = LocalOcr.SliceCrop(pageImage, page.PixelWidth, page.PixelHeight, region, out var left, out var top);
                        sliced[i] = (region, crop, left, top);
                    }
                    var preclassified = new ScriptGuess?[remaining.Length];
                    var precomputedJa = new string?[remaining.Length];
                    var degree = run.Recipe.Reader == ReadingEngine.OneOcr ? 1 : Math.Clamp(Environment.ProcessorCount - 1, 2, 4);

                    if (GpuAcceleration.Enabled && run.Recipe.Reader is ReadingEngine.Local or ReadingEngine.Japanese)
                    {
                        if (run.Recipe.Reader == ReadingEngine.Local)
                        {
                            await AutoOcrModels.EnsureClassifierAsync(token);
                            await Parallel.ForEachAsync(Enumerable.Range(0, remaining.Length),
                                new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = token },
                                (i, ct) =>
                                {
                                    preclassified[i] = OcrScriptClassifier.Detect(sliced[i].Crop, ct);
                                    return ValueTask.CompletedTask;
                                });
                        }
                        var jaIndices = new List<int>();
                        var jaInputs = new List<JapaneseOcrInput>();
                        for (var i = 0; i < remaining.Length; i++)
                        {
                            var assumed = run.Recipe.Reader == ReadingEngine.Japanese;
                            var script = assumed ? new ScriptGuess("Japanese", "ch") : preclassified[i]!;
                            if (!LocalOcr.ShouldTryPrimaryJapanese(sliced[i].Crop, sliced[i].Region.Kind, script, assumed))
                                continue;
                            var inputCrop = script.Script.EndsWith("-dn", StringComparison.Ordinal)
                                ? LocalOcr.RotateUpsideDown(sliced[i].Crop)
                                : sliced[i].Crop;
                            if (!ReferenceEquals(inputCrop, sliced[i].Crop)) rotatedJa.Add(inputCrop);
                            var dialogue = sliced[i].Region.Kind is TextRegionKind.Balloon or TextRegionKind.Unknown;
                            jaIndices.Add(i);
                            jaInputs.Add(new JapaneseOcrInput(inputCrop, dialogue, Inferred: false));
                        }
                        if (jaInputs.Count > 0)
                        {
                            await AutoOcrModels.EnsureBucketAsync("ja", token);
                            var jaTexts = await JapaneseOcr.ReadBatchAsync(jaInputs, token);
                            for (var k = 0; k < jaIndices.Count; k++)
                                precomputedJa[jaIndices[k]] = jaTexts[k];
                        }
                    }

                    var results = new OcrSuggestion?[remaining.Length];
                    var errors = new string?[remaining.Length];
                    await Parallel.ForEachAsync(Enumerable.Range(0, remaining.Length),
                        new ParallelOptions { MaxDegreeOfParallelism = degree, CancellationToken = token },
                        async (i, ct) =>
                        {
                            var item = sliced[i];
                            try
                            {
                                results[i] = await LocalOcr.ReadCropLocalAsync(
                                    item.Crop, item.Region, item.Left, item.Top,
                                    run.Recipe.Reader, allowEmpty: true, ct, includePreview,
                                    preclassified[i], precomputedJa[i]).ConfigureAwait(false);
                            }
                            catch (OcrException ex) when (run.Recipe.Read == StepPolicy.Automatic)
                            {
                                errors[i] = ex.Message;
                            }
                        });

                    // Apply notes, cache previews, and append readings in deterministic region order.
                    for (var i = 0; i < remaining.Length; i++)
                    {
                        var region = remaining[i];
                        if (errors[i] is { } error)
                        {
                            run.Note(page.Id, region.Id, WorkflowStep.Read, error);
                            readings.Add(new(new(Document.DocumentId, page.Id, region.Id, region.X, region.Y, region.Width, region.Height, region.Source), "", "empty", "und", ""));
                            continue;
                        }
                        var result = results[i]!;
                        if (result.ReviewCandidate.Length > 0 && string.IsNullOrWhiteSpace(region.Source))
                            run.Note(page.Id, region.Id, WorkflowStep.Read, "ข้อความสั้นอาจเป็นเสียงประกอบ · ตรวจภาพก่อนใช้",
                                result.ReviewCandidate, new(Document.DocumentId, page.Id, region.Id, region.X, region.Y,
                                    region.Width, region.Height, region.Source));
                        var preview = result.Preview.Length == 0 ? "" : await _automationCache!.PutAsync(result.Preview, token);
                        readings.Add(new(new(Document.DocumentId, page.Id, region.Id, region.X, region.Y, region.Width, region.Height, region.Source), result.Text,
                            result.Status, result.Language, preview)
                        {
                            Columns = result.Alternative is { } alternative ? new(result.Text, alternative, result.RetryAlternative != null) : null
                        });
                    }
                }
                finally
                {
                    foreach (var bmp in rotatedJa) bmp.Dispose();
                    foreach (var item in sliced) item.Crop?.Dispose();
                }
            }
        }
        else
        {
            var key = ReadRunGoogleKey(run) ?? throw new TranslationException("โปรไฟล์ API ของรอบนี้ยังไม่มีคีย์");
            foreach (var group in remaining.Chunk(settings.CropsPerRequest))
            {
                token.ThrowIfCancellationRequested();
                foreach (var prepared in await GoogleImageInput.GroupsAsync(page, group, run.Recipe.ReadOverview, settings.CropsPerRequest, settings.ImageRequestMiB, token))
                {
                    var result = await MeasureWorkflowAsync(
                        () => _cloud.ReadRegionsAsync(key, settings.EffectiveReadingModel, prepared.Regions, prepared.Visual, settings.ReadingThinking, token,
                            TimeSpan.FromSeconds(settings.RequestTimeoutSeconds)),
                        elapsed => job.Timing.Google += elapsed);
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
    // Only adjacent, independent text jobs can share a request. Stage each response
    // as a normal partial draft so resume, lettering, stale checks and Undo stay per page.
    private async Task StageTranslationBatchAsync(WorkflowRun run, WorkflowJob first, string key,
        TranslationReference reference, ModelRoute route, CancellationToken token)
    {
        if (reference.Owner.Accumulate || run.Recipe.Images != ImageInputMode.None ||
            run.Recipe.Translate != StepPolicy.Automatic || run.ReplaceTranslations || first.Draft is not null) return;

        var batch = new List<BatchPageInput>();
        var jobs = new Dictionary<Guid, (WorkflowJob Job, PageTranslationTarget Target, string Stamp)>();
        var count = 0;
        long characters = 0;
        foreach (var next in run.Jobs.Skip(run.Jobs.IndexOf(first)).Take(Mcp.McpProtocol.BatchPages))
        {
            if (next.Step != WorkflowStep.Translate || next != first && next.State != WorkflowJobState.Waiting ||
                next.DraftHash.Length != 0 || next.Draft is not null || _removedAutomationPages.Contains(next.PageId)) break;
            var candidate = Document.Pages.FirstOrDefault(p => p.Id == next.PageId);
            if (candidate is null || run.Artwork.GetValueOrDefault(next.PageId) != ArtworkHash(candidate)) break;
            var target = PageTranslation.Capture(Document.DocumentId, Document.Pages, candidate.Id, replaceExisting: false);
            count += target.Frames.Length;
            characters += target.Frames.Sum(f => (long)f.Source.Length + f.Text.Length);
            if (!target.Frames.Any(f => f.Translate) || count > PageTranslation.ChunkFrames ||
                characters > PageTranslation.ChunkCharacters) break;
            batch.Add(new(candidate.Id, Document.Pages.IndexOf(candidate) + 1, "", target.Frames));
            jobs.Add(candidate.Id, (next, target, AutomationStamp(next.Step, candidate)));
        }
        if (batch.Count < 2) return;

        var reply = await MeasureWorkflowAsync(() => _cloud.TranslateBatchAsync(key, route.Model, batch,
            run.Settings.Google.Language, reference, collectMemory: false, route.ThinkingLevel, token,
            timeout: TimeSpan.FromSeconds(run.Settings.RequestTimeoutSeconds)), elapsed => first.Timing.Google += elapsed);
        foreach (var part in reply.Pages)
        {
            token.ThrowIfCancellationRequested();
            if (_closed || _automationRun != run || Document.DocumentId != run.DocumentId)
                throw new OperationCanceledException(token);
            var (job, target, stamp) = jobs[part.PageId];
            if (Document.Pages.FirstOrDefault(p => p.Id == part.PageId) is not { } current ||
                AutomationStamp(job.Step, current) != stamp)
            {
                if (job == first) throw new TranslationException("ต้นฉบับเปลี่ยนระหว่างแปลชุด · เก็บงานที่แก้");
                continue;
            }
            if (part.Translations.Sum(f => (long)f.Text.Length) > PageTranslation.PageOutputCharacters)
                throw new TranslationException("ผลแปลหนึ่งหน้าใหญ่เกินกำหนด");
            job.InputStamp = stamp;
            await SaveAutomationDraftAsync(job, new()
            {
                Complete = false, TranslationTarget = target, Reference = reference, NextChunk = 1,
                Translation = new(part.Translations, null, reply.Warning)
            }, token);
        }
    }

    private async Task<WorkflowPayload?> PrepareAutomationTranslationAsync(WorkflowJob job, PageDocument page, CancellationToken token)
    {
        var run = _automationRun!; var settings = run.Settings;
        var target = PageTranslation.Capture(Document.DocumentId, Document.Pages, page.Id, replaceExisting: run.ReplaceTranslations);
        if (!target.Frames.Any(f => f.Translate)) return null;
        var guidance = run.Guidance ??= Document.Story with { Memories = [] };
        if (guidance.Notes != Document.Story.Notes || guidance.Glossary != Document.Story.Glossary || guidance.Accumulate != Document.Story.Accumulate)
            throw new TranslationException("บริบทเจ้าของเปลี่ยน · เริ่มงานอัตโนมัติใหม่สำหรับงานที่เหลือ");
        var reference = PageTranslation.Reference(Document.Pages, guidance with { Memories = Document.Story.Memories }, page.Id, settings.Google.Language);
        var key = ReadRunGoogleKey(run) ?? throw new TranslationException("โปรไฟล์ API ของรอบนี้ยังไม่มีคีย์");
        var route = ModelRouting.Route(TranslationModelRole.DialogueTranslation, settings.Google);
        if (route.Model != settings.Google.Model || route.ThinkingLevel != settings.Google.ThinkingLevel)
            throw new TranslationException("ตรวจโมเดลและระดับความคิดที่เลือกก่อนเริ่มแปล");
        await StageTranslationBatchAsync(run, job, key, reference, route, token);
        var previous = job.Draft;
        var outputs = previous?.Translation?.Translations.ToList() ?? [];
        var memory = previous?.Translation?.Memory; var warnings = previous?.Translation?.Warning ?? "";
        var memoryComplete = previous?.MemoryComplete ?? true;
        // Resume by accepted response IDs because older saved drafts used crop-sized batches.
        var staged = outputs.Select(frame => frame.Id).ToHashSet();
        var remaining = target.Frames.Select(frame => staged.Contains(frame.Id) ? frame with { Translate = false } : frame).ToImmutableArray();
        var chunks = PageTranslation.Chunks(remaining);
        var visual = run.Recipe.Images == ImageInputMode.Page && chunks.Length != 0
            ? await GoogleImageInput.PreparePageAsync(page, TranslationVisualRegions(page, remaining), settings.ImageRequestMiB, token)
            : null;
        var nextChunk = previous?.NextChunk ?? 0;
        foreach (var chunk in chunks)
        {
            token.ThrowIfCancellationRequested();
            var effective = memory is null ? reference : reference with { Summary = PageTranslation.Summaries([reference.Summary, memory.Summary]), Terms = memory.Terms };
            var reply = await MeasureWorkflowAsync(
                () => _cloud.TranslateAsync(key, route.Model, chunk, settings.Google.Language, effective, guidance.Accumulate,
                    route.ThinkingLevel, token, visual, TimeSpan.FromSeconds(settings.RequestTimeoutSeconds)),
                elapsed => job.Timing.Google += elapsed);
            if (outputs.Sum(o => (long)o.Text.Length) + reply.Translations.Sum(o => (long)o.Text.Length) > PageTranslation.PageOutputCharacters)
                throw new TranslationException("ผลแปลหนึ่งหน้าใหญ่เกินกำหนด");
            outputs.AddRange(reply.Translations);
            if (reply.Memory is { } next) memory = next with { Summary = PageTranslation.Summaries([memory?.Summary ?? "", next.Summary], 2000) };
            else if (guidance.Accumulate) memoryComplete = false;
            if (reply.Warning.Length > 0) warnings = reply.Warning;
            await SaveAutomationDraftAsync(job, new() { Complete = false, MemoryComplete = memoryComplete, TranslationTarget = target, Reference = reference, NextChunk = ++nextChunk,
                Translation = new([.. outputs], memory, warnings) }, token);
        }
        var appearances = await AutomaticLettering.PrepareAsync(page, outputs, token, settings.DefaultFontFamily,
            McpLettering.ProtectedWords(reference, memory), autoSize: run.Recipe.Fit == StepPolicy.Automatic, context: Document.DialogueContext);
        return new() { MemoryComplete = memoryComplete, TranslationTarget = target, Reference = reference, NextChunk = nextChunk,
            Translation = new([.. outputs], memoryComplete ? memory : null, warnings), LetteringAppearances = appearances };
    }

    private sealed record PreparedCleanMask(SourceRegion Region, CleanArea? Area, SKBitmap? AreaBitmap, byte[]? Mask, bool IsTiled = false, string? Error = null, bool ReviewOutline = false, byte[]? Expected = null, LocalClean.CleanTileBounds? OutputTile = null);

    private async Task<WorkflowPayload?> PrepareAutomationCleanAsync(WorkflowJob job, PageDocument page, CancellationToken token)
    {
        var run = _automationRun!;
        var regions = page.Regions.Where(r => CanClean(run, page, r)).ToArray();
        if (run.MissingCleanOnly && !page.Paint.IsEmpty && regions.Length > 0)
        {
            var painted = await Task.Run(() => regions.Where(r => LocalClean.HasBrushPaint(page, r, token)).ToHashSet(), token);
            foreach (var r in painted)
                run.Note(page.Id, r.Id, WorkflowStep.Clean, "ข้ามกรอบที่มีรอย Brush · เก็บภาพเดิมไว้");
            regions = regions.Where(r => !painted.Contains(r)).ToArray();
        }
        if (regions.Length == 0) return null;
        var entries = job.Draft?.Clean.Where(entry => regions.Any(region => region.Id == entry.Region.Id)).ToList() ?? [];
        var pending = regions.Where(r => !entries.Any(e => e.Region.Id == r.Id)).ToArray();
        var projectedPatches = entries.Count + pending.Sum(r => Math.Max(1, LocalClean.GetTileBounds(page, r).Length));
        if (page.Patches.Length + projectedPatches > 128) throw new CleanException("หน้านี้จะเกิน 128 ชั้นแก้ภาพ · แบ่งงานหรือเอาชั้นแก้ภาพที่ไม่ได้ใช้ออกก่อน");
        if (pending.Length == 0) return entries.Count == 0 ? null : new() { Clean = entries.ToArray() };

        var includePreview = !(run.McpStep && run.Recipe.Clean == StepPolicy.Automatic);
        var timingLock = new object();

        if (!TextSegmenter.IsInstalled && pending.Any(r => !r.IsBalloonTarget()))
        {
            try { await TextSegmenter.EnsureModelAsync(null, token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or CleanException)
            {
                token.ThrowIfCancellationRequested();
                // Keep cleaning with the bundled fallback if offline or download fails.
            }
        }

        // Decode page artwork with existing patches once and run pixel text segmentation once per page.
        using var pageBitmap = await Task.Run(() => SkiaBuffers.CropPageWithPatches(page, 0, 0, page.PixelWidth, page.PixelHeight, token), token);
        var pageSeg = TextSegmenter.IsInstalled
            ? await MeasureWorkflowAsync(() => TextSegmenter.SegmentPageAsync(page, pageBitmap, token),
                elapsed => { lock (timingLock) job.Timing.Mask += elapsed; })
            : null;

        // Overlap CPU mask preparation (item i+1) with GPU/LaMa cleaning (item i) while keeping strict region order.
        var channel = Channel.CreateBounded<PreparedCleanMask>(new BoundedChannelOptions(2)
        {
            SingleWriter = true,
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });

        using var producerCts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var producer = Task.Run(async () =>
        {
            Exception? failure = null;
            try
            {
                foreach (var region in pending)
                {
                    producerCts.Token.ThrowIfCancellationRequested();
                    var tiles = LocalClean.GetTileBounds(page, region);
                    if (tiles.Length > 1)
                    {
                        await channel.Writer.WriteAsync(new PreparedCleanMask(region, null, null, null, IsTiled: true), producerCts.Token).ConfigureAwait(false);
                        continue;
                    }
                    var outputTile = tiles[0];
                    var (ix0, iy0, ix1, iy1) = LocalClean.ComputeInferenceBounds(page, region, outputTile);
                    SKBitmap? areaBitmap = null;
                    try
                    {
                        var area = await MeasureWorkflowAsync(() => Task.Run(() =>
                        {
                            producerCts.Token.ThrowIfCancellationRequested();
                            var iw = ix1 - ix0;
                            var ih = iy1 - iy0;
                            var bmp = new SKBitmap(iw, ih, SKColorType.Bgra8888, SKAlphaType.Premul);
                            using (var canvas = new SKCanvas(bmp))
                            {
                                canvas.Clear(SKColors.White);
                                canvas.DrawBitmap(pageBitmap, new SKRect(ix0, iy0, ix1, iy1), new SKRect(0, 0, iw, ih));
                            }
                            using var png = bmp.Encode(SKEncodedImageFormat.Png, 100);
                            return (Area: new CleanArea(ix0, iy0, iw, ih, png.ToArray()), Bitmap: bmp);
                        }, producerCts.Token), elapsed => { lock (timingLock) job.Timing.Crop += elapsed; }).ConfigureAwait(false);
                        areaBitmap = area.Bitmap;
                        var (mask, review) = await MeasureWorkflowAsync(() => CleanMaskSuggestion.ForPageAsync(page, area.Area, region, pageSeg, pageBitmap, producerCts.Token, false, areaBitmap),
                            elapsed => { lock (timingLock) job.Timing.Mask += elapsed; }).ConfigureAwait(false);
                        var expected = mask.ToArray();
                        if ((run.McpStep || run.Recipe.Clean == StepPolicy.Automatic) && areaBitmap is not null)
                            await Task.Run(() => ResidualInk.Refine(areaBitmap, area.Area, region, page, mask, producerCts.Token), producerCts.Token).ConfigureAwait(false);
                        await channel.Writer.WriteAsync(new PreparedCleanMask(region, area.Area, areaBitmap, mask, ReviewOutline: review, Expected: expected, OutputTile: outputTile), producerCts.Token).ConfigureAwait(false);
                        areaBitmap = null; // Ownership transferred to consumer.
                    }
                    catch (CleanException ex) when (run.Recipe.Clean == StepPolicy.Automatic)
                    {
                        areaBitmap?.Dispose();
                        await channel.Writer.WriteAsync(new PreparedCleanMask(region, null, null, null, Error: ex.Message), producerCts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                        areaBitmap?.Dispose();
                        throw;
                    }
                }
            }
            catch (Exception ex) { failure = ex; }
            finally { channel.Writer.TryComplete(failure); }
        }, CancellationToken.None);

        try
        {
            await foreach (var item in channel.Reader.ReadAllAsync(token))
            {
                using var ownedBitmap = item.AreaBitmap;
                if (item.Error is not null)
                {
                    run.Note(page.Id, item.Region.Id, job.Step, item.Error);
                    continue;
                }
                if (item.IsTiled)
                {
                    var tiled = await PrepareTiledCleanRegionAsync(run, job, page, item.Region, pageSeg, pageBitmap, includePreview, timingLock, token);
                    if (tiled.Length > 0) entries.AddRange(tiled);
                    continue;
                }
                var entry = await PrepareCleanRegionAsync(run, job, page, item, includePreview, entries, timingLock, token);
                if (entry is not null) entries.Add(entry);
            }
            await producer;
        }
        finally
        {
            producerCts.Cancel();
            while (channel.Reader.TryRead(out var leftover))
                leftover.AreaBitmap?.Dispose();
            try { await producer; } catch (OperationCanceledException) { }
        }
        if (entries.Count == 0 && regions.Length == 1 && run.Recipe.Clean == StepPolicy.Automatic &&
            run.Notes.FirstOrDefault(n => n.PageId == page.Id && n.RegionId == regions[0].Id &&
                n.Step == job.Step && n.Message is CleanResidue.Empty or CleanResidue.Protected) is { } empty)
            job.Error = empty.Message;
        return entries.Count == 0 ? null : new() { Clean = entries.ToArray() };
    }

    private async Task<WorkflowCleanDraft[]> PrepareTiledCleanRegionAsync(
        WorkflowRun run,
        WorkflowJob job,
        PageDocument page,
        SourceRegion region,
        PageSegmentationMap? pageSeg,
        SKBitmap? pageBitmap,
        bool includePreview,
        object timingLock,
        CancellationToken token)
    {
        try
        {
            var refine = run.McpStep || run.Recipe.Clean == StepPolicy.Automatic;
            var results = await MeasureWorkflowAsync(
                () => LocalClean.CleanRegionAutoAsync(page, region, pageSeg, token, includePreview: includePreview, refineMask: refine, predecodedSource: pageBitmap),
                elapsed => { lock (timingLock) job.Timing.Clean += elapsed; });
            if (results.Length == 0)
            {
                job.Error = "บางกรอบไม่มีมาสก์ข้อความ";
                if (run.Recipe.Clean == StepPolicy.Automatic) run.Note(page.Id, region.Id, job.Step, CleanResidue.Empty);
                return [];
            }
            var drafts = new List<WorkflowCleanDraft>(results.Length);
            foreach (var result in results)
            {
                lock (timingLock)
                {
                    switch (result.Backend)
                    {
                        case CleanBackend.FlatFill: job.Timing.FlatFills++; break;
                        case CleanBackend.Gpu: job.Timing.GpuCleans++; break;
                        case CleanBackend.Cpu: job.Timing.CpuCleans++; break;
                    }
                    if (result.FellBackToCpu) job.Timing.GpuFallbacks++;
                }
                var patch = result.Patch;
                var (tileAreaBytes, tileMaskBytes) = await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    using var crop = SkiaBuffers.CropPageWithPatches(page, patch.X, patch.Y, patch.X + patch.Width, patch.Y + patch.Height, token);
                    using var areaPng = crop.Encode(SKEncodedImageFormat.Png, 100);
                    var mask = new byte[patch.Width * patch.Height];
                    using var patchBmp = SkiaBuffers.DecodeBitmap(patch.Image);
                    if (patchBmp is not null && patchBmp.Width == patch.Width && patchBmp.Height == patch.Height)
                    {
                        var span = SkiaBuffers.BgraSpan(patchBmp);
                        var rowBytes = patchBmp.RowBytes;
                        for (var y = 0; y < patch.Height; y++)
                        {
                            token.ThrowIfCancellationRequested();
                            var srcRow = span.Slice(y * rowBytes, patch.Width * 4);
                            var dstRow = mask.AsSpan(y * patch.Width, patch.Width);
                            for (var x = 0; x < patch.Width; x++)
                                if (srcRow[x * 4 + 3] != 0) dstRow[x] = 255;
                        }
                    }
                    return (areaPng.ToArray(), mask);
                }, token);
                drafts.Add(new WorkflowCleanDraft(region, patch.X, patch.Y, patch.Width, patch.Height,
                    await _automationCache!.PutAsync(tileAreaBytes, token),
                    await _automationCache.PutAsync(tileMaskBytes, token),
                    await _automationCache.PutAsync(patch.Image.ToArray(), token),
                    !includePreview ? "" : await _automationCache.PutAsync(result.Preview, token),
                    patch.Id, Residue: result.Residue, ReviewOutline: result.ReviewOutline && run.Recipe.Clean == StepPolicy.Automatic));
            }
            return drafts.ToArray();
        }
        catch (CleanException ex) when (run.Recipe.Clean == StepPolicy.Automatic)
        {
            run.Note(page.Id, region.Id, job.Step, ex.Message);
            return [];
        }
    }

    // Isolated per-region clean execution helper so tiled CleanResult[] integration stays localized at merge.
    private async Task<WorkflowCleanDraft?> PrepareCleanRegionAsync(
        WorkflowRun run,
        WorkflowJob job,
        PageDocument page,
        PreparedCleanMask item,
        bool includePreview,
        IReadOnlyList<WorkflowCleanDraft> priorEntries,
        object timingLock,
        CancellationToken token)
    {
        var region = item.Region;
        var area = item.Area!;
        var mask = item.Mask!;
        var areaBitmap = item.AreaBitmap;
        try
        {
            if (!mask.Any(b => b != 0))
            {
                job.Error = "บางกรอบไม่มีมาสก์ข้อความ";
                if (run.Recipe.Clean == StepPolicy.Automatic) run.Note(page.Id, region.Id, job.Step,
                    item.Expected!.Any(b => b != 0) ? CleanResidue.Protected : CleanResidue.Empty);
                return null;
            }
            var result = await MeasureWorkflowAsync(() => LocalClean.GenerateForDetectedTextAsync(area, region, mask, token, includePreview: includePreview, predecodedSource: areaBitmap),
                elapsed => { lock (timingLock) job.Timing.Clean += elapsed; });
            if (run.McpStep && region.Kind == TextRegionKind.Balloon)
            {
                result = await Task.Run(() => ResidualInk.RepairDialogue(area, region, page, result, token, areaBitmap), token);
                foreach (var prior in priorEntries.Where(e => e.Included && e.Region.Kind == TextRegionKind.Balloon &&
                    e.Region.X < region.X + region.Width && e.Region.X + e.Region.Width > region.X &&
                    e.Region.Y < region.Y + region.Height && e.Region.Y + e.Region.Height > region.Y))
                    result = await Task.Run(() => ResidualInk.MergeOverlap(area, result,
                        new CleanPatch(prior.PatchId, prior.X, prior.Y, prior.Width, prior.Height,
                            _automationCache!.Read(prior.PatchHash)), token), token);
            }
            var isOutside = !region.IsBalloonTarget();
            bool checkDamage = (run.McpStep || run.Recipe.Clean == StepPolicy.Automatic && isOutside) &&
                result.Backend != CleanBackend.FlatFill;
            var inspection = await Task.Run(() => ResidualInk.Inspect(area, region, result, token, areaBitmap, checkDamage, item.Expected), token);
            if (isOutside && inspection.Residue && !inspection.Damaged && areaBitmap is not null)
            {
                result = await LocalClean.TryRetryOutsideResidueAsync(page, region, area, areaBitmap, mask, item.Expected!, result, includePreview, token);
                inspection = await Task.Run(() => ResidualInk.Inspect(area, region, result, token, areaBitmap, checkDamage, item.Expected), token);
            }
            if (inspection.Damaged)
            {
                job.Error = "พื้นภาพอาจเสียหายหลัง Clean";
                run.Note(page.Id, region.Id, job.Step, "damagedBackground · เก็บภาพเดิมไว้ ตรวจคำแปลที่ซ้อนต้นฉบับ");
                return null;
            }
            lock (timingLock)
            {
                switch (result.Backend)
                {
                    case CleanBackend.FlatFill: job.Timing.FlatFills++; break;
                    case CleanBackend.Gpu: job.Timing.GpuCleans++; break;
                    case CleanBackend.Cpu: job.Timing.CpuCleans++; break;
                }
                if (result.FellBackToCpu) job.Timing.GpuFallbacks++;
            }
            var draftArea = area;
            var draftMask = mask;
            if (item.OutputTile is { } outputTile &&
                (area.X != outputTile.X || area.Y != outputTile.Y || area.Width != outputTile.Width || area.Height != outputTile.Height))
            {
                result = await Task.Run(() => LocalClean.CropResultToTile(result, area, outputTile, includePreview, areaBitmap), token);
                var sliced = await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    var ox = outputTile.X - area.X;
                    var oy = outputTile.Y - area.Y;
                    using var crop = new SKBitmap(outputTile.Width, outputTile.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
                    if (areaBitmap is not null)
                    {
                        using var canvas = new SKCanvas(crop);
                        canvas.Clear(SKColors.White);
                        canvas.DrawBitmap(areaBitmap, new SKRect(ox, oy, ox + outputTile.Width, oy + outputTile.Height), new SKRect(0, 0, outputTile.Width, outputTile.Height));
                    }
                    using var areaPng = crop.Encode(SKEncodedImageFormat.Png, 100);
                    var subMask = new byte[outputTile.Width * outputTile.Height];
                    for (var y = 0; y < outputTile.Height; y++)
                    {
                        var srcY = oy + y;
                        if (srcY < 0 || srcY >= area.Height) continue;
                        var copyX0 = Math.Max(0, -ox);
                        var copyX1 = Math.Min(outputTile.Width, area.Width - ox);
                        if (copyX1 <= copyX0) continue;
                        mask.AsSpan(srcY * area.Width + (ox + copyX0), copyX1 - copyX0)
                            .CopyTo(subMask.AsSpan(y * outputTile.Width + copyX0, copyX1 - copyX0));
                    }
                    return (Area: new CleanArea(outputTile.X, outputTile.Y, outputTile.Width, outputTile.Height, areaPng.ToArray()), Mask: subMask);
                }, token);
                draftArea = sliced.Area;
                draftMask = sliced.Mask;
            }
            return new WorkflowCleanDraft(region, draftArea.X, draftArea.Y, draftArea.Width, draftArea.Height,
                await _automationCache!.PutAsync(draftArea.Image, token),
                await _automationCache.PutAsync(draftMask, token),
                await _automationCache.PutAsync(result.Patch.Image.ToArray(), token),
                !includePreview ? "" : await _automationCache.PutAsync(result.Preview, token),
                result.Patch.Id, Residue: inspection.Residue,
                ReviewOutline: item.ReviewOutline && run.Recipe.Clean == StepPolicy.Automatic);
        }
        catch (CleanException ex) when (run.Recipe.Clean == StepPolicy.Automatic)
        {
            run.Note(page.Id, region.Id, job.Step, ex.Message);
            return null;
        }
    }

    internal static bool CanClean(WorkflowRun run, PageDocument page, SourceRegion region)
    {
        if (region.Kind == TextRegionKind.BackgroundText) return false;
        // A standalone manual Clean can intentionally clear artwork before lettering.
        var automatic = run.MissingCleanOnly || run.McpStep || run.InWorkspace && !run.SingleStep && run.Recipe.Clean == StepPolicy.Automatic || run.Recipe.Translate != StepPolicy.Skip ||
            run.Recipe.Clean == StepPolicy.Automatic &&
                (run.Recipe.Read != StepPolicy.Skip || run.Recipe.Detect != StepPolicy.Skip ||
                 run.InWorkspace && !run.SingleStep && run.Settings.McpEnabled);
        if (!automatic) return true;
        if (!LocalClean.HasReplacement(page, region))
        {
            run.Note(page.Id, region.Id, WorkflowStep.Clean, "ยังไม่มีต้นฉบับหรือคำแปล · เก็บภาพเดิมไว้");
            return false;
        }
        return LocalClean.NeedsClean(page, region);
    }

    private static async Task<T> MeasureWorkflowAsync<T>(Func<Task<T>> work, Action<TimeSpan> record)
    {
        var started = Stopwatch.GetTimestamp();
        try { return await work(); }
        finally { record(Stopwatch.GetElapsedTime(started)); }
    }

    private bool ApplyAutomationDraft(WorkflowJob job, WorkflowPayload payload)
    {
        var run = _automationRun!; var page = Document.Pages.FirstOrDefault(p => p.Id == job.PageId);
        if (page is null || run.DocumentId != Document.DocumentId || _removedAutomationPages.Contains(page.Id) ||
            ArtworkHash(page) != job.ArtworkStamp || job.Step != WorkflowStep.Read && AutomationStamp(job.Step, page) != job.InputStamp)
        { job.State = WorkflowJobState.Skipped; job.Error = "ข้อมูลต้นทางเปลี่ยน · เก็บงานที่แก้ไว้"; return false; }
        _applyingAutomation = true;
        try
        {
            bool applied;
            switch (job.Step)
            {
                case WorkflowStep.Detect:
                    var regions = payload.Regions.Where((_, i) => payload.Included.ElementAtOrDefault(i)).ToImmutableArray();
                    if (page.Regions.Length + regions.Length > EditorDocument.MaxRegions) { job.Error = "หน้านี้จะเกิน 1,000 กรอบ · ลดกรอบที่เลือก"; return false; }
                    applied = regions.IsEmpty || Document.TryAddDetectedRegions(new(Document.DocumentId, page), regions);
                    break;
                case WorkflowStep.Read:
                    var readable = payload.Readings.Where(r => !r.Applied && !r.Skipped && !string.IsNullOrWhiteSpace(r.Text) &&
                        !(run.Recipe.Read == StepPolicy.Automatic && run.CompareSource && !string.IsNullOrWhiteSpace(r.Target.Source)) &&
                        Document.IsCurrentOcrTarget(r.Target with { DocumentId = Document.DocumentId })).ToArray();
                    applied = readable.Length == 0 || Document.TryApplyOcrBatch(readable.Select(r => (r.Target with { DocumentId = Document.DocumentId }, r.Text)).ToArray());
                    if (applied && run.Recipe.Read == StepPolicy.Automatic)
                        foreach (var row in readable)
                            if (row.Columns is { } choice && row.Text == choice.Original && !row.Edited)
                                run.Note(page.Id, row.Target.RegionId, WorkflowStep.Read,
                                    choice.Retry ? "OneOCR มีผลอ่านซ้ำ · ตรวจภาพก่อนใช้ คำแปลเดิมยังอยู่" :
                                    "OneOCR มีผลจัดคอลัมน์ให้ตรวจ · เทียบกับภาพก่อนใช้ คำแปลเดิมจะยังอยู่",
                                    choice.Alternative, row.Target with { Source = row.Text });
                    break;
                case WorkflowStep.Translate:
                    if (payload.TranslationTarget is not { } captured || payload.Translation is not { } reply || payload.Reference is not { } reference) return false;
                    var target = captured with { DocumentId = Document.DocumentId, Frames = [.. captured.Frames.Select(f => f with { Target = f.Target with { DocumentId = Document.DocumentId } })] };
                    applied = ApplyPageTranslation(target, reply, reference, run.Settings.Google.Language, true, run.Settings.DefaultFontFamily, out var overflows,
                        fitNewLettering: false, appearances: payload.LetteringAppearances, preserveSceneText: true);
                    if (applied)
                    {
                        var current = Document.Pages.First(p => p.Id == page.Id);
                        foreach (var frame in target.Frames.Where(f => f.Translate))
                        {
                            var id = frame.Target.RegionId is { } regionId ? current.Regions.First(r => r.Id == regionId).TextId : frame.Target.TextId;
                            if (id is not { } textId) continue;
                            run.UpdatedTexts.Add(textId);
                            if (run.Recipe.Fit == StepPolicy.Review && !page.Texts.Any(t => t.Id == textId))
                                run.NewLetteringStamps[textId] = PageTranslation.Hash(current.Texts.First(t => t.Id == textId));
                        }
                        if (overflows) job.Error = "ข้อความยังล้น · ปรับให้พอดีก่อนส่งออก";
                    }
                    break;
                case WorkflowStep.Clean:
                    var clean = payload.Clean.Where(c => c.Included &&
                        page.Regions.FirstOrDefault(r => r.Id == c.Region.Id) is { } currentRegion &&
                        currentRegion == c.Region && CanClean(run, page, currentRegion)).ToArray();
                    if (clean.Any(c => c.PatchHash.Length != 64)) { job.Error = "มาสก์เปลี่ยน · สร้างตัวอย่างใหม่ก่อนรับ"; return false; }
                    // Transparent patches overlap only at painted pixels. Preserve the bubble's
                    // background where a nearby caption or sound effect crosses its mask.
                    var patches = clean.OrderBy(c => c.Region.Kind == TextRegionKind.Balloon)
                        .Select(c => (new CleanTarget(Document.DocumentId, page, c.Region),
                            new CleanPatch(c.PatchId, c.X, c.Y, c.Width, c.Height, _automationCache!.Read(c.PatchHash)))).ToArray();
                    applied = patches.Length == 0 || Document.TryApplyCleanBatch(patches);
                    if (applied && patches.Length > 0)
                    {
                        var updated = Document.Pages.First(p => p.Id == page.Id);
                        foreach (var group in clean.GroupBy(c => c.Region.Id))
                            run.UpdateResidue(updated, group.First().Region, group.Any(c => c.Residue), group.Any(c => c.ReviewOutline));
                    }
                    break;
                default:
                    applied = (payload.FitPage is null || ReferenceEquals(payload.FitPage, page)) &&
                        (payload.BalloonLayouts.Count == 0 || payload.FitGeometryStamp == PageTranslation.GeometryStamp(page)) &&
                        Document.TryApplyWorkflowFit(page.Id, payload.FitTargets, payload.FontSizes, payload.VerticalShifts, payload.BalloonLayouts);
                    break;
            }
            job.State = applied ? WorkflowJobState.Applied : WorkflowJobState.Skipped;
            if (!applied) job.Error = "ผลไม่ตรงกับข้อมูลปัจจุบัน";
            job.OutputStamp = AutomationStamp(job.Step, Document.Pages.First(p => p.Id == page.Id));
            return applied;
        }
        finally { _applyingAutomation = false; }
    }
}
