using System.Collections.Immutable;
using System.Text.Json;
using Avalonia.Threading;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;
using SkiaSharp;

namespace Moxzk.Desktop.Mcp;

public sealed class McpWorkspaceBridge
{
    private const string EditingGuardMessage = "ผู้ใช้กำลังแก้ไขหน้านี้อยู่ กรุณารอสักครู่แล้วลองใหม่";

    private const string ThaiLetteringInstruction = """
        For Thai lettering, write dialogue that sounds like people speaking in this scene. Use natural Thai word order and rhythm. Keep questions, reactions, teasing, and unfinished thoughts in their original form. Distinguish speech, inner thoughts, and narration.
        Choose pronouns, forms of address, and particles from the speaker, listener, and their established relationship. Omit pronouns when the meaning remains clear. Use ครับ or ค่ะ only when the scene supports that degree of politeness. Keep casual speech casual and preserve deliberate formality. Follow the owner's notes and glossary. Do not invent relationships, add unsupported slang or profanity, or change who did what. Translate idioms by meaning and keep the source's uncertainty and details.
        """;

    private readonly MainWindow _window;

    internal McpWorkspaceBridge(MainWindow window) => _window = window;

    public Task<McpWireResponse> HandleAsync(McpWireRequest request, CancellationToken token = default)
    {
        if (string.IsNullOrWhiteSpace(request.Action))
            return Task.FromResult(McpWireResponse.Failure("ไม่ได้ระบุชื่อคำสั่ง (action)"));

        return request.Action switch
        {
            "get_project_overview" => GetProjectOverviewAsync(token),
            "get_story_context" => GetStoryContextAsync(token),
            "update_story_context" => UpdateStoryContextAsync(request.Arguments, token),
            "get_page_translation_packet" => GetPageTranslationPacketAsync(request.Arguments, token),
            "get_visual_context" => GetVisualContextAsync(request.Arguments, token),
            "update_source_text" => UpdateSourceTextAsync(request.Arguments, token),
            "apply_page_translation" => ApplyPageTranslationAsync(request.Arguments, token),
            "run_local_step" => RunLocalStepAsync(request.Arguments, token),
            "focus_canvas_target" => FocusCanvasTargetAsync(request.Arguments, token),
            _ => Task.FromResult(McpWireResponse.Failure($"ไม่รองรับคำสั่ง MCP: {request.Action}"))
        };
    }

    private async Task<McpWireResponse> GetProjectOverviewAsync(CancellationToken token)
    {
        var snapshot = await Dispatcher.UIThread.InvokeAsync(() => (
            DocumentId: _window.Document.DocumentId,
            ProjectName: _window.McpProjectName,
            SelectedPageId: _window.Document.SelectedPageId,
            Language: _window.McpLanguage,
            IsProcessing: _window.McpIsBusyOrProcessing,
            Story: _window.Document.Story,
            Pages: _window.Document.Pages));

        var pages = await Task.Run(() =>
        {
            var list = new List<object>(snapshot.Pages.Length);
            for (var i = 0; i < snapshot.Pages.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var page = snapshot.Pages[i];
                var blankSourceCount = page.Regions.Count(r =>
                    r.Kind != TextRegionKind.BackgroundText && string.IsNullOrWhiteSpace(r.Source));
                var pendingTranslationCount = PageTranslation.Frames(snapshot.DocumentId, page)
                    .Count(f => f.Translate);
                var translatedCount = page.Texts.Count(t => !string.IsNullOrWhiteSpace(t.Text));
                var overflowCount = page.Texts.Count(TextFitting.Overflows);

                list.Add(new
                {
                    pageId = page.Id,
                    index = i + 1,
                    name = page.Name,
                    pixelWidth = page.PixelWidth,
                    pixelHeight = page.PixelHeight,
                    regionCount = page.Regions.Length,
                    blankSourceCount,
                    pendingTranslationCount,
                    translatedCount,
                    overflowCount
                });
            }
            return list;
        }, token).ConfigureAwait(false);

        return McpWireResponse.SuccessJson(new
        {
            documentId = snapshot.DocumentId,
            projectName = snapshot.ProjectName,
            selectedPageId = snapshot.SelectedPageId,
            language = snapshot.Language,
            isProcessing = snapshot.IsProcessing,
            storySummary = new
            {
                hasNotes = !string.IsNullOrWhiteSpace(snapshot.Story.Notes),
                hasGlossary = !string.IsNullOrWhiteSpace(snapshot.Story.Glossary),
                accumulate = snapshot.Story.Accumulate,
                memoryCount = snapshot.Story.Memories.Length
            },
            pages
        });
    }

