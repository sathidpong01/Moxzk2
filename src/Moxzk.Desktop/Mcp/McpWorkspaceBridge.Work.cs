using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Detection;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop.Mcp;

public sealed partial class McpWorkspaceBridge
{
    // The same immutable page and recipe as the editor. Status never grants write access.
    private sealed record FrameStatus(Guid? RegionId, Guid? TextId, string ReadState, string TranslateState,
        string CleanState, string FitState, bool SourceChanged, bool ManualOverride, double? Angle, double? SuggestedAngle,
        string? CleanIssue);

    // Capture notes on the UI thread. Match the saved crop revision on the worker.
    private WorkflowNote[] CleanNotes() =>
        _window.AutomationRun is { } run && run.DocumentId == _window.Document.DocumentId
            ? run.Notes.Where(n => !n.Reviewed && n.Step == WorkflowStep.Clean && n.RegionId != null).ToArray()
            : [];

    internal static string? CleanIssue(PageDocument page, SourceRegion region, IEnumerable<WorkflowNote> notes)
    {
        foreach (var note in notes)
        {
            if (note.PageId != page.Id || note.RegionId != region.Id || note.Reviewed || note.Step != WorkflowStep.Clean ||
                note.CleanStamp != null && note.CleanStamp != WorkflowRun.CleanRevision(page, region)) continue;
            var issue = note.Message switch
            {
                CleanResidue.Empty => "emptyMask",
                CleanResidue.Protected => "protectedMask",
                CleanResidue.Message => "possibleResidue",
                FreeTextOutline.CheckMessage => "checkOutline",
                _ => null
            };
            if (issue != null) return issue;
        }
        return null;
    }

    private WorkflowRecipe WorkRecipe => _plan?.Recipe ?? WorkflowRecipe.FullAutomatic;

    private static Dictionary<Guid, FrameStatus> DescribeWork(PageDocument page, WorkflowRecipe recipe, WorkflowNote[] notes)
    {
        var byRegion = notes.Where(n => n.PageId == page.Id).ToLookup(n => n.RegionId);
        var regions = page.Regions.ToDictionary(r => r.Id);
        var texts = page.Texts.ToDictionary(t => t.Id);
        var result = new Dictionary<Guid, FrameStatus>();
        foreach (var frame in FrameWork.ForPage(page, recipe))
        {
            var region = regions.GetValueOrDefault(frame.Id);
            var text = region == null ? texts.GetValueOrDefault(frame.Id) :
                region.TextId is { } id ? texts.GetValueOrDefault(id) : null;
            var changed = text != null && TranslationBasis.Changed(page, text, region?.Source ?? text.Source);
            var manual = text != null && page.Evidence.Fit.GetValueOrDefault(text.Id)?.Manual == true;
            result[frame.Id] = new(region?.Id, text?.Id, frame.Read.ToString(), frame.Translate.ToString(),
                frame.Clean.ToString(), frame.Fit.ToString(), changed, manual, text?.Angle, LineAngle.Suggest(region),
                region == null ? null : CleanIssue(page, region, byRegion[region.Id]));
        }
        return result;
    }

    private static object WorkCounts(PageDocument page, WorkflowRecipe recipe)
    {
        var frames = FrameWork.ForPage(page, recipe);
        return new
        {
            detectPending = recipe.Detect != StepPolicy.Skip && page.Regions.IsEmpty && !page.Evidence.Detected,
            pending = frames.Count(f => f.Pending),
            review = frames.Count(f => f.Review),
            readPending = frames.Count(f => f.Read == WorkState.Pending),
            cleanPending = frames.Count(f => f.Clean == WorkState.Pending),
            fitPending = frames.Count(f => f.Fit == WorkState.Pending)
        };
    }
}
