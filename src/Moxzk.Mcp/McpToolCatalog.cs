using System.Text.Json;
using Moxzk.Desktop.Mcp;
using System.Text.Json.Nodes;

namespace Moxzk.Mcp;

internal static class McpToolCatalog
{
    public const string TranslateThaiPromptName = "moxzk_translate_thai";

    private static readonly HashSet<string> KnownToolNames = new(StringComparer.Ordinal)
    {
        "list_open_windows", "get_project_overview", "get_story_context", "update_story_context",
        "get_page_translation_packet", "get_pages_translation_packet", "get_pages_visual_context",
        "apply_visual_review", "review_rendered_pages", "get_visual_context", "update_source_text",
        "delete_region", "preserve_artwork", "apply_page_translation", "apply_pages_translation",
        "adjust_lettering", "run_local_step", "focus_canvas_target"
    };

    public static bool IsKnownTool(string? name) =>
        !string.IsNullOrWhiteSpace(name) && KnownToolNames.Contains(name);

    private static JsonObject TranslationProperties() => new()
    {
        ["id"] = Prop("string", "Frame / region ID (GUID or short id like f1) copied from the packet."),
        ["text"] = Prop("string", "Translated lettering text for this frame."),
        ["kind"] = EnumProp("Optional classification for outside-balloon free text.", "sound_effect", "aside", "background_text"),
        ["emotion"] = Prop("string", "Optional emotion: neutral, happy, angry, sad, fear, surprise, embarrassed, playful, serious, desperate, unknown."),
        ["delivery"] = Prop("string", "Infer from context while translating. Optional whisper, soft, normal, emphasis, raised, shout, scream, trembling, weak or thought. Include intensity and confidence with delivery. Omit for ordinary speech."),
        ["intensity"] = Prop("integer", "Strength of delivery, 1 to 5."),
        ["confidence"] = Prop("string", "Confidence in delivery: low, medium or high.")
    };

    private static JsonObject PageTranslationSchema(bool includeReplace = true) => Schema(new JsonObject
    {
        ["pageId"] = Prop("string", "Target page ID (GUID)."),
        ["packetStamp"] = Prop("string", "Required for short IDs. Copy this page’s packetStamp from the latest packet. Refetch after any edit."),
        ["sourceStamp"] = Prop("string", "Exact sourceStamp from get_pages_translation_packet."),
        ["translations"] = Arr(Schema(TranslationProperties(), "id", "text")),
        ["memory"] = Schema(new JsonObject
        {
            ["summary"] = Prop("string", "Concise factual summary of events on this page (1-2 short sentences, target <= 250 chars)."),
            ["terms"] = Arr(Schema(new JsonObject
            {
                ["source"] = Prop("string", "Verbatim source term."),
                ["translation"] = Prop("string", "Preferred translated spelling.")
            }, "source", "translation"))
        }, "summary", "terms"),
        ["replaceExisting"] = includeReplace ? Prop("boolean", "If true, allow replacing existing accepted translations on this page.") : null
    }, "pageId", "sourceStamp", "translations");

    private static JsonObject StoryBibleSchema() => Schema(new JsonObject
    {
        ["characters"] = Arr(Schema(new JsonObject
        {
            ["name"] = Prop("string", "Canonical character name."),
            ["aliases"] = Arr(new JsonObject { ["type"] = "string" }, "Known alternate names or nicknames."),
            ["gender"] = Prop("string", "Character gender."),
            ["personality"] = Prop("string", "Key personality traits."),
            ["speechStyle"] = Prop("string", "Typical tone and speaking style."),
            ["selfPronoun"] = Prop("string", "Preferred Thai first-person pronoun."),
            ["addressRules"] = Prop("string", "How this character addresses others.")
        }, "name"), "Recurring character profiles (up to 24)."),
        ["settingAndArcs"] = Prop("string", "Concise setting and active story arcs (<= 1,600 chars)."),
        ["glossary"] = Arr(Schema(new JsonObject
        {
            ["source"] = Prop("string", "Verbatim source term."),
            ["translation"] = Prop("string", "Preferred translated spelling.")
        }, "source", "translation"), "Consistent story glossary terms (up to 64).")
    });

