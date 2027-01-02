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
    public IReadOnlyDictionary<Guid, WorkflowStep> StartSteps { get; init; } = new Dictionary<Guid, WorkflowStep>();

    // Pages are immutable. Reuse the source stamp across workspace refreshes, never across edits.
    private sealed record SavedTextStamps(string Current, string? Unwrapped, string Memory);
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<PageDocument, SavedTextStamps> SourceStamps = new();

    public static bool NeedsRead(PageDocument page, StoryContext story, WorkflowRecipe recipe)
    {
        if (recipe.Read == StepPolicy.Skip || !page.Regions.Any(r =>
            FrameWork.NeedsRead(page, r))) return false;
        if (recipe.Read != StepPolicy.Automatic || recipe.Translate != StepPolicy.Automatic) return true;

        // OCR can leave blank decorations even after the page was translated and its memory saved.
        var memory = story.Memories.FirstOrDefault(m => m.PageId == page.Id);
        if (memory is null) return true;
        var stamps = SourceStamps.GetValue(page, static p =>
        {
            // Lettering adjustments may replace spaces with line breaks after PageMemory was saved.
            // Compare locally for OCR only. Keep the exact stamp for translation and context validation.
            var unwrapped = p.Texts.Any(t => t.Text.Contains('\n') || t.Text.Contains('\r'))
                ? PageTranslation.DialogueStamp(p with
                {
                    Texts = [.. p.Texts.Select(t => t with { Text = t.Text.ReplaceLineEndings(" ") })]
                }) : null;
            var exact = PageTranslation.DialogueStamp(p);
            return new(exact, unwrapped, unwrapped is null ? exact : PageTranslation.MemoryStamp(p));
        });
        return memory.SourceStamp != stamps.Current && memory.SourceStamp != stamps.Unwrapped && memory.SourceStamp != stamps.Memory;
    }

    private readonly Dictionary<Guid, PageDocument> _expected = pages.ToDictionary(p => p.Id);
    private readonly HashSet<(Guid, WorkflowStep)> _finished = [];
    private readonly HashSet<Guid> _createdTextIds = [];
    private readonly HashSet<Guid> _repairedPages = [];
    public HashSet<Guid> AwaitingReview { get; } = [];
    private readonly HashSet<Guid> _rendered = [];
    private readonly HashSet<Guid> _flagged = [];

    public void RecordRendered(PageDocument page, bool needsReview)
    {
        if (!Current(page)) return;
        AwaitingReview.Remove(page.Id);
        if (Mode != AssistantRunMode.Polish) return;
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
        Allows(page, step, out _);

    public bool Allows(PageDocument page, WorkflowStep step, out Guid[] pendingFrameIds)
    {
        pendingFrameIds = [];
        if (!Permitted(page, step)) return false;
        if (step is WorkflowStep.Clean or WorkflowStep.Fit)
            pendingFrameIds = PendingFrameIds(documentId, page);
        return pendingFrameIds.Length == 0;
    }

    public static Guid[] PendingFrameIds(Guid documentId, PageDocument page) =>
        [.. PageTranslation.Frames(documentId, page).Where(f => f.Translate).Select(f => f.Id)];

    private bool Permitted(PageDocument page, WorkflowStep step) =>
        mode == AssistantRunMode.Translate &&
        (!StartSteps.TryGetValue(page.Id, out var start) || start < WorkflowStep.Clean || step >= start) &&
        Current(page) && !_finished.Contains((page.Id, step)) &&
        (recipe.Policy(step) == StepPolicy.Automatic || step == WorkflowStep.Translate && recipe.Translate == StepPolicy.Review) &&
        (step < WorkflowStep.Clean || recipe.Translate == StepPolicy.Automatic) &&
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

    public static IReadOnlyList<Guid[]> PartitionWindows(IReadOnlyList<Guid> pageIds, int windowSize = McpProtocol.BatchPages)
    {
        if (pageIds.Count == 0) return [];
        var size = Math.Clamp(windowSize, 1, McpProtocol.BatchPages);
        var windows = new List<Guid[]>((pageIds.Count + size - 1) / size);
        for (var i = 0; i < pageIds.Count; i += size)
        {
            var count = Math.Min(size, pageIds.Count - i);
            var slice = new Guid[count];
            for (var j = 0; j < count; j++) slice[j] = pageIds[i + j];
            windows.Add(slice);
        }
        return windows;
    }
}
