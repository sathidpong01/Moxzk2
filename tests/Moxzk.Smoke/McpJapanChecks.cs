using System.Text.Json;
using Moxzk.Desktop;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Mcp;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Translation;

namespace Moxzk.Smoke;

internal static class McpJapanChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static void Run(string folder)
    {
        Directory.CreateDirectory(folder);
        using var input = File.OpenRead("tests/fixtures/Image Japan/11_11.webp");
        using var imported = UiPump.Wait(ImageImport.ReadAsync("11_11.webp", input));
        var text = new TextObject(Guid.NewGuid(), 834, 923, 360, 110, Text: "ทดสอบ", FontSize: 26) { Angle = 0 };
        var sign = new SourceRegion(Guid.NewGuid(), 834, 923, 360, 110, "カン", text.Id)
        {
            Kind = TextRegionKind.FreeText,
            TextShape = new(new(834,943),new(1189,923),new(1194,1013),new(840,1033))
        };
        var blank = new SourceRegion(Guid.NewGuid(), 400, 200, 80, 120) { Kind = TextRegionKind.Balloon };
        var page = (imported.Document with { Regions = [sign, blank], Texts = [text] })
            .Accept(text.Id, sign.Source).RecordFit([text], true);
        var run = new WorkflowRun();
        run.UpdateResidue(page, sign, true);
        Check(McpWorkspaceBridge.CleanIssue(page, sign, run.Notes) == "possibleResidue" &&
            McpWorkspaceBridge.CleanIssue(page, sign with { X = 833 }, run.Notes) == null, "Stale residue");
        run.UpdateResidue(page, sign, false);
        run.Note(page.Id, sign.Id, WorkflowStep.Clean, CleanResidue.Protected);
        run.Note(page.Id, blank.Id, WorkflowStep.Clean, CleanResidue.Empty);
        Check(McpWorkspaceBridge.CleanIssue(page, sign, run.Notes) == "protectedMask" &&
              McpWorkspaceBridge.CleanIssue(page, blank, run.Notes) == "emptyMask", "Empty mask evidence");
        using var http = new HttpClient();
        var window = new MainWindow(new TranslationSettingsStore(Path.Combine(folder, "settings")),
            new GoogleApiClient(http), Path.Combine(folder, "recovery"));
        window.Show();
        window.AddImages([UiPump.Wait(ImageImport.DecodeAsync(page))]);
        var bridge = new McpWorkspaceBridge(window);
        var doc = window.Document;
        var documentId = doc.DocumentId;
        var pageIds = new[] { page.Id };
        var prompts = new AssistantPrompts(doc, "test");
        var recipe = WorkflowRecipe.FullAutomatic;
        foreach (var prompt in new[] { prompts.BuildAntigravityPrompt("test", pageIds, recipe),
                     prompts.BuildStatelessWindowPrompt("test", 1, 1, pageIds, recipe), prompts.BuildPolishPrompt("test", pageIds) })
            Check(prompt.Contains("sourceChanged") && prompt.Contains("manualOverride") &&
                  prompt.Contains("cleanIssue") && prompt.Contains("suggestedAngle"), "Missing frame guidance");

        JsonElement Call(string tool, object args, string name)
        {
            var reply = UiPump.Wait(bridge.HandleAsync(new(tool, JsonSerializer.SerializeToElement(args))));
            Check(reply.Ok, tool + " " + reply.Error);
            var json = reply.Content!.Single(c => c.Type == "text").Text!;
            File.WriteAllText(Path.Combine(folder, name + ".json"), json);
            return JsonSerializer.Deserialize<JsonElement>(json);
        }
        JsonElement Packet(string name) => Call("get_page_translation_packet", new { documentId, pageId = page.Id }, name);
        JsonElement Sign(JsonElement packet) => packet.GetProperty("frames").EnumerateArray()
            .Single(f => f.GetProperty("work").GetProperty("regionId").GetGuid() == sign.Id);
        var original = Packet("original");
        var work = Sign(original).GetProperty("work");
        Check(work.GetProperty("manualOverride").GetBoolean() && work.GetProperty("angle").GetDouble() == 0 &&
              work.GetProperty("suggestedAngle").GetDouble() == -3.2 && !work.GetProperty("sourceChanged").GetBoolean() &&
              work.GetProperty("cleanState").GetString() == "Pending", "Original state");
        doc.SelectRegion(sign.Id);
        doc.UpdateSource("カン！");
        doc.EndEdit();
        var changed = Packet("changed");
        var frame = Sign(changed);
        Check(!frame.GetProperty("translate").GetBoolean() && frame.GetProperty("work").GetProperty("sourceChanged").GetBoolean() &&
              frame.GetProperty("work").GetProperty("translateState").GetString() == "Review", "Stale translation exposed as writable");
        var batch = Call("get_pages_translation_packet", new { documentId, pageIds, compact = true }, "batch")
            .GetProperty("pages")[0];
        Check(Sign(batch).GetProperty("work").GetRawText() == frame.GetProperty("work").GetRawText(), "Compact mismatch");
        var counts = Call("get_project_overview", new { documentId }, "overview").GetProperty("pages")[0].GetProperty("workCounts");
        Check(counts.GetProperty("review").GetInt32() == 1 && counts.GetProperty("readPending").GetInt32() == 1, "Overview mismatch");
        var review = Call("review_rendered_pages", new { documentId, pageIds }, "review");
        Check(review.GetProperty("frameWork").EnumerateArray().Any(f => f.GetProperty("sourceChanged").GetBoolean()) &&
            review.GetProperty("status").GetString() != "pass", "Polish missed changed source");
        doc.Undo();
        Check(!Sign(Packet("undo")).GetProperty("work").GetProperty("sourceChanged").GetBoolean() &&
              doc.Pages[0].Texts.Single() == text, "Undo or review changed lettering");
        doc.SelectText(text.Id);
        doc.UpdateText(text with { Angle = -15 });
        doc.EndEdit();
        var rotated = Packet("rotated");
        Check(Sign(rotated).GetProperty("work").GetProperty("angle").GetDouble() == -15 &&
              rotated.GetProperty("packetStamp").GetString() != original.GetProperty("packetStamp").GetString() &&
              rotated.GetProperty("sourceStamp").GetString() == original.GetProperty("sourceStamp").GetString(), "Angle stamp");
        doc.MarkSaved(doc.CaptureSnapshot());
        window.Close();
        Console.WriteLine("PASS Japanese MCP overview, packet, batch, review, mask notes, manual 0, angle, Undo and three prompts.");
    }
}
