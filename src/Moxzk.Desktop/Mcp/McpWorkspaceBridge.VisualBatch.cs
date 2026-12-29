using System.Text.Json;
using Avalonia.Threading;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;
using SkiaSharp;

namespace Moxzk.Desktop.Mcp;

public sealed partial class McpWorkspaceBridge
{
    private static bool BatchPages(JsonElement? args, bool idsOnly, out Guid document, out Dictionary<Guid, JsonElement> pages)
    {
        pages = [];
        if (!TryGetGuid(args, "documentId", out document) ||
            !args!.Value.TryGetProperty(idsOnly ? "pageIds" : "pages", out var list) ||
            list.ValueKind != JsonValueKind.Array || list.GetArrayLength() is < 1 or > MaxBatchPages) return false;
        foreach (var item in list.EnumerateArray())
        {
            Guid id;
            if (idsOnly)
            {
                if (item.ValueKind != JsonValueKind.String || !item.TryGetGuid(out id) || id == Guid.Empty) return false;
            }
            else if (!TryGetGuid(item, "pageId", out id)) return false;
            if (!pages.TryAdd(id, item)) return false;
        }
        return true;
    }

    private static bool Number(JsonElement bounds, string name, out double value)
    {
        value = 0;
        return bounds.ValueKind == JsonValueKind.Object && bounds.TryGetProperty(name, out var n) &&
            n.ValueKind == JsonValueKind.Number && n.TryGetDouble(out value) && double.IsFinite(value);
    }

    private static SourceRegion Resize(SourceRegion r, double x, double y, double w, double h) =>
        r with { X = x, Y = y, Width = w, Height = h, TextShape = null, LineAngle = null,
            Balloon = r.Balloon?.Contains(x, y, x + w, y + h) == true ? r.Balloon : null };

