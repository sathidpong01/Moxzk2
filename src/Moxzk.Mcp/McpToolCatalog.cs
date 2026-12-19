using System.Text.Json;
using System.Text.Json.Nodes;

namespace Moxzk.Mcp;

internal static class McpToolCatalog
{
    public const string TranslateThaiPromptName = "moxzk_translate_thai";

    private static readonly HashSet<string> KnownToolNames = new(StringComparer.Ordinal)
    {
        "list_open_windows",
        "get_project_overview",
        "get_story_context",
        "update_story_context",
        "get_page_translation_packet",
        "get_visual_context",
        "update_source_text",
        "delete_region",
        "apply_page_translation",
        "run_local_step",
        "focus_canvas_target"
    };

    public static bool IsKnownTool(string? name) =>
        !string.IsNullOrWhiteSpace(name) && KnownToolNames.Contains(name);

    public static JsonArray BuildToolsList() => new(
        Tool(
            "list_open_windows",
            "List all currently open Moxzk Desktop windows with MCP enabled, sorted by most recently active.",
            Schema(new JsonObject())),
        Tool(
            "get_project_overview",
            "Get the active Moxzk project metadata, documentId, page list, translation/OCR progress, and status counts.",
            Schema(TargetProperties())),
        Tool(
            "get_story_context",
            "Read the project's owner notes, glossary, accumulation setting, and accumulated story memory (summary and terms).",
            Schema(TargetProperties())),
        Tool(
            "update_story_context",
            "Update the project's owner notes, glossary, or automatic memory accumulation setting.",
            Schema(WithTarget(new JsonObject
            {
                ["notes"] = Prop("string", "Owner translation notes (tone, character relationships, style rules)."),
                ["glossary"] = Prop("string", "Owner glossary lines mapping source terms to preferred translations."),
                ["accumulate"] = Prop("boolean", "Whether to accumulate automatic per-page story memory.")
            }))),
        Tool(
            "get_page_translation_packet",
            "Fetch a page's OCR dialogue frames (in manga RTL reading order with x/y/width/height, calibrated estimatedThaiChars, and blank Balloon regions flagged with needsVisualOcr), sourceStamp, bounded automatic.summary (with summaryMeta), and bounded neighboringDialogue (nearest 1-2 pages).",
            Schema(WithTarget(new JsonObject
            {
                ["pageId"] = Prop("string", "Target page ID (GUID) from get_project_overview."),
                ["pageIndex"] = Prop("integer", "Target 1-based page index when pageId is not provided."),
                ["replaceExisting"] = Prop("boolean", "If true, mark frames with existing translations for re-translation as well.")
            }))),
        Tool(
            "get_visual_context",
            "Render the full manga page or a cropped region as a PNG image. Defaults to raw artwork (includeOverlay=false) for OCR/speaker inspection; set includeOverlay=true to render Clean patches, Paint, and Thai lettering for post-translation visual QA.",
            Schema(WithTarget(new JsonObject
            {
                ["pageId"] = Prop("string", "Target page ID (GUID)."),
                ["pageIndex"] = Prop("integer", "Target 1-based page index when pageId is not provided."),
                ["regionId"] = Prop("string", "Optional source region ID (GUID) to crop around a specific balloon/text region."),
                ["maxWidth"] = Prop("integer", "Optional maximum image width in pixels for downscaling."),
                ["includeOverlay"] = Prop("boolean", "If true, render Clean patches, Paint, and Thai lettering overlay instead of raw artwork (default false).")
            }))),
        Tool(
            "update_source_text",
            "Correct an OCR source text string in a specific region using optimistic concurrency (expectedSource must match).",
            Schema(
                WithTarget(new JsonObject
                {
                    ["pageId"] = Prop("string", "Target page ID (GUID)."),
                    ["regionId"] = Prop("string", "Target source region ID (GUID)."),
                    ["expectedSource"] = Prop("string", "Current OCR source text expected before applying the fix."),
                    ["newSource"] = Prop("string", "Corrected source text.")
                }),
                "documentId", "pageId", "regionId", "expectedSource", "newSource")),
        Tool(
            "delete_region",
            "Undoably remove/dismiss a duplicate or noise source region on a page (enters Moxzk's normal Undo stack; never deletes pages or writes .moxzk to disk; refuses regions that already have linked non-blank translations).",
            Schema(
                WithTarget(new JsonObject
                {
                    ["pageId"] = Prop("string", "Target page ID (GUID)."),
                    ["regionId"] = Prop("string", "Target source region ID (GUID) to remove."),
                    ["expectedSource"] = Prop("string", "Current OCR source text expected before removing (pass \"\" for a blank region)."),
                    ["reason"] = Prop("string", "Optional brief reason for dismissing this region (e.g. duplicate, noise).")
                }),
                "documentId", "pageId", "regionId", "expectedSource")),
        Tool(
            "apply_page_translation",
            "Apply translated text items to a page in Moxzk (undoable) with sourceStamp verification and optional story memory update.",
            Schema(
                WithTarget(new JsonObject
                {
                    ["pageId"] = Prop("string", "Target page ID (GUID)."),
                    ["sourceStamp"] = Prop("string", "Exact sourceStamp returned by get_page_translation_packet."),
                    ["translations"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "List of translated items matching requested frame IDs.",
                        ["items"] = new JsonObject
                        {
                            ["type"] = "object",
                            ["properties"] = new JsonObject
                            {
                                ["id"] = Prop("string", "Frame / region ID (GUID) copied from the packet."),
                                ["text"] = Prop("string", "Translated lettering text for this frame."),
                                ["kind"] = new JsonObject
                                {
                                    ["type"] = "string",
                                    ["description"] = "Optional classification for outside-balloon free text.",
                                    ["enum"] = new JsonArray("sound_effect", "aside", "background_text")
                                }
                            },
                            ["required"] = new JsonArray("id", "text")
                        }
                    },
                    ["memory"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["description"] = "Optional per-page story memory to append when accumulation is enabled.",
                        ["properties"] = new JsonObject
                        {
                            ["summary"] = Prop("string", "Concise factual summary of events on this page."),
                            ["terms"] = new JsonObject
                            {
                                ["type"] = "array",
                                ["description"] = "Key terms/names appearing verbatim on this page with preferred translations.",
                                ["items"] = new JsonObject
                                {
                                    ["type"] = "object",
                                    ["properties"] = new JsonObject
                                    {
                                        ["source"] = Prop("string", "Verbatim source term."),
                                        ["translation"] = Prop("string", "Preferred translated spelling.")
                                    },
                                    ["required"] = new JsonArray("source", "translation")
                                }
                            }
                        },
                        ["required"] = new JsonArray("summary", "terms")
                    },
                    ["replaceExisting"] = Prop("boolean", "If true, allow replacing existing accepted translations on this page.")
                }),
                "documentId", "pageId", "sourceStamp", "translations")),
        Tool(
            "run_local_step",
            "Run a local Moxzk processing step (detect, ocr, clean, or fit) for the project or selected pages.",
            Schema(
                WithTarget(new JsonObject
                {
                    ["step"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Local processing stage to execute.",
                        ["enum"] = new JsonArray("detect", "ocr", "clean", "fit")
                    },
                    ["scope"] = new JsonObject
                    {
                        ["type"] = "string",
                        ["description"] = "Which pages to process.",
                        ["enum"] = new JsonArray("all", "current", "pages")
                    },
                    ["pageIds"] = new JsonObject
                    {
                        ["type"] = "array",
                        ["description"] = "Required when scope is 'pages': list of page IDs (GUIDs) to process.",
                        ["items"] = new JsonObject { ["type"] = "string" }
                    }
                }),
                "documentId", "step", "scope")),
        Tool(
            "focus_canvas_target",
            "Navigate the Moxzk Desktop canvas to a specific page and optionally select/focus a source region or text item.",
            Schema(
                WithTarget(new JsonObject
                {
                    ["pageId"] = Prop("string", "Target page ID (GUID)."),
                    ["regionId"] = Prop("string", "Optional source region ID (GUID) to highlight/select."),
                    ["textId"] = Prop("string", "Optional translated text item ID (GUID) to focus.")
                }),
                "documentId", "pageId"))
    );

