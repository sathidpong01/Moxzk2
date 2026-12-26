using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop.Mcp;

internal enum AssistantRunMode { Translate, Polish }

internal sealed class AssistantRunPlan(Guid documentId, WorkflowRecipe recipe, PageDocument[] pages,
    AssistantRunMode mode = AssistantRunMode.Translate)
{
    public Guid Id { get; } = Guid.NewGuid();
    public Guid DocumentId => documentId;
    public WorkflowRecipe Recipe => recipe;
    public AssistantRunMode Mode => mode;
    public Guid[] PageIds { get; } = pages.Select(p => p.Id).ToArray();
    private readonly Dictionary<Guid, PageDocument> _expected = pages.ToDictionary(p => p.Id);
    private readonly HashSet<(Guid, WorkflowStep)> _finished = [];
    private readonly HashSet<Guid> _createdTextIds = [];
    private readonly HashSet<Guid> _repairedPages = [];
    private readonly HashSet<Guid> _rendered = [];
    private readonly HashSet<Guid> _flagged = [];

    public void RecordRendered(PageDocument page, bool needsReview)
    {
        if (Mode != AssistantRunMode.Polish || !Current(page)) return;
        _rendered.Add(page.Id);
        if (needsReview) _flagged.Add(page.Id);
        else _flagged.Remove(page.Id);
    }

    public int Flagged(IEnumerable<PageDocument> pages) =>
        pages.Count(page => _flagged.Contains(page.Id) && Current(page));

    public int Reviewed(IEnumerable<PageDocument> pages) =>
        pages.Count(page => _rendered.Contains(page.Id) && Current(page));

    public int Adjusted(IEnumerable<PageDocument> pages) =>
        pages.Count(page => _repairedPages.Contains(page.Id) && Current(page));

    public WorkflowRun? ReviewRun { get; set; }

    public bool Current(PageDocument page) => _expected.TryGetValue(page.Id, out var expected) && ReferenceEquals(expected, page);
    public bool Allows(PageDocument page, WorkflowStep step) =>
        mode == AssistantRunMode.Translate &&
        Current(page) && !_finished.Contains((page.Id, step)) &&
        (recipe.Policy(step) == StepPolicy.Automatic || step == WorkflowStep.Translate && recipe.Translate == StepPolicy.Review) &&
        (step < WorkflowStep.Clean || recipe.Translate == StepPolicy.Automatic &&
            !PageTranslation.Frames(documentId, page).Any(f => f.Translate)) &&
        (step != WorkflowStep.Fit || recipe.Clean != StepPolicy.Review);

    public void TrackCreatedTexts(IEnumerable<Guid> textIds)
    {
        foreach (var id in textIds)
            _createdTextIds.Add(id);
    }

    public bool AllowsLetteringRepair(PageDocument page, Guid textId) =>
        Current(page) && !_repairedPages.Contains(page.Id) &&
        (mode == AssistantRunMode.Polish
            ? page.Texts.Any(t => t.Id == textId)
            : recipe.Translate == StepPolicy.Automatic && _createdTextIds.Contains(textId));

    public void CompleteLetteringRepair(PageDocument updatedPage)
    {
        Advance(updatedPage);
        _flagged.Remove(updatedPage.Id);
        _rendered.Remove(updatedPage.Id); // The updated version needs another render.
        _repairedPages.Add(updatedPage.Id);
    }

    public void Advance(PageDocument page, WorkflowStep? completed = null)
    {
        if (!_expected.ContainsKey(page.Id)) return;
        _expected[page.Id] = page;
        if (completed is { } step) _finished.Add((page.Id, step));
    }

    public static WorkflowRecipe LocalPrep(WorkflowRecipe recipe) => recipe with
    {
        Reader = ReadingEngine.Local, Translate = StepPolicy.Skip, Clean = StepPolicy.Skip, Fit = StepPolicy.Skip
    };
}
