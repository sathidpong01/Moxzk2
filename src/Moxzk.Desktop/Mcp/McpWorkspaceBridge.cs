using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Threading;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;
using SkiaSharp;

namespace Moxzk.Desktop.Mcp;

public sealed partial class McpWorkspaceBridge
{
    internal const int PacketSummaryMaxCharacters = PageTranslation.MemoryCharacters;
    internal const int PacketSummaryRecentPageLimit = PageTranslation.SummaryRecentPageLimit;
    internal const int PacketSummaryRecentEntryMaxCharacters = PageTranslation.SummaryRecentEntryMaxCharacters;
    internal const int PacketSummaryOlderEntryMaxCharacters = PageTranslation.SummaryOlderEntryMaxCharacters;
    internal const int MaxBatchPages = McpProtocol.BatchPages;
    internal const int DefaultFullPageVisualMaxWidth = 720;
    internal const int DefaultRegionVisualMaxWidth = 1280;
    internal const int FullPageVisualJpegQuality = 78;
    internal const int ReviewSheetJpegQuality = 82;

    private const string EditingGuardMessage = "ผู้ใช้กำลังแก้ไขหน้านี้อยู่ กรุณารอสักครู่แล้วลองใหม่";

    private const string ThaiLetteringInstruction = PageTranslation.McpThaiGuidanceInstruction + "\n" + SpeechCue.Instruction;

    private readonly MainWindow _window;

    internal McpWorkspaceBridge(MainWindow window) => _window = window;

    private readonly AssistantRunPlan? _plan;
    private const string OutsidePlan = "รอบงาน หน้า หรือขั้นตอนไม่ตรงกับที่อนุญาต · ตรวจงานบน Canvas";
    private McpWorkspaceBridge(MainWindow window, AssistantRunPlan? plan) : this(window) => _plan = plan;
    private bool Allowed(PageDocument page, WorkflowStep step) =>
        _window.AssistantPlan == _plan && (_plan is null || _plan.Allows(page, step));

    private bool CanEditSourceText(PageDocument page) =>
        _window.AssistantPlan == _plan && (_plan is null || _plan.Current(page) &&
            _plan.Recipe.Read == StepPolicy.Automatic &&
            _plan.Allows(page, WorkflowStep.Translate));

    private bool CanEditRegions(PageDocument page) =>
        CanEditSourceText(page) && (_plan is null || _plan.Recipe.Detect == StepPolicy.Automatic);

    public async Task<McpWireResponse> HandleAsync(McpWireRequest request, CancellationToken token = default)
    {
        var access = await Dispatcher.UIThread.InvokeAsync(() =>
            (Matches: _window.MatchAssistant(request.AssistantRunId), Plan: _window.AssistantPlan));
        if (!access.Matches) return McpWireResponse.Failure(OutsidePlan);
        if (access.Plan is { } plan)
        {
            if (request.Action == McpActions.UpdateStoryContext ||
                request.Arguments is { ValueKind: JsonValueKind.Object } args && !InScope(args, plan))
                return McpWireResponse.Failure(OutsidePlan);
        }
        return await new McpWorkspaceBridge(_window, access.Plan).DispatchAsync(request, token).ConfigureAwait(false);
    }

    private static bool InScope(JsonElement args, AssistantRunPlan plan)
    {
        if (TryGetGuid(args, "pageId", out var pageId) && !plan.PageIds.Contains(pageId)) return false;
        if (TryGetBool(args, "replaceExisting", out var replace) && replace) return false;
        if (args.TryGetProperty("pageIds", out var ids) && ids.ValueKind == JsonValueKind.Array &&
            ids.EnumerateArray().Any(id => id.ValueKind != JsonValueKind.String || !id.TryGetGuid(out var value) || !plan.PageIds.Contains(value))) return false;
        return !args.TryGetProperty("pages", out var pages) || pages.ValueKind != JsonValueKind.Array ||
            pages.EnumerateArray().All(item => item.ValueKind == JsonValueKind.Object && InScope(item, plan));
    }

    private Task<McpWireResponse> DispatchAsync(McpWireRequest request, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(request.Action))
            return Task.FromResult(McpWireResponse.Failure("ไม่ได้ระบุชื่อคำสั่ง (action)"));