    public static JsonArray BuildToolsList() => new(
        Tool("list_open_windows",
            "List all currently open Moxzk Desktop windows with MCP enabled, sorted by most recently active.",
            Schema(new JsonObject())),
        Tool("get_project_overview",
            "Get the active Moxzk project metadata, documentId, page list, translation/OCR progress and workCounts (detectPending, pending, review, readPending, cleanPending, fitPending). Counts may overlap. Respect resumeAt.",
            Schema(TargetProperties())),
        Tool("get_story_context",
            "Read the project's owner notes, glossary, accumulation setting, and accumulated story memory (summary and terms).",
            Schema(TargetProperties())),
        Tool("update_story_context",
            "Update the project's owner notes, glossary, automatic memory accumulation setting, or storyBible (characters, settingAndArcs, glossary, <= 4,000 chars).",
            Schema(WithTarget(new JsonObject
            {
                ["notes"] = Prop("string", "Owner translation notes (tone, character relationships, style rules)."),
                ["glossary"] = Prop("string", "Owner glossary lines mapping source terms to preferred translations."),
                ["accumulate"] = Prop("boolean", "Whether to accumulate automatic per-page story memory."),
                ["storyBible"] = StoryBibleSchema()
            }))),
        Tool("get_page_translation_packet",
            "Fetch a single page's OCR dialogue frames (in manga RTL reading order with x/y/width/height, calibrated estimatedThaiChars, and blank balloons needing visual reading flagged with needsVisualOcr, and per-frame work with stage states, sourceChanged, manualOverride, angle, suggestedAngle and cleanIssue), sourceStamp, bounded automatic.summary (with summaryMeta), and bounded neighboringDialogue. Prefer get_pages_translation_packet when translating multiple pages.",
            Schema(WithTarget(new JsonObject
            {
                ["pageId"] = Prop("string", "Target page ID (GUID) from get_project_overview."),
                ["pageIndex"] = Prop("integer", "Target 1-based page index when pageId is not provided."),
                ["replaceExisting"] = Prop("boolean", "If true, mark frames with existing translations for re-translation as well."),
                ["compact"] = Prop("boolean", "If true, omit repeated static guidance, owner context, and neighboringDialogue to save tokens in continuing chats.")
            }))),
        Tool("get_pages_translation_packet",
            $"Fetch 1–{McpProtocol.BatchPages} pages with shared story context and short RTL frame IDs (f1..fN), packetStamp, sourceStamp, estimatedThaiChars, visualReview and frames[].work even in compact mode. Translate only pending writable frames. Pass compact=true on batch 2+ to omit repeated owner notes/glossary while keeping thaiGuidance, storyBible, and neighboringDialogue.",
            Schema(WithTarget(new JsonObject
            {
                ["pageIds"] = Arr(new JsonObject { ["type"] = "string" }, $"1 to {McpProtocol.BatchPages} target page IDs (GUIDs) from get_project_overview, processed in ascending pageIndex order."),
                ["replaceExisting"] = Prop("boolean", "If true, mark frames with existing translations for re-translation as well."),
                ["compact"] = Prop("boolean", "If true, omit repeated owner notes/glossary while keeping thaiGuidance, storyBible, and neighboringDialogue to save tokens in continuing chats.")
            }), "documentId", "pageIds")),
        Tool("get_pages_visual_context",
            $"Fetch 1–{McpProtocol.BatchPages} pages in order. Each page can request a full scene or numbered region crops. Each image precedes its metadata.",
            Schema(WithTarget(new JsonObject
            {
                ["pages"] = Batch(Schema(new JsonObject
                {
                    ["pageId"] = Prop("string", "Page GUID."),
                    ["packetStamp"] = Prop("string", "Required for short IDs."),
                    ["regionIds"] = Batch(Prop("string", "Region GUID or fN."), 9),
                    ["maxWidth"] = Prop("integer", "Use 640 for scenes."),
                    ["includeOverlay"] = Prop("boolean", "Include Clean, Paint and lettering.")
                }, "pageId"))
            }), "documentId", "pages")),
        Tool("apply_visual_review",
            "Correct OCR, resize, merge, delete duplicate regions or preserve artwork before translation. One Undo per page. Check each page result then refetch packets.",
            Schema(WithTarget(new JsonObject
            {
                ["pages"] = Batch(Schema(new JsonObject
                {
                    ["pageId"] = Prop("string", "Page GUID."),
                    ["packetStamp"] = Prop("string", "Latest packet stamp for the whole page."),
                    ["items"] = Batch(Schema(new JsonObject
                    {
                        ["regionId"] = Prop("string", "GUID or fN. Use new only for visually confirmed missing dialogue as an aside, with empty expectedSource, newSource and original page pixel bounds."),
                        ["expectedSource"] = Prop("string", "Exact original OCR or empty string."),
                        ["newSource"] = Prop("string", "Verified source correction. Omit for preserveArtwork."),
                        ["deleteRegion"] = Prop("boolean", "True only for verified duplicates or false detections. Use alone."),
                        ["mergeRegions"] = Batch(Prop("string", "Additional same-kind GUID or fN. Supply complete newSource in reading order. Uses union bounds."), 8),
                        ["bounds"] = Schema(new JsonObject
                        {
                            ["x"] = Prop("number", "Page pixel left."), ["y"] = Prop("number", "Page pixel top."),
                            ["width"] = Prop("number", "Pixel width."), ["height"] = Prop("number", "Pixel height.")
                        }, "x", "y", "width", "height"),
                        ["preserveArtwork"] = Prop("boolean", "True for original outside effects. May include bounds to exclude nearby dialogue.")
                    }, "regionId", "expectedSource"), 32)
                }, "pageId", "packetStamp", "items"))
            }), "documentId", "pages")),
        Tool("review_rendered_pages",
            "Read-only review after Clean and Fit. frameWork lists states, sourceChanged, manualOverride, angle, suggestedAngle and cleanIssue by regionId/textId. Pending or failed pages return status only. Continue independent work and retry pending IDs once ready. Reports severity, missing Clean, damage, incomplete bounds, residual ink, collisions, small type, awkward wrapping and overflow. Up to six comparison rows per page in rowRegionIds order. Inspect omitted crops separately.",
            Schema(WithTarget(new JsonObject { ["pageIds"] = Batch(Prop("string", "Page GUID.")) }), "documentId", "pageIds")),
        Tool("get_visual_context",
            "Render a cropped region (PNG) or full manga page (JPEG, default maxWidth=960). Use regionIds for numbered crop sheets. Omit both ID fields and set maxWidth=640 for new characters, scenes or visual ambiguity. Set includeOverlay=true to inspect rendered Clean patches, Paint, and Thai lettering.",
            Schema(WithTarget(new JsonObject
            {
                ["pageId"] = Prop("string", "Target page ID (GUID)."),
                ["pageIndex"] = Prop("integer", "Target 1-based page index when pageId is not provided."),
                ["packetStamp"] = Prop("string", "Required for short IDs. Copy this page’s packetStamp from the latest packet. Refetch after any edit."),
                ["regionId"] = Prop("string", "Optional source region ID (GUID or short frame id like f1) to crop around a specific balloon/text region."),
                ["regionIds"] = Batch(new JsonObject { ["type"] = "string" }, 9, "Render a numbered contact sheet of 1-9 crops on pageId. Use IDs from visualReview, omit regionId. Short IDs require packetStamp."),
                ["maxWidth"] = Prop("integer", "Optional maximum image width in pixels (defaults to 960 for full page, 1280 for cropped region)."),
                ["includeOverlay"] = Prop("boolean", "If true, render Clean patches, Paint, and Thai lettering overlay instead of raw artwork (default false).")
            }))),
        Tool("update_source_text",
            "Correct an OCR source text string in a specific region using optimistic concurrency (expectedSource must match).",
            Schema(WithTarget(new JsonObject
            {
                ["pageId"] = Prop("string", "Target page ID (GUID)."),
                ["packetStamp"] = Prop("string", "Required for short IDs. Copy this page’s packetStamp from the latest packet. Refetch after any edit."),
                ["regionId"] = Prop("string", "Target source region ID (GUID or short frame id like f1)."),
                ["expectedSource"] = Prop("string", "Current OCR source text expected before applying the fix."),
                ["newSource"] = Prop("string", "Corrected source text.")
            }), "documentId", "pageId", "regionId", "expectedSource", "newSource")),
        Tool("preserve_artwork",
            "Undoably mark unlettered outside text or decorative SFX as original artwork. Keeps the region and skips OCR, translation and Clean. Does not undo existing patches.",
            Schema(WithTarget(new JsonObject
            {
                ["pageId"] = Prop("string", "Page GUID."),
                ["regionId"] = Prop("string", "Region GUID from visualReview or short frame ID."),
                ["packetStamp"] = Prop("string", "Current page packetStamp. Required for short IDs."),
                ["expectedSource"] = Prop("string", "Exact source or empty string if unread.")
            }), "documentId", "pageId", "regionId", "expectedSource")),
        Tool("delete_region",
            "Undoably remove/dismiss a duplicate or noise source region on a page (enters Moxzk's normal Undo stack; never deletes pages or writes .mzk/.moxzk to disk; refuses regions that already have linked non-blank translations).",
            Schema(WithTarget(new JsonObject
            {
                ["pageId"] = Prop("string", "Target page ID (GUID)."),
                ["packetStamp"] = Prop("string", "Required for short IDs. Copy this page’s packetStamp from the latest packet. Refetch after any edit."),
                ["regionId"] = Prop("string", "Target source region ID (GUID or short frame id like f1) to remove."),
                ["expectedSource"] = Prop("string", "Current OCR source text expected before removing (pass \"\" for a blank region)."),
                ["reason"] = Prop("string", "Optional brief reason for dismissing this region (e.g. duplicate, noise).")
            }), "documentId", "pageId", "regionId", "expectedSource")),
        Tool("apply_page_translation",
            "Apply translated text items to a single page in Moxzk (undoable) with sourceStamp verification, optional per-page memory, and optional storyBible (characters, settingAndArcs, glossary, <= 4,000 chars). Accepts full GUIDs or short frame IDs (f1, f2, ...).",
            Schema(WithTarget(new JsonObject
            {
                ["pageId"] = Prop("string", "Target page ID (GUID)."),
                ["packetStamp"] = Prop("string", "Required for short IDs. Copy this page’s packetStamp from the latest packet. Refetch after any edit."),
                ["sourceStamp"] = Prop("string", "Exact sourceStamp returned by get_page_translation_packet or get_pages_translation_packet."),
                ["translations"] = Arr(Schema(TranslationProperties(), "id", "text"), "List of translated items matching requested frame IDs."),
                ["memory"] = Schema(new JsonObject
                {
                    ["summary"] = Prop("string", "Concise factual summary of events on this page (1-2 short sentences, target <= 250 chars)."),
                    ["terms"] = Arr(Schema(new JsonObject
                    {
                        ["source"] = Prop("string", "Verbatim source term."),
                        ["translation"] = Prop("string", "Preferred translated spelling.")
                    }, "source", "translation"), "Key terms/names appearing verbatim on this page with preferred translations.")
                }, "summary", "terms"),
                ["storyBible"] = StoryBibleSchema(),
                ["replaceExisting"] = Prop("boolean", "If true, allow replacing existing accepted translations on this page.")
            }), "documentId", "pageId", "sourceStamp", "translations")),
        Tool("apply_pages_translation",
            $"Apply translated text items to 1–{McpProtocol.BatchPages} pages sequentially in one MCP call, chaining per-page PageMemory, optionally updating storyBible (characters, settingAndArcs, glossary, <= 4,000 chars), and creating separate per-page Undo entries. Accepts full GUIDs or short frame IDs (f1, f2, ...).",
            Schema(WithTarget(new JsonObject
            {
                ["pages"] = Arr(PageTranslationSchema(), $"1 to {McpProtocol.BatchPages} pages to apply sequentially in ascending pageIndex order."),
                ["storyBible"] = StoryBibleSchema()
            }), "documentId", "pages")),
        Tool("adjust_lettering",
            "Adjust lettering after review_rendered_pages (1 repair pass per page in scoped assistant runs; Translate: run-created frames only, Polish: existing frames on selected pages). Preserve manual formatting and angles. Do not change stale translations. Supports nudging/resizing, tightening text (auto-shrinks if overflowing without explicit fontSize), fontSize, outlineWidth/outlineColor, and bold. One Undo entry per page.",
            Schema(WithTarget(new JsonObject
            {
                ["pages"] = Batch(Schema(new JsonObject
                {
                    ["pageId"] = Prop("string", "Target page ID (GUID)."),
                    ["items"] = Batch(Schema(new JsonObject
                    {
                        ["textId"] = Prop("string", "Target TextObject GUID (required if regionId is omitted)."),
                        ["regionId"] = Prop("string", "Source region GUID linked to the target TextObject (required if textId is omitted)."),
                        ["expectedText"] = Prop("string", "For proofreading, copy existingTranslation exactly from frames or additionalLettering in get_pages_translation_packet. A mismatch rejects this page."),
                        ["text"] = Prop("string", "Revised Thai wording. Smooth stiff literal novelese into natural spoken Thai matching character voice and era. On explicit proofreading requests read all existing dialogue, including Done frames, even when layout fits. Send only changed lines using work.textId and expectedText."),
                        ["dx"] = Prop("number", "Optional horizontal pixel nudge (cannot combine with x)."),
                        ["dy"] = Prop("number", "Optional vertical pixel nudge (cannot combine with y)."),
                        ["x"] = Prop("number", "Optional absolute left X in page pixels (cannot combine with dx)."),
                        ["y"] = Prop("number", "Optional absolute top Y in page pixels (cannot combine with dy)."),
                        ["width"] = Prop("number", "Optional box width in page pixels (>= 8)."),
                        ["height"] = Prop("number", "Optional box height in page pixels (>= 8)."),
                        ["fontSize"] = Prop("number", $"Optional font size ({McpProtocol.MinimumRepairFont} to {McpProtocol.MaximumRepairFont})."),
                        ["outlineWidth"] = Prop("number", $"Optional outline width (0 to {McpProtocol.MaximumRepairOutline})."),
                        ["outlineColor"] = Prop("string", "Optional outline color as #RRGGBB or #AARRGGBB."),
                        ["bold"] = Prop("boolean", "Optional bold emphasis toggle.")
                    }), 32, "1 to 32 lettering adjustments on this page.")
                }, "pageId", "items"))
            }), "documentId", "pages")),
        Tool("run_local_step",
            "Run a local Moxzk processing step (detect, ocr, clean, or fit) for the project or selected pages. Inspect deferredPages for pending translations. Retry only deferred pages after resolving pendingFrameIds.",
            Schema(WithTarget(new JsonObject
            {
                ["step"] = EnumProp("Local processing stage to execute.", "detect", "ocr", "clean", "fit"),
                ["scope"] = EnumProp("Provide scope or pageIds. pageIds alone implies pages. Never combine pageIds with current/all.", "all", "current", "pages"),
                ["pageIds"] = Arr(new JsonObject { ["type"] = "string" }, "Required when scope is 'pages': list of page IDs (GUIDs) to process.")
            }), "documentId", "step")),
        Tool("focus_canvas_target",
            "Navigate the Moxzk Desktop canvas to a specific page and optionally select/focus a source region or text item.",
            Schema(WithTarget(new JsonObject
            {
                ["pageId"] = Prop("string", "Target page ID (GUID)."),
                ["packetStamp"] = Prop("string", "Required for short IDs. Copy this page’s packetStamp from the latest packet. Refetch after any edit."),
                ["regionId"] = Prop("string", "Optional source region ID (GUID or short frame id like f1) to highlight/select."),
                ["textId"] = Prop("string", "Optional translated text item ID (GUID) to focus.")
            }), "documentId", "pageId"))
    );