    private async Task<McpWireResponse> ApplyVisualReviewAsync(JsonElement? args, CancellationToken token)
    {
        if (!BatchPages(args, false, out var document, out var pages))
            return McpWireResponse.Failure($"ระบุ documentId และ pages 1–{MaxBatchPages} หน้าที่ไม่ซ้ำกัน");
        var results = new List<object>();
        foreach (var (pageId, item) in pages)
        {
            token.ThrowIfCancellationRequested();
            var error = await Dispatcher.UIThread.InvokeAsync<string?>(() =>
            {
                var doc = _window.Document;
                if (document != doc.DocumentId || doc.Pages.FirstOrDefault(p => p.Id == pageId) is not { } page)
                    return "ไม่พบหน้าในโปรเจกต์นี้";
                if (_window.McpIsBusyOrProcessing || _window.McpIsUserEditingSelectedPage(pageId)) return EditingGuardMessage;
                if (!CanEditSourceText(page)) return OutsidePlan;
                var canEditRegions = CanEditRegions(page);
                if (!item.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array ||
                    items.GetArrayLength() is < 1 or > 32) return "ระบุ items 1–32 กรอบ";
                var target = PageTranslation.Capture(document, [page], page.Id);
                var ordered = BuildOrderedPacketFrames(target, page, ComfortableDialogueFontSize(page.PixelWidth), null);
                if (!MatchesPacket(item, document, page, ordered, true)) return StalePacket;
                var changes = new Dictionary<Guid, SourceRegion>();
                var removed = new HashSet<Guid>();
                var added = new List<SourceRegion>();
                foreach (var change in items.EnumerateArray())
                {
                    if (TryGetString(change, "regionId", out var regionKey) && regionKey == "new")
                    {
                        if (!canEditRegions) return OutsidePlan;
                        if (page.Regions.Length + added.Count >= EditorDocument.MaxRegions ||
                            change.EnumerateObject().Any(p => p.Name is not ("regionId" or "expectedSource" or "newSource" or "bounds") &&
                                p.Value.ValueKind != JsonValueKind.Null) ||
                            !TryGetString(change, "expectedSource", out var blank) || blank != "" ||
                            !TryGetString(change, "newSource", out var aside) || string.IsNullOrWhiteSpace(aside) || aside.Length > 2000 ||
                            !change.TryGetProperty("bounds", out var rect) || !Number(rect, "x", out var left) ||
                            !Number(rect, "y", out var top) || !Number(rect, "width", out var width) || !Number(rect, "height", out var height) ||
                            left < 0 || top < 0 || width < 4 || height < 4 || left + width > page.PixelWidth || top + height > page.PixelHeight)
                            return "ระบุข้อความที่ตกหล่นพร้อมขอบเขตในหน้า";
                        var missing = new SourceRegion(Guid.NewGuid(), left, top, width, height, aside.Trim()) { Kind = TextRegionKind.Aside };
                        if (LocalClean.HasMatchingPatch(page, missing) || page.Regions.Concat(added).Any(r => SameDialogueArea(r, missing)))
                            return "กรอบใหม่ซ้อนกรอบเดิม · ตรวจภาพก่อนเพิ่ม";
                        added.Add(missing);
                        continue;
                    }
                    if (!TryGetString(change, "regionId", out var raw) || raw == null || !TryFrame(raw, ordered, out var id))
                        return "รหัสกรอบไม่ถูกต้องหรือข้อมูลเปลี่ยน · ดึงหน้าใหม่";
                    if (removed.Contains(id) || changes.ContainsKey(id))
                        return $"กรอบ {id} ซ้ำในคำขอเดียวกัน";
                    if (page.Regions.FirstOrDefault(r => r.Id == id) is not { TextId: null } region ||
                        region.Kind == TextRegionKind.BackgroundText)
                        return $"กรอบ {id} มีคำแปลแล้ว เก็บภาพไว้ หรือไม่อยู่ในหน้านี้ · ดึงหน้าใหม่";
                    if (!TryGetString(change, "expectedSource", out var expected) || expected is null)
                        return $"กรอบ {region.Id} ต้องระบุ expectedSource (ต้นฉบับจริงคือ {JsonSerializer.Serialize(region.Source, McpProtocol.PayloadJson)})";
                    if (expected.Replace("\r\n", "\n", StringComparison.Ordinal) != region.Source.Replace("\r\n", "\n", StringComparison.Ordinal))
                        return $"กรอบ {region.Id} expectedSource ไม่ตรงกับต้นฉบับจริง ({JsonSerializer.Serialize(region.Source, McpProtocol.PayloadJson)}) · ดึงหน้าใหม่";
                    static bool Present(JsonElement obj, string name, out JsonElement value) =>
                        obj.TryGetProperty(name, out value) && value.ValueKind != JsonValueKind.Null;
                    bool hasDelete = Present(change, "deleteRegion", out var deleteProp);
                    bool hasPreserve = Present(change, "preserveArtwork", out var preserveProp);
                    if (hasDelete && deleteProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
                        hasPreserve && preserveProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return "เลือกเก็บภาพหรือลบกรอบอย่างเดียว";
                    bool delete = hasDelete && deleteProp.ValueKind == JsonValueKind.True;
                    bool preserve = hasPreserve && preserveProp.ValueKind == JsonValueKind.True;
                    bool correct = Present(change, "newSource", out _);
                    bool resize = Present(change, "bounds", out var bounds);
                    bool merge = Present(change, "mergeRegions", out var others);
                    if (!canEditRegions && (delete || preserve || resize || merge))
                        return OutsidePlan;
                    if (delete || preserve && !resize)
                    {
                        if (delete == preserve || correct || resize || merge)
                            return "เลือกเก็บภาพหรือลบกรอบอย่างเดียว";
                        if (delete && !LocalClean.HasMatchingPatch(page, region)) removed.Add(id);
                        else if (preserve && region.Kind.IsOutsideBalloon())
                            changes.Add(id, region.WithKind(TextRegionKind.BackgroundText));
                        else return "กรอบมีชั้นแก้ภาพหรือเก็บภาพไม่ได้";
                        continue;
                    }
                    if (preserve && (correct || merge || !region.Kind.IsOutsideBalloon())) return "ปรับขอบเขตก่อนเก็บภาพเท่านั้น";
                    if ((resize || merge) && LocalClean.HasMatchingPatch(page, region)) return "กรอบนี้มีชั้นแก้ภาพแล้ว";
                    if (correct)
                    {
                        if (!TryGetString(change, "newSource", out var source) || string.IsNullOrWhiteSpace(source) ||
                            source.Length > 20000) return "ระบุต้นฉบับที่ตรวจแล้ว";
                        region = region with { Source = source.Trim() };
                    }
                    if (merge)
                    {
                        if (!correct || resize || others.ValueKind != JsonValueKind.Array || others.GetArrayLength() is < 1 or > 8)
                            return "รวมกรอบต้องส่ง newSource และ mergeRegions 1–8 กรอบ";
                        foreach (var other in others.EnumerateArray())
                        {
                            if (other.ValueKind != JsonValueKind.String || !TryFrame(other.GetString()!, ordered, out var key) ||
                                key == id || changes.ContainsKey(key) || !removed.Add(key) ||
                                page.Regions.FirstOrDefault(r => r.Id == key) is not { TextId: null } part ||
                                part.Kind != region.Kind || LocalClean.HasMatchingPatch(page, part))
                                return "กรอบที่จะรวมซ้ำ ต่างชนิด หรือแก้ไปแล้ว";
                            double x = Math.Min(region.X, part.X), y = Math.Min(region.Y, part.Y);
                            region = Resize(region, x, y, Math.Max(region.X + region.Width, part.X + part.Width) - x,
                                Math.Max(region.Y + region.Height, part.Y + part.Height) - y);
                        }
                    }
                    if (resize)
                    {
                        if (!Number(bounds, "x", out var x) || !Number(bounds, "y", out var y) ||
                            !Number(bounds, "width", out var w) || !Number(bounds, "height", out var h) ||
                            x < 0 || y < 0 || w < 1 || h < 1 || x + w > page.PixelWidth || y + h > page.PixelHeight)
                            return "ขอบเขตกรอบไม่ถูกต้อง";
                        region = Resize(region, x, y, w, h);
                    }
                    if (!correct && !resize) return "ระบุการแก้ไขกรอบ";
                    changes.Add(id, preserve ? region.WithKind(TextRegionKind.BackgroundText) : region);
                }
                token.ThrowIfCancellationRequested();
                doc.ApplyVisualReview(page, [.. page.Regions.Where(r => !removed.Contains(r.Id)).Select(r => changes.GetValueOrDefault(r.Id, r)), .. added]);
                _plan?.Advance(doc.Pages.First(p => p.Id == pageId));
                return null;
            });
            results.Add(new { pageId, applied = error == null, error });
        }
        return McpWireResponse.SuccessJson(new { pages = results });
    }

    private async Task<McpWireResponse> VisualBatchAsync(JsonElement? args, bool review, CancellationToken token)
    {
        if (!BatchPages(args, review, out var document, out var pages))
            return McpWireResponse.Failure($"ระบุ documentId และหน้า 1–{MaxBatchPages} หน้าที่ไม่ซ้ำกัน");
        var snapshot = await Dispatcher.UIThread.InvokeAsync(() => (
            _window.Document.DocumentId, _window.Document.Pages, _window.McpImageRequestMiB,
            CleanNotes: review ? CleanNotes() : [],
            States: review ? pages.Keys.ToDictionary(id => id, _window.PipelineStatus) : null));
        if (snapshot.DocumentId != document || pages.Keys.Any(id => !snapshot.Pages.Any(p => p.Id == id)))
            return McpWireResponse.Failure("ไม่พบหน้าที่ขอในโปรเจกต์นี้");
        var blocks = new List<McpContentBlock>();
        var flagged = new HashSet<Guid>();
        var windowCapBytes = Math.Min(Math.Clamp(snapshot.McpImageRequestMiB, 1, 16) * 1024L * 1024, McpProtocol.BatchMaxImageBytes);
        var budget = Math.Max(64 * 1024L, (windowCapBytes - 128 * 1024) / pages.Count);
        foreach (var (pageId, item) in pages)
        {
            token.ThrowIfCancellationRequested();
            var page = snapshot.Pages.First(p => p.Id == pageId);
            var state = snapshot.States?[pageId];
            if (review && state is null && _plan is { Mode: AssistantRunMode.Translate } &&
                AssistantRunPlan.PendingFrameIds(document, page).Length > 0)
                state = "pendingTranslation";
            if (state is { } status)
            {
                blocks.AddRange(McpWireResponse.SuccessJson(new { pageId, status, retry = status == "pending" }).Content!);
                continue;
            }
            McpWireResponse reply;
            if (review)
            {
                var result = await Task.Run(() => ReviewRenderedAsync(page, budget, token, WorkRecipe, snapshot.CleanNotes), token).ConfigureAwait(false);
                reply = result.Reply;
                if (result.NeedsReview) flagged.Add(pageId);
            }
            else
            {
                var options = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(item)!;
                options["documentId"] = JsonSerializer.SerializeToElement(document);
                reply = await GetVisualContextAsync(JsonSerializer.SerializeToElement(options), token, budget);
            }
            if (!reply.Ok) return McpWireResponse.Failure($"{pageId} · {reply.Error}");
            blocks.AddRange(reply.Content!);
        }
        token.ThrowIfCancellationRequested();
        if (review && _plan is { } plan)
            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (_window.AssistantPlan != plan || token.IsCancellationRequested) return;
                foreach (var page in snapshot.Pages)
                    if (pages.ContainsKey(page.Id) && snapshot.States?[page.Id] is null) plan.RecordRendered(page, flagged.Contains(page.Id));
                _window.RefreshAssistantProgress();
            });
        return McpWireResponse.SuccessBlocks([.. blocks]);
    }

    internal static async Task<(McpWireResponse Reply, bool NeedsReview)> ReviewRenderedAsync(PageDocument page, long budget, CancellationToken token, WorkflowRecipe? recipe = null, WorkflowNote[]? notes = null)
    {
        using var original = ArtworkFit.DecodeOriginal(page, token);
        using var clean = ArtworkFit.Composite(page, original, token);
        var inspection = ArtworkFit.Inspect(page, clean, false, token, original);
        var issues = inspection.Issues;
        var collisions = McpLettering.Collisions(page, token);
        var conflicts = collisions.SelectMany(c => new[] { c.TextId, c.OtherTextId }).ToHashSet();
        foreach (var region in page.Regions)
            if (region.TextId is { } textId && conflicts.Contains(textId))
                issues.Add(new(region.Id, textId, "textCollision", "reposition"));
        foreach (var r in page.Regions)
            if (r.TextId is { } id && DuplicateCandidate(page, r) is { TextId: not null })
                issues.Add(new(r.Id, id, "possibleDuplicate", "inspectDialogue"));
        var ids = issues.OrderBy(i => i.Severity == "high" ? 0 : i.Severity == "warning" ? 1 : 2)
            .Select(i => i.RegionId).Distinct().ToArray();
        var rows = ids.Take(6).ToArray();
        var omittedCrops = ids.Length - rows.Length;
        var work = DescribeWork(page, recipe ?? WorkflowRecipe.FullAutomatic, notes ?? []);
        var workReview = work.Values.Any(f => f.SourceChanged || f.CleanIssue != null);
        var status = issues.Any(i => i.Severity == "high") || collisions.Length > 0 ? "confirmedDefect"
            : workReview || issues.Count > 0 || omittedCrops > 0 ? "reviewRequired"
            : inspection.CheckedRegions == 0 && page.Regions.Length > 0 ? "unverified"
            : "pass";
        var categoryCounts = new
        {
            image = issues.Count(i => i.Category == "image"),
            layout = issues.Count(i => i.Category == "layout"),
            completeness = issues.Count(i => i.Category == "completeness")
        };
        var meta = new
        {
            pageId = page.Id, status, categoryCounts, issues, frameWork = work.Values, collidingFrames = collisions,
            totalRegions = page.Regions.Length, checkedRegions = inspection.CheckedRegions,
            uncheckedRegions = page.Regions.Length - inspection.CheckedRegions, cropCount = rows.Length,
            dialogueReviewRequired = issues.Any(i => i.Severity != "info" &&
                page.Regions.Any(r => r.Id == i.RegionId && r.Kind is TextRegionKind.Balloon or TextRegionKind.Aside)),
            columns = new[] { "original", "clean", "rendered" }, rowRegionIds = rows, omittedCrops
        };
        // Manually placed text can collide without a source region to crop.
        var needsReview = workReview || collisions.Length > 0 || issues.Any(i => i.Severity != "info");
        if (rows.Length == 0 || status == "pass") return (McpWireResponse.SuccessJson(meta), needsReview);
        using var final = await RenderOverlayAsync(page, token).ConfigureAwait(false);
        const int cell = 300;
        using var sheet = new SKBitmap(cell * 3, cell * rows.Length);
        using var canvas = new SKCanvas(sheet);
        canvas.Clear(new SKColor(38, 41, 46));
        int col = 0;
        foreach (var bitmap in new[] { original, clean, final })
        {
            using var image = SKImage.FromBitmap(bitmap);
            for (int i = 0; i < rows.Length; i++)
            {
                token.ThrowIfCancellationRequested();
                var r = page.Regions.First(r => r.Id == rows[i]);
                var pad = ArtworkFit.NarrowColumn(r) ? Math.Clamp(r.Width, 20, 96) : 12;
                var bounds = new Avalonia.Rect(r.X, r.Y, r.Width, r.Height);
                if (r.TextId is { } tid && page.Texts.FirstOrDefault(t => t.Id == tid) is { } lettering)
                    bounds = bounds.Union(lettering.RotatedBounds());
                var src = new SKRect((float)Math.Max(0, bounds.Left - pad), (float)Math.Max(0, bounds.Top - 12),
                    (float)Math.Min(page.PixelWidth, bounds.Right + pad), (float)Math.Min(page.PixelHeight, bounds.Bottom + 12));
                var scale = (cell - 4) / Math.Max(src.Width, src.Height);
                float w = src.Width * scale, h = src.Height * scale;
                canvas.DrawImage(image, src, SKRect.Create(col * cell + (cell - w) / 2, i * cell + (cell - h) / 2, w, h),
                    new SKSamplingOptions(SKFilterMode.Linear));
            }
            col++;
        }
        canvas.Flush();
        var (bytes, _, _) = EncodeImageWithinBudget(sheet, sheet.Width, budget, SKEncodedImageFormat.Jpeg, ReviewSheetJpegQuality, token);
        if (bytes == null) return (McpWireResponse.Failure("ภาพตรวจใหญ่เกินไป · ลดจำนวนหน้า"), true);
        return (McpWireResponse.SuccessBlocks(new("image", Data: Convert.ToBase64String(bytes), MimeType: "image/jpeg"),
            new("text", Text: JsonSerializer.Serialize(meta, McpProtocol.PayloadJson))), needsReview);
    }
}