        return request.Action switch
        {
            McpActions.GetProjectOverview => GetProjectOverviewAsync(token),
            McpActions.GetStoryContext => GetStoryContextAsync(token),
            McpActions.UpdateStoryContext => UpdateStoryContextAsync(request.Arguments, token),
            McpActions.GetPageTranslationPacket => GetPageTranslationPacketAsync(request.Arguments, token),
            McpActions.GetPagesTranslationPacket => GetPagesTranslationPacketAsync(request.Arguments, token),
            McpActions.GetPagesVisualContext => VisualBatchAsync(request.Arguments, false, token),
            McpActions.ReviewRenderedPages => VisualBatchAsync(request.Arguments, true, token),
            McpActions.ApplyVisualReview => ApplyVisualReviewAsync(request.Arguments, token),
            McpActions.GetVisualContext => GetVisualContextAsync(request.Arguments, token),
            McpActions.UpdateSourceText => UpdateSourceTextAsync(request.Arguments, token),
            McpActions.PreserveArtwork => DeleteRegionAsync(request.Arguments, token, preserve: true),
            McpActions.DeleteRegion => DeleteRegionAsync(request.Arguments, token),
            McpActions.ApplyPageTranslation => ApplyPageTranslationAsync(request.Arguments, token),
            McpActions.ApplyPagesTranslation => ApplyPagesTranslationAsync(request.Arguments, token),
            McpActions.AdjustLettering => AdjustLetteringAsync(request.Arguments, token),
            McpActions.RunLocalStep => RunLocalStepAsync(request.Arguments, token),
            McpActions.FocusCanvasTarget => FocusCanvasTargetAsync(request.Arguments, token),
            _ => Task.FromResult(McpWireResponse.Failure($"ไม่รองรับคำสั่ง MCP: {request.Action}"))
        };
    }

    private async Task<McpWireResponse> GetProjectOverviewAsync(CancellationToken token)
    {
        var snapshot = await Dispatcher.UIThread.InvokeAsync(() => (
            DocumentId: _window.Document.DocumentId, ProjectName: _window.McpProjectName, SelectedPageId: _window.Document.SelectedPageId,
            Language: _window.McpLanguage, IsProcessing: _window.McpIsBusyOrProcessing, Story: _window.Document.Story, Pages: _window.Document.Pages,
            Reviews: _plan?.AwaitingReview.ToDictionary(id => id, id => _window.PipelineStatus(id) ?? "ready")));
        var pages = await Task.Run(() =>
        {
            var list = new List<object>(snapshot.Pages.Length);
            for (var i = 0; i < snapshot.Pages.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var page = snapshot.Pages[i];
                if (_plan is not null && !_plan.PageIds.Contains(page.Id)) continue;
                list.Add(new
                {
                    pageId = page.Id, index = i + 1, name = page.Name, pixelWidth = page.PixelWidth, pixelHeight = page.PixelHeight,
                    reviewState = snapshot.Reviews?.GetValueOrDefault(page.Id),
                    resumeAt = _plan?.StartSteps.TryGetValue(page.Id, out var start) == true
                        ? start == WorkflowStep.Read ? "ocr" : start.ToString().ToLowerInvariant()
                        : null,
                    workCounts = WorkCounts(page, WorkRecipe),
                    regionCount = page.Regions.Length,
                    blankSourceCount = page.Regions.Count(r => r.Kind != TextRegionKind.BackgroundText && string.IsNullOrWhiteSpace(r.Source)),
                    pendingTranslationCount = PageTranslation.Frames(snapshot.DocumentId, page).Count(f => f.Translate),
                    visualReviewCount = page.Regions.Count(r => NeedsImage(page, r)),
                    cleanWithoutTranslation = CleanWithoutTranslation(page),
                    translationWithoutClean = TranslationWithoutClean(page),
                    translatedCount = page.Texts.Count(t => !string.IsNullOrWhiteSpace(t.Text)),
                    overflowCount = page.Texts.Count(t => TextFitting.Overflows(page, t))
                });
            }
            return list;
        }, token).ConfigureAwait(false);
        return McpWireResponse.SuccessJson(new
        {
            documentId = snapshot.DocumentId, projectName = snapshot.ProjectName,
            selectedPageId = _plan is null || snapshot.SelectedPageId is { } selected && _plan.PageIds.Contains(selected) ? snapshot.SelectedPageId : null,
            language = snapshot.Language, isProcessing = snapshot.IsProcessing,
            storySummary = new
            {
                hasNotes = !string.IsNullOrWhiteSpace(snapshot.Story.Notes),
                hasGlossary = !string.IsNullOrWhiteSpace(snapshot.Story.Glossary),
                accumulate = snapshot.Story.Accumulate,
                memoryCount = snapshot.Story.Memories.Length,
                hasStoryBible = snapshot.Story.HasBible,
                storyBibleChars = snapshot.Story.Bible?.TotalLength ?? 0
            },
            pages
        });
    }

    private async Task<McpWireResponse> GetStoryContextAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var (documentId, story) = await Dispatcher.UIThread.InvokeAsync(() => (_window.Document.DocumentId, _window.Document.Story));
        return McpWireResponse.SuccessJson(new
        {
            documentId, notes = story.Notes, glossary = story.Glossary, accumulate = story.Accumulate,
            storyBible = SerializeStoryBible(story.Bible),
            memories = story.Memories.Select(m => new { pageId = m.PageId, summary = m.Summary, terms = m.Terms.Select(t => new { source = t.Source, translation = t.Translation }).ToArray() }).ToArray()
        });
    }

    private async Task<McpWireResponse> UpdateStoryContextAsync(JsonElement? args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!TryGetGuid(args, "documentId", out var documentId)) return McpWireResponse.Failure("กรุณาระบุ documentId ให้ถูกต้อง");
        var hasNotes = TryGetString(args, "notes", out var notes);
        var hasGlossary = TryGetString(args, "glossary", out var glossary);
        var hasAccumulate = TryGetBool(args, "accumulate", out var accumulate);
        var hasBible = args is { ValueKind: JsonValueKind.Object } argObj && argObj.TryGetProperty("storyBible", out _);
        StoryBible? bibleUpdate = null;
        if (hasBible && !TryParseStoryBible(args, out bibleUpdate, out var bibleErr))
            return McpWireResponse.Failure(bibleErr);
        if (!hasNotes && !hasGlossary && !hasAccumulate && !hasBible) return McpWireResponse.Failure("ต้องระบุอย่างน้อยหนึ่งฟิลด์ (notes, glossary, accumulate, storyBible)");
        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_window.Document.DocumentId != documentId) return McpWireResponse.Failure("documentId ไม่ตรงกับโปรเจกต์ที่เปิดอยู่");
            if (_window.McpIsBusyOrProcessing) return McpWireResponse.Failure("แอปกำลังประมวลผลอยู่ กรุณารอให้เสร็จก่อน");
            var current = _window.Document.Story;
            var nextBible = hasBible
                ? StoryBible.Normalize(bibleUpdate is null ? null : (current.Bible ?? StoryBible.Empty).Merge(bibleUpdate))
                : current.Bible;
            var next = current with
            {
                Notes = hasNotes ? notes ?? "" : current.Notes,
                Glossary = hasGlossary ? glossary ?? "" : current.Glossary,
                Accumulate = hasAccumulate ? accumulate : current.Accumulate,
                Bible = nextBible
            };
            try { next.Validate(); }
            catch (InvalidDataException ex) { return McpWireResponse.Failure(ex.Message); }
            _window.Document.UpdateStory(next);
            return McpWireResponse.SuccessJson(new
            {
                updated = true, documentId,
                hasNotes = !string.IsNullOrWhiteSpace(next.Notes),
                hasGlossary = !string.IsNullOrWhiteSpace(next.Glossary),
                accumulate = next.Accumulate,
                hasStoryBible = next.HasBible,
                storyBibleChars = next.Bible?.TotalLength ?? 0
            });
        });
    }

    private static object SerializePacketFrame(PacketFrameEntry f, object id, bool omitEmptyTranslation, FrameStatus work) => new
    {
        id, work,
        source = f.Source,
        existingTranslation = omitEmptyTranslation && string.IsNullOrEmpty(f.ExistingTranslation) ? null : f.ExistingTranslation,
        translate = f.Translate,
        kind = f.Kind,
        x = Math.Round(f.X, 1),
        y = Math.Round(f.Y, 1),
        width = Math.Round(f.Width, 1),
        height = Math.Round(f.Height, 1),
        estimatedThaiChars = f.EstimatedThaiChars,
        blankSource = f.BlankSource,
        needsVisualOcr = f.NeedsVisualOcr,
        ocrNote = f.OcrNote
    };

    // Keep source-less lettering available for proofreading without changing f1..fN.
    private static object[]? AdditionalLettering(PageDocument page, List<PacketFrameEntry> frames, Dictionary<Guid, FrameStatus> work)
    {
        var included = frames.Select(f => f.Id).ToHashSet();
        var texts = page.Texts.ToDictionary(t => t.Id);
        var extra = new List<object>();
        foreach (var (id, status) in work)
            if (!included.Contains(id) && status.TextId is { } textId && texts.TryGetValue(textId, out var text) &&
                !string.IsNullOrWhiteSpace(text.Text))
                extra.Add(new { work = status, existingTranslation = text.Text, translate = false, text.X, text.Y });
        return extra.Count == 0 ? null : extra.ToArray();
    }

    private static object SerializeOwner(TranslationReference reference) => new
    {
        notes = reference.Owner.Notes,
        glossary = reference.Owner.Glossary,
        accumulate = reference.Owner.Accumulate
    };

    private static object SerializeSummaryMeta(BoundedSummaryResult s) => new
    {
        totalPages = s.TotalPages,
        includedPages = s.IncludedPages,
        compactedPages = s.CompactedPages,
        omittedPages = s.OmittedPages,
        truncated = s.Truncated,
        maxCharacters = s.MaxCharacters
    };

    private string? ValidateActiveDocumentPage(Guid documentId, Guid pageId, out PageDocument? page, bool requireIdle = true, bool guardEdit = true)
    {
        page = null;
        if (_window.Document.DocumentId != documentId) return "documentId ไม่ตรงกับโปรเจกต์ที่เปิดอยู่";
        if (requireIdle && _window.McpIsBusyOrProcessing) return "แอปกำลังประมวลผลอยู่ กรุณารอให้เสร็จก่อน";
        if (guardEdit && _window.McpIsUserEditingSelectedPage(pageId)) return EditingGuardMessage;
        page = _window.Document.Pages.FirstOrDefault(p => p.Id == pageId);
        return page is null ? "ไม่พบหน้าที่ระบุ" : null;
    }

    private async Task<McpWireResponse> GetPageTranslationPacketAsync(JsonElement? args, CancellationToken token)
    {
        var replaceExisting = TryGetBool(args, "replaceExisting", out var replaceFlag) && replaceFlag;
        var compact = TryGetBool(args, "compact", out var compactFlag) && compactFlag;
        var snapshot = await Dispatcher.UIThread.InvokeAsync(() => (
            DocumentId: _window.Document.DocumentId, Pages: _window.Document.Pages, SelectedPageId: _window.Document.SelectedPageId,
            Story: _window.Document.Story, Language: _window.McpLanguage,
            CleanNotes: CleanNotes(),
            ReadNotes: _window.AutomationRun?.Notes.Where(n => !n.Reviewed && n.Step == WorkflowStep.Read && n.RegionId is not null).ToArray() ?? []));

        var (page, pageIndex) = ResolvePage(snapshot.Pages, snapshot.SelectedPageId, args);
        if (page is null || _plan is not null && !_plan.PageIds.Contains(page.Id))
            return McpWireResponse.Failure("ไม่พบหน้าที่ระบุในโปรเจกต์ปัจจุบัน");

        var packet = await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var target = PageTranslation.Capture(snapshot.DocumentId, snapshot.Pages, page.Id, replaceExisting: replaceExisting);
            var reference = PageTranslation.Reference(snapshot.Pages, snapshot.Story, page.Id, snapshot.Language);
            var boundedSummary = BuildBoundedAutomaticSummary(CollectPriorSummaries(snapshot.Pages, snapshot.Story, page.Id, snapshot.Language));
            var orderedFrames = BuildOrderedPacketFrames(target, page, ComfortableDialogueFontSize(page.PixelWidth), BuildReadNoteMap(snapshot.ReadNotes, page));
            var work = DescribeWork(page, WorkRecipe, snapshot.CleanNotes);
            return new
            {
                documentId = snapshot.DocumentId, pageId = page.Id, pageIndex = pageIndex + 1, pageName = page.Name,
                sourceStamp = target.SourceStamp, packetStamp = PacketStamp(snapshot.DocumentId, page, orderedFrames),
                prefixStamp = compact ? null : reference.PrefixStamp, ownerStamp = compact ? null : reference.OwnerStamp,
                language = snapshot.Language,
                defaultFontSize = Math.Round(TextObject.InitialFontSize(page.PixelWidth), 1),
                readableMinFontSize = Math.Round(ReadableMinimumFontSize(page.PixelWidth), 1),
                thaiGuidance = ThaiLetteringInstruction,
                owner = compact ? null : SerializeOwner(reference),
                storyBible = SerializeStoryBible(reference.Owner.Bible),
                automatic = new
                {
                    summary = boundedSummary.Summary,
                    summaryMeta = SerializeSummaryMeta(boundedSummary),
                    terms = reference.Terms.Select(t => new { source = t.Source, translation = t.Translation }).ToArray(),
                    neighboringDialogue = reference.NeighboringDialogue
                },
                visualReview = VisualReview(page),
                reviewCandidates = ReviewCandidates(snapshot.ReadNotes, page),
                additionalLettering = AdditionalLettering(page, orderedFrames, work),
                frames = orderedFrames.Select(f => SerializePacketFrame(f, f.Id, compact, work[f.Id])).ToArray()
            };
        }, token).ConfigureAwait(false);
        return McpWireResponse.SuccessJson(packet);
    }

    private async Task<McpWireResponse> GetPagesTranslationPacketAsync(JsonElement? args, CancellationToken token)
    {
        if (!TryGetGuid(args, "documentId", out var documentId))
            return McpWireResponse.Failure("กรุณาระบุ documentId ให้ถูกต้อง");
        var replaceExisting = TryGetBool(args, "replaceExisting", out var replaceFlag) && replaceFlag;
        var compact = TryGetBool(args, "compact", out var compactFlag) && compactFlag;
        if (args is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty("pageIds", out var idsEl) || idsEl.ValueKind != JsonValueKind.Array)
            return McpWireResponse.Failure($"กรุณาระบุ pageIds เป็นรายการ UUID (1 ถึง {MaxBatchPages} หน้า)");

        var requestedIds = new List<Guid>();
        var seen = new HashSet<Guid>();
        foreach (var item in idsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var id) || id == Guid.Empty)
                return McpWireResponse.Failure("พบ pageId ที่ไม่ถูกต้องใน pageIds");
            if (seen.Add(id)) requestedIds.Add(id);
        }
        if (requestedIds.Count == 0) return McpWireResponse.Failure("กรุณาระบุ pageIds อย่างน้อย 1 หน้า");
        if (requestedIds.Count > MaxBatchPages) return McpWireResponse.Failure($"สามารถดึงได้สูงสุด {MaxBatchPages} หน้าต่อชุด");

        var snapshot = await Dispatcher.UIThread.InvokeAsync(() => (
            DocumentId: _window.Document.DocumentId, Pages: _window.Document.Pages, Story: _window.Document.Story, Language: _window.McpLanguage,
            CleanNotes: CleanNotes(),
            ReadNotes: _window.AutomationRun?.Notes.Where(n => !n.Reviewed && n.Step == WorkflowStep.Read && n.RegionId is not null).ToArray() ?? []));
        if (snapshot.DocumentId != documentId) return McpWireResponse.Failure("documentId ไม่ตรงกับโปรเจกต์ที่เปิดอยู่");

        var resolved = new List<(PageDocument Page, int Index)>(requestedIds.Count);
        foreach (var id in requestedIds)
        {
            var foundIndex = snapshot.Pages.IndexOf(snapshot.Pages.FirstOrDefault(p => p.Id == id)!);
            if (foundIndex < 0) return McpWireResponse.Failure($"ไม่พบหน้า {id} ในโปรเจกต์ปัจจุบัน");
            resolved.Add((snapshot.Pages[foundIndex], foundIndex));
        }
        resolved.Sort((a, b) => a.Index.CompareTo(b.Index));

        var packet = await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var firstPage = resolved[0].Page;
            var reference = PageTranslation.Reference(snapshot.Pages, snapshot.Story, firstPage.Id, snapshot.Language);
            var boundedSummary = BuildBoundedAutomaticSummary(CollectPriorSummaries(snapshot.Pages, snapshot.Story, firstPage.Id, snapshot.Language));
            var mergedTerms = new Dictionary<string, MemoryTerm>(StringComparer.OrdinalIgnoreCase);
            foreach (var term in reference.Terms) mergedTerms.TryAdd(term.Source, term);

            var pagePayloads = new List<object>(resolved.Count);
            var deferredPageIds = new List<Guid>();
            var totalFrames = 0;
            foreach (var (page, pageIndex) in resolved)
            {
                token.ThrowIfCancellationRequested();
                var target = PageTranslation.Capture(snapshot.DocumentId, snapshot.Pages, page.Id, replaceExisting: replaceExisting);
                var orderedFrames = BuildOrderedPacketFrames(target, page, ComfortableDialogueFontSize(page.PixelWidth), BuildReadNoteMap(snapshot.ReadNotes, page));
                // Dynamic frame cap (~100 frames per window). Always include at least 1 page so dense pages cannot deadlock.
                if (pagePayloads.Count > 0 && totalFrames + orderedFrames.Count > McpProtocol.BatchMaxFrames)
                {
                    deferredPageIds.Add(page.Id);
                    continue;
                }
                if (deferredPageIds.Count > 0)
                {
                    deferredPageIds.Add(page.Id);
                    continue;
                }
                totalFrames += orderedFrames.Count;
                var work = DescribeWork(page, WorkRecipe, snapshot.CleanNotes);
                if (page.Id != firstPage.Id)
                    foreach (var term in PageTranslation.Reference(snapshot.Pages, snapshot.Story, page.Id, snapshot.Language).Terms)
                        mergedTerms.TryAdd(term.Source, term);
                pagePayloads.Add(new
                {
                    pageId = page.Id, pageIndex = pageIndex + 1, pageName = page.Name,
                    sourceStamp = target.SourceStamp, packetStamp = PacketStamp(snapshot.DocumentId, page, orderedFrames),
                    defaultFontSize = Math.Round(TextObject.InitialFontSize(page.PixelWidth), 1),
                    readableMinFontSize = Math.Round(ReadableMinimumFontSize(page.PixelWidth), 1),
                    visualReview = VisualReview(page),
                    reviewCandidates = ReviewCandidates(snapshot.ReadNotes, page),
                    additionalLettering = AdditionalLettering(page, orderedFrames, work),
                    frames = orderedFrames.Select((f, idx) => SerializePacketFrame(f, $"f{idx + 1}", true, work[f.Id])).ToArray()
                });
            }
            return new
            {
                documentId = snapshot.DocumentId, language = snapshot.Language, compact, shortFrameIds = true,
                batchTruncated = deferredPageIds.Count > 0,
                maxFramesPerBatch = McpProtocol.BatchMaxFrames,
                totalFrames,
                deferredPageIds = deferredPageIds.Count > 0 ? deferredPageIds : null,
                thaiGuidance = ThaiLetteringInstruction,
                owner = compact ? null : SerializeOwner(reference),
                storyBible = SerializeStoryBible(reference.Owner.Bible),
                automatic = new
                {
                    summary = boundedSummary.Summary,
                    summaryMeta = SerializeSummaryMeta(boundedSummary),
                    terms = mergedTerms.Values.Take(32).Select(t => new { source = t.Source, translation = t.Translation }).ToArray(),
                    neighboringDialogue = reference.NeighboringDialogue
                },
                pages = pagePayloads
            };
        }, token).ConfigureAwait(false);
        return McpWireResponse.SuccessJson(packet);
    }

    internal static object[]? ReviewCandidates(WorkflowNote[] notes, PageDocument page)
    {
        var candidates = notes.Where(n => n.PageId == page.Id && !n.Reviewed && n.Step == WorkflowStep.Read &&
            n.Candidate.Length > 0 && n.Target is { } t && page.Regions.Any(r => r.Id == n.RegionId &&
                r.Kind.IsOutsideBalloon() && string.IsNullOrWhiteSpace(r.Source) && r.Source == t.Source &&
                r.X == t.X && r.Y == t.Y && r.Width == t.Width && r.Height == t.Height))
            .Select(n => (object)new { regionId = n.RegionId, candidate = n.Candidate, needsVisualOcr = true }).ToArray();
        return candidates.Length == 0 ? null : candidates;
    }

    internal static Dictionary<Guid, string> BuildReadNoteMap(WorkflowNote[] readNotes, PageDocument page)
    {
        var map = new Dictionary<Guid, string>();
        foreach (var note in readNotes)
        {
            if (note.PageId != page.Id || note.RegionId is not { } rid || note.Reviewed ||
                string.IsNullOrWhiteSpace(note.Message) || page.Regions.FirstOrDefault(r => r.Id == rid) is not { } region)
                continue;
            // Derive visibility from current content so Undo/Redo restores the matching note.
            if (note.Target is { } t ? t.Source != region.Source || t.X != region.X || t.Y != region.Y ||
                t.Width != region.Width || t.Height != region.Height : !string.IsNullOrWhiteSpace(region.Source)) continue;
            map.TryAdd(rid, note.Message);
        }
        return map;
    }

    private static List<PacketFrameEntry> BuildOrderedPacketFrames(
        PageTranslationTarget target,
        PageDocument page,
        double comfortableFontSize,
        IReadOnlyDictionary<Guid, string>? readNoteByRegion)
    {
        var rawFrames = new List<PacketFrameEntry>(target.Frames.Length + 4);
        var includedRegionIds = new HashSet<Guid>();

        foreach (var frame in target.Frames)
        {
            var region = frame.Target.RegionId is { } rid ? page.Regions.FirstOrDefault(r => r.Id == rid) : null;
            var textObj = frame.Target.TextId is { } tid ? page.Texts.FirstOrDefault(t => t.Id == tid) : null;
            if (region is not null) includedRegionIds.Add(region.Id);

            var x = region?.X ?? textObj?.X ?? 0;
            var y = region?.Y ?? textObj?.Y ?? 0;
            var width = region?.Width ?? textObj?.Width ?? 0;
            var height = region?.Height ?? textObj?.Height ?? 0;
            var estimateFont = textObj?.FontSize ?? comfortableFontSize;
            var estimatedThaiChars = EstimateThaiChars(width, height, estimateFont);
            string? ocrNote = null;
            readNoteByRegion?.TryGetValue(frame.Id, out ocrNote);
            if (SuspiciousSource(frame.Source)) ocrNote ??= "ตรวจภาพ · n อาจเป็นเครื่องหมายท้ายประโยค";

            rawFrames.Add(new PacketFrameEntry(
                Id: frame.Id,
                Source: frame.Source,
                ExistingTranslation: frame.Text,
                Translate: frame.Translate,
                Kind: frame.Kind.ToString(),
                X: x,
                Y: y,
                Width: width,
                Height: height,
                EstimatedThaiChars: estimatedThaiChars,
                BlankSource: null,
                NeedsVisualOcr: null,
                OcrNote: ocrNote));
        }

        foreach (var region in page.Regions)
        {
            if (region.Kind != TextRegionKind.Balloon ||
                !string.IsNullOrWhiteSpace(region.Source) ||
                !includedRegionIds.Add(region.Id))
                continue;

            var textObj = region.TextId is { } tid ? page.Texts.FirstOrDefault(t => t.Id == tid) : null;
            var estimateFont = textObj?.FontSize ?? comfortableFontSize;
            var estimatedThaiChars = EstimateThaiChars(region.Width, region.Height, estimateFont);
            string? ocrNote = null;
            readNoteByRegion?.TryGetValue(region.Id, out ocrNote);

            rawFrames.Add(new PacketFrameEntry(
                Id: region.Id,
                Source: "",
                ExistingTranslation: textObj?.Text ?? "",
                Translate: false,
                Kind: region.Kind.ToString(),
                X: region.X,
                Y: region.Y,
                Width: region.Width,
                Height: region.Height,
                EstimatedThaiChars: estimatedThaiChars,
                BlankSource: true,
                NeedsVisualOcr: FrameWork.NeedsRead(page, region),
                OcrNote: ocrNote));
        }

        return SortMangaReadingOrder(rawFrames, f => (f.Id, f.X, f.Y, f.Width, f.Height));
    }

    private const string StalePacket = "กรอบไม่ตรงหรือขาด packetStamp · กรุณาดึงข้อมูลหน้าใหม่ก่อนใช้รหัสกรอบ";

    // Geometry and blank balloons affect short IDs but must not invalidate Story memory.
    private static string PacketStamp(Guid documentId, PageDocument page, List<PacketFrameEntry> ordered) =>
        PageTranslation.Hash(new
        {
            documentId, page.Id, page.PixelWidth, page.PixelHeight,
            regions = page.Regions.Select(r => new { r.Id, r.TextId, r.X, r.Y, r.Width, r.Height, r.Kind, r.Source, r.LineAngle, r.TextShape }),
            lettering = page.Texts.Select(t => new { t.Id, t.Angle, t.X, t.Y, t.Width, t.Height, t.FontSize,
                basis = page.TranslationSources.GetValueOrDefault(t.Id), fit = page.Evidence.Fit.GetValueOrDefault(t.Id) }),
            frames = ordered.Select(f => new { f.Id, f.X, f.Y, f.Width, f.Height, f.Kind, f.Source, f.ExistingTranslation })
        })[..32];

    private static bool MatchesPacket(JsonElement? args, Guid documentId, PageDocument page,
        List<PacketFrameEntry> ordered, bool required)
    {
        if (args is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty("packetStamp", out _))
            return !required;
        return TryGetString(args, "packetStamp", out var stamp) && stamp == PacketStamp(documentId, page, ordered);
    }

    private static bool TryResolveFrameId(JsonElement? args, Guid documentId, PageDocument page,
        string? rawId, out Guid id)
    {
        id = Guid.Empty;
        if (string.IsNullOrWhiteSpace(rawId)) return false;
        var target = PageTranslation.Capture(documentId, [page], page.Id);
        var ordered = BuildOrderedPacketFrames(target, page, ComfortableDialogueFontSize(page.PixelWidth), null);
        return MatchesPacket(args, documentId, page, ordered, !Guid.TryParse(rawId, out _)) &&
            TryFrame(rawId, ordered, out id);
    }

    private static bool TryFrame(string raw, List<PacketFrameEntry> ordered, out Guid id)
    {
        var value = raw.Trim();
        if (Guid.TryParse(value, out id)) return id != Guid.Empty;
        var digits = value.AsSpan();
        if (digits.Length > 0 && digits[0] is 'f' or 'F') digits = digits[1..];
        if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var index) ||
            index < 1 || index > ordered.Count) return false;
        id = ordered[index - 1].Id;
        return true;
    }

    private static async Task<SKBitmap> RenderOverlayAsync(PageDocument page, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var artwork = ImageImport.DecodeArtwork(page);
        using var rendered = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            token.ThrowIfCancellationRequested();
            return PageExport.Render(page, artwork);
        });
        token.ThrowIfCancellationRequested();
        var size = rendered.PixelSize;
        var pixels = new SKBitmap(size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        try
        {
            rendered.CopyPixels(new PixelRect(size), pixels.GetPixels(), pixels.ByteCount, pixels.RowBytes);
            token.ThrowIfCancellationRequested();
            return pixels;
        }
        catch { pixels.Dispose(); throw; }
    }

    private async Task<McpWireResponse> GetVisualContextAsync(JsonElement? args, CancellationToken token, long? batchBudget = null)
    {
        var hasRegionArg = TryGetString(args, "regionId", out var rawRegionId) && !string.IsNullOrWhiteSpace(rawRegionId);
        var includeOverlay = TryGetBool(args, "includeOverlay", out var overlayFlag) && overlayFlag;
        var hasRequestedMaxWidth = TryGetInt(args, "maxWidth", out var requestedMaxWidth);
        var maxWidth = hasRequestedMaxWidth
            ? Math.Clamp(requestedMaxWidth, 64, 4096)
            : (hasRegionArg ? DefaultRegionVisualMaxWidth : DefaultFullPageVisualMaxWidth);

        var snapshot = await Dispatcher.UIThread.InvokeAsync(() => (
            DocumentId: _window.Document.DocumentId,
            Pages: _window.Document.Pages,
            SelectedPageId: _window.Document.SelectedPageId,
            MaxMiB: _window.McpImageRequestMiB));

        if (TryGetGuid(args, "documentId", out var requestedDocument) && requestedDocument != snapshot.DocumentId)
            return McpWireResponse.Failure("documentId ไม่ตรงกับโปรเจกต์ที่เปิดอยู่");
        var (page, _) = ResolvePage(snapshot.Pages, snapshot.SelectedPageId, args);
        if (page is null || _plan is not null && !_plan.PageIds.Contains(page.Id))
            return McpWireResponse.Failure("ไม่พบหน้าที่ระบุในโปรเจกต์ปัจจุบัน");

        SourceRegion? region = null;
        if (hasRegionArg)
        {
            if (!TryResolveFrameId(args, snapshot.DocumentId, page, rawRegionId, out var regionId))
                return McpWireResponse.Failure(StalePacket);
            region = page.Regions.FirstOrDefault(r => r.Id == regionId);
            if (region is null)
                return McpWireResponse.Failure("ไม่พบกรอบต้นฉบับ (regionId) ที่ระบุในหน้านี้");
        }

        var sheetRegions = new List<SourceRegion>();
        if (args is { ValueKind: JsonValueKind.Object } options && options.TryGetProperty("regionIds", out var ids))
        {
            if (hasRegionArg || ids.ValueKind != JsonValueKind.Array || ids.GetArrayLength() is < 1 or > 9 ||
                !TryGetGuid(args, "pageId", out var sheetPageId) || sheetPageId != page.Id)
                return McpWireResponse.Failure("กรุณาระบุ pageId และ regionIds 1–9 กรอบ โดยไม่ส่ง regionId");
            foreach (var item in ids.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String ||
                    !TryResolveFrameId(args, snapshot.DocumentId, page, item.GetString(), out var id) ||
                    page.Regions.FirstOrDefault(r => r.Id == id) is not { } tile || sheetRegions.Contains(tile))
                    return McpWireResponse.Failure(StalePacket);
                sheetRegions.Add(tile);
            }
        }

        if (page.Artwork.IsEmpty)
            return McpWireResponse.Failure("หน้านี้ไม่มีภาพต้นฉบับ");

        return await Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            using var source = includeOverlay ? await RenderOverlayAsync(page, token).ConfigureAwait(false)
                : SKBitmap.Decode(page.Artwork.Span);
            if (source is null)
                return McpWireResponse.Failure(includeOverlay ? "เรนเดอร์ภาพพร้อมข้อความไม่สำเร็จ" : "อ่านภาพต้นฉบับไม่ได้");

            var budgetBytes = batchBudget ?? Math.Clamp(snapshot.MaxMiB, 1, 16) * 1024L * 1024 - 128 * 1024;

            if (sheetRegions.Count != 0)
                return ReviewSheet(page, source, sheetRegions, includeOverlay, maxWidth, budgetBytes, token);

            McpWireResponse EncodeVisualBlock(SKBitmap target, SKEncodedImageFormat format, int quality, string mimeType, string tooLargeError, Func<int, int, object> buildMeta)
            {
                var (bytes, renderedWidth, renderedHeight) = EncodeImageWithinBudget(target, maxWidth, budgetBytes, format, quality, token);
                if (bytes is null) return McpWireResponse.Failure(tooLargeError);
                return McpWireResponse.SuccessBlocks(
                    new McpContentBlock("image", Data: Convert.ToBase64String(bytes), MimeType: mimeType),
                    new McpContentBlock("text", Text: JsonSerializer.Serialize(buildMeta(renderedWidth, renderedHeight), McpProtocol.PayloadJson)));
            }

            if (region is not null)
            {
                var box = new SKRectI(
                    Math.Max(0, (int)Math.Floor(region.X) - 8),
                    Math.Max(0, (int)Math.Floor(region.Y) - 8),
                    Math.Min(source.Width, (int)Math.Ceiling(region.X + region.Width) + 8),
                    Math.Min(source.Height, (int)Math.Ceiling(region.Y + region.Height) + 8));

                if (box.Width < 1 || box.Height < 1)
                    return McpWireResponse.Failure("ขอบเขตกรอบไม่ถูกต้อง");

                using var crop = new SKBitmap();
                if (!source.ExtractSubset(crop, box))
                    return McpWireResponse.Failure("ตัดภาพกรอบไม่สำเร็จ");

                return EncodeVisualBlock(crop, SKEncodedImageFormat.Png, 100, "image/png",
                    "ภาพกรอบมีขนาดเกินขีดจำกัด · ลด maxWidth แล้วลองใหม่",
                    (renderedWidth, renderedHeight) => new
                    {
                        pageId = page.Id, pageName = page.Name, regionId = region.Id, includeOverlay,
                        cropX = box.Left, cropY = box.Top, cropWidth = box.Width, cropHeight = box.Height,
                        renderedWidth, renderedHeight, pageWidth = page.PixelWidth, pageHeight = page.PixelHeight
                    });
            }

            var useJpeg = !includeOverlay;
            return EncodeVisualBlock(source,
                useJpeg ? SKEncodedImageFormat.Jpeg : SKEncodedImageFormat.Png,
                useJpeg ? FullPageVisualJpegQuality : 100,
                useJpeg ? "image/jpeg" : "image/png",
                "ภาพเต็มหน้ามีขนาดเกินขีดจำกัด · ลด maxWidth แล้วลองใหม่",
                (renderedWidth, renderedHeight) => new
                {
                    pageId = page.Id, pageName = page.Name, includeOverlay,
                    renderedWidth, renderedHeight, pageWidth = page.PixelWidth, pageHeight = page.PixelHeight,
                    regions = page.Regions.Select(r => new
                    {
                        id = r.Id, x = Math.Round(r.X, 1), y = Math.Round(r.Y, 1),
                        width = Math.Round(r.Width, 1), height = Math.Round(r.Height, 1), kind = r.Kind.ToString()
                    }).ToArray()
                });
        }, token).ConfigureAwait(false);
    }

    private async Task<McpWireResponse> UpdateSourceTextAsync(JsonElement? args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (RequireDocAndPage(args, out var documentId, out var pageId) is { } idError)
            return McpWireResponse.Failure(idError);
        if (!TryGetString(args, "regionId", out var rawRegionId) || string.IsNullOrWhiteSpace(rawRegionId))
            return McpWireResponse.Failure("กรุณาระบุ regionId ให้ถูกต้อง");
        if (!TryGetString(args, "expectedSource", out var expectedSource) || expectedSource is null)
            return McpWireResponse.Failure("กรุณาระบุ expectedSource เพื่อตรวจความตรงกันของข้อมูล");
        if (!TryGetString(args, "newSource", out var newSource) || string.IsNullOrWhiteSpace(newSource))
            return McpWireResponse.Failure("newSource ต้องไม่ว่าง");
        if (newSource.Length > 20_000)
            return McpWireResponse.Failure("newSource ยาวเกิน 20,000 ตัวอักษร");

        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (ValidateActiveDocumentPage(documentId, pageId, out var page) is { } err) return McpWireResponse.Failure(err);
            if (!CanEditSourceText(page!)) return McpWireResponse.Failure(OutsidePlan);
            if (!TryResolveFrameId(args, documentId, page!, rawRegionId, out var regionId)) return McpWireResponse.Failure(StalePacket);

            var region = page!.Regions.FirstOrDefault(r => r.Id == regionId);
            if (region is null or { Kind: TextRegionKind.BackgroundText }) return McpWireResponse.Failure("ไม่พบกรอบต้นฉบับ (regionId) ที่ระบุ");
            if (!string.Equals(region.Source, expectedSource, StringComparison.Ordinal))
                return McpWireResponse.Failure("ต้นฉบับของกรอบนี้เปลี่ยนไปแล้ว (expectedSource ไม่ตรง) · กรุณาอ่านข้อมูลหน้าใหม่");

            var target = new OcrTarget(documentId, page.Id, region.Id, region.X, region.Y, region.Width, region.Height, region.Source);
            var trimmed = newSource.Trim();
            token.ThrowIfCancellationRequested();
            if (!_window.Document.TryApplyOcrBatch([(target, trimmed)]))
                return McpWireResponse.Failure("ไม่สามารถอัปเดตต้นฉบับได้เนื่องจากข้อมูลเปลี่ยนระหว่างทำงาน");

            var updatedPage = _window.Document.Pages.First(p => p.Id == page.Id);
            _plan?.Advance(updatedPage);
            return McpWireResponse.SuccessJson(new { applied = true, pageId = page.Id, regionId = region.Id, source = trimmed, sourceStamp = PageTranslation.SourceStamp(updatedPage) });
        });
    }

    private async Task<McpWireResponse> DeleteRegionAsync(JsonElement? args, CancellationToken token, bool preserve = false)
    {
        token.ThrowIfCancellationRequested();
        if (RequireDocAndPage(args, out var documentId, out var pageId) is { } idError)
            return McpWireResponse.Failure(idError);
        if (!TryGetString(args, "regionId", out var rawRegionId) || string.IsNullOrWhiteSpace(rawRegionId))
            return McpWireResponse.Failure("กรุณาระบุ regionId ให้ถูกต้อง");
        if (!TryGetString(args, "expectedSource", out var expectedSource) || expectedSource is null)
            return McpWireResponse.Failure("กรุณาระบุ expectedSource เพื่อตรวจความตรงกันของข้อมูล (ระบุ \"\" สำหรับกรอบว่าง)");

        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (ValidateActiveDocumentPage(documentId, pageId, out var page) is { } err) return McpWireResponse.Failure(err);
            if (!CanEditRegions(page!)) return McpWireResponse.Failure(OutsidePlan);
            if (!TryResolveFrameId(args, documentId, page!, rawRegionId, out var regionId)) return McpWireResponse.Failure(StalePacket);

            token.ThrowIfCancellationRequested();
            if (!_window.Document.TryRemoveSourceRegion(documentId, pageId, regionId, expectedSource, out var error, preserve))
                return McpWireResponse.Failure(error);

            var updatedPage = _window.Document.Pages.First(p => p.Id == pageId);
            _plan?.Advance(updatedPage);
            return McpWireResponse.SuccessJson(new { deleted = !preserve, preserved = preserve, pageId, regionId, remainingRegionCount = updatedPage.Regions.Length, sourceStamp = PageTranslation.SourceStamp(updatedPage) });
        });
    }

    private sealed record RawTranslatedFrame(string RawId, string Text, TextRegionKind? Kind, SpeechCue? Speech);

    private sealed record SinglePageApplyOutcome(
        bool Applied,
        Guid PageId,
        string? Error,
        object? Payload, bool Queued = false);

    private async Task<McpWireResponse> ApplyPageTranslationAsync(JsonElement? args, CancellationToken token)
    {
        if (RequireDocAndPage(args, out var documentId, out var pageId) is { } idError)
            return McpWireResponse.Failure(idError);
        if (!TryGetString(args, "sourceStamp", out var sourceStamp) || string.IsNullOrWhiteSpace(sourceStamp))
            return McpWireResponse.Failure("กรุณาระบุ sourceStamp ให้ถูกต้อง");

        var replaceExisting = TryGetBool(args, "replaceExisting", out var replaceFlag) && replaceFlag;
        var outcome = await ApplySinglePageAsync(documentId, pageId, sourceStamp, args, replaceExisting, token).ConfigureAwait(false);
        return outcome.Applied && outcome.Payload is not null
            ? McpWireResponse.SuccessJson(outcome.Payload)
            : McpWireResponse.Failure(outcome.Error ?? "ไม่สามารถใช้ผลแปลได้");
    }

    private async Task<McpWireResponse> ApplyPagesTranslationAsync(JsonElement? args, CancellationToken token)
    {
        if (!TryGetGuid(args, "documentId", out var documentId))
            return McpWireResponse.Failure("กรุณาระบุ documentId ให้ถูกต้อง");
        if (args is not { ValueKind: JsonValueKind.Object } obj ||
            !obj.TryGetProperty("pages", out var pagesEl) ||
            pagesEl.ValueKind != JsonValueKind.Array ||
            pagesEl.GetArrayLength() == 0)
            return McpWireResponse.Failure($"กรุณาระบุ pages เป็นรายการที่ไม่ว่าง (1 ถึง {MaxBatchPages} หน้า)");

        if (pagesEl.GetArrayLength() > MaxBatchPages)
            return McpWireResponse.Failure($"สามารถส่งคำแปลได้สูงสุด {MaxBatchPages} หน้าต่อชุด");

        if (!TryParseStoryBible(args, out var batchStoryBible, out var bibleParseError))
            return McpWireResponse.Failure(bibleParseError);
        var hasExplicitPipeline = TryGetBool(args, "backgroundCleanFit", out var explicitPipelineFlag);
        var enqueuePipeline = hasExplicitPipeline
            ? explicitPipelineFlag
            : _plan is { Mode: AssistantRunMode.Translate, Recipe.Translate: StepPolicy.Automatic } &&
              (_plan.Recipe.Clean == StepPolicy.Automatic || _plan.Recipe.Fit == StepPolicy.Automatic);

        var pageOrder = await Dispatcher.UIThread.InvokeAsync(() =>
        {
            var map = new Dictionary<Guid, int>();
            if (_window.Document.DocumentId == documentId)
            {
                for (var i = 0; i < _window.Document.Pages.Length; i++)
                    map[_window.Document.Pages[i].Id] = i;
            }
            return (Matches: _window.Document.DocumentId == documentId, Order: map);
        });

        if (!pageOrder.Matches)
            return McpWireResponse.Failure("documentId ไม่ตรงกับโปรเจกต์ที่เปิดอยู่");

        var parsedItems = new List<(int SortIndex, Guid PageId, string SourceStamp, JsonElement Item, bool ReplaceExisting)>();
        var seenPages = new HashSet<Guid>();
        foreach (var item in pagesEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                return McpWireResponse.Failure("รายการใน pages ต้องเป็น JSON Object");
            if (!TryGetGuid(item, "pageId", out var pageId))
                return McpWireResponse.Failure("กรุณาระบุ pageId ให้ถูกต้องในทุกรายการของ pages");
            if (!seenPages.Add(pageId))
                return McpWireResponse.Failure($"pageId ซ้ำกันในชุดคำขอ: {pageId}");
            if (!TryGetString(item, "sourceStamp", out var sourceStamp) || string.IsNullOrWhiteSpace(sourceStamp))
                return McpWireResponse.Failure($"กรุณาระบุ sourceStamp สำหรับหน้า {pageId}");
            var replaceExisting = TryGetBool(item, "replaceExisting", out var replaceFlag) && replaceFlag;
            var sortIndex = pageOrder.Order.TryGetValue(pageId, out var idx) ? idx : int.MaxValue;
            parsedItems.Add((sortIndex, pageId, sourceStamp, item.Clone(), replaceExisting));
        }

        parsedItems.Sort((a, b) => a.SortIndex.CompareTo(b.SortIndex));

        var results = new List<object>(parsedItems.Count);
        var appliedCount = 0;
        var failedCount = 0;
        var pendingReviewCount = 0;
        var queuedPageIds = new List<Guid>();

        foreach (var entry in parsedItems)
        {
            token.ThrowIfCancellationRequested();
            var outcome = await ApplySinglePageAsync(
                documentId,
                entry.PageId,
                entry.SourceStamp,
                entry.Item,
                entry.ReplaceExisting,
                token,
                enqueuePipeline).ConfigureAwait(false);

            if (outcome.Applied && outcome.Payload is not null)
            {
                if (_plan?.Recipe.Translate == StepPolicy.Review) pendingReviewCount++;
                else appliedCount++;
                if (outcome.Queued) queuedPageIds.Add(entry.PageId);
                results.Add(outcome.Payload);
            }
            else
            {
                failedCount++;
                results.Add(new
                {
                    applied = false,
                    pageId = entry.PageId,
                    error = outcome.Error ?? "ไม่สามารถใช้ผลแปลได้"
                });
            }
        }

        bool storyBibleUpdated = false;
        int storyBibleChars = 0;
        if (batchStoryBible is { IsEmpty: false } && appliedCount > 0 && _plan?.Recipe.Translate != StepPolicy.Review)
        {
            var bibleResult = await Dispatcher.UIThread.InvokeAsync<(bool Updated, int Chars)>(() =>
            {
                if (_window.Document.DocumentId != documentId || _window.McpIsBusyOrProcessing)
                    return (false, _window.Document.Story.Bible?.TotalLength ?? 0);
                var current = _window.Document.Story;
                var merged = StoryBible.Normalize((current.Bible ?? StoryBible.Empty).Merge(batchStoryBible));
                if (merged == current.Bible)
                    return (false, merged?.TotalLength ?? 0);
                var nextStory = current with { Bible = merged };
                nextStory.Validate();
                _window.Document.UpdateStory(nextStory);
                return (true, merged?.TotalLength ?? 0);
            });
            storyBibleUpdated = bibleResult.Updated;
            storyBibleChars = bibleResult.Chars;
        }

        return McpWireResponse.SuccessJson(new
        {
            documentId,
            appliedCount,
            failedCount,
            pendingReviewCount,
            totalRequested = parsedItems.Count,
            storyBibleUpdated,
            storyBibleChars,
            pipelineQueued = queuedPageIds.Count > 0,
            queuedPageIds,
            results
        });
    }

    private async Task<SinglePageApplyOutcome> ApplySinglePageAsync(
        Guid documentId,
        Guid pageId,
        string sourceStamp,
        JsonElement? args,
        bool replaceExisting,
        CancellationToken token,
        bool? enqueuePipelineOverride = null)
    {
        if (!TryParseRawTranslations(args, out var rawTranslations, out var parseError))
            return new(false, pageId, parseError, null);

        if (!TryParseMemory(args, out var memoryUpdate, out var memoryError))
            return new(false, pageId, memoryError, null);

        if (!TryParseStoryBible(args, out var pageStoryBible, out var bibleError))
            return new(false, pageId, bibleError, null);

        var enqueuePipeline = enqueuePipelineOverride ??
            (TryGetBool(args, "backgroundCleanFit", out var bgFlag)
                ? bgFlag
                : _plan is { Mode: AssistantRunMode.Translate, Recipe.Translate: StepPolicy.Automatic } &&
                  (_plan.Recipe.Clean == StepPolicy.Automatic || _plan.Recipe.Fit == StepPolicy.Automatic));

        // Step 1: Capture immutable snapshot, resolve short frame IDs against verified sourceStamp, and validate on UI thread.
        DialogueContext dialogue = default;
        var capture = await Dispatcher.UIThread.InvokeAsync<(string? Error, PageDocument? Page, PageTranslationTarget? Target, TranslationReference? Reference, ImmutableArray<TranslatedFrame> TranslatedFrames, string Language, string FontFamily, bool CollectMemory)>(() =>
        {
            if (_window.Document.DocumentId != documentId)
                return ("documentId ไม่ตรงกับโปรเจกต์ที่เปิดอยู่", null, null, null, [], "", "", false);
            if (_window.McpIsBusyOrProcessing)
                return ("แอปกำลังประมวลผลอยู่ กรุณารอให้เสร็จก่อน", null, null, null, [], "", "", false);

            var page = _window.Document.Pages.FirstOrDefault(p => p.Id == pageId);
            if (page is null)
                return ("ไม่พบหน้าที่ระบุ", null, null, null, [], "", "", false);

            if (!string.Equals(PageTranslation.SourceStamp(page), sourceStamp, StringComparison.Ordinal))
                return ("sourceStamp ไม่ตรงกับหน้าปัจจุบัน · กรุณาเรียก get_page_translation_packet ใหม่", null, null, null, [], "", "", false);

            if (!Allowed(page, WorkflowStep.Translate) || _plan is not null && replaceExisting)
                return (OutsidePlan, null, null, null, [], "", "", false);
            var fullTarget = PageTranslation.Capture(documentId, _window.Document.Pages, page.Id, replaceExisting: replaceExisting);
            var orderedFrames = BuildOrderedPacketFrames(fullTarget, page, ComfortableDialogueFontSize(page.PixelWidth), null);
            if (!MatchesPacket(args, documentId, page, orderedFrames, rawTranslations.Any(r => !Guid.TryParse(r.RawId, out _))))
                return (StalePacket, null, null, null, [], "", "", false);

            var resolvedBuilder = ImmutableArray.CreateBuilder<TranslatedFrame>(rawTranslations.Length);
            var seenResolved = new HashSet<Guid>();

            foreach (var raw in rawTranslations)
            {
                if (!TryFrame(raw.RawId, orderedFrames, out var resolvedId))
                    return ($"รหัสกรอบ (id) ใน translations ไม่ถูกต้อง: {raw.RawId}", null, null, null, [], "", "", false);

                if (!seenResolved.Add(resolvedId))
                    return ("รหัสกรอบ (id) ใน translations ซ้ำกัน", null, null, null, [], "", "", false);

                resolvedBuilder.Add(new TranslatedFrame(resolvedId, raw.Text, raw.Kind, raw.Speech));
            }

            var translatedFrames = resolvedBuilder.ToImmutable();
            var writableIds = fullTarget.Frames.Where(f => f.Translate).Select(f => f.Id).ToHashSet();
            var allFrameMap = fullTarget.Frames.ToDictionary(f => f.Id);

            foreach (var item in translatedFrames)
            {
                if (!writableIds.Contains(item.Id))
                {
                    if (allFrameMap.TryGetValue(item.Id, out var existingFrame) && !string.IsNullOrWhiteSpace(existingFrame.Text))
                        return ($"กรอบ {item.Id} มีคำแปลเดิมอยู่แล้วและ replaceExisting เป็น false · ไม่เขียนทับคำแปลเดิม", null, null, null, [], "", "", false);
                    return ($"กรอบ {item.Id} ไม่อยู่ในรายการที่อนุญาตให้แปลของหน้านี้", null, null, null, [], "", "", false);
                }
            }

            var submittedIds = translatedFrames.Select(t => t.Id).ToHashSet();
            if (_plan?.Recipe.Translate == StepPolicy.Review && !submittedIds.SetEquals(writableIds))
                return ($"ร่างคำแปลยังขาด {writableIds.Count - submittedIds.Count} กรอบ · ส่งคำแปลทุกกรอบที่รอแปลในหน้านี้พร้อมกันอีกครั้ง",
                    null, null, null, [], "", "", false);
            var effectiveFrames = fullTarget.Frames
                .Select(f => f with { Translate = submittedIds.Contains(f.Id) })
                .ToImmutableArray();
            var effectiveTarget = fullTarget with { Frames = effectiveFrames };

            var language = _window.McpLanguage;
            var reference = PageTranslation.Reference(_window.Document.Pages, _window.Document.Story, page.Id, language);
            var collectMemory = reference.Owner.Accumulate && (memoryUpdate is not null || submittedIds.SetEquals(writableIds));

            dialogue = _window.Document.DialogueContext;
            return (null, page, effectiveTarget, reference, translatedFrames, language, _window.McpDefaultFontFamily, collectMemory);
        });

        if (capture.Error is not null || capture.Page is null || capture.Target is null || capture.Reference is null)
            return new(false, pageId, capture.Error ?? "ไม่สามารถเตรียมคำแปลสำหรับหน้านี้ได้", null);

        var translatedFrames = capture.TranslatedFrames;

        // Step 2: Prepare AutomaticLettering and TextFitting OFF the UI thread.
        var words = McpLettering.ProtectedWords(capture.Reference, memoryUpdate);
        var autoFit = _plan is null || _plan.Recipe.Fit == StepPolicy.Automatic;
        var appearances = await AutomaticLettering.PrepareAsync(capture.Page, translatedFrames, token, capture.FontFamily,
            words, autoSize: autoFit, context: dialogue).ConfigureAwait(false);

        if (_plan is { Recipe.Translate: StepPolicy.Review } review)
        {
            var payload = new WorkflowPayload
            {
                TranslationTarget = capture.Target, Reference = capture.Reference,
                Translation = new(translatedFrames, capture.CollectMemory ? memoryUpdate : null),
                LetteringAppearances = appearances
            };
            var saved = await Dispatcher.UIThread.InvokeAsync(() =>
                _window.StageAssistantReviewAsync(review, capture.Page, payload, token));
            return saved ? new(true, pageId, null, new { pageId, applied = false, pendingReview = true })
                : new(false, pageId, OutsidePlan, null);
        }

        var prepared = await Task.Run(() =>
        {
            var list = new List<PreparedTranslation>(translatedFrames.Length);
            foreach (var output in translatedFrames)
            {
                token.ThrowIfCancellationRequested();
                var frame = capture.Target.Frames.First(f => f.Id == output.Id && f.Translate);
                var existing = capture.Page.Texts.FirstOrDefault(t => t.Id == frame.Target.TextId);

                if (existing is null && capture.Page.Regions.FirstOrDefault(r => r.Id == frame.Target.RegionId) is { } region)
                {
                    if (McpLettering.KeepEllipsis(region.Source, output.Text) && !LocalClean.HasMatchingPatch(capture.Page, region))
                    {
                        list.Add(new(frame.Target, output.Text, null, Kind: TextRegionKind.BackgroundText, PreserveArtwork: true));
                        continue;
                    }
                    if (region.Kind == TextRegionKind.FreeText && output.Kind == TextRegionKind.BackgroundText)
                    {
                        list.Add(new(frame.Target, output.Text, null, Kind: output.Kind, PreserveArtwork: true));
                        continue;
                    }

                    var lettering = new TextObject(
                        Guid.Empty,
                        region.X,
                        region.Y,
                        region.Width,
                        region.Height,
                        Text: output.Text,
                        FontFamily: capture.FontFamily,
                        FontSize: TextObject.InitialFontSize(capture.Page.PixelWidth));

                    LetteringAppearance? appearance = null;
                    if (appearances.TryGetValue(region.Id, out var style))
                    {
                        appearance = style;
                        lettering = style.Apply(lettering);
                    }

                    var placed = lettering;
                    if (appearance?.AutomaticSize is null && region is { Kind: TextRegionKind.Balloon, Balloon: not null } &&
                        lettering.Text.Any(c => c is >= 'ก' and <= '๛'))
                    {
                        if (appearance?.Frame is null)
                        {
                            var safe = McpLettering.AvoidNeighborBalloons(capture.Page, region,
                                new Avalonia.Rect(lettering.X, lettering.Y, lettering.Width, lettering.Height), lettering.OutlineWidth);
                            lettering = lettering with { X = safe.X, Y = safe.Y, Width = safe.Width, Height = safe.Height };
                            placed = lettering;
                        }
                        // Keep raw Thai intact even when the contour has no usable line plan.
                        if (autoFit)
                        {
                            placed = lettering with
                            {
                                FontSize = TextFitting.FontSizeToFit(lettering) ?? TextFitting.MinimumAutomaticFontSize
                            };
                            if (!output.Text.Contains('\n')) placed = ThaiLineBreaking.Materialize(placed);
                        }
                        using var layout = PageDrawing.CreateTextLayout(placed);
                        if (appearance?.Frame is not null && !TextFitting.Overflows(placed, layout))
                            placed = TextFitting.CenterInSafeFrame(placed, layout);
                    }
                    else if (appearance?.AutomaticSize is null)
                        placed = McpLettering.Place(capture.Page, region, lettering,
                            region.Kind.IsOutsideBalloon() ? output.Kind ?? region.Kind : region.Kind, words, token, appearance?.Frame);
                    if (autoFit && (output.Kind ?? region.Kind) != TextRegionKind.BackgroundText)
                        placed = AutomaticLettering.InitialAngle(capture.Page, region, placed);
                    list.Add(new(frame.Target, placed.Text, placed.FontSize, appearance, output.Kind) { NewLettering = placed, Speech = output.Speech });
                }
                else if (existing is not null)
                {
                    var nextText = ThaiLineBreaking.RetranslatedText(existing.Text, output.Text);
                    var replaced = existing with { Text = nextText, Wrap = null };
                    if (autoFit && !nextText.Contains('\n')) replaced = ThaiLineBreaking.Materialize(replaced);
                    list.Add(new(frame.Target, replaced.Text, null, null, output.Kind) { Speech = output.Speech });
                }
                else
                {
                    return (List<PreparedTranslation>?)null;
                }
            }
            McpLettering.Harmonize(capture.Page, list, words, token);
            return list;
        }, token).ConfigureAwait(false);

        if (prepared is null)
            return new(false, pageId, "ไม่สามารถจับคู่กรอบคำแปลกับข้อมูลหน้าปัจจุบันได้", null);

        var queued = false;
        // Step 3: Apply atomically as 1 Undo step on UI thread with strict live-edit guard.
        var applyResult = await Dispatcher.UIThread.InvokeAsync<(string? Error, PageDocument? UpdatedPage)>(() =>
        {
            if (_window.Document.DocumentId != documentId)
                return ("โปรเจกต์เปลี่ยนระหว่างเตรียมคำแปล", null);
            if (_window.McpIsBusyOrProcessing)
                return ("แอปกำลังประมวลผลอยู่ กรุณารอให้เสร็จก่อน", null);

            // CRITICAL LIVE-EDIT GUARD: Never CommitPendingEdits() or steal focus/switch page!
            if (_window.McpIsUserEditingSelectedPage(pageId))
                return (EditingGuardMessage, null);

            var currentPage = _window.Document.Pages.FirstOrDefault(p => p.Id == pageId);
            if (currentPage is null || !string.Equals(PageTranslation.SourceStamp(currentPage), sourceStamp, StringComparison.Ordinal))
                return ("ต้นฉบับของหน้าเปลี่ยนระหว่างเตรียมคำแปล · กรุณาอ่านข้อมูลหน้าใหม่", null);

            if (!ReferenceEquals(currentPage, capture.Page) &&
                (!currentPage.Regions.SequenceEqual(capture.Page.Regions) ||
                 !currentPage.Texts.SequenceEqual(capture.Page.Texts) || currentPage.Patches != capture.Page.Patches))
                return (StalePacket, null);
            token.ThrowIfCancellationRequested();
            if (!Allowed(currentPage, WorkflowStep.Translate)) return (OutsidePlan, null);
            var ok = _window.Document.TryApplyPageTranslation(
                capture.Target,
                prepared,
                capture.Reference,
                capture.Language,
                memoryUpdate,
                capture.CollectMemory,
                capture.FontFamily,
                pageStoryBible);

            if (!ok)
                return ("ไม่สามารถใช้ผลแปลได้เนื่องจากข้อมูลหรือบริบทเปลี่ยนระหว่างทำงาน", null);

            var afterPage = _window.Document.Pages.First(p => p.Id == pageId);
            _plan?.Advance(afterPage);
            var createdIds = new List<Guid>();
            foreach (var created in afterPage.Texts.Where(t => !currentPage.Texts.Any(old => old.Id == t.Id)))
            {
                ArtworkFit.Track(created);
                createdIds.Add(created.Id);
            }
            if (createdIds.Count > 0) _plan?.TrackCreatedTexts(createdIds);
            if (enqueuePipeline && AssistantRunPlan.PendingFrameIds(documentId, afterPage).Length == 0)
            {
                var runClean = _plan?.Allows(afterPage, WorkflowStep.Clean) ?? true;
                var runFit = _plan?.Allows(afterPage, WorkflowStep.Fit) ?? true;
                queued = runClean || runFit;
                if (queued)
                {
                    _window.EnqueueMcpPipelinePage(documentId, afterPage, createdIds, runClean, runFit, _plan);
                    _plan?.AwaitingReview.Add(pageId);
                }
            }
            return (null, afterPage);
        });

        if (applyResult.Error is not null || applyResult.UpdatedPage is null)
            return new(false, pageId, applyResult.Error ?? "ไม่สามารถใช้ผลแปลได้", null);

        // Step 4: Check overflows and fitted font sizes OFF the UI thread so agents can tighten Thai lines.
        var updatedPage = applyResult.UpdatedPage;
        var updatedFrameIds = translatedFrames.Select(t => t.Id).ToHashSet();
        var readableMinFontSize = ReadableMinimumFontSize(updatedPage.PixelWidth);
        var layoutReport = await Task.Run(() =>
        {
            var frameReports = new List<object>();
            var overflows = new List<object>();
            var smallFonts = new List<object>();
            var regionByTextId = updatedPage.Regions
                .Where(r => r.TextId is not null)
                .ToDictionary(r => r.TextId!.Value, r => r.Id);

            foreach (var text in updatedPage.Texts)
            {
                token.ThrowIfCancellationRequested();
                regionByTextId.TryGetValue(text.Id, out var linkedRegionId);
                var wasUpdated = updatedFrameIds.Contains(text.Id) || (linkedRegionId != Guid.Empty && updatedFrameIds.Contains(linkedRegionId));
                if (!wasUpdated) continue;

                var frameId = linkedRegionId != Guid.Empty ? linkedRegionId : text.Id;
                var isOverflow = TextFitting.Overflows(updatedPage, text);
                var fittedFontSize = Math.Round(text.FontSize, 1);
                var belowReadableMinimum = text.FontSize < readableMinFontSize - 0.001;

                frameReports.Add(new
                {
                    id = frameId,
                    angle = text.Angle,
                    textId = text.Id,
                    regionId = linkedRegionId == Guid.Empty ? (Guid?)null : linkedRegionId,
                    fittedFontSize,
                    overflows = isOverflow,
                    belowReadableMinimum
                });

                if (isOverflow)
                {
                    overflows.Add(new
                    {
                        id = frameId,
                        textId = text.Id,
                        regionId = linkedRegionId == Guid.Empty ? (Guid?)null : linkedRegionId,
                        text = text.Text,
                        width = Math.Round(text.Width, 1),
                        height = Math.Round(text.Height, 1),
                        fontSize = fittedFontSize,
                        fittedFontSize,
                        belowReadableMinimum
                    });
                }

                if (belowReadableMinimum)
                {
                    smallFonts.Add(new
                    {
                        id = frameId,
                        textId = text.Id,
                        regionId = linkedRegionId == Guid.Empty ? (Guid?)null : linkedRegionId,
                        text = text.Text,
                        width = Math.Round(text.Width, 1),
                        height = Math.Round(text.Height, 1),
                        fittedFontSize,
                        readableMinFontSize = Math.Round(readableMinFontSize, 1),
                        overflows = isOverflow
                    });
                }
            }
            return (Frames: frameReports, Overflows: overflows, SmallFonts: smallFonts, Collisions: McpLettering.Collisions(updatedPage, token));
        }, token).ConfigureAwait(false);

        return new(true, updatedPage.Id, null, new
        {
            applied = true,
            pageId = updatedPage.Id,
            pipelineQueued = queued,
            translatedCount = prepared.Count,
            pendingFrameIds = AssistantRunPlan.PendingFrameIds(documentId, updatedPage),
            preservedArtwork = prepared.Where(o => o.PreserveArtwork).Select(o => o.Target.RegionId).ToArray(),
            sourceStamp = PageTranslation.SourceStamp(updatedPage),
            readableMinFontSize = Math.Round(readableMinFontSize, 1),
            frames = layoutReport.Frames,
            overflowingFrames = layoutReport.Overflows,
            collidingFrames = layoutReport.Collisions,
            smallFontFrames = layoutReport.SmallFonts
        }, queued);
    }

    private async Task<McpWireResponse> RunLocalStepAsync(JsonElement? args, CancellationToken token)
    {
        if (!TryGetGuid(args, "documentId", out var documentId))
            return McpWireResponse.Failure("กรุณาระบุ documentId ให้ถูกต้อง");
        if (!TryGetString(args, "step", out var stepName) || string.IsNullOrWhiteSpace(stepName))
            return McpWireResponse.Failure("กรุณาระบุ step (detect, ocr, clean, fit)");

        WorkflowStep? parsedStep = stepName.Trim().ToLowerInvariant() switch
        {
            "detect" => WorkflowStep.Detect,
            "ocr" => WorkflowStep.Read,
            "clean" => WorkflowStep.Clean,
            "fit" => WorkflowStep.Fit,
            _ => null
        };

        if (parsedStep is not { } step)
            return McpWireResponse.Failure("รองรับเฉพาะขั้นตอนในเครื่อง: detect, ocr, clean, fit");

        if (args is not { ValueKind: JsonValueKind.Object } obj)
            return McpWireResponse.Failure("กรุณาระบุขอบเขตงาน");
        var hasIds = obj.TryGetProperty("pageIds", out var idsElement) && idsElement.ValueKind != JsonValueKind.Null;
        var hasScope = obj.TryGetProperty("scope", out var scopeElement) && scopeElement.ValueKind != JsonValueKind.Null;
        var scope = hasScope
            ? TryGetString(args, "scope", out var scopeArg) ? scopeArg?.Trim().ToLowerInvariant() : null
            : hasIds ? "pages" : null;
        if (scope is not ("all" or "current" or "pages") || hasIds != (scope == "pages"))
            return McpWireResponse.Failure("ระบุ scope เป็น all หรือ current โดยไม่ส่ง pageIds หรือส่ง pageIds สำหรับหน้าที่ต้องการ");
        var requestedPageIds = new HashSet<Guid>();
        if (hasIds)
        {
            if (idsElement.ValueKind != JsonValueKind.Array || idsElement.GetArrayLength() == 0)
                return McpWireResponse.Failure("pageIds ต้องมีอย่างน้อยหนึ่งหน้า");
            foreach (var item in idsElement.EnumerateArray())
                if (item.ValueKind != JsonValueKind.String || !Guid.TryParse(item.GetString(), out var id) ||
                    id == Guid.Empty || !requestedPageIds.Add(id))
                    return McpWireResponse.Failure("pageIds มีรหัสหน้าไม่ถูกต้องหรือซ้ำกัน");
        }

        var deferredPages = new List<object>();
        // Validate and run on UI thread (StartAutomationAsync coordinates UI & background execution).
        var runOutcome = await Dispatcher.UIThread.InvokeAsync<(string? Error, WorkflowRun? Run, ImmutableArray<PageDocument> Pages, long ElapsedMs)>(async () =>
        {
            if (_window.Document.DocumentId != documentId)
                return ("documentId ไม่ตรงกับโปรเจกต์ที่เปิดอยู่", null, ImmutableArray<PageDocument>.Empty, 0);
            if (!_window.McpCanRunLocalStep)
                return ("แอปกำลังประมวลผลหรือติดหน้าต่างยืนยันอยู่ กรุณารอสักครู่แล้วลองใหม่", null, ImmutableArray<PageDocument>.Empty, 0);
            if (_window.Document.Pages.IsEmpty)
                return ("โปรเจกต์ยังไม่มีหน้าภาพ", null, ImmutableArray<PageDocument>.Empty, 0);

            HashSet<Guid> targetPages;
            if (scope == "all")
            {
                targetPages = _window.Document.Pages.Select(p => p.Id).ToHashSet();
            }
            else if (scope == "current")
            {
                if (_window.Document.SelectedPageId is not { } selectedId)
                    return ("ยังไม่ได้เลือกหน้าปัจจุบัน", null, ImmutableArray<PageDocument>.Empty, 0);
                targetPages = [selectedId];
            }
            else
            {
                var existingIds = _window.Document.Pages.Select(p => p.Id).ToHashSet();
                targetPages = requestedPageIds.Where(existingIds.Contains).ToHashSet();
                if (targetPages.Count != requestedPageIds.Count)
                    return ("ไม่พบหน้าบางรายการใน pageIds · ยังไม่ได้เริ่มงาน", null, ImmutableArray<PageDocument>.Empty, 0);
            }

            if (_window.AssistantPlan != _plan || _plan is not null && (scope != "pages" || _plan.ReviewRun is not null))
                return (OutsidePlan, null, ImmutableArray<PageDocument>.Empty, 0);
            if (step is WorkflowStep.Clean or WorkflowStep.Fit)
            {
                foreach (var id in targetPages.Where(id => _window.PipelineStatus(id) == "pending").ToArray())
                {
                    targetPages.Remove(id);
                    deferredPages.Add(new { pageId = id, reason = "pipelinePending" });
                }
                if (targetPages.Count == 0) return (null, null, _window.Document.Pages, 0);
            }
            if (_plan is not null)
            {
                foreach (var page in _window.Document.Pages.Where(p => targetPages.Contains(p.Id)))
                {
                    if (!_plan.Allows(page, step, out var pendingFrameIds))
                    {
                        if (pendingFrameIds.Length == 0)
                            return (OutsidePlan, null, ImmutableArray<PageDocument>.Empty, 0);
                        targetPages.Remove(page.Id);
                        deferredPages.Add(new { pageId = page.Id, reason = "pendingTranslation", pendingFrameIds });
                        continue;
                    }
                    if (step == WorkflowStep.Detect && !_window.NeedsDetection(page) ||
                        step == WorkflowStep.Read && !page.Regions.Any(r => r.Kind != TextRegionKind.BackgroundText && string.IsNullOrWhiteSpace(r.Source)))
                        return (OutsidePlan, null, ImmutableArray<PageDocument>.Empty, 0);
                }
                if (targetPages.Count == 0)
                    return (null, null, _window.Document.Pages, 0);
            }
            var recipe = _window.McpBuildLocalStepRecipe(step);
            if (_plan is not null) recipe = recipe with { Reader = ReadingEngine.Local };
            var startedAt = Stopwatch.GetTimestamp();
            try
            {
                var run = await _window.McpRunLocalStepAsync(targetPages, recipe, token);
                var elapsedMs = (long)Math.Round(Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
                if (_plan is not null && run is not null && _window.AssistantPlan == _plan)
                    foreach (var job in run.Jobs.Where(j => j.State == WorkflowJobState.Applied ||
                        j.State == WorkflowJobState.Skipped && j.Error == WorkflowRun.NoInputError))
                        if (_window.Document.Pages.FirstOrDefault(p => p.Id == job.PageId) is { } page)
                        {
                            _plan.Advance(page, step);
                            if (step is WorkflowStep.Clean or WorkflowStep.Fit &&
                                !page.Regions.Any(r => LocalClean.NeedsClean(page, r)))
                                _window.ClearPipelineFailure(page.Id);
                        }
                return (null, run, _window.Document.Pages, elapsedMs);
            }
            catch (OperationCanceledException)
            {
                return ("ยกเลิกการรันขั้นตอนในเครื่องแล้ว", _window.AutomationRun, _window.Document.Pages,
                    (long)Math.Round(Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds));
            }
            catch (Exception ex)
            {
                return (ex.Message, _window.AutomationRun, _window.Document.Pages,
                    (long)Math.Round(Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds));
            }
        });

        if (runOutcome.Error is not null)
            return McpWireResponse.Failure(runOutcome.Error);

        var summary = await Task.Run(() =>
        {
            var pageMap = runOutcome.Pages.ToDictionary(p => p.Id);
            var jobs = runOutcome.Run?.Jobs ?? [];
            var perPage = new List<object>(jobs.Count);
            var remainingOverflowCount = 0;

            foreach (var job in jobs)
            {
                token.ThrowIfCancellationRequested();
                pageMap.TryGetValue(job.PageId, out var page);
                var overflowCount = page?.Texts.Count(t => TextFitting.Overflows(page, t)) ?? 0;
                remainingOverflowCount += overflowCount;
                var blankSourceCount = page?.Regions.Count(r =>
                    r.Kind != TextRegionKind.BackgroundText && string.IsNullOrWhiteSpace(r.Source)) ?? 0;

                perPage.Add(new
                {
                    pageId = job.PageId,
                    state = job.State.ToString(),
                    error = job.Error,
                    regionCount = page?.Regions.Length ?? 0,
                    blankSourceCount,
                    smallFontFrames = page != null && step == WorkflowStep.Fit
                        ? page.Texts.Where(t => t.FontSize < ReadableMinimumFontSize(page.PixelWidth) - .001)
                            .Select(t => new { textId = t.Id, t.FontSize }).ToArray() : null,
                    collidingFrames = page != null && step == WorkflowStep.Fit ? McpLettering.Collisions(page, token) : null,
                    notes = runOutcome.Run?.Notes.Where(n => n.PageId == job.PageId && n.Step == step && !n.Reviewed)
                        .Select(n => new { regionId = n.RegionId, message = n.Message }).ToArray(),
                    cleanWithoutTranslation = page == null ? null : CleanWithoutTranslation(page),
                    translationWithoutClean = page == null ? null : TranslationWithoutClean(page),
                    workCounts = page == null ? null : WorkCounts(page, WorkRecipe),
                    overflowCount
                });
            }

            object? backends = null;
            if (step == WorkflowStep.Clean)
            {
                var cleanJobs = jobs.Where(j => j.Step == WorkflowStep.Clean).ToArray();
                backends = new
                {
                    flatFills = cleanJobs.Sum(j => (long)j.Timing.FlatFills),
                    gpuCleans = cleanJobs.Sum(j => (long)j.Timing.GpuCleans),
                    cpuCleans = cleanJobs.Sum(j => (long)j.Timing.CpuCleans),
                    gpuFallbacks = cleanJobs.Sum(j => (long)j.Timing.GpuFallbacks)
                };
            }

            return new
            {
                step = stepName.Trim().ToLowerInvariant(),
                scope,
                elapsedMs = runOutcome.ElapsedMs,
                backends,
                deferredPages,
                nextAction = deferredPages.Count == 0 ? null :
                    "ข้าม pipelinePending ไปทำหน้าอื่น ตรวจภาพและดึง packet ใหม่เฉพาะหน้าที่ค้าง แก้ pendingFrameIds แล้วลองขั้นตอนนี้ซ้ำเฉพาะหน้าเหล่านั้น หากยังติดให้ทำชุดถัดไปต่อ",
                processedPageIds = jobs.Select(j => j.PageId).Distinct().ToArray(),
                appliedCount = jobs.Count(j => j.State == WorkflowJobState.Applied),
                skippedCount = jobs.Count(j => j.State == WorkflowJobState.Skipped),
                failedCount = jobs.Count(j => j.State == WorkflowJobState.Failed),
                remainingOverflowCount,
                pages = perPage
            };
        }, token).ConfigureAwait(false);

        return McpWireResponse.SuccessJson(summary);
    }

    private async Task<McpWireResponse> FocusCanvasTargetAsync(JsonElement? args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (RequireDocAndPage(args, out var documentId, out var pageId) is { } idError)
            return McpWireResponse.Failure(idError);

        var hasRegionArg = TryGetString(args, "regionId", out var rawRegionId) && !string.IsNullOrWhiteSpace(rawRegionId);
        Guid? textId = TryGetGuid(args, "textId", out var tid) ? tid : null;

        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (ValidateActiveDocumentPage(documentId, pageId, out var page, requireIdle: false) is { } err) return McpWireResponse.Failure(err);
            Guid? regionId = null;
            if (hasRegionArg)
            {
                if (!TryResolveFrameId(args, documentId, page!, rawRegionId, out var resolvedRid) || !page!.Regions.Any(item => item.Id == resolvedRid))
                    return McpWireResponse.Failure(StalePacket);
                regionId = resolvedRid;
            }
            if (textId is { } t && !page!.Texts.Any(item => item.Id == t)) return McpWireResponse.Failure("ไม่พบ textId ที่ระบุในหน้านี้");
            _window.McpFocusCanvasTarget(pageId, regionId, textId);
            return McpWireResponse.SuccessJson(new { focused = true, pageId, regionId, textId });
        });
    }

    internal sealed record SummaryEntry(int PageNumber, string PageName, string Summary);

    internal sealed record BoundedSummaryResult(
        string Summary,
        int TotalPages,
        int IncludedPages,
        int CompactedPages,
        int OmittedPages,
        bool Truncated,
        int MaxCharacters);

    internal static List<SummaryEntry> CollectPriorSummaries(
        ImmutableArray<PageDocument> pages,
        StoryContext owner,
        Guid pageId,
        string language)
    {
        var entries = new List<SummaryEntry>();
        if (!owner.Accumulate)
            return entries;

        var ownerStamp = PageTranslation.Hash(new { owner.Notes, owner.Glossary, language });
        var stamp = ownerStamp;
        for (var i = 0; i < pages.Length; i++)
        {
            var page = pages[i];
            if (page.Id == pageId)
                break;

            var memory = PageTranslation.CompatibleMemory(page, owner, ownerStamp, stamp, out var sourceStamp);

            if (memory is not null && !string.IsNullOrWhiteSpace(memory.Summary))
                entries.Add(new SummaryEntry(i + 1, page.Name, memory.Summary));

            stamp = PageTranslation.Hash(new { previous = stamp, page.Id, sourceStamp, memory });
        }

        return entries;
    }

    internal static BoundedSummaryResult BuildBoundedAutomaticSummary(
        IReadOnlyList<SummaryEntry> entries,
        int maxCharacters = PacketSummaryMaxCharacters)
    {
        var shared = PageTranslation.BuildBoundedSummary(
            entries.Select(e => new Editing.SummaryEntry(e.PageNumber, e.PageName, e.Summary)).ToList(), maxCharacters);
        return new(shared.Summary, shared.TotalPages, shared.IncludedPages, shared.CompactedPages,
            shared.OmittedPages, shared.Truncated, shared.MaxCharacters);
    }

    internal static double ReadableMinimumFontSize(int pageWidth) =>
        Math.Clamp(Math.Round(pageWidth / 75.0), 14, 26);

    internal static double ComfortableDialogueFontSize(int pageWidth) =>
        Math.Clamp(Math.Round(pageWidth / 52.0), ReadableMinimumFontSize(pageWidth), 36);

    internal static int EstimateThaiChars(double width, double height, double fontSize)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            return 12;

        // Thai strings carry ~25-30% zero-width combining marks (สระบน/ล่าง/วรรณยุกต์) and default line spacing is 120%.
        var effectiveFont = Math.Clamp(fontSize, TextFitting.MinimumAutomaticFontSize, 96);
        var charsPerLine = Math.Max(1.0, width / (effectiveFont * 0.48));
        var lines = Math.Max(1.0, Math.Floor(height / (effectiveFont * 1.20)));
        return (int)Math.Clamp(Math.Round(charsPerLine * lines), 4, 2000);
    }

    private sealed record PacketFrameEntry(
        Guid Id,
        string Source,
        string ExistingTranslation,
        bool Translate,
        string Kind,
        double X,
        double Y,
        double Width,
        double Height,
        int EstimatedThaiChars,
        bool? BlankSource,
        bool? NeedsVisualOcr,
        string? OcrNote);

    private readonly record struct BoxItem<T>(T Value, Guid Id, double Left, double Top, double Right, double Bottom)
    {
        public double CenterX => (Left + Right) * 0.5;
        public double Height => Math.Max(0, Bottom - Top);
    }

    internal static List<T> SortMangaReadingOrder<T>(
        IReadOnlyList<T> items,
        Func<T, (Guid Id, double X, double Y, double Width, double Height)> bounds)
    {
        if (items.Count <= 1) return [.. items];

        var boxes = new List<BoxItem<T>>(items.Count);
        foreach (var item in items)
        {
            var (id, x, y, width, height) = bounds(item);
            boxes.Add(new BoxItem<T>(item, id, x, y, x + Math.Max(0, width), y + Math.Max(0, height)));
        }

        var output = new List<T>(items.Count);
        SortMangaSegment(boxes, output);
        return output;
    }

    private static List<int> FindGutterSplits<T>(List<BoxItem<T>> sorted, Func<BoxItem<T>, double> start, Func<BoxItem<T>, double> end)
    {
        var splits = new List<int>();
        var maxEnd = end(sorted[0]);
        for (var i = 1; i < sorted.Count; i++)
        {
            if (start(sorted[i]) >= maxEnd) splits.Add(i);
            var candidateEnd = end(sorted[i]);
            if (candidateEnd > maxEnd) maxEnd = candidateEnd;
        }
        return splits;
    }

    private static void SortMangaSegment<T>(List<BoxItem<T>> segment, List<T> output)
    {
        if (segment.Count == 0) return;
        if (segment.Count == 1)
        {
            output.Add(segment[0].Value);
            return;
        }

        // 1. Horizontal cut (top-to-bottom bands across clear horizontal gutters).
        var byTop = segment.OrderBy(b => b.Top).ThenBy(b => b.Bottom).ThenBy(b => b.Id).ToList();
        var hSplits = FindGutterSplits(byTop, b => b.Top, b => b.Bottom);
        if (hSplits.Count > 0)
        {
            var start = 0;
            foreach (var split in hSplits)
            {
                SortMangaSegment(byTop.GetRange(start, split - start), output);
                start = split;
            }
            SortMangaSegment(byTop.GetRange(start, byTop.Count - start), output);
            return;
        }

        // 2. Vertical cut (right-to-left columns across clear vertical gutters).
        var byLeft = segment.OrderBy(b => b.Left).ThenBy(b => b.Right).ThenBy(b => b.Id).ToList();
        var vSplits = FindGutterSplits(byLeft, b => b.Left, b => b.Right);
        if (vSplits.Count > 0)
        {
            var columns = new List<List<BoxItem<T>>>(vSplits.Count + 1);
            var start = 0;
            foreach (var split in vSplits)
            {
                columns.Add(byLeft.GetRange(start, split - start));
                start = split;
            }
            columns.Add(byLeft.GetRange(start, byLeft.Count - start));

            for (var c = columns.Count - 1; c >= 0; c--)
                SortMangaSegment(columns[c], output);
            return;
        }

        // 3. Fallback for overlapping/touching boxes: anchor-based vertical row clusters, right-to-left inside each cluster.
        var ordered = segment.OrderBy(b => b.Top).ThenByDescending(b => b.CenterX).ThenBy(b => b.Id).ToList();
        var clusters = new List<List<BoxItem<T>>>();
        foreach (var box in ordered)
        {
            if (clusters.Count == 0)
            {
                clusters.Add([box]);
                continue;
            }

            var anchor = clusters[^1][0];
            var overlapY = Math.Min(anchor.Bottom, box.Bottom) - Math.Max(anchor.Top, box.Top);
            var minHeight = Math.Min(anchor.Height, box.Height);
            if (overlapY > 0 && (minHeight <= 0 || overlapY >= minHeight * 0.30))
                clusters[^1].Add(box);
            else
                clusters.Add([box]);
        }

        foreach (var cluster in clusters)
        {
            cluster.Sort((a, b) =>
            {
                var cmp = b.CenterX.CompareTo(a.CenterX);
                if (cmp != 0) return cmp;
                cmp = a.Top.CompareTo(b.Top);
                return cmp != 0 ? cmp : a.Id.CompareTo(b.Id);
            });
            foreach (var box in cluster)
                output.Add(box.Value);
        }
    }

    private static (PageDocument? Page, int Index) ResolvePage(ImmutableArray<PageDocument> pages, Guid? selectedPageId, JsonElement? args)
    {
        if (TryGetGuid(args, "pageId", out var id))
            for (var i = 0; i < pages.Length; i++) if (pages[i].Id == id) return (pages[i], i);
        if (TryGetInt(args, "pageIndex", out var index) && index >= 1 && index <= pages.Length)
            return (pages[index - 1], index - 1);
        if (!TryGetGuid(args, "pageId", out _) && !TryGetInt(args, "pageIndex", out _) && selectedPageId is { } sel)
            for (var i = 0; i < pages.Length; i++) if (pages[i].Id == sel) return (pages[i], i);
        return (null, -1);
    }

    private static (byte[]? Bytes, int Width, int Height) EncodeImageWithinBudget(SKBitmap source, int maxWidth, long budgetBytes, SKEncodedImageFormat format, int quality, CancellationToken token)
    {
        var initialScale = source.Width > maxWidth ? (double)maxWidth / source.Width : 1.0;
        for (var scale = initialScale; scale >= initialScale * 0.25; scale *= 0.8)
        {
            token.ThrowIfCancellationRequested();
            var tw = Math.Max(1, (int)Math.Round(source.Width * scale));
            var th = Math.Max(1, (int)Math.Round(source.Height * scale));
            using var resized = tw != source.Width || th != source.Height ? source.Resize(new SKImageInfo(tw, th), new SKSamplingOptions(SKFilterMode.Linear)) : null;
            if (tw != source.Width || th != source.Height) { if (resized is null) return (null, 0, 0); }
            var target = resized ?? source;
            using var encoded = target.Encode(format, quality);
            token.ThrowIfCancellationRequested();
            if (encoded is not null && 4L * ((encoded.Size + 2) / 3) + 256 <= budgetBytes)
                return (encoded.ToArray(), target.Width, target.Height);
        }
        return (null, 0, 0);
    }

    private const string TranslationsShapeHint = "ตัวอย่าง: translations: [{\"id\":\"f1\",\"text\":\"...\"}]";
    private const string MemoryShapeHint = "ตัวอย่าง: memory: {\"summary\":\"...\",\"terms\":[{\"source\":\"...\",\"translation\":\"...\"}]}";

    private static bool TryParseRawTranslations(JsonElement? args, out ImmutableArray<RawTranslatedFrame> result, out string error)
    {
        result = []; error = "";
        if (args is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty("translations", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() == 0)
        { error = $"กรุณาระบุ translations เป็นรายการที่ไม่ว่าง · {TranslationsShapeHint}"; return false; }
        var builder = ImmutableArray.CreateBuilder<RawTranslatedFrame>(list.GetArrayLength());
        long totalChars = 0;
        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) { error = $"รายการใน translations ต้องเป็น JSON Object · {TranslationsShapeHint}"; return false; }
            if (!TryGetString(item, "id", out var rawId) || string.IsNullOrWhiteSpace(rawId)) { error = $"รหัสกรอบ (id) ใน translations ไม่ถูกต้อง · {TranslationsShapeHint}"; return false; }
            if (!TryGetString(item, "text", out var text) || string.IsNullOrWhiteSpace(text)) { error = $"คำแปลของกรอบ {rawId} ว่างเปล่า · {TranslationsShapeHint}"; return false; }
            if (text.Length > 40_000) { error = $"คำแปลของกรอบ {rawId} ยาวเกิน 40,000 ตัวอักษร"; return false; }
            if ((totalChars += text.Length) > PageTranslation.PageOutputCharacters) { error = "ความยาวรวมของคำแปลทั้งหน้าเกินกำหนด"; return false; }
            TextRegionKind? kind = TryGetString(item, "kind", out var k) && !string.IsNullOrWhiteSpace(k) ? k.Trim().ToLowerInvariant() switch
            {
                "sound_effect" or "soundeffect" => TextRegionKind.SoundEffect,
                "aside" => TextRegionKind.Aside,
                "background_text" or "backgroundtext" => TextRegionKind.BackgroundText,
                "balloon" => TextRegionKind.Balloon,
                "free_text" or "freetext" => TextRegionKind.FreeText,
                _ => null
            } : null;
            builder.Add(new RawTranslatedFrame(rawId, text, kind, SpeechCue.Read(item)));
        }
        result = builder.ToImmutable();
        return true;
    }

    private static bool TryParseMemory(JsonElement? args, out MemoryUpdate? memory, out string error)
    {
        memory = null; error = "";
        if (args is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty("memory", out var mem) || mem.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) return true;
        if (mem.ValueKind != JsonValueKind.Object) { error = $"memory ต้องเป็น JSON Object · {MemoryShapeHint}"; return false; }
        var summary = TryGetString(mem, "summary", out var s) && s is not null ? s.Trim() : "";
        if (summary.Length > 2000) { error = "memory.summary ยาวเกิน 2,000 ตัวอักษร"; return false; }
        var terms = ImmutableArray.CreateBuilder<MemoryTerm>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (mem.TryGetProperty("terms", out var termsEl) && termsEl.ValueKind == JsonValueKind.Array)
            foreach (var entry in termsEl.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object || !TryGetString(entry, "source", out var src) || !TryGetString(entry, "translation", out var dst)) continue;
                var term = new MemoryTerm((src ?? "").Trim(), (dst ?? "").Trim());
                if (!StoryContext.ValidTerm(term) || !seen.Add(term.Source)) continue;
                terms.Add(term);
                if (terms.Count >= 32) break;
            }
        memory = new MemoryUpdate(summary, terms.ToImmutable());
        return true;
    }

    internal static object? SerializeStoryBible(StoryBible? bible)
    {
        if (bible is null || bible.IsEmpty) return null;
        return new
        {
            characters = bible.Characters.Select(c => new
            {
                name = c.Name,
                aliases = c.Aliases.IsEmpty ? null : c.Aliases.ToArray(),
                gender = string.IsNullOrWhiteSpace(c.Gender) ? null : c.Gender,
                personality = string.IsNullOrWhiteSpace(c.Personality) ? null : c.Personality,
                speechStyle = string.IsNullOrWhiteSpace(c.SpeechStyle) ? null : c.SpeechStyle,
                selfPronoun = string.IsNullOrWhiteSpace(c.SelfPronoun) ? null : c.SelfPronoun,
                addressRules = string.IsNullOrWhiteSpace(c.AddressRules) ? null : c.AddressRules
            }).ToArray(),
            settingAndArcs = string.IsNullOrWhiteSpace(bible.SettingAndArcs) ? null : bible.SettingAndArcs,
            glossary = bible.Glossary.IsEmpty ? null : bible.Glossary.Select(t => new { source = t.Source, translation = t.Translation }).ToArray(),
            totalChars = bible.TotalLength,
            maxChars = StoryBible.MaxTotalCharacters
        };
    }

    internal static bool TryParseStoryBible(JsonElement? args, out StoryBible? bible, out string error)
    {
        bible = null;
        error = "";
        if (args is not { ValueKind: JsonValueKind.Object } obj ||
            !obj.TryGetProperty("storyBible", out var el) ||
            el.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return true;
        if (el.ValueKind != JsonValueKind.Object)
        {
            error = "storyBible ต้องเป็น JSON Object";
            return false;
        }
        return TryParseStoryBibleObject(el, out bible, out error);
    }

    internal static bool TryParseStoryBibleObject(JsonElement el, out StoryBible? bible, out string error)
    {
        bible = null;
        error = "";
        if (el.ValueKind != JsonValueKind.Object)
        {
            error = "storyBible ต้องเป็น JSON Object";
            return false;
        }

        var characters = ImmutableArray.CreateBuilder<CharacterProfile>();
        var charNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (el.TryGetProperty("characters", out var charsEl) && charsEl.ValueKind != JsonValueKind.Null)
        {
            if (charsEl.ValueKind != JsonValueKind.Array)
            {
                error = "storyBible.characters ต้องเป็นรายการ (Array)";
                return false;
            }
            foreach (var c in charsEl.EnumerateArray())
            {
                if (c.ValueKind != JsonValueKind.Object || !TryGetString(c, "name", out var rawName) || string.IsNullOrWhiteSpace(rawName))
                    continue;
                var name = rawName.Trim();
                if (!charNames.Add(name) || characters.Count >= StoryBible.MaxCharacters) continue;
                var aliases = ImmutableArray.CreateBuilder<string>();
                var aliasSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (c.TryGetProperty("aliases", out var aliasesEl) && aliasesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var a in aliasesEl.EnumerateArray())
                    {
                        if (a.ValueKind != JsonValueKind.String) continue;
                        var alias = a.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(alias) && alias.Length <= CharacterProfile.AliasLimit && aliasSeen.Add(alias))
                        {
                            aliases.Add(alias);
                            if (aliases.Count >= CharacterProfile.MaxAliases) break;
                        }
                    }
                }
                static string OptField(JsonElement obj, string key) =>
                    TryGetString(obj, key, out var v) && !string.IsNullOrWhiteSpace(v)
                        ? (v.Trim().Length <= CharacterProfile.FieldLimit ? v.Trim() : v.Trim()[..CharacterProfile.FieldLimit])
                        : "";
                var profile = new CharacterProfile(
                    name.Length <= CharacterProfile.NameLimit ? name : name[..CharacterProfile.NameLimit],
                    aliases.ToImmutable(),
                    OptField(c, "gender"),
                    OptField(c, "personality"),
                    OptField(c, "speechStyle"),
                    OptField(c, "selfPronoun"),
                    OptField(c, "addressRules"));
                if (profile.IsValid()) characters.Add(profile);
            }
        }

        var settingAndArcs = "";
        if (TryGetString(el, "settingAndArcs", out var rawArcs) && rawArcs is not null)
        {
            settingAndArcs = rawArcs.Trim();
            if (settingAndArcs.Length > StoryBible.MaxSettingAndArcsLength)
            {
                error = $"storyBible.settingAndArcs ยาวเกิน {StoryBible.MaxSettingAndArcsLength} ตัวอักษร";
                return false;
            }
        }

        var glossary = ImmutableArray.CreateBuilder<MemoryTerm>();
        var seenTerms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (el.TryGetProperty("glossary", out var glossaryEl) && glossaryEl.ValueKind != JsonValueKind.Null)
        {
            if (glossaryEl.ValueKind != JsonValueKind.Array)
            {
                error = "storyBible.glossary ต้องเป็นรายการ (Array)";
                return false;
            }
            foreach (var t in glossaryEl.EnumerateArray())
            {
                if (t.ValueKind != JsonValueKind.Object || !TryGetString(t, "source", out var src) || !TryGetString(t, "translation", out var dst))
                    continue;
                var term = new MemoryTerm((src ?? "").Trim(), (dst ?? "").Trim());
                if (!StoryContext.ValidTerm(term) || !seenTerms.Add(term.Source)) continue;
                glossary.Add(term);
                if (glossary.Count >= StoryBible.MaxGlossaryTerms) break;
            }
        }

        var candidate = new StoryBible(characters.ToImmutable(), settingAndArcs, glossary.ToImmutable());
        if (candidate.IsEmpty) return true;
        bible = candidate.TotalLength > StoryBible.MaxTotalCharacters
            ? StoryBible.Empty.Merge(candidate)
            : candidate;
        return true;
    }

    private static bool TryGetString(JsonElement? container, string name, out string? value)
    {
        value = null;
        if (container is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty(name, out var prop)) return false;
        if (prop.ValueKind == JsonValueKind.Null) return true;
        if (prop.ValueKind != JsonValueKind.String) return false;
        value = prop.GetString();
        return true;
    }

    private static string? RequireDocAndPage(JsonElement? args, out Guid documentId, out Guid pageId)
    {
        pageId = Guid.Empty;
        if (!TryGetGuid(args, "documentId", out documentId)) return "กรุณาระบุ documentId ให้ถูกต้อง";
        if (!TryGetGuid(args, "pageId", out pageId)) return "กรุณาระบุ pageId ให้ถูกต้อง";
        return null;
    }

    private static bool TryGetGuid(JsonElement? container, string name, out Guid value)
    { value = Guid.Empty; return TryGetString(container, name, out var raw) && Guid.TryParse(raw, out value) && value != Guid.Empty; }

    private static bool TryGetBool(JsonElement? container, string name, out bool value)
    {
        value = false;
        if (container is not { ValueKind: JsonValueKind.Object } obj || !obj.TryGetProperty(name, out var prop) || prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
        value = prop.GetBoolean();
        return true;
    }

    private static bool TryGetInt(JsonElement? container, string name, out int value)
    {
        value = 0;
        return container is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out value);
    }
}