    public static JsonArray BuildPromptsList() => new(new JsonObject
    {
        ["name"] = TranslateThaiPromptName,
        ["description"] = "Moxzk Thai manga lettering and translation workflow guidelines for MCP translation sessions.",
        ["arguments"] = new JsonArray(new JsonObject
        {
            ["name"] = "pageRef",
            ["description"] = "Optional page index, range, or pageId to focus on.",
            ["required"] = false
        })
    });

    public static JsonObject? BuildPromptGetResult(string? name, JsonElement? arguments)
    {
        if (!string.Equals(name, TranslateThaiPromptName, StringComparison.Ordinal)) return null;
        var pageRef = arguments is { ValueKind: JsonValueKind.Object } args &&
            args.TryGetProperty("pageRef", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
        var focusLine = string.IsNullOrWhiteSpace(pageRef) ? "" : $"\nTarget focus: {pageRef}\n";
        var promptText = $"""
            You are translating manga lettering into Thai inside Moxzk Desktop via MCP.{focusLine}
            ## Frame state
            Respect page scope, resumeAt and queuedPageIds. Check workCounts, frames[].work and review_rendered_pages.frameWork (regionId/textId). Use readState, translateState, cleanState and fitState to skip Done/Skipped, wait for prerequisites on Waiting and flag Review for the owner. Pending never grants extra permissions.
            Submit only translate=true with work.translateState=Pending. Use other frames for context. For sourceChanged=true keep the translation, report page and frame for the owner to decide on Canvas and continue independent work. Preserve manualOverride formatting and position.
            Preserve angle (clockwise degrees, including explicit zero). Check rotated ink for clipping. suggestedAngle is advisory only. Do not rotate vertical Japanese or send angle to adjust_lettering.
            Check cleanIssue even after Clean is Done. Report emptyMask/protectedMask for manual masking. Inspect possibleResidue/checkOutline against original and clean images, especially white Japanese lettering with black outlines. Never loop Clean.
            ## Workflow
            1. Call `list_open_windows` (if multiple windows may be open) and `get_project_overview` to get `documentId` and page status.
            2. Call `get_story_context` once to read the owner's notes, glossary, and accumulated story memory before translating.
            3. Fetch pending pages in batches of 1–{McpProtocol.BatchPages} pages using `get_pages_translation_packet` (use `compact: false` on batch 1, and `compact: true` on batches 2+ in the same chat to omit repeated owner notes/glossary while keeping `thaiGuidance`, `storyBible`, and `neighboringDialogue`). Frames are ordered in manga RTL reading order with short IDs (`f1`, `f2`, ...), coordinates, calibrated `estimatedThaiChars`, and blank balloons needing visual reading flagged `needsVisualOcr: true`.
            4. Inspect visualReview even when no translations are pending. In automatic detection and OCR, compare each page image with the packet for missing asides. Verify checkDuplicate pairs before merging. Use apply_visual_review with regionId=new only for visible missing dialogue. Read interrupted speech across frames as one thought. Use get_visual_context(pageId, regionIds) for numbered sheets of 1–9 crops. Confirm uncertain OneOCR readings, CJK punctuation mistaken for n, interjections and handwritten effects visually. Use update_source_text for verified text, preserve_artwork for intentional original effects, delete_region only for false detections/duplicates. Leave uncertain artwork intact for review. Pass the matching packetStamp for every short ID and refetch after edits.
            5. Use get_visual_context(pageId, maxWidth=640) for a scene change, new character or ambiguous speaker, action, anatomy (hair vs fur), gender or tone. Record only verified visual facts in memory.summary and names in memory.terms when accumulation is enabled.
            6. Send apply_pages_translation with sourceStamp and packetStamp per page and optional top-level storyBible (characters, settingAndArcs, glossary, <= 4,000 chars) so subsequent windows keep character/story context. Mark actual sounds sound_effect and asides aside. Preserve names and words. Run clean then fit via run_local_step only for unqueued pages. Never rerun queuedPageIds. Review ready pages while other pages process. Check notes, translationWithoutClean, cleanWithoutTranslation, overflowingFrames, smallFontFrames and collidingFrames. Call review_rendered_pages for 1–{McpProtocol.BatchPages} pages after Fit. Inspect comparison rows and request omitted crops via get_pages_visual_context with includeOverlay. If dialogueReviewRequired, inspect every flagged dialogue crop. When confirmed lettering issues remain (collisions, overflow, smallFont, awkwardLineBreak, low contrast on complexBackground), call adjust_lettering once on only affected pages (run-created frames only), re-run review_rendered_pages on those adjusted pages, then report unresolved issues by page and focus the first one. Zero overflow does not guarantee clean art. Keep names together and tighten verbose Thai to fit naturally. Never replace accepted text without permission.

            ## Thai Lettering Guidelines
            - Infer vocal delivery from dialogue and scene context while translating. Anger can be quiet. For distinctive speech or thoughts send delivery, intensity (1–5), confidence (low, medium, high) and optional emotion on each translation. Omit if unclear. Do not use punctuation alone, add labels to text or specify font sizes.
            - Write dialogue that sounds like real spoken Thai in the scene, never stiff literal novel translation (avoid ทว่า, เหตุใด, อย่างนั้นเหรอ, ให้ตายสิ, บ้าจริง, ชะมัด, สินะ, ซะแล้วสิ, หรอกนะ).
            - Keep questions, reactions, teasing, and unfinished thoughts in natural Thai rhythm. Distinguish speech, inner thoughts, and narration.
            - Drop pronouns when clear instead of mechanically mapping ฉัน, นาย, or เธอ. Choose pronouns, forms of address, and particles from the speaker, listener, and their actual relationship.
            - Use ครับ or ค่ะ only when the scene supports that degree of politeness. Keep casual speech casual and preserve deliberate formality.
            - For young people in modern settings, default to contemporary spoken Thai and current trend phrasing when it fits the beat, even without literal slang in the source. Use natural particles (อะ, ดิ, ปะ, เนอะ, เหอะ, มั้ง, ละ) and fitting everyday or trendy expressions (เอาดีๆ, จริงดิ, ทรงนี้, โคตร..., สุดจัด, เก็ตละ, ชิลๆ, นอยด์, เฟล, ช็อตฟีล, ปั่น, ตึงจัด, จึ้ง, ขิง, เบียว). Vary phrasing across adjacent balloons and keep period settings, heavy serious drama, and deliberately formal speakers free of anachronistic internet slang.
            - Follow the owner's notes and glossary strictly; they override automatic memory. Verbatim earlier source dialogue is stronger evidence than generated notes or prior translations.
            - Do not invent relationships, increase profanity beyond the character, or change who did what. Translate idioms by meaning and preserve the source's uncertainty and details.
            - For `outsideBalloon` IDs only, include optional `kind`: `sound_effect` (sound/impact), `aside` (detached spoken aside), or `background_text` (signage/scenery lettering). Omit `kind` when uncertain or for story captions. Keep effects and asides concise for the artwork space.
            - Each translated `text` must contain only the lettering to place in the frame — never paste notes, explanations, or memory into translations.
            """;
        return new JsonObject
        {
            ["description"] = "Moxzk Thai manga translation guidelines and MCP tool workflow.",
            ["messages"] = new JsonArray(new JsonObject
            {
                ["role"] = "user",
                ["content"] = new JsonObject { ["type"] = "text", ["text"] = promptText }
            })
        };
    }

    private static JsonObject Tool(string name, string description, JsonObject inputSchema) =>
        new() { ["name"] = name, ["description"] = description, ["inputSchema"] = inputSchema };

    private static JsonObject TargetProperties() => new()
    {
        ["documentId"] = Prop("string", "Optional target Moxzk documentId. Defaults to the most recently active window."),
        ["windowId"] = Prop("string", "Optional target Moxzk windowId. Defaults to the most recently active window.")
    };

    private static JsonObject WithTarget(JsonObject extra)
    {
        var props = TargetProperties();
        foreach (var kv in extra) props[kv.Key] = kv.Value?.DeepClone();
        return props;
    }

    private static JsonObject Prop(string type, string description) =>
        new() { ["type"] = type, ["description"] = description };

    private static JsonObject EnumProp(string description, params string[] values) => new()
    {
        ["type"] = "string", ["description"] = description, ["enum"] = new JsonArray(values.Select(v => (JsonNode)v).ToArray())
    };

    private static JsonObject Arr(JsonObject items, string? description = null)
    {
        var obj = new JsonObject { ["type"] = "array", ["items"] = items };
        if (description is not null) obj["description"] = description;
        return obj;
    }

    private static JsonObject Batch(JsonObject items, int max = McpProtocol.BatchPages, string? description = null)
    {
        var obj = new JsonObject { ["type"] = "array", ["items"] = items, ["minItems"] = 1, ["maxItems"] = max };
        if (description is not null) obj["description"] = description;
        return obj;
    }

    private static JsonObject Schema(JsonObject properties, params string[] required)
    {
        var clean = new JsonObject();
        foreach (var kv in properties)
            if (kv.Value is not null) clean[kv.Key] = kv.Value.DeepClone();
        var schema = new JsonObject { ["type"] = "object", ["properties"] = clean };
        if (required.Length > 0) schema["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray());
        return schema;
    }
}