    private async Task<McpWireResponse> GetStoryContextAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var snapshot = await Dispatcher.UIThread.InvokeAsync(() => (
            DocumentId: _window.Document.DocumentId,
            Story: _window.Document.Story));

        return McpWireResponse.SuccessJson(new
        {
            documentId = snapshot.DocumentId,
            notes = snapshot.Story.Notes,
            glossary = snapshot.Story.Glossary,
            accumulate = snapshot.Story.Accumulate,
            memories = snapshot.Story.Memories.Select(m => new
            {
                pageId = m.PageId,
                summary = m.Summary,
                terms = m.Terms.Select(t => new { source = t.Source, translation = t.Translation }).ToArray()
            }).ToArray()
        });
    }

    private async Task<McpWireResponse> UpdateStoryContextAsync(JsonElement? args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!TryGetGuid(args, "documentId", out var documentId))
            return McpWireResponse.Failure("กรุณาระบุ documentId ให้ถูกต้อง");

        var hasNotes = TryGetString(args, "notes", out var notes);
        var hasGlossary = TryGetString(args, "glossary", out var glossary);
        var hasAccumulate = TryGetBool(args, "accumulate", out var accumulate);

        if (!hasNotes && !hasGlossary && !hasAccumulate)
            return McpWireResponse.Failure("ต้องระบุอย่างน้อยหนึ่งฟิลด์ (notes, glossary, accumulate)");

        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_window.Document.DocumentId != documentId)
                return McpWireResponse.Failure("documentId ไม่ตรงกับโปรเจกต์ที่เปิดอยู่");
            if (_window.McpIsBusyOrProcessing)
                return McpWireResponse.Failure("แอปกำลังประมวลผลอยู่ กรุณารอให้เสร็จก่อน");

            var current = _window.Document.Story;
            var next = current with
            {
                Notes = hasNotes ? notes ?? "" : current.Notes,
                Glossary = hasGlossary ? glossary ?? "" : current.Glossary,
                Accumulate = hasAccumulate ? accumulate : current.Accumulate
            };

            try
            {
                next.Validate();
            }
            catch (InvalidDataException ex)
            {
                return McpWireResponse.Failure(ex.Message);
            }

            _window.Document.UpdateStory(next);
            return McpWireResponse.SuccessJson(new
            {
                updated = true,
                documentId,
                hasNotes = !string.IsNullOrWhiteSpace(next.Notes),
                hasGlossary = !string.IsNullOrWhiteSpace(next.Glossary),
                accumulate = next.Accumulate
            });
        });
    }

    private async Task<McpWireResponse> GetPageTranslationPacketAsync(JsonElement? args, CancellationToken token)
    {
        var hasPageId = TryGetGuid(args, "pageId", out var requestedPageId);
        var replaceExisting = TryGetBool(args, "replaceExisting", out var replaceFlag) && replaceFlag;

        var snapshot = await Dispatcher.UIThread.InvokeAsync(() => (
            DocumentId: _window.Document.DocumentId,
            Pages: _window.Document.Pages,
            SelectedPageId: _window.Document.SelectedPageId,
            Story: _window.Document.Story,
            Language: _window.McpLanguage));

        var pageId = hasPageId ? requestedPageId : snapshot.SelectedPageId ?? Guid.Empty;
        var pageIndex = -1;
        PageDocument? page = null;
        for (var i = 0; i < snapshot.Pages.Length; i++)
        {
            if (snapshot.Pages[i].Id == pageId)
            {
                page = snapshot.Pages[i];
                pageIndex = i;
                break;
            }
        }

        if (page is null)
            return McpWireResponse.Failure("ไม่พบหน้าที่ระบุในโปรเจกต์ปัจจุบัน");

        var packet = await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            var target = PageTranslation.Capture(snapshot.DocumentId, snapshot.Pages, page.Id, replaceExisting: replaceExisting);
            var reference = PageTranslation.Reference(snapshot.Pages, snapshot.Story, page.Id, snapshot.Language);
            var defaultFontSize = TextObject.InitialFontSize(page.PixelWidth);

            var frames = target.Frames.Select(frame =>
            {
                var region = frame.Target.RegionId is { } rid ? page.Regions.FirstOrDefault(r => r.Id == rid) : null;
                var textObj = frame.Target.TextId is { } tid ? page.Texts.FirstOrDefault(t => t.Id == tid) : null;
                var width = region?.Width ?? textObj?.Width ?? 0;
                var height = region?.Height ?? textObj?.Height ?? 0;
                var fontSize = textObj?.FontSize ?? defaultFontSize;
                var estimatedThaiChars = EstimateThaiChars(width, height, fontSize);

                return new
                {
                    id = frame.Id,
                    source = frame.Source,
                    existingTranslation = frame.Text,
                    translate = frame.Translate,
                    kind = frame.Kind.ToString(),
                    width = Math.Round(width, 1),
                    height = Math.Round(height, 1),
                    estimatedThaiChars
                };
            }).ToArray();

            return new
            {
                documentId = snapshot.DocumentId,
                pageId = page.Id,
                pageIndex = pageIndex + 1,
                pageName = page.Name,
                sourceStamp = target.SourceStamp,
                prefixStamp = reference.PrefixStamp,
                ownerStamp = reference.OwnerStamp,
                language = snapshot.Language,
                thaiGuidance = ThaiLetteringInstruction,
                owner = new
                {
                    notes = reference.Owner.Notes,
                    glossary = reference.Owner.Glossary,
                    accumulate = reference.Owner.Accumulate
                },
                automatic = new
                {
                    summary = reference.Summary,
                    terms = reference.Terms.Select(t => new { source = t.Source, translation = t.Translation }).ToArray(),
                    neighboringDialogue = reference.NeighboringDialogue
                },
                frames
            };
        }, token).ConfigureAwait(false);

        return McpWireResponse.SuccessJson(packet);
    }

    private async Task<McpWireResponse> GetVisualContextAsync(JsonElement? args, CancellationToken token)
    {
        var hasPageId = TryGetGuid(args, "pageId", out var requestedPageId);
        var hasRegionId = TryGetGuid(args, "regionId", out var regionId);
        var maxWidth = TryGetInt(args, "maxWidth", out var requestedMaxWidth)
            ? Math.Clamp(requestedMaxWidth, 64, 4096)
            : 1280;

        var snapshot = await Dispatcher.UIThread.InvokeAsync(() => (
            Pages: _window.Document.Pages,
            SelectedPageId: _window.Document.SelectedPageId,
            MaxMiB: _window.McpImageRequestMiB));

        var pageId = hasPageId ? requestedPageId : snapshot.SelectedPageId ?? Guid.Empty;
        var page = snapshot.Pages.FirstOrDefault(p => p.Id == pageId);
        if (page is null)
            return McpWireResponse.Failure("ไม่พบหน้าที่ระบุในโปรเจกต์ปัจจุบัน");

        SourceRegion? region = null;
        if (hasRegionId)
        {
            region = page.Regions.FirstOrDefault(r => r.Id == regionId);
            if (region is null)
                return McpWireResponse.Failure("ไม่พบกรอบต้นฉบับ (regionId) ที่ระบุในหน้านี้");
        }

        return await Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();
            if (page.Artwork.IsEmpty)
                return McpWireResponse.Failure("หน้านี้ไม่มีภาพต้นฉบับ");

            using var source = SKBitmap.Decode(page.Artwork.ToArray());
            if (source is null)
                return McpWireResponse.Failure("อ่านภาพต้นฉบับไม่ได้");

            var budgetBytes = Math.Clamp(snapshot.MaxMiB, 1, 16) * 1024L * 1024 - 128 * 1024;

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

                var (pngBytes, renderedWidth, renderedHeight) = EncodePngWithinBudget(crop, maxWidth, budgetBytes, token);
                if (pngBytes is null)
                    return McpWireResponse.Failure("ภาพกรอบมีขนาดเกินขีดจำกัด · ลด maxWidth แล้วลองใหม่");

                var meta = JsonSerializer.Serialize(new
                {
                    pageId = page.Id,
                    pageName = page.Name,
                    regionId = region.Id,
                    cropX = box.Left,
                    cropY = box.Top,
                    cropWidth = box.Width,
                    cropHeight = box.Height,
                    renderedWidth,
                    renderedHeight,
                    pageWidth = page.PixelWidth,
                    pageHeight = page.PixelHeight
                }, McpProtocol.PayloadJson);

                return McpWireResponse.SuccessBlocks(
                    new McpContentBlock("image", Data: Convert.ToBase64String(pngBytes), MimeType: "image/png"),
                    new McpContentBlock("text", Text: meta));
            }
            else
            {
                var (pngBytes, renderedWidth, renderedHeight) = EncodePngWithinBudget(source, maxWidth, budgetBytes, token);
                if (pngBytes is null)
                    return McpWireResponse.Failure("ภาพเต็มหน้ามีขนาดเกินขีดจำกัด · ลด maxWidth แล้วลองใหม่");

                var meta = JsonSerializer.Serialize(new
                {
                    pageId = page.Id,
                    pageName = page.Name,
                    renderedWidth,
                    renderedHeight,
                    pageWidth = page.PixelWidth,
                    pageHeight = page.PixelHeight,
                    regions = page.Regions.Select(r => new
                    {
                        id = r.Id,
                        x = Math.Round(r.X, 1),
                        y = Math.Round(r.Y, 1),
                        width = Math.Round(r.Width, 1),
                        height = Math.Round(r.Height, 1),
                        kind = r.Kind.ToString()
                    }).ToArray()
                }, McpProtocol.PayloadJson);

                return McpWireResponse.SuccessBlocks(
                    new McpContentBlock("image", Data: Convert.ToBase64String(pngBytes), MimeType: "image/png"),
                    new McpContentBlock("text", Text: meta));
            }
        }, token).ConfigureAwait(false);
    }

    private async Task<McpWireResponse> UpdateSourceTextAsync(JsonElement? args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!TryGetGuid(args, "documentId", out var documentId))
            return McpWireResponse.Failure("กรุณาระบุ documentId ให้ถูกต้อง");
        if (!TryGetGuid(args, "pageId", out var pageId))
            return McpWireResponse.Failure("กรุณาระบุ pageId ให้ถูกต้อง");
        if (!TryGetGuid(args, "regionId", out var regionId))
            return McpWireResponse.Failure("กรุณาระบุ regionId ให้ถูกต้อง");
        if (!TryGetString(args, "expectedSource", out var expectedSource) || expectedSource is null)
            return McpWireResponse.Failure("กรุณาระบุ expectedSource เพื่อตรวจความตรงกันของข้อมูล");
        if (!TryGetString(args, "newSource", out var newSource) || string.IsNullOrWhiteSpace(newSource))
            return McpWireResponse.Failure("newSource ต้องไม่ว่าง");
        if (newSource.Length > 20_000)
            return McpWireResponse.Failure("newSource ยาวเกิน 20,000 ตัวอักษร");

        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_window.Document.DocumentId != documentId)
                return McpWireResponse.Failure("documentId ไม่ตรงกับโปรเจกต์ที่เปิดอยู่");
            if (_window.McpIsBusyOrProcessing)
                return McpWireResponse.Failure("แอปกำลังประมวลผลอยู่ กรุณารอให้เสร็จก่อน");
            if (_window.McpIsUserEditingSelectedPage(pageId))
                return McpWireResponse.Failure(EditingGuardMessage);

            var page = _window.Document.Pages.FirstOrDefault(p => p.Id == pageId);
            if (page is null)
                return McpWireResponse.Failure("ไม่พบหน้าที่ระบุ");

            var region = page.Regions.FirstOrDefault(r => r.Id == regionId);
            if (region is null)
                return McpWireResponse.Failure("ไม่พบกรอบต้นฉบับ (regionId) ที่ระบุ");

            if (!string.Equals(region.Source, expectedSource, StringComparison.Ordinal))
                return McpWireResponse.Failure("ต้นฉบับของกรอบนี้เปลี่ยนไปแล้ว (expectedSource ไม่ตรง) · กรุณาอ่านข้อมูลหน้าใหม่");

            var target = new OcrTarget(documentId, page.Id, region.Id, region.X, region.Y, region.Width, region.Height, region.Source);
            var trimmed = newSource.Trim();
            if (!_window.Document.TryApplyOcrBatch([(target, trimmed)]))
                return McpWireResponse.Failure("ไม่สามารถอัปเดตต้นฉบับได้เนื่องจากข้อมูลเปลี่ยนระหว่างทำงาน");

            var updatedPage = _window.Document.Pages.First(p => p.Id == page.Id);
            return McpWireResponse.SuccessJson(new
            {
                applied = true,
                pageId = page.Id,
                regionId = region.Id,
                source = trimmed,
                sourceStamp = PageTranslation.SourceStamp(updatedPage)
            });
        });
    }

    private async Task<McpWireResponse> ApplyPageTranslationAsync(JsonElement? args, CancellationToken token)
    {
        if (!TryGetGuid(args, "documentId", out var documentId))
            return McpWireResponse.Failure("กรุณาระบุ documentId ให้ถูกต้อง");
        if (!TryGetGuid(args, "pageId", out var pageId))
            return McpWireResponse.Failure("กรุณาระบุ pageId ให้ถูกต้อง");
        if (!TryGetString(args, "sourceStamp", out var sourceStamp) || string.IsNullOrWhiteSpace(sourceStamp))
            return McpWireResponse.Failure("กรุณาระบุ sourceStamp ให้ถูกต้อง");

        var replaceExisting = TryGetBool(args, "replaceExisting", out var replaceFlag) && replaceFlag;

        if (!TryParseTranslations(args, out var translatedFrames, out var parseError))
            return McpWireResponse.Failure(parseError);

        if (!TryParseMemory(args, out var memoryUpdate, out var memoryError))
            return McpWireResponse.Failure(memoryError);

        // Step 1: Capture immutable snapshot and validate on UI thread (no edits yet).
        var capture = await Dispatcher.UIThread.InvokeAsync<(string? Error, PageDocument? Page, PageTranslationTarget? Target, TranslationReference? Reference, string Language, string FontFamily, bool CollectMemory)>(() =>
        {
            if (_window.Document.DocumentId != documentId)
                return ("documentId ไม่ตรงกับโปรเจกต์ที่เปิดอยู่", null, null, null, "", "", false);
            if (_window.McpIsBusyOrProcessing)
                return ("แอปกำลังประมวลผลอยู่ กรุณารอให้เสร็จก่อน", null, null, null, "", "", false);

            var page = _window.Document.Pages.FirstOrDefault(p => p.Id == pageId);
            if (page is null)
                return ("ไม่พบหน้าที่ระบุ", null, null, null, "", "", false);

            if (!string.Equals(PageTranslation.SourceStamp(page), sourceStamp, StringComparison.Ordinal))
                return ("sourceStamp ไม่ตรงกับหน้าปัจจุบัน · กรุณาเรียก get_page_translation_packet ใหม่", null, null, null, "", "", false);

            var fullTarget = PageTranslation.Capture(documentId, _window.Document.Pages, page.Id, replaceExisting: replaceExisting);
            var writableIds = fullTarget.Frames.Where(f => f.Translate).Select(f => f.Id).ToHashSet();
            var allFrameMap = fullTarget.Frames.ToDictionary(f => f.Id);

            foreach (var item in translatedFrames)
            {
                if (!writableIds.Contains(item.Id))
                {
                    if (allFrameMap.TryGetValue(item.Id, out var existingFrame) && !string.IsNullOrWhiteSpace(existingFrame.Text))
                        return ($"กรอบ {item.Id} มีคำแปลเดิมอยู่แล้วและ replaceExisting เป็น false · ไม่เขียนทับคำแปลเดิม", null, null, null, "", "", false);
                    return ($"กรอบ {item.Id} ไม่อยู่ในรายการที่อนุญาตให้แปลของหน้านี้", null, null, null, "", "", false);
                }
            }

            var submittedIds = translatedFrames.Select(t => t.Id).ToHashSet();
            var effectiveFrames = fullTarget.Frames
                .Select(f => f with { Translate = submittedIds.Contains(f.Id) })
                .ToImmutableArray();
            var effectiveTarget = fullTarget with { Frames = effectiveFrames };

            var language = _window.McpLanguage;
            var reference = PageTranslation.Reference(_window.Document.Pages, _window.Document.Story, page.Id, language);
            var collectMemory = reference.Owner.Accumulate && (memoryUpdate is not null || submittedIds.SetEquals(writableIds));

            return (null, page, effectiveTarget, reference, language, _window.McpDefaultFontFamily, collectMemory);
        });

        if (capture.Error is not null || capture.Page is null || capture.Target is null || capture.Reference is null)
            return McpWireResponse.Failure(capture.Error ?? "ไม่สามารถเตรียมคำแปลสำหรับหน้านี้ได้");

        // Step 2: Prepare AutomaticLettering and TextFitting OFF the UI thread.
        var appearances = await AutomaticLettering.PrepareAsync(capture.Page, translatedFrames, token).ConfigureAwait(false);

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

                    var fitSize = TextFitting.FontSizeToFit(lettering) ?? TextFitting.MinimumAutomaticFontSize;
                    list.Add(new(frame.Target, output.Text, fitSize, appearance, output.Kind));
                }
                else if (existing is not null)
                {
                    list.Add(new(frame.Target, output.Text, null, null, output.Kind));
                }
                else
                {
                    return (List<PreparedTranslation>?)null;
                }
            }
            return list;
        }, token).ConfigureAwait(false);

        if (prepared is null)
            return McpWireResponse.Failure("ไม่สามารถจับคู่กรอบคำแปลกับข้อมูลหน้าปัจจุบันได้");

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

            var ok = _window.Document.TryApplyPageTranslation(
                capture.Target,
                prepared,
                capture.Reference,
                capture.Language,
                memoryUpdate,
                capture.CollectMemory,
                capture.FontFamily);

            if (!ok)
                return ("ไม่สามารถใช้ผลแปลได้เนื่องจากข้อมูลหรือบริบทเปลี่ยนระหว่างทำงาน", null);

            var afterPage = _window.Document.Pages.First(p => p.Id == pageId);
            return (null, afterPage);
        });

        if (applyResult.Error is not null || applyResult.UpdatedPage is null)
            return McpWireResponse.Failure(applyResult.Error ?? "ไม่สามารถใช้ผลแปลได้");

        // Step 4: Check overflows on updated frames OFF the UI thread so Antigravity can tighten Thai lines.
        var updatedPage = applyResult.UpdatedPage;
        var updatedFrameIds = translatedFrames.Select(t => t.Id).ToHashSet();
        var overflowingFrames = await Task.Run(() =>
        {
            var overflows = new List<object>();
            var regionByTextId = updatedPage.Regions
                .Where(r => r.TextId is not null)
                .ToDictionary(r => r.TextId!.Value, r => r.Id);

            foreach (var text in updatedPage.Texts)
            {
                token.ThrowIfCancellationRequested();
                regionByTextId.TryGetValue(text.Id, out var linkedRegionId);
                var wasUpdated = updatedFrameIds.Contains(text.Id) || (linkedRegionId != Guid.Empty && updatedFrameIds.Contains(linkedRegionId));
                if (!wasUpdated) continue;

                if (TextFitting.Overflows(text))
                {
                    overflows.Add(new
                    {
                        textId = text.Id,
                        regionId = linkedRegionId == Guid.Empty ? (Guid?)null : linkedRegionId,
                        text = text.Text,
                        width = Math.Round(text.Width, 1),
                        height = Math.Round(text.Height, 1),
                        fontSize = Math.Round(text.FontSize, 1)
                    });
                }
            }
            return overflows;
        }, token).ConfigureAwait(false);

        return McpWireResponse.SuccessJson(new
        {
            applied = true,
            pageId = updatedPage.Id,
            translatedCount = prepared.Count,
            sourceStamp = PageTranslation.SourceStamp(updatedPage),
            overflowingFrames
        });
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

        var scope = TryGetString(args, "scope", out var scopeArg) && !string.IsNullOrWhiteSpace(scopeArg)
            ? scopeArg.Trim().ToLowerInvariant()
            : "current";

        if (scope is not ("all" or "current" or "pages"))
            return McpWireResponse.Failure("scope ต้องเป็น all, current หรือ pages");

        var requestedPageIds = new List<Guid>();
        if (scope == "pages")
        {
            if (args is not { ValueKind: JsonValueKind.Object } obj ||
                !obj.TryGetProperty("pageIds", out var idsElement) ||
                idsElement.ValueKind != JsonValueKind.Array)
                return McpWireResponse.Failure("เมื่อ scope เป็น pages ต้องระบุ pageIds เป็นรายการ UUID");

            foreach (var item in idsElement.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && Guid.TryParse(item.GetString(), out var id))
                    requestedPageIds.Add(id);
            }
            if (requestedPageIds.Count == 0)
                return McpWireResponse.Failure("ไม่พบ pageIds ที่ถูกต้อง");
        }

        // Validate and run on UI thread (StartAutomationAsync coordinates UI & background execution).
        var runOutcome = await Dispatcher.UIThread.InvokeAsync<(string? Error, WorkflowRun? Run, ImmutableArray<PageDocument> Pages)>(async () =>
        {
            if (_window.Document.DocumentId != documentId)
                return ("documentId ไม่ตรงกับโปรเจกต์ที่เปิดอยู่", null, ImmutableArray<PageDocument>.Empty);
            if (!_window.McpCanRunLocalStep)
                return ("แอปกำลังประมวลผลหรือติดหน้าต่างยืนยันอยู่ กรุณารอสักครู่แล้วลองใหม่", null, ImmutableArray<PageDocument>.Empty);
            if (_window.Document.Pages.IsEmpty)
                return ("โปรเจกต์ยังไม่มีหน้าภาพ", null, ImmutableArray<PageDocument>.Empty);

            HashSet<Guid> targetPages;
            if (scope == "all")
            {
                targetPages = _window.Document.Pages.Select(p => p.Id).ToHashSet();
            }
            else if (scope == "current")
            {
                if (_window.Document.SelectedPageId is not { } selectedId)
                    return ("ยังไม่ได้เลือกหน้าปัจจุบัน", null, ImmutableArray<PageDocument>.Empty);
                targetPages = [selectedId];
            }
            else
            {
                var existingIds = _window.Document.Pages.Select(p => p.Id).ToHashSet();
                targetPages = requestedPageIds.Where(existingIds.Contains).ToHashSet();
                if (targetPages.Count == 0)
                    return ("ไม่พบหน้าใดที่ระบุใน pageIds", null, ImmutableArray<PageDocument>.Empty);
            }

            var recipe = _window.McpBuildLocalStepRecipe(step);
            try
            {
                var run = await _window.McpRunLocalStepAsync(targetPages, recipe, token);
                return (null, run, _window.Document.Pages);
            }
            catch (OperationCanceledException)
            {
                return ("ยกเลิกการรันขั้นตอนในเครื่องแล้ว", _window.AutomationRun, _window.Document.Pages);
            }
            catch (Exception ex)
            {
                return (ex.Message, _window.AutomationRun, _window.Document.Pages);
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
                var overflowCount = page?.Texts.Count(TextFitting.Overflows) ?? 0;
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
                    overflowCount
                });
            }

            return new
            {
                step = stepName.Trim().ToLowerInvariant(),
                scope,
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
        if (!TryGetGuid(args, "documentId", out var documentId))
            return McpWireResponse.Failure("กรุณาระบุ documentId ให้ถูกต้อง");
        if (!TryGetGuid(args, "pageId", out var pageId))
            return McpWireResponse.Failure("กรุณาระบุ pageId ให้ถูกต้อง");

        Guid? regionId = TryGetGuid(args, "regionId", out var rid) ? rid : null;
        Guid? textId = TryGetGuid(args, "textId", out var tid) ? tid : null;

        return await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (_window.Document.DocumentId != documentId)
                return McpWireResponse.Failure("documentId ไม่ตรงกับโปรเจกต์ที่เปิดอยู่");

            var page = _window.Document.Pages.FirstOrDefault(p => p.Id == pageId);
            if (page is null)
                return McpWireResponse.Failure("ไม่พบหน้าที่ระบุ");

            if (_window.McpIsUserEditingSelectedPage(pageId))
                return McpWireResponse.Failure(EditingGuardMessage);

            if (regionId is { } r && !page.Regions.Any(item => item.Id == r))
                return McpWireResponse.Failure("ไม่พบ regionId ที่ระบุในหน้านี้");
            if (textId is { } t && !page.Texts.Any(item => item.Id == t))
                return McpWireResponse.Failure("ไม่พบ textId ที่ระบุในหน้านี้");

            _window.McpFocusCanvasTarget(pageId, regionId, textId);
            return McpWireResponse.SuccessJson(new
            {
                focused = true,
                pageId,
                regionId,
                textId
            });
        });
    }

    internal static int EstimateThaiChars(double width, double height, double fontSize)
    {
        if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
            return 12;

        var effectiveFont = Math.Clamp(fontSize, TextFitting.MinimumAutomaticFontSize, 96);
        var charsPerLine = Math.Max(1.0, Math.Floor(width / (effectiveFont * 0.55)));
        var lines = Math.Max(1.0, Math.Floor(height / (effectiveFont * 1.25)));
        return (int)Math.Clamp(charsPerLine * lines, 4, 2000);
    }

    private static (byte[]? Png, int Width, int Height) EncodePngWithinBudget(
        SKBitmap source,
        int maxWidth,
        long budgetBytes,
        CancellationToken token)
    {
        var initialScale = source.Width > maxWidth ? (double)maxWidth / source.Width : 1.0;
        for (var scale = initialScale; scale >= initialScale * 0.25 && scale >= 0.05; scale *= 0.8)
        {
            token.ThrowIfCancellationRequested();
            var targetWidth = Math.Max(1, (int)Math.Round(source.Width * scale));
            var targetHeight = Math.Max(1, (int)Math.Round(source.Height * scale));

            SKBitmap? resized = null;
            try
            {
                var bitmapToEncode = source;
                if (targetWidth != source.Width || targetHeight != source.Height)
                {
                    resized = source.Resize(new SKImageInfo(targetWidth, targetHeight), new SKSamplingOptions(SKFilterMode.Linear));
                    if (resized is null) return (null, 0, 0);
                    bitmapToEncode = resized;
                }

                using var png = bitmapToEncode.Encode(SKEncodedImageFormat.Png, 100);
                if (png is not null && png.Size * 4L / 3 + 256 <= budgetBytes)
                    return (png.ToArray(), bitmapToEncode.Width, bitmapToEncode.Height);
            }
            finally
            {
                resized?.Dispose();
            }
        }

        return (null, 0, 0);
    }

    private static bool TryParseTranslations(
        JsonElement? args,
        out ImmutableArray<TranslatedFrame> result,
        out string error)
    {
        result = [];
        error = "";

        if (args is not { ValueKind: JsonValueKind.Object } obj ||
            !obj.TryGetProperty("translations", out var list) ||
            list.ValueKind != JsonValueKind.Array ||
            list.GetArrayLength() == 0)
        {
            error = "กรุณาระบุ translations เป็นรายการที่ไม่ว่าง";
            return false;
        }

        var builder = ImmutableArray.CreateBuilder<TranslatedFrame>(list.GetArrayLength());
        var seen = new HashSet<Guid>();
        long totalChars = 0;

        foreach (var item in list.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                error = "รายการใน translations ต้องเป็น JSON Object";
                return false;
            }
            if (!TryGetGuid(item, "id", out var id) || !seen.Add(id))
            {
                error = "รหัสกรอบ (id) ใน translations ไม่ถูกต้องหรือซ้ำกัน";
                return false;
            }
            if (!TryGetString(item, "text", out var text) || string.IsNullOrWhiteSpace(text))
            {
                error = $"คำแปลของกรอบ {id} ว่างเปล่า";
                return false;
            }
            if (text.Length > 40_000)
            {
                error = $"คำแปลของกรอบ {id} ยาวเกิน 40,000 ตัวอักษร";
                return false;
            }

            totalChars += text.Length;
            if (totalChars > PageTranslation.PageOutputCharacters)
            {
                error = "ความยาวรวมของคำแปลทั้งหน้าเกินกำหนด";
                return false;
            }

            TextRegionKind? kind = null;
            if (TryGetString(item, "kind", out var kindText) && !string.IsNullOrWhiteSpace(kindText))
            {
                kind = kindText.Trim().ToLowerInvariant() switch
                {
                    "sound_effect" or "soundeffect" => TextRegionKind.SoundEffect,
                    "aside" => TextRegionKind.Aside,
                    "background_text" or "backgroundtext" => TextRegionKind.BackgroundText,
                    "balloon" => TextRegionKind.Balloon,
                    "free_text" or "freetext" => TextRegionKind.FreeText,
                    _ => null
                };
            }

            builder.Add(new TranslatedFrame(id, text, kind));
        }

        result = builder.ToImmutable();
        return true;
    }

    private static bool TryParseMemory(JsonElement? args, out MemoryUpdate? memory, out string error)
    {
        memory = null;
        error = "";

        if (args is not { ValueKind: JsonValueKind.Object } obj ||
            !obj.TryGetProperty("memory", out var mem) ||
            mem.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return true;

        if (mem.ValueKind != JsonValueKind.Object)
        {
            error = "memory ต้องเป็น JSON Object";
            return false;
        }

        var summary = TryGetString(mem, "summary", out var s) && s is not null ? s.Trim() : "";
        if (summary.Length > 2000)
        {
            error = "memory.summary ยาวเกิน 2,000 ตัวอักษร";
            return false;
        }

        var terms = ImmutableArray.CreateBuilder<MemoryTerm>();
        var seenSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (mem.TryGetProperty("terms", out var termsEl) && termsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var entry in termsEl.EnumerateArray())
            {
                if (entry.ValueKind != JsonValueKind.Object) continue;
                if (!TryGetString(entry, "source", out var src) || !TryGetString(entry, "translation", out var dst)) continue;
                var term = new MemoryTerm((src ?? "").Trim(), (dst ?? "").Trim());
                if (!StoryContext.ValidTerm(term) || !seenSources.Add(term.Source)) continue;
                terms.Add(term);
                if (terms.Count >= 32) break;
            }
        }

        memory = new MemoryUpdate(summary, terms.ToImmutable());
        return true;
    }

    private static bool TryGetString(JsonElement? container, string name, out string? value)
    {
        value = null;
        if (container is not { ValueKind: JsonValueKind.Object } obj) return false;
        if (!obj.TryGetProperty(name, out var prop)) return false;
        if (prop.ValueKind == JsonValueKind.Null) return true;
        if (prop.ValueKind != JsonValueKind.String) return false;
        value = prop.GetString();
        return true;
    }

    private static bool TryGetGuid(JsonElement? container, string name, out Guid value)
    {
        value = Guid.Empty;
        return TryGetString(container, name, out var raw) && Guid.TryParse(raw, out value) && value != Guid.Empty;
    }

    private static bool TryGetBool(JsonElement? container, string name, out bool value)
    {
        value = false;
        if (container is not { ValueKind: JsonValueKind.Object } obj) return false;
        if (!obj.TryGetProperty(name, out var prop)) return false;
        if (prop.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) return false;
        value = prop.GetBoolean();
        return true;
    }

    private static bool TryGetInt(JsonElement? container, string name, out int value)
    {
        value = 0;
        if (container is not { ValueKind: JsonValueKind.Object } obj) return false;
        if (!obj.TryGetProperty(name, out var prop)) return false;
        return prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out value);
    }
}
