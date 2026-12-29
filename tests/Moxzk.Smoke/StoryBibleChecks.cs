using System.Collections.Immutable;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Threading;
using Moxzk.Desktop;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Mcp;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Translation;
using SkiaSharp;

namespace Moxzk.Smoke;

internal static class StoryBibleChecks
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void CheckThrows<T>(Action action, string message) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}: {message}");
    }

    private static byte[] MakePng(int w = 400, int h = 600)
    {
        using var bmp = new SKBitmap(w, h);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.White);
        using var paint = new SKPaint { Color = SKColors.Black };
        canvas.DrawRect(10, 10, w - 20, h - 20, new SKPaint { Color = SKColors.LightGray, IsStroke = true });
        using var data = bmp.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static PageDocument MakePage(int number, byte[] png, params SourceRegion[] regions) =>
        new(Guid.NewGuid(), $"page-{number:00}.png", png, 400, 600, [])
        {
            Regions = [.. regions]
        };

    private static int ReadProjectVersion(string mzkPath)
    {
        using var zip = ZipFile.OpenRead(mzkPath);
        using var stream = zip.GetEntry("project.json")!.Open();
        using var doc = JsonDocument.Parse(stream);
        return doc.RootElement.GetProperty("version").GetInt32();
    }

    private static bool ProjectHasBibleProperty(string mzkPath)
    {
        using var zip = ZipFile.OpenRead(mzkPath);
        using var stream = zip.GetEntry("project.json")!.Open();
        using var doc = JsonDocument.Parse(stream);
        return doc.RootElement.TryGetProperty("story", out var story) &&
               story.TryGetProperty("bible", out _);
    }

    private static void RewriteManifest(string srcPath, string dstPath, Func<JsonObject, JsonObject> mutate)
    {
        using var srcZip = ZipFile.OpenRead(srcPath);
        using var dstStream = File.Create(dstPath);
        using var dstZip = new ZipArchive(dstStream, ZipArchiveMode.Create);
        foreach (var entry in srcZip.Entries)
        {
            using var inStream = entry.Open();
            using var outStream = dstZip.CreateEntry(entry.FullName).Open();
            if (entry.FullName == "project.json")
            {
                var root = JsonNode.Parse(inStream)!.AsObject();
                var mutated = mutate(root);
                using var writer = new Utf8JsonWriter(outStream);
                mutated.WriteTo(writer);
            }
            else
            {
                inStream.CopyTo(outStream);
            }
        }
    }

    private static StoryBible MakeSampleBible() => new(
        Characters:
        [
            new CharacterProfile(
                "อากิระ",
                ["Akira", "อากิ"],
                Gender: "ชาย",
                Personality: "ใจร้อนแต่รักเพื่อน",
                SpeechStyle: "พูดตรงๆ สั้นกระชับ",
                SelfPronoun: "ฉัน",
                AddressRules: "เรียกเร็นว่า \"นาย\""),
            new CharacterProfile(
                "เร็น",
                ["Ren"],
                Gender: "หญิง",
                Personality: "สุภาพ รอบคอบ",
                SpeechStyle: "นุ่มนวล",
                SelfPronoun: "หนู",
                AddressRules: "เรียกอากิระว่า \"พี่\"")
        ],
        SettingAndArcs: "ช่วงต้นภาคแรก: ทั้งสองเดินทางมาถึงเมืองท่าหลังพายุสงบ และกำลังตามหาแผนที่ที่หายไป",
        Glossary:
        [
            new MemoryTerm("Harbor Guild", "กิลด์ท่าเรือ"),
            new MemoryTerm("Storm Bell", "ระฆังพายุ")
        ]);

    public static void Run(string artifactsDir)
    {
        var frame = new DispatcherFrame();
        Exception? failure = null;
        _ = RunAsync(artifactsDir).ContinueWith(t =>
        {
            failure = t.Exception?.GetBaseException();
            frame.Continue = false;
        }, TaskScheduler.Default);
        Dispatcher.UIThread.PushFrame(frame);
        if (failure is not null)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    public static async Task RunAsync(string artifactsDir)
    {
        var tempRoot = Path.Combine(artifactsDir, "story-bible-checks-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(tempRoot);
        try
        {
            var png = MakePng();

            // 1. Progressive .mzk v13 (empty StoryBible) vs v14 (populated StoryBible) + validation limits.
            var emptyPath = Path.Combine(tempRoot, "empty.mzk");
            var v14Path = Path.Combine(tempRoot, "populated.mzk");
            var doc = new EditorDocument();
            doc.LoadProject([MakePage(1, png)], new StoryContext("owner note", "Akira=อากิระ"));
            await ProjectFile.SaveAsync(emptyPath, doc.CaptureSnapshot());
            var emptyVersion = ReadProjectVersion(emptyPath);
            Check(emptyVersion is >= 9 and <= 13 && !ProjectHasBibleProperty(emptyPath),
                $"Empty StoryBible must write v9-v13 without bible property (got v{emptyVersion})");

            // Empty StoryBible instance should also omit bible and stay <= v13.
            doc.UpdateStory(doc.Story with { Bible = StoryBible.Empty });
            await ProjectFile.SaveAsync(emptyPath, doc.CaptureSnapshot());
            Check(ReadProjectVersion(emptyPath) <= 13 && !ProjectHasBibleProperty(emptyPath),
                "Explicitly empty StoryBible must still write v9-v13 without bible property.");

            // Reload v9-v13 cleanly with empty Bible.
            var loadedEmpty = await ProjectFile.LoadAsync(emptyPath);
            Check(loadedEmpty.Story.Bible is null && loadedEmpty.Story.Notes == "owner note",
                "Loading v9-v13 must yield null/empty Bible and preserve owner notes.");

            // Populated StoryBible writes v14 and roundtrips losslessly.
            var sampleBible = MakeSampleBible();
            doc.UpdateStory(doc.Story with { Bible = sampleBible });
            await ProjectFile.SaveAsync(v14Path, doc.CaptureSnapshot());
            Check(ReadProjectVersion(v14Path) == 14 && ProjectHasBibleProperty(v14Path),
                "Populated StoryBible must write format version 14 with story.bible.");
            var loadedV14 = await ProjectFile.LoadAsync(v14Path);
            Check(loadedV14.Story.Bible == sampleBible &&
                  loadedV14.Story.Notes == "owner note" &&
                  loadedV14.Story.Glossary == "Akira=อากิระ",
                "v14 roundtrip must preserve StoryBible and owner Notes/Glossary identically.");

            // v13 with explicit bible:null must be rejected.
            var badV13Null = Path.Combine(tempRoot, "bad-v13-null.mzk");
            RewriteManifest(emptyPath, badV13Null, root =>
            {
                root["story"]!.AsObject()["bible"] = null;
                return root;
            });
            var rejectedNull = false;
            try { await ProjectFile.LoadAsync(badV13Null); }
            catch (InvalidDataException) { rejectedNull = true; }
            Check(rejectedNull, "v<14 with explicit bible:null must be rejected.");

            // v14 with empty bible must be rejected.
            var badV14Empty = Path.Combine(tempRoot, "bad-v14-empty.mzk");
            RewriteManifest(v14Path, badV14Empty, root =>
            {
                var b = root["story"]!["bible"]!.AsObject();
                b["characters"] = new JsonArray();
                b["settingAndArcs"] = "";
                b["glossary"] = new JsonArray();
                return root;
            });
            var rejectedEmptyV14 = false;
            try { await ProjectFile.LoadAsync(badV14Empty); }
            catch (InvalidDataException) { rejectedEmptyV14 = true; }
            Check(rejectedEmptyV14, "v14 with empty StoryBible must be rejected.");

            // Bounds validation checks.
            CheckThrows<InvalidDataException>(
                () => new StoryBible(SettingAndArcs: new string('ก', StoryBible.MaxSettingAndArcsLength + 1)).Validate(),
                "settingAndArcs > 1600 must fail Validate()");
            CheckThrows<InvalidDataException>(
                () => new StoryBible(Characters: [.. Enumerable.Range(1, StoryBible.MaxCharacters + 1).Select(i => new CharacterProfile($"C{i}"))]).Validate(),
                "characters > 24 must fail Validate()");
            CheckThrows<InvalidDataException>(
                () => new StoryBible(Glossary: [.. Enumerable.Range(1, StoryBible.MaxGlossaryTerms + 1).Select(i => new MemoryTerm($"S{i}", $"T{i}"))]).Validate(),
                "glossary > 64 must fail Validate()");
            var oversizedChars = Enumerable.Range(1, 10).Select(i =>
                new CharacterProfile($"Char{i}", Personality: new string('x', 220), SpeechStyle: new string('y', 220))).ToImmutableArray();
            CheckThrows<InvalidDataException>(
                () => new StoryBible(Characters: oversizedChars).Validate(),
                "total StoryBible > 4000 chars must fail Validate()");

            // 2. StoryBible Undo/Redo + Merge cap + Owner Notes/Glossary precedence.
            var undoDoc = new EditorDocument();
            undoDoc.LoadProject([MakePage(1, png)], new StoryContext("Owner Rule: keep polite tone", "Hero=พระเอก"));
            undoDoc.MarkSaved(undoDoc.CaptureSnapshot());
            Check(!undoDoc.IsDirty, "Document should start clean after MarkSaved.");
            var merged = StoryBible.Empty.Merge(sampleBible);
            merged = merged.Merge(new StoryBible(
                Characters: [new CharacterProfile("อากิระ", ["คิระ"], SpeechStyle: "ดุดันขึ้น")],
                Glossary: [new MemoryTerm("Harbor Guild", "กิลด์ใหม่ที่ห้ามทับ"), new MemoryTerm("Sea Map", "แผนที่ทะเล")]));
            Check(merged.Characters.Length == 2 && merged.Characters[0].Aliases.Contains("คิระ") &&
                  merged.Glossary.First(t => t.Source == "Harbor Guild").Translation == "กิลด์ท่าเรือ" &&
                  merged.Glossary.Any(t => t.Source == "Sea Map") &&
                  merged.TotalLength <= StoryBible.MaxTotalCharacters,
                "StoryBible.Merge must union aliases, keep existing glossary spelling on conflict, and stay <= 4000 chars.");
            undoDoc.UpdateStory(undoDoc.Story with { Bible = merged });
            Check(undoDoc.IsDirty && undoDoc.Story.Notes == "Owner Rule: keep polite tone" && undoDoc.Story.Glossary == "Hero=พระเอก",
                "StoryBible update must mark dirty and never overwrite owner Notes/Glossary.");
            undoDoc.Undo();
            Check(!undoDoc.IsDirty && undoDoc.Story.Bible is null, "Undo must restore StoryBible to null and clean state.");
            undoDoc.Redo();
            Check(undoDoc.IsDirty && undoDoc.Story.Bible == merged, "Redo must restore StoryBible identically.");

            // Direct Gemini batch prompt stability, parsing, and model routing.
            var stableSys1 = GoogleApiClient.BuildStableSystemInstruction("Thai", "th", undoDoc.Story, hasVisual: false, hasFreeText: false, collectMemory: true, includeStoryBible: true);
            var stableSys2 = GoogleApiClient.BuildStableSystemInstruction("Thai", "th", undoDoc.Story with { Bible = sampleBible }, hasVisual: false, hasFreeText: false, collectMemory: true, includeStoryBible: true);
            Check(stableSys1 == stableSys2 &&
                  stableSys1.Contains("Thai lettering", StringComparison.Ordinal) &&
                  stableSys1.Contains("Owner Rule: keep polite tone", StringComparison.Ordinal) &&
                  !stableSys1.Contains("Storm Bell", StringComparison.Ordinal),
                "System instruction must be stable across StoryBible updates and keep owner notes ahead of dynamic input.");

            var batchPage1 = new BatchPageInput(Guid.NewGuid(), 1, "p1.png", [new DialogueFrame(Guid.NewGuid(), "Hello", "", true, new(Guid.NewGuid(), Guid.NewGuid(), null, "Hello", ""))]);
            var batchPage2 = new BatchPageInput(Guid.NewGuid(), 2, "p2.png", [new DialogueFrame(Guid.NewGuid(), "World", "", true, new(Guid.NewGuid(), Guid.NewGuid(), null, "World", ""))]);
            var (_, shortMap) = GoogleApiClient.BuildBatchRequestPayload("gemini-3.8-flash", [batchPage1, batchPage2], "th", "Thai",
                new TranslationReference(undoDoc.Story, "summary", [], new string('0', 64), new string('0', 64)) { NeighboringDialogue = "prev dialogue" },
                collectMemory: true, thinkingLevel: "low");
            var fakeBatchReply = JsonSerializer.Serialize(new
            {
                pages = new object[]
                {
                    new { pageId = batchPage1.PageId, translations = new[] { new { id = "p1_f1", text = "สวัสดี" } }, memory = new { summary = "ทักทาย", terms = Array.Empty<object>() } },
                    new { pageId = batchPage2.PageId, translations = new[] { new { id = "p2_f1", text = "โลก" } }, memory = new { summary = "ตอบรับ", terms = Array.Empty<object>() } }
                },
                storyBible = new
                {
                    settingAndArcs = "เริ่มการเดินทางในเมืองท่า",
                    characters = new[] { new { name = "ไค", selfPronoun = "ผม" } },
                    glossary = new[] { new { source = "Hello", translation = "สวัสดี" } }
                }
            });
            var parsedBatch = GoogleApiClient.ParseBatchReply(fakeBatchReply, [batchPage1, batchPage2], shortMap, sampleBible, collectMemory: true);
            Check(parsedBatch.Pages.Length == 2 &&
                  parsedBatch.StoryBible is not null &&
                  parsedBatch.StoryBible.Characters.Any(c => c.Name == "ไค") &&
                  parsedBatch.StoryBible.Characters.Any(c => c.Name == "อากิระ"),
                "ParseBatchReply must validate all pages and merge StoryBible.");

            var badBibleReply = JsonSerializer.Serialize(new
            {
                pages = new object[]
                {
                    new { pageId = batchPage1.PageId, translations = new[] { new { id = "p1_f1", text = "สวัสดี" } } },
                    new { pageId = batchPage2.PageId, translations = new[] { new { id = "p2_f1", text = "โลก" } } }
                },
                storyBible = "invalid-shape"
            });
            var parsedFallback = GoogleApiClient.ParseBatchReply(badBibleReply, [batchPage1, batchPage2], shortMap, sampleBible, collectMemory: false);
            Check(parsedFallback.Pages.Length == 2 &&
                  parsedFallback.Warning.Length > 0 &&
                  parsedFallback.StoryBible == sampleBible,
                "Malformed optional storyBible must warn without discarding valid translations.");

            var qaRoute = ModelRouting.Route(TranslationModelRole.OcrTriageAndQa, new TranslationPreferences("gemini-3.8-flash", "th", "high"));
            var txRoute = ModelRouting.Route(TranslationModelRole.DialogueTranslation, new TranslationPreferences("gemini-3.8-flash", "th", "medium"));
            Check(qaRoute.Effort == "low" && qaRoute.Model.Contains("lite", StringComparison.OrdinalIgnoreCase) &&
                  txRoute.Model == "gemini-3.8-flash" && txRoute.Effort == "medium",
                "ModelRouting must route OCR/QA to fast low-effort model and dialogue translation to language model.");

            // 3. Stateless window partitioning & launcher script.
            var ids35 = Enumerable.Range(0, 35).Select(_ => Guid.NewGuid()).ToArray();
            var windows = AssistantRunPlan.PartitionWindows(ids35, McpProtocol.BatchPages);
            Check(windows.Count == 3 && windows[0].Length == 15 && windows[1].Length == 15 && windows[2].Length == 5,
                "PartitionWindows must split 35 pages into 15/15/5.");
            var promptDoc = new EditorDocument();
            promptDoc.LoadProject([.. ids35.Select((id, i) => new PageDocument(id, $"p{i + 1}.png", png, 400, 600, []))], new StoryContext());
            var recipe = new WorkflowRecipe { Detect = StepPolicy.Automatic, Read = StepPolicy.Automatic, Translate = StepPolicy.Automatic, Clean = StepPolicy.Automatic, Fit = StepPolicy.Automatic };
            var winPrompts = new AssistantPrompts(promptDoc, "Demo").BuildStatelessWindowPrompts("ทั้งเรื่อง", ids35, recipe, isLocalPrepped: true);
            Check(winPrompts.All(w => w.Contains("resumeAt") && w.Contains("reviewState=ready") && w.Contains("queuedPageIds")),
                "Every window must resume, skip queued work and pick up ready reviews.");
            Check(winPrompts.Count == 3 &&
                  winPrompts[0].Contains("ชุดที่ 1/3", StringComparison.Ordinal) &&
                  !winPrompts[0].Contains("step `detect`", StringComparison.Ordinal) &&
                  winPrompts[0].Contains("get_pages_visual_context", StringComparison.Ordinal) &&
                  winPrompts[0].Contains("regionId=new", StringComparison.Ordinal) &&
                  winPrompts[1].Contains("storyBible", StringComparison.Ordinal),
                "Stateless window prompts must skip prepped detect/ocr, include full visual review instructions (get_pages_visual_context, regionId=new), and reference storyBible.");
            var launchDir = Path.Combine(tempRoot, "launch");
            var (_, scriptPath) = AssistantCliLauncher.WriteLaunchFiles(
                new AssistantLaunchOptions(winPrompts[0], "agy.exe", tempRoot, null, "medium", false, "Demo", Guid.NewGuid(), winPrompts),
                launchDir);
            var scriptText = File.ReadAllText(scriptPath);
            var (_, installPath) = AssistantCliLauncher.WriteLaunchFiles(
                new AssistantLaunchOptions(winPrompts[0], null, tempRoot, null, "medium", true, "Demo", Guid.NewGuid(), winPrompts),
                Path.Combine(tempRoot, "install"));
            Check(File.ReadAllText(installPath).Contains(AssistantCliSetup.InstallCommand) &&
                !scriptText.Contains("login --status"), "Install-first must work before the multi-window loop.");
            Check(Directory.GetFiles(launchDir, "prompt-*-w*.txt").Length == 3 &&
                  scriptText.Contains("for ($i = 0; $i -lt $promptPaths.Count; $i++)", StringComparison.Ordinal) &&
                  scriptText.Contains("'-p'", StringComparison.Ordinal) &&
                  !scriptText.Contains("'-i'", StringComparison.Ordinal),
                "Windowed launch script must emit 3 prompt files, loop fresh agy per window, emit '-p', and not emit '-i'.");

            // 3b. Verify live Moxzk.Mcp tools/list schema (storyBible + BatchPages=15 maxItems).
            var toolsArray = QueryMcpToolsList();
            JsonObject FindTool(string name) =>
                toolsArray.OfType<JsonObject>().FirstOrDefault(t => t["name"]?.GetValue<string>() == name)
                ?? throw new InvalidOperationException($"Missing MCP tool '{name}' in tools/list.");
            foreach (var toolName in new[] { "update_story_context", "apply_page_translation", "apply_pages_translation" })
            {
                var props = FindTool(toolName)["inputSchema"]!["properties"]!.AsObject();
                Check(props["storyBible"] is JsonObject bibleSchema &&
                      bibleSchema["properties"]?["characters"] is JsonObject &&
                      bibleSchema["properties"]?["settingAndArcs"] is JsonObject &&
                      bibleSchema["properties"]?["glossary"] is JsonObject,
                    $"Tool '{toolName}' must expose storyBible schema with characters, settingAndArcs, and glossary.");
            }
            foreach (var (toolName, arrayKey) in new[]
            {
                ("get_pages_visual_context", "pages"),
                ("apply_visual_review", "pages"),
                ("review_rendered_pages", "pageIds"),
                ("adjust_lettering", "pages")
            })
            {
                var maxItems = FindTool(toolName)["inputSchema"]!["properties"]![arrayKey]!["maxItems"]!.GetValue<int>();
                Check(maxItems == McpProtocol.BatchPages,
                    $"Tool '{toolName}.{arrayKey}.maxItems' must equal McpProtocol.BatchPages ({McpProtocol.BatchPages}), got {maxItems}.");
            }

            // 4. Visual payload constants + review_rendered_pages JPEG q=82 & pass omission.
            Check(McpWorkspaceBridge.DefaultFullPageVisualMaxWidth == 720 &&
                  McpWorkspaceBridge.FullPageVisualJpegQuality == 78 &&
                  McpWorkspaceBridge.ReviewSheetJpegQuality == 82 &&
                  McpProtocol.BatchPages == 15,
                "MCP constants must match 720px/q78, review q82, and BatchPages=15.");

            var passPage = MakePage(1, png);
            var (passReply, passNeedsReview) = await McpWorkspaceBridge.ReviewRenderedAsync(passPage, 2 * 1024 * 1024, CancellationToken.None);
            var passMeta = JsonNode.Parse(passReply.Content!.Single(b => b.Type == "text").Text!)!;
            Check(passReply.Ok &&
                  passMeta["status"]!.GetValue<string>() == "pass" &&
                  !passReply.Content!.Any(b => b.Type == "image") &&
                  !passNeedsReview,
                "review_rendered_pages must omit image block when status == pass.");

            var t1 = new TextObject(Guid.NewGuid(), 40, 40, 200, 120, "", "สวัสดีครับ", FontSize: 28);
            var t2 = new TextObject(Guid.NewGuid(), 60, 60, 200, 120, "", "ชนกันเต็มๆ", FontSize: 28);
            var r1 = new SourceRegion(Guid.NewGuid(), 40, 40, 200, 120, "Hello", t1.Id);
            var r2 = new SourceRegion(Guid.NewGuid(), 60, 60, 200, 120, "Collision", t2.Id);
            var flaggedPage = new PageDocument(Guid.NewGuid(), "flagged.png", png, 400, 600, [t1, t2]) { Regions = [r1, r2] };
            var (flagReply, flagNeedsReview) = await McpWorkspaceBridge.ReviewRenderedAsync(flaggedPage, 2 * 1024 * 1024, CancellationToken.None);
            var imgBlock = flagReply.Content!.FirstOrDefault(b => b.Type == "image");
            Check(flagReply.Ok && flagNeedsReview && imgBlock is not null && imgBlock.MimeType == "image/jpeg",
                "Flagged review_rendered_pages must return image/jpeg crop sheet.");
            var jpgBytes = Convert.FromBase64String(imgBlock!.Data!);
            Check(jpgBytes.Length > 3 && jpgBytes[0] == 0xFF && jpgBytes[1] == 0xD8 && jpgBytes[2] == 0xFF,
                "Flagged review crop sheet bytes must be valid JPEG.");

            // 5. Live MainWindow: 15-page compact MCP batch keeping thaiGuidance & neighboringDialogue + dynamic frame cap + pipeline overlap queue.
            var window = new MainWindow();
            window.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                var pages = new List<PageDocument>(17);
                var memories = new List<PageMemory>();
                var ownerNotes = "Owner: ใช้ภาษาเป็นกันเอง";
                var ownerGlossary = "Guild=สมาคมเจ้าของ";
                var ownerStamp = PageTranslation.Hash(new { Notes = ownerNotes, Glossary = ownerGlossary, language = "th" });
                var prefixStamp = ownerStamp;

                for (var i = 0; i < 17; i++)
                {
                    var rid = Guid.NewGuid();
                    var src = i < 2 ? $"Prior line {i + 1}" : $"Dialogue line {i + 1}";
                    var txText = i < 2 ? $"ประโยคก่อนหน้า {i + 1}" : "";
                    var txId = i < 2 ? Guid.NewGuid() : (Guid?)null;
                    var texts = txId.HasValue
                        ? ImmutableArray.Create(new TextObject(txId.Value, 30, 30, 260, 80, "", txText, FontSize: 22))
                        : [];
                    var page = new PageDocument(Guid.NewGuid(), $"p{i + 1:00}.png", png, 400, 600, texts)
                    {
                        Regions = [new SourceRegion(rid, 30, 30, 260, 80, src, txId)]
                    };
                    pages.Add(page);
                    if (i < 2)
                    {
                        var srcStamp = PageTranslation.DialogueStamp(page);
                        var mem = new PageMemory(page.Id, srcStamp, prefixStamp, ownerStamp, $"สรุปหน้า {i + 1}", []);
                        memories.Add(mem);
                        prefixStamp = PageTranslation.Hash(new { previous = prefixStamp, page.Id, sourceStamp = srcStamp, memory = mem });
                    }
                }

                window.Document.LoadProject([.. pages], new StoryContext(ownerNotes, ownerGlossary)
                {
                    Memories = [.. memories],
                    Bible = sampleBible
                });
                Dispatcher.UIThread.RunJobs();

                var bridge = new McpWorkspaceBridge(window);
                var target15Ids = pages.Skip(2).Select(p => p.Id).ToArray();
                var batchArgs = JsonSerializer.SerializeToElement(new
                {
                    documentId = window.Document.DocumentId,
                    pageIds = target15Ids,
                    compact = true
                });
                var batchResp = await bridge.HandleAsync(new McpWireRequest(McpActions.GetPagesTranslationPacket, batchArgs));
                Check(batchResp.Ok, $"15-page compact packet failed: {batchResp.Error}");
                var batchJson = JsonNode.Parse(batchResp.Content![0].Text!)!;
                Check(batchJson["pages"]!.AsArray().Count == 15 &&
                      batchJson["compact"]!.GetValue<bool>() &&
                      batchJson["owner"] is null &&
                      batchJson["thaiGuidance"]!.GetValue<string>().Contains("Thai lettering", StringComparison.Ordinal) &&
                      batchJson["automatic"]!["neighboringDialogue"]!.GetValue<string>().Contains("Prior line 1", StringComparison.Ordinal) &&
                      batchJson["storyBible"] is not null,
                    "15-page compact packet must retain thaiGuidance, neighboringDialogue (last 2 pages), and storyBible while omitting owner.");

                // Dynamic ~100 frame cap check on dense pages (2 pages * 60 frames = 120 > 100).
                var densePages = new List<PageDocument>();
                for (var p = 0; p < 2; p++)
                {
                    var regs = Enumerable.Range(0, 60)
                        .Select(i => new SourceRegion(Guid.NewGuid(), 10 + (i % 6) * 55, 10 + (i / 6) * 50, 48, 40, $"F{p}_{i}"))
                        .ToImmutableArray();
                    densePages.Add(new PageDocument(Guid.NewGuid(), $"dense-{p}.png", png, 400, 600, []) { Regions = regs });
                }
                window.Document.LoadProject([.. densePages], new StoryContext(ownerNotes, ownerGlossary));
                Dispatcher.UIThread.RunJobs();
                var denseResp = await bridge.HandleAsync(new McpWireRequest(McpActions.GetPagesTranslationPacket,
                    JsonSerializer.SerializeToElement(new
                    {
                        documentId = window.Document.DocumentId,
                        pageIds = densePages.Select(p => p.Id).ToArray(),
                        compact = true
                    })));
                Check(denseResp.Ok, $"Dense packet failed: {denseResp.Error}");
                var denseJson = JsonNode.Parse(denseResp.Content![0].Text!)!;
                Check(denseJson["batchTruncated"]!.GetValue<bool>() &&
                      denseJson["pages"]!.AsArray().Count == 1 &&
                      denseJson["deferredPageIds"]!.AsArray().Count == 1,
                    "Dynamic frame cap (~100 frames) must defer overflow page into deferredPageIds.");

                // Apply with top-level storyBible updates Bible without touching owner Notes/Glossary.
                var firstDense = denseJson["pages"]![0]!;
                var denseTranslations = firstDense["frames"]!.AsArray()
                    .Select(f => new { id = f!["id"]!.GetValue<string>(), text = "คำ" })
                    .ToArray();
                var applyResp = await bridge.HandleAsync(new McpWireRequest(McpActions.ApplyPagesTranslation,
                    JsonSerializer.SerializeToElement(new
                    {
                        documentId = window.Document.DocumentId,
                        backgroundCleanFit = false,
                        storyBible = new { settingAndArcs = "ฉากต่อสู้กลางตลาด" },
                        pages = new[]
                        {
                            new
                            {
                                pageId = firstDense["pageId"]!.GetValue<string>(),
                                sourceStamp = firstDense["sourceStamp"]!.GetValue<string>(),
                                packetStamp = firstDense["packetStamp"]!.GetValue<string>(),
                                translations = denseTranslations
                            }
                        }
                    })));
                Check(applyResp.Ok, $"apply_pages_translation with storyBible failed: {applyResp.Error}");
                var applyJson = JsonNode.Parse(applyResp.Content![0].Text!)!;
                Check(applyJson["storyBibleUpdated"]!.GetValue<bool>() &&
                      window.Document.Story.Bible?.SettingAndArcs == "ฉากต่อสู้กลางตลาด" &&
                      window.Document.Story.Notes == ownerNotes &&
                      window.Document.Story.Glossary == ownerGlossary,
                    "apply_pages_translation must update StoryBible without altering owner Notes/Glossary.");

                // Pipeline overlap queue: stale page skip, normal apply, and cancellation.
                var pipeText = new TextObject(Guid.NewGuid(), 20, 20, 120, 80, "", "ข้อความยาวมากกกกกกกกกก", FontSize: 40);
                var pipePage = new PageDocument(Guid.NewGuid(), "pipe.png", png, 400, 600, [pipeText]);
                window.Document.LoadProject([pipePage, passPage], new StoryContext());
                Dispatcher.UIThread.RunJobs();

                var queue = window.McpPipeline;
                // (a) Stale page test: edit page before WorkOverride finishes -> must skip and preserve manual edit!
                var staleReady = new TaskCompletionSource();
                var releaseStale = new TaskCompletionSource();
                queue.WorkOverride = async (item, ct) =>
                {
                    staleReady.TrySetResult();
                    await releaseStale.Task.WaitAsync(ct);
                    return new MainWindow.McpPipelineWorkResult([], [pipeText], new Dictionary<Guid, double> { [pipeText.Id] = 16 });
                };
                var beforeSkipped = queue.SkippedCount;
                window.EnqueueMcpPipelinePage(window.Document.DocumentId, pipePage, [pipeText.Id], runClean: false, runFit: true);
                await staleReady.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var mixedReview = await bridge.HandleAsync(new McpWireRequest(McpActions.ReviewRenderedPages,
                    JsonSerializer.SerializeToElement(new { documentId = window.Document.DocumentId, pageIds = new[] { pipePage.Id, passPage.Id } })));
                Check(mixedReview.Ok && mixedReview.Content!.Count == 2 &&
                    JsonNode.Parse(mixedReview.Content[0].Text!)!["status"]!.GetValue<string>() == "pending" &&
                    JsonNode.Parse(mixedReview.Content[1].Text!)!["status"]!.GetValue<string>() == "pass",
                    "Ready pages must return without waiting for unfinished pages.");
                // User manually edits pipePage text while background work is in flight.
                window.Document.SelectPage(pipePage.Id);
                window.Document.SelectText(pipeText.Id);
                window.Document.UpdateText(pipeText with { Text = "แก้ไขด้วยมือ" });
                Dispatcher.UIThread.RunJobs();
                releaseStale.TrySetResult();
                await queue.DrainAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
                Check(queue.SkippedCount > beforeSkipped &&
                      window.Document.Pages[0].Texts[0].Text == "แก้ไขด้วยมือ" &&
                      Math.Abs(window.Document.Pages[0].Texts[0].FontSize - 40) < 0.01,
                    "Pipeline overlap queue must skip stale/manually edited pages and never overwrite edits.");

                // (b) Normal apply test: untouched page receives background Fit update (undoable).
                var freshPage = window.Document.Pages[0];
                var freshText = freshPage.Texts[0];
                var beforeCompleted = queue.CompletedCount;
                queue.WorkOverride = (_, _) => Task.FromResult(
                    new MainWindow.McpPipelineWorkResult([], [freshText], new Dictionary<Guid, double> { [freshText.Id] = 24 }));
                window.EnqueueMcpPipelinePage(window.Document.DocumentId, freshPage, [freshText.Id], runClean: false, runFit: true);
                await queue.DrainAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
                Dispatcher.UIThread.RunJobs();
                Check(queue.CompletedCount > beforeCompleted &&
                      Math.Abs(window.Document.Pages[0].Texts[0].FontSize - 24) < 0.01,
                    "Pipeline overlap queue must apply background Fit to untouched committed pages.");
                window.Document.Undo();
                Dispatcher.UIThread.RunJobs();
                Check(Math.Abs(window.Document.Pages[0].Texts[0].FontSize - 40) < 0.01,
                    "Background pipeline Fit must be cleanly Undoable.");

                // (c) Cancellation test.
                var cancelStarted = new TaskCompletionSource();
                queue.WorkOverride = async (_, ct) =>
                {
                    cancelStarted.TrySetResult();
                    await Task.Delay(Timeout.Infinite, ct);
                    return new MainWindow.McpPipelineWorkResult([], [], new Dictionary<Guid, double>());
                };
                window.EnqueueMcpPipelinePage(window.Document.DocumentId, window.Document.Pages[0], [], runClean: false, runFit: true);
                await cancelStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
                window.EnqueueMcpPipelinePage(window.Document.DocumentId, passPage, [], false, true);
                var draining = queue.DrainAsync(new CancellationTokenSource(TimeSpan.FromSeconds(5)).Token);
                window.CancelMcpPipeline();
                await draining;
                queue.WorkOverride = null;
                Check(queue.PendingCount == 0 && window.PipelineStatus(pipePage.Id) is null,
                    "Cancellation must clear pending state.");

                var chapter = ids35.Select(id => pipePage with
                {
                    Id = id, Texts = [pipeText with { Id = Guid.NewGuid() }]
                }).ToArray();
                window.Document.LoadProject([.. chapter], new StoryContext());
                var countBefore = queue.CompletedCount;
                queue.WorkOverride = (item, _) =>
                {
                    var text = item.ExpectedPage.Texts.Single();
                    return Task.FromResult(new MainWindow.McpPipelineWorkResult([], [text],
                        new Dictionary<Guid, double> { [text.Id] = 22 }));
                };
                foreach (var batch in chapter.Chunk(15))
                    foreach (var page in batch)
                        window.EnqueueMcpPipelinePage(window.Document.DocumentId, page, [page.Texts[0].Id], false, true);
                await queue.DrainAsync(new CancellationTokenSource(TimeSpan.FromSeconds(15)).Token);
                Check(queue.PendingCount == 0 && queue.CompletedCount == countBefore + 35 &&
                    window.Document.Pages.All(p => p.Texts[0].FontSize == 22 && window.PipelineStatus(p.Id) is null),
                    "All three windows must finish their background work.");
                queue.WorkOverride = null;
            }
            finally
            {
                window.Close();
                Dispatcher.UIThread.RunJobs();
            }

            Console.WriteLine("PASS: StoryBible v13/v14 progressive persistence, validation limits, Undo/Redo, owner precedence, Gemini multi-page batch stability & ModelRouting, 15-page compact MCP batch (thaiGuidance + neighboringDialogue + dynamic frame cap), JPEG q=82 review & pass image omission, stateless windowed runner, and async pipeline overlap guards.");
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    private static JsonArray QueryMcpToolsList()
    {
        var baseDir = AppContext.BaseDirectory;
        var candidates = new List<string>
        {
            Path.Combine(baseDir, "Moxzk.Mcp.exe"),
            Path.Combine(baseDir, "Moxzk.Mcp.dll")
        };
        var baseInfo = new DirectoryInfo(baseDir);
        var configName = baseInfo.Name;
        if (baseInfo.Parent is { Name: "Moxzk.Smoke" } smokeParent && smokeParent.Parent is { } binDir)
        {
            candidates.Add(Path.Combine(binDir.FullName, "Moxzk.Mcp", configName, "Moxzk.Mcp.exe"));
            candidates.Add(Path.Combine(binDir.FullName, "Moxzk.Mcp", configName, "Moxzk.Mcp.dll"));
        }
        for (var dir = baseInfo; dir is not null; dir = dir.Parent)
        {
            var mcpBin = Path.Combine(dir.FullName, "src", "Moxzk.Mcp", "bin");
            if (!Directory.Exists(mcpBin)) continue;
            foreach (var cfg in new[] { "Release", "Debug" })
            {
                candidates.Add(Path.Combine(mcpBin, cfg, "net10.0", "Moxzk.Mcp.exe"));
                candidates.Add(Path.Combine(mcpBin, cfg, "net10.0", "Moxzk.Mcp.dll"));
            }
            break;
        }
        string? fileName = null;
        var arguments = "";
        foreach (var path in candidates)
        {
            var full = Path.GetFullPath(path);
            if (!File.Exists(full)) continue;
            if (full.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) { fileName = full; break; }
            if (fileName is null && full.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            {
                var dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
                fileName = !string.IsNullOrWhiteSpace(dotnetRoot) ? Path.Combine(dotnetRoot, "dotnet.exe") : "dotnet";
                arguments = $"\"{full}\"";
            }
        }
        if (fileName is null) throw new FileNotFoundException("Could not locate Moxzk.Mcp executable/dll for tools/list schema check.");

        var utf8NoBom = new UTF8Encoding(false);
        var psi = new ProcessStartInfo(fileName, arguments)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = utf8NoBom,
            StandardOutputEncoding = utf8NoBom,
            StandardErrorEncoding = utf8NoBom,
            CreateNoWindow = true
        };
        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start Moxzk.Mcp.");
        try
        {
            proc.StandardInput.WriteLine("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"smoke","version":"1.0"}}}""");
            proc.StandardInput.WriteLine("""{"jsonrpc":"2.0","id":2,"method":"tools/list","params":{}}""");
            proc.StandardInput.Flush();
            proc.StandardInput.Close();
            JsonArray? tools = null;
            string? line;
            while ((line = proc.StandardOutput.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                var node = JsonNode.Parse(line);
                if (node?["id"]?.GetValue<int>() == 2)
                {
                    tools = node["result"]?["tools"]?.AsArray();
                    break;
                }
            }
            return tools ?? throw new InvalidOperationException("Moxzk.Mcp did not return tools/list array.");
        }
        finally
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
            proc.WaitForExit(2000);
        }
    }
}
