using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Processing;

namespace Moxzk.Smoke;

internal static class FrameWorkChecks
{
    internal static void Run()
    {
        var texts = Enumerable.Range(0, 3).Select(i => new TextObject(Guid.NewGuid(), 10, 10, 200, 100,
            Text: "ไทย", FontSize: 18)).ToArray();
        var regions = Enumerable.Range(0, 5).Select(i => new SourceRegion(Guid.NewGuid(), 100, 100, 100, 80,
            i == 4 ? "" : "アホ", i < 3 ? texts[i].Id : null)).ToArray();
        var page = new PageDocument(Guid.NewGuid(), "page", new byte[] { 1 }, 600, 600, [.. texts])
            { Regions = [.. regions] };
        page = page.Accept(texts[2].Id, "昔").RecordFit([texts[0]], false);
        var doc = new EditorDocument();
        doc.LoadProject([page]);
        var tile = LocalClean.GetTileBounds(page, regions[0]).Single();
        var patch = new CleanPatch(Guid.NewGuid(), tile.X, tile.Y, tile.Width, tile.Height, new byte[] { 1 });
        if (!doc.TryApplyClean(new(doc.DocumentId, page, regions[0]), patch)) throw new Exception("Apply");
        page = doc.Pages[0];
        var plan = FrameWork.ForPage(page, WorkflowRecipe.FullAutomatic);
        if (plan[0].Pending || plan[0].Review || plan[1].Clean != WorkState.Pending ||
            plan[2].Translate != WorkState.Review || plan[2].Pending || plan[3].Translate != WorkState.Pending ||
            plan[4].Read != WorkState.Pending || plan[4].Translate != WorkState.Waiting)
            throw new Exception("Resume targeted completed or stale frames");
        if (FrameWork.CleanState(page with { Patches = [patch with { Image = new byte[] { 2 } }] }, regions[0]) != WorkState.Review ||
            FrameWork.CleanState(page, regions[0] with { X = 101 }) != WorkState.Review ||
            FrameWork.CleanState(page with { Patches = [] }, regions[0]) != WorkState.Review)
            throw new Exception("Restore, move or missing tile treated as complete");
        Console.WriteLine("PASS frame plan and patch identity");
    }
}
