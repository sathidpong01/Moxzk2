using System.Collections.Immutable;
using System.Globalization;
using System.Text.Json;
using Avalonia.Threading;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;

namespace Moxzk.Desktop.Mcp;

public sealed partial class McpWorkspaceBridge
{
    private const string AdjustHint = "ตัวอย่าง: pages: [{\"pageId\":\"...\",\"items\":[{\"textId\":\"...\",\"dx\":-6,\"fontSize\":38,\"outlineWidth\":4}]}]";

    private sealed record LetteringAdjustmentSpec(
        Guid TextId,
        string? Text,
        double? Dx,
        double? Dy,
        double? X,
        double? Y,
        double? Width,
        double? Height,
        double? FontSize,
        double? OutlineWidth,
        uint? OutlineColor,
        bool? Bold);

    private static bool TryParseOptionalDouble(JsonElement item, string name, out double? value, out string? error)
    {
        value = null;
        error = null;
        if (!item.TryGetProperty(name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            return true;
        if (prop.ValueKind != JsonValueKind.Number || !prop.TryGetDouble(out var parsed) || !double.IsFinite(parsed))
        {
            error = $"ค่า {name} ต้องเป็นตัวเลขที่ถูกต้อง · {AdjustHint}";
            return false;
        }
        value = parsed;
        return true;
    }

    private static bool TryParseHexColor(string? raw, out uint color)
    {
        color = 0;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var span = raw.AsSpan().Trim();
        if (span.Length > 0 && span[0] == '#') span = span[1..];
        if (span.Length == 6)
        {
            if (!uint.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb)) return false;
            color = 0xFF000000u | rgb;
            return true;
        }
        if (span.Length == 8)
            return uint.TryParse(span, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out color);
        return false;
    }

    private static bool TryParseAdjustItem(PageDocument page, JsonElement item, out LetteringAdjustmentSpec? spec, out string? error)
    {
        spec = null;
        error = null;
        if (item.ValueKind != JsonValueKind.Object)
        {
            error = $"รายการใน items ต้องเป็น JSON Object · {AdjustHint}";
            return false;
        }

        var hasTextId = TryGetString(item, "textId", out var rawTextId) && !string.IsNullOrWhiteSpace(rawTextId);
        var hasRegionId = TryGetString(item, "regionId", out var rawRegionId) && !string.IsNullOrWhiteSpace(rawRegionId);
        if (!hasTextId && !hasRegionId)
        {
            error = $"ต้องระบุ textId หรือ regionId ในทุกรายการของ items · {AdjustHint}";
            return false;
        }

        Guid textId = Guid.Empty;
        if (hasTextId)
        {
            if (!Guid.TryParse(rawTextId, out textId) || textId == Guid.Empty)
            {
                error = $"textId ไม่ถูกต้อง: {rawTextId}";
                return false;
            }
        }
        if (hasRegionId)
        {
            if (!Guid.TryParse(rawRegionId, out var regionId) || regionId == Guid.Empty)
            {
                error = $"regionId ไม่ถูกต้อง: {rawRegionId}";
                return false;
            }
            var region = page.Regions.FirstOrDefault(r => r.Id == regionId);
            if (region?.TextId is not { } linkedId)
            {
                error = $"ไม่พบข้อความที่ผูกกับ regionId {regionId}";
                return false;
            }
            if (hasTextId && textId != linkedId)
            {
                error = $"textId {textId} ไม่ตรงกับ regionId {regionId}";
                return false;
            }
            textId = linkedId;
        }

        string? newText = null;
        if (item.TryGetProperty("text", out var textProp) && textProp.ValueKind != JsonValueKind.Null)
        {
            if (textProp.ValueKind != JsonValueKind.String)
            {
                error = $"ค่า text ต้องเป็นข้อความ · {AdjustHint}";
                return false;
            }
            newText = textProp.GetString();
            if (string.IsNullOrWhiteSpace(newText))
            {
                error = $"text ของกรอบ {textId} ต้องไม่ว่าง";
                return false;
            }
            if (newText.Length > 40_000)
            {
                error = $"text ของกรอบ {textId} ยาวเกิน 40,000 ตัวอักษร";
                return false;
            }
        }

        if (!TryParseOptionalDouble(item, "dx", out var dx, out error) ||
            !TryParseOptionalDouble(item, "dy", out var dy, out error) ||
            !TryParseOptionalDouble(item, "x", out var x, out error) ||
            !TryParseOptionalDouble(item, "y", out var y, out error) ||
            !TryParseOptionalDouble(item, "width", out var width, out error) ||
            !TryParseOptionalDouble(item, "height", out var height, out error) ||
            !TryParseOptionalDouble(item, "fontSize", out var fontSize, out error) ||
            !TryParseOptionalDouble(item, "outlineWidth", out var outlineWidth, out error))
            return false;

        if (dx.HasValue && x.HasValue)
        {
            error = "ห้ามส่ง dx พร้อมกับ x ในรายการเดียวกัน";
            return false;
        }
        if (dy.HasValue && y.HasValue)
        {
            error = "ห้ามส่ง dy พร้อมกับ y ในรายการเดียวกัน";
            return false;
        }

        uint? outlineColor = null;
        if (item.TryGetProperty("outlineColor", out var colorProp) && colorProp.ValueKind != JsonValueKind.Null)
        {
            if (colorProp.ValueKind != JsonValueKind.String || !TryParseHexColor(colorProp.GetString(), out var parsedColor))
            {
                error = "outlineColor ต้องเป็นรูปแบบ #RRGGBB หรือ #AARRGGBB";
                return false;
            }
            outlineColor = parsedColor;
        }

        bool? bold = null;
        if (item.TryGetProperty("bold", out var boldProp) && boldProp.ValueKind != JsonValueKind.Null)
        {
            if (boldProp.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                error = "ค่า bold ต้องเป็น true หรือ false";
                return false;
            }
            bold = boldProp.GetBoolean();
        }

        if (newText is null && !dx.HasValue && !dy.HasValue && !x.HasValue && !y.HasValue &&
            !width.HasValue && !height.HasValue && !fontSize.HasValue &&
            !outlineWidth.HasValue && !outlineColor.HasValue && !bold.HasValue)
        {
            error = $"ต้องระบุการปรับแต่งอย่างน้อย 1 ฟิลด์สำหรับกรอบ {textId} · {AdjustHint}";
            return false;
        }

        if (fontSize is { } fs && fs is < McpProtocol.MinimumRepairFont or > McpProtocol.MaximumRepairFont)
        {
            error = $"fontSize ต้องอยู่ระหว่าง {McpProtocol.MinimumRepairFont} ถึง {McpProtocol.MaximumRepairFont} (ได้รับ {fs})";
            return false;
        }
        if (outlineWidth is { } ow && ow is < 0 or > McpProtocol.MaximumRepairOutline)
        {
            error = $"outlineWidth ต้องอยู่ระหว่าง 0 ถึง {McpProtocol.MaximumRepairOutline} (ได้รับ {ow})";
            return false;
        }

        spec = new(textId, newText, dx, dy, x, y, width, height, fontSize, outlineWidth, outlineColor, bold);
        return true;
    }

    private static bool TryApplySpecToText(PageDocument page, TextObject existing, LetteringAdjustmentSpec spec,
        out TextObject updated, out bool shouldAutoShrink, out string? error)
    {
        updated = existing;
        shouldAutoShrink = false;
        error = null;

        var newWidth = spec.Width ?? existing.Width;
        var newHeight = spec.Height ?? existing.Height;
        if (newWidth < 8 || newHeight < 8)
        {
            error = $"ขนาดกรอบ {existing.Id} ต้องกว้างและสูงอย่างน้อย 8 px";
            return false;
        }

        double newX;
        double newY;
        if (spec.X.HasValue || spec.Y.HasValue || spec.Width.HasValue || spec.Height.HasValue)
        {
            newX = spec.X ?? existing.X;
            newY = spec.Y ?? existing.Y;
            if (newX < 0 || newY < 0 || newX + newWidth > page.PixelWidth || newY + newHeight > page.PixelHeight)
            {
                error = $"ขอบเขตกรอบ {existing.Id} อยู่นอกหน้า ({page.PixelWidth}x{page.PixelHeight})";
                return false;
            }
        }
        else
        {
            newX = existing.X;
            newY = existing.Y;
        }

        if (spec.Dx is { } dx)
            newX = Math.Clamp(existing.X + dx, 0, Math.Max(0, page.PixelWidth - newWidth));
        if (spec.Dy is { } dy)
            newY = Math.Clamp(existing.Y + dy, 0, Math.Max(0, page.PixelHeight - newHeight));

        var newText = spec.Text ?? existing.Text;
        var newFontSize = spec.FontSize ?? existing.FontSize;
        var newOutlineWidth = spec.OutlineWidth ?? existing.OutlineWidth;
        var newOutlineColor = spec.OutlineColor ??
            (newOutlineWidth > 0 && existing.OutlineWidth == 0 ? 0xFFFFFFFFu : existing.OutlineColor);
        var newBold = spec.Bold ?? existing.Bold;

        var textChanged = !string.Equals(newText, existing.Text, StringComparison.Ordinal);
        var widthChanged = Math.Abs(newWidth - existing.Width) > 0.001;
        var fontSizeChanged = Math.Abs(newFontSize - existing.FontSize) > 0.001;
        var clearWrap = textChanged || widthChanged || fontSizeChanged;

        updated = existing with
        {
            X = newX,
            Y = newY,
            Width = newWidth,
            Height = newHeight,
            Text = newText,
            FontSize = newFontSize,
            OutlineWidth = newOutlineWidth,
            OutlineColor = newOutlineColor,
            Bold = newBold,
            Wrap = clearWrap ? null : existing.Wrap
        };
        shouldAutoShrink = textChanged && !spec.FontSize.HasValue;
        return true;
    }

    private async Task<McpWireResponse> AdjustLetteringAsync(JsonElement? args, CancellationToken token)
    {
        if (!BatchPages(args, false, out var documentId, out var pages))
            return McpWireResponse.Failure($"ระบุ documentId และ pages 1–5 หน้าที่ไม่ซ้ำกัน · {AdjustHint}");

        var results = new List<object>(pages.Count);
        foreach (var (pageId, pageItem) in pages)
        {
            token.ThrowIfCancellationRequested();

            // Step 1: Capture immutable snapshot and validate permissions & arguments on UI thread.
            var capture = await Dispatcher.UIThread.InvokeAsync<(string? Error, PageDocument? Page, List<(TextObject Existing, TextObject Candidate, bool AutoShrink)>? Pending)>(() =>
            {
                var doc = _window.Document;
                if (documentId != doc.DocumentId || doc.Pages.FirstOrDefault(p => p.Id == pageId) is not { } page)
                    return ("ไม่พบหน้าในโปรเจกต์นี้", null, null);
                if (_window.PipelineStatus(pageId) == "pending" || _window.McpIsBusyOrProcessing || _window.McpIsUserEditingSelectedPage(pageId))
                    return (EditingGuardMessage, null, null);
                if (!pageItem.TryGetProperty("items", out var itemsEl) || itemsEl.ValueKind != JsonValueKind.Array ||
                    itemsEl.GetArrayLength() is < 1 or > 32)
                    return ($"ระบุ items 1–32 กรอบ · {AdjustHint}", null, null);

                var pending = new List<(TextObject Existing, TextObject Candidate, bool AutoShrink)>(itemsEl.GetArrayLength());
                var seenIds = new HashSet<Guid>();
                foreach (var itemEl in itemsEl.EnumerateArray())
                {
                    if (!TryParseAdjustItem(page, itemEl, out var spec, out var parseError) || spec is null)
                        return (parseError, null, null);
                    if (!seenIds.Add(spec.TextId))
                        return ($"textId ซ้ำกันในรายการปรับแต่ง: {spec.TextId}", null, null);
                    if (page.Texts.FirstOrDefault(t => t.Id == spec.TextId) is not { } existing)
                        return ($"ไม่พบข้อความ textId {spec.TextId} ในหน้านี้", null, null);
                    if (_plan is not null && (_window.AssistantPlan != _plan || !_plan.AllowsLetteringRepair(page, existing.Id)))
                        return (OutsidePlan, null, null);
                    if (itemEl.TryGetProperty("expectedText", out var expected) &&
                        (expected.ValueKind != JsonValueKind.String || expected.GetString() != existing.Text))
                        return ("ข้อความเดิมเปลี่ยนแล้ว · อ่านหน้าใหม่ก่อนเกลา", null, null);
                    if (spec.Text is not null)
                    {
                        var source = page.Regions.FirstOrDefault(r => r.TextId == existing.Id)?.Source ?? existing.Source;
                        if (TranslationBasis.Changed(page, existing, source) ||
                            _plan?.Mode == AssistantRunMode.Polish && string.IsNullOrWhiteSpace(existing.Text))
                            return ("ข้ามกรอบที่ต้นฉบับเปลี่ยนหรือยังไม่มีคำแปล", null, null);
                    }
                    if (!TryApplySpecToText(page, existing, spec, out var candidate, out var autoShrink, out var applyError))
                        return (applyError, null, null);
                    pending.Add((existing, candidate, autoShrink && page.Evidence.Fit.GetValueOrDefault(existing.Id)?.Manual != true));
                }

                long totalChars = 0;
                var replacementMap = pending.ToDictionary(p => p.Existing.Id, p => p.Candidate);
                foreach (var t in page.Texts)
                {
                    var effective = replacementMap.TryGetValue(t.Id, out var r) ? r : t;
                    if ((totalChars += effective.Text.Length) > PageTranslation.PageOutputCharacters)
                        return ("ความยาวรวมของข้อความทั้งหน้าเกินกำหนด", null, null);
                }

                return (null, page, pending);
            });

            if (capture.Error is not null || capture.Page is null || capture.Pending is null)
            {
                results.Add(new { pageId, applied = false, error = capture.Error ?? "ไม่สามารถปรับแต่งข้อความได้" });
                continue;
            }

            // Step 2: Optional auto-shrink for tightened text OFF the UI thread.
            var capturedPage = capture.Page;
            var pendingList = capture.Pending;
            var preparedTexts = await Task.Run(() =>
            {
                var updatedMap = new Dictionary<Guid, TextObject>(pendingList.Count);
                foreach (var (existing, candidate, autoShrink) in pendingList)
                {
                    token.ThrowIfCancellationRequested();
                    var final = candidate;
                    var textChanged = !string.Equals(candidate.Text, existing.Text, StringComparison.Ordinal);
                    if (autoShrink && TextFitting.Overflows(capturedPage, final))
                    {
                        final = final with
                        {
                            FontSize = TextFitting.FontSizeToFit(capturedPage, final) ?? TextFitting.MinimumAutomaticFontSize
                        };
                    }
                    if (textChanged && !final.Text.Contains('\n'))
                        final = ThaiLineBreaking.Materialize(final);
                    updatedMap[final.Id] = final;
                }
                return (
                    Map: updatedMap,
                    Array: capturedPage.Texts.Select(t => updatedMap.TryGetValue(t.Id, out var next) ? next : t).ToImmutableArray());
            }, token).ConfigureAwait(false);

            // Step 3: Commit atomically as 1 Undo entry per page on UI thread without stealing focus.
            var commit = await Dispatcher.UIThread.InvokeAsync<(string? Error, PageDocument? UpdatedPage)>(() =>
            {
                var doc = _window.Document;
                if (documentId != doc.DocumentId)
                    return ("โปรเจกต์เปลี่ยนระหว่างปรับแต่งข้อความ", null);
                if (_window.PipelineStatus(pageId) == "pending" || _window.McpIsBusyOrProcessing || _window.McpIsUserEditingSelectedPage(pageId))
                    return (EditingGuardMessage, null);
                if (_plan is not null && (_window.AssistantPlan != _plan ||
                    pendingList.Any(p => !_plan.AllowsLetteringRepair(capturedPage, p.Existing.Id))))
                    return (OutsidePlan, null);
                token.ThrowIfCancellationRequested();
                if (!doc.TryApplyLetteringAdjustments(capturedPage, preparedTexts.Array))
                    return ("ข้อมูลหน้าเปลี่ยนระหว่างปรับแต่งข้อความ · กรุณาดึงข้อมูลหน้าใหม่", null);
                var afterPage = doc.Pages.First(p => p.Id == pageId);
                _plan?.CompleteLetteringRepair(afterPage);
                if (_plan?.Mode == AssistantRunMode.Polish) _window.RefreshAssistantProgress();
                return (null, afterPage);
            });

            if (commit.Error is not null || commit.UpdatedPage is null)
            {
                results.Add(new { pageId, applied = false, error = commit.Error ?? "ไม่สามารถปรับแต่งข้อความได้" });
                continue;
            }

            // Step 4: Return post-adjustment layout feedback OFF the UI thread.
            var afterPage = commit.UpdatedPage;
            var feedback = await Task.Run(() =>
            {
                var adjusted = new List<object>(preparedTexts.Map.Count);
                foreach (var (id, _) in preparedTexts.Map)
                {
                    token.ThrowIfCancellationRequested();
                    var text = afterPage.Texts.First(t => t.Id == id);
                    adjusted.Add(new
                    {
                        textId = text.Id,
                        x = Math.Round(text.X, 1),
                        y = Math.Round(text.Y, 1),
                        width = Math.Round(text.Width, 1),
                        height = Math.Round(text.Height, 1),
                        fontSize = Math.Round(text.FontSize, 1),
                        outlineWidth = Math.Round(text.OutlineWidth, 1),
                        angle = text.Angle,
                        overflows = TextFitting.Overflows(afterPage, text),
                        awkward = McpLettering.Awkward(text)
                    });
                }
                return (Items: adjusted, Collisions: McpLettering.Collisions(afterPage, token));
            }, token).ConfigureAwait(false);

            results.Add(new
            {
                pageId,
                applied = true,
                adjustedCount = preparedTexts.Map.Count,
                items = feedback.Items,
                collidingFrames = feedback.Collisions
            });
        }

        return McpWireResponse.SuccessJson(new { pages = results });
    }
}