    public static JsonArray BuildPromptsList() => new(
        new JsonObject
        {
            ["name"] = TranslateThaiPromptName,
            ["description"] = "Moxzk Thai manga lettering and translation workflow guidelines for MCP translation sessions.",
            ["arguments"] = new JsonArray(
                new JsonObject
                {
                    ["name"] = "pageRef",
                    ["description"] = "Optional page index, range, or pageId to focus on.",
                    ["required"] = false
                })
        });

    public static JsonObject? BuildPromptGetResult(string? name, JsonElement? arguments)
    {
        if (!string.Equals(name, TranslateThaiPromptName, StringComparison.Ordinal))
        {
            return null;
        }

        string? pageRef = null;
        if (arguments is { ValueKind: JsonValueKind.Object } args &&
            args.TryGetProperty("pageRef", out var pageRefProp) &&
            pageRefProp.ValueKind == JsonValueKind.String)
        {
            pageRef = pageRefProp.GetString();
        }

        var focusLine = string.IsNullOrWhiteSpace(pageRef)
            ? ""
            : $"\nTarget focus: {pageRef}\n";

        var promptText = $"""
            You are translating manga lettering into Thai inside Moxzk Desktop via MCP.{focusLine}
            ## Workflow
            1. Call `list_open_windows` (if multiple windows may be open) and `get_project_overview` to get `documentId` and page status.
            2. Call `get_story_context` to read the owner's notes, glossary, and accumulated story memory before translating.
            3. For each page to translate, call `get_page_translation_packet` to obtain frames in manga RTL reading order (`x`, `y`, `width`, `height`, `estimatedThaiChars`, `sourceStamp`, and any blank balloons flagged `blankSource: true` / `needsVisualOcr: true`).
            4. When speaker identity, tone, SFX context, or OCR accuracy is unclear — or a frame has `needsVisualOcr: true` — call `get_visual_context` (with `includeOverlay: false`, default) to inspect the raw artwork. Fix clear OCR errors with `update_source_text`, dismiss duplicate/noise regions safely with `delete_region` (undoable), and re-fetch the packet before applying translations.
            5. Call `apply_page_translation` with the exact `documentId`, `pageId`, `sourceStamp`, every requested frame `id`, and optional `memory` (factual summary + verbatim terms) when accumulation is enabled. Inspect returned `overflowingFrames` and `smallFontFrames` (frames squeezed below `readableMinFontSize`), tighten overly long Thai lines, and optionally inspect rendered Thai lettering via `get_visual_context(..., includeOverlay: true)`.

            ## Thai Lettering Guidelines
            - Write dialogue that sounds like real people speaking in the scene, using natural Thai word order and rhythm.
            - Keep questions, reactions, teasing, and unfinished thoughts in their original form. Distinguish speech, inner thoughts, and narration.
            - Choose pronouns, forms of address, and particles from the speaker, listener, and their established relationship. Omit pronouns when the meaning remains clear.
            - Use ครับ or ค่ะ only when the scene supports that degree of politeness. Keep casual speech casual and preserve deliberate formality.
            - Follow the owner's notes and glossary strictly; they override automatic memory. Verbatim earlier source dialogue is stronger evidence than generated notes or prior translations.
            - Do not invent relationships, add unsupported slang or profanity, or change who did what. Translate idioms by meaning and preserve the source's uncertainty and details.
            - For `outsideBalloon` IDs only, include optional `kind`: `sound_effect` (sound/impact), `aside` (detached spoken aside), or `background_text` (signage/scenery lettering). Omit `kind` when uncertain or for story captions. Keep effects and asides concise for the artwork space.
            - Each translated `text` must contain only the lettering to place in the frame — never paste notes, explanations, or memory into translations.
            """;

        return new JsonObject
        {
            ["description"] = "Moxzk Thai manga translation guidelines and MCP tool workflow.",
            ["messages"] = new JsonArray(
                new JsonObject
                {
                    ["role"] = "user",
                    ["content"] = new JsonObject
                    {
                        ["type"] = "text",
                        ["text"] = promptText
                    }
                })
        };
    }

    private static JsonObject Tool(string name, string description, JsonObject inputSchema) => new()
    {
        ["name"] = name,
        ["description"] = description,
        ["inputSchema"] = inputSchema
    };

    private static JsonObject TargetProperties() => new()
    {
        ["documentId"] = Prop("string", "Optional target Moxzk documentId. Defaults to the most recently active window."),
        ["windowId"] = Prop("string", "Optional target Moxzk windowId. Defaults to the most recently active window.")
    };

    private static JsonObject WithTarget(JsonObject extra)
    {
        var props = TargetProperties();
        foreach (var kv in extra)
        {
            props[kv.Key] = kv.Value?.DeepClone();
        }

        return props;
    }

    private static JsonObject Prop(string type, string description) => new()
    {
        ["type"] = type,
        ["description"] = description
    };

    private static JsonObject Schema(JsonObject properties, params string[] required)
    {
        var schema = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties
        };

        if (required.Length > 0)
        {
            var req = new JsonArray();
            foreach (var r in required)
            {
                req.Add(r);
            }

            schema["required"] = req;
        }

        return schema;
    }
}
