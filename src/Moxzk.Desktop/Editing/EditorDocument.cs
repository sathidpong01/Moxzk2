using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop.Editing;

public enum ParagraphAlignment { Left, Center, Right }
public enum TextRegionKind { Unknown, Balloon, FreeText, SoundEffect, Aside, BackgroundText }

internal static class TextRegionKinds
{
    internal static bool IsOutsideBalloon(this TextRegionKind kind) =>
        kind is TextRegionKind.FreeText or TextRegionKind.SoundEffect or TextRegionKind.Aside or TextRegionKind.BackgroundText;
}

public sealed record TextObject(Guid Id, double X, double Y, double Width, double Height,
    string Source = "", string Text = "ข้อความใหม่", string FontFamily = TextObject.DefaultFontFamily,
    double FontSize = 32, double LineSpacing = 120, bool Bold = false,
    ParagraphAlignment Alignment = ParagraphAlignment.Center, uint Color = 0xFF000000,
    bool Italic = false, bool Underline = false, double OutlineWidth = 0, uint OutlineColor = 0xFFFFFFFF)
{
    public const string DefaultFontFamily = "Segoe UI";
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BalloonWrap? Wrap { get; init; }
    // Null is untouched. Zero is an explicit horizontal choice.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? Angle { get; init; }
    public static readonly double MaximumOutlineWidth = double.BitDecrement((double)decimal.MaxValue);
    public static double InitialFontSize(int pageWidth) => Math.Clamp(pageWidth / 30.0, 12, 64);
    internal static bool IsValidFontFamily(string? family)
    {
        if (string.IsNullOrWhiteSpace(family) || family.Length > 512) return false;
        foreach (var c in family)
            if (char.IsControl(c)) return false;
        return true;
    }
}

public sealed record PageDocument(Guid Id, string Name, ReadOnlyMemory<byte> Artwork,
    int PixelWidth, int PixelHeight, ImmutableArray<TextObject> Texts)
{
    public PageEvidence Evidence { get; init; } = PageEvidence.Empty;
    [JsonIgnore] public bool HasEvidence => Evidence.HasData || !TranslationSources.IsEmpty || Texts.Any(t => t.Angle.HasValue) || Regions.Any(r => r.LineAngle.HasValue);
    public ImmutableDictionary<Guid, string> TranslationSources { get; init; } = ImmutableDictionary<Guid, string>.Empty;
    public ImmutableArray<SourceRegion> Regions { get; init; } = [];
    public ImmutableArray<CleanPatch> Patches { get; init; } = [];
    public ImmutableArray<PaintTile> Paint { get; init; } = [];
}
public sealed record CleanPatch(Guid Id, int X, int Y, int Width, int Height, ReadOnlyMemory<byte> Image);
public sealed record PaintTile(int X, int Y, ReadOnlyMemory<byte> Image)
{
    public const int Edge = 256;
    public static int Extent(int origin, int edge) => Math.Min(Edge, edge - origin);
}
public sealed record CleanTarget(Guid DocumentId, PageDocument Page, SourceRegion Region);
public sealed record BalloonBounds(double X, double Y, double Width, double Height)
{
    internal bool Contains(double left, double top, double right, double bottom) =>
        left >= X && top >= Y && right <= X + Width && bottom <= Y + Height;

    internal bool IsInside(PageDocument page) =>
        X >= 0 && Y >= 0 && Width > 0 && Height > 0 && X + Width <= page.PixelWidth && Y + Height <= page.PixelHeight;
}
public readonly record struct TextPoint(double X, double Y);
public sealed record TextQuadrilateral(TextPoint A, TextPoint B, TextPoint C, TextPoint D)
{
    internal TextPoint[] Points() => [A, B, C, D];
    internal bool IsInside(SourceRegion region) => Points().All(p =>
        p.X >= region.X && p.X <= region.X + region.Width && p.Y >= region.Y && p.Y <= region.Y + region.Height);
}
public sealed record SourceRegion(Guid Id, double X, double Y, double Width, double Height,
    string Source = "", Guid? TextId = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BalloonBounds? Balloon { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public TextRegionKind Kind { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TextQuadrilateral? TextShape { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? LineAngle { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SpeechAnnotation? Speech { get; init; }

    internal SourceRegion WithKind(TextRegionKind kind) => this with
    {
        Kind = kind,
        LineAngle = kind == TextRegionKind.FreeText ? LineAngle : null,
        TextShape = kind.IsOutsideBalloon() ? TextShape : null
    };
}
public sealed record ProjectSnapshot(Guid DocumentId, long Revision, ImmutableArray<PageDocument> Pages)
{
    public StoryContext Story { get; init; } = new();
    public WorkflowRecipe? Workflow { get; init; }
    public DialogueScale? Dialogue { get; init; }
}
public sealed record TranslationTarget(Guid DocumentId, Guid PageId, Guid? TextId, string Source, string Text, Guid? RegionId = null, string? RegionStamp = null);
public sealed record OcrTarget(Guid DocumentId, Guid PageId, Guid RegionId, double X, double Y, double Width, double Height, string Source)
{
    [JsonIgnore] internal ReadOnlyMemory<byte> Artwork { get; init; }
}
public sealed record DetectionTarget(Guid DocumentId, PageDocument Page);

// History stores immutable document snapshots; artwork is shared, not copied on each edit.
public sealed partial class EditorDocument
{
    private sealed record History(EditAction Action, ImmutableArray<PageDocument> Before, ImmutableArray<PageDocument> After,
        Guid? PageId, Guid? TextId, Guid? RegionId, StoryContext BeforeStory, StoryContext AfterStory,
        ImmutableHashSet<Guid>? AdditionalTextIds = null, bool WorkflowEdit = false,
        WorkflowRecipe? BeforeWorkflow = null, WorkflowRecipe? AfterWorkflow = null, DialogueScale? InstalledDialogue = null,
        ImmutableHashSet<Guid>? RegionGroup = null);

    private readonly HistoryStack _undo;
    private readonly HistoryStack _redo = new(long.MaxValue);

    public EditorDocument() : this(128L * 1024 * 1024) { }
    internal EditorDocument(long undoImageBudget) => _undo = new(undoImageBudget);
    private ImmutableArray<PageDocument>? _editStart;
    private StoryContext _editStory = new();
    private Guid? _editPage;
    private Guid? _editText;
    private Guid? _editRegion;
    private ImmutableHashSet<Guid> _additionalTextIds = [];
    private ImmutableHashSet<Guid> _editAdditionalTextIds = [];
    private ImmutableArray<PageDocument> _savedPages = [];
    private StoryContext _savedStory = new();
    private WorkflowRecipe? _savedWorkflow;
    private DialogueScale? _savedDialogue;
    public DialogueScale? Dialogue { get; private set; }
    internal DialogueContext DialogueContext => new(Pages, Dialogue);
    public WorkflowRecipe? Workflow { get; private set; }

    public ImmutableArray<PageDocument> Pages { get; private set; } = [];
    public StoryContext Story { get; private set; } = new();
    public Guid DocumentId { get; private set; } = Guid.NewGuid();
    public bool IsDirty => Dialogue != _savedDialogue || Workflow != _savedWorkflow || Story != _savedStory || Pages != _savedPages && !SameContent(Pages, _savedPages);
    public Guid? SelectedPageId { get; private set; }
    public Guid? SelectedTextId { get; private set; }
    public Guid? SelectedRegionId { get; private set; }
    public PageDocument? SelectedPage => Pages.FirstOrDefault(p => p.Id == SelectedPageId);
    public TextObject? SelectedText => SelectedPage?.Texts.FirstOrDefault(t => t.Id == SelectedTextId);
    public bool HasMultipleTexts => !_additionalTextIds.IsEmpty;
    public IEnumerable<TextObject> SelectedTexts => SelectedPage?.Texts.Where(t => t.Id == SelectedTextId || _additionalTextIds.Contains(t.Id)) ?? [];
    public SourceRegion? SelectedRegion => SelectedPage?.Regions.FirstOrDefault(r => r.Id == SelectedRegionId);
    public SourceRegion? SourceOfSelection => HasMultipleTexts ? null : SelectedRegion ?? SelectedPage?.Regions.FirstOrDefault(r => SelectedTextId is not null && r.TextId == SelectedTextId);
    public string SelectedSource => HasMultipleTexts ? "" : SourceOfSelection?.Source ?? SelectedText?.Source ?? "";
    public long Revision { get; private set; }
    public bool CanUndo => _undo.Count > 0 || _editStart is { } start && (start != Pages || _editStory != Story);
    public bool CanRedo => _redo.Count > 0;
    public event Action? Changed;
    internal const int MaxPages = 1000, MaxRegions = 1000, MaxTexts = 1000;
    internal event Action<string>? LimitReached;

    internal bool CanAddPages(int count) => count <= MaxPages - Pages.Length ||
        ReportLimit($"โปรเจกต์รองรับ {MaxPages:N0} หน้า · เพิ่มได้อีก {MaxPages - Pages.Length:N0} หน้า");

    private bool CanAddRegions(PageDocument page, int count) => count <= MaxRegions - page.Regions.Length ||
        ReportLimit($"หน้านี้รองรับ {MaxRegions:N0} กรอบต้นฉบับ · เพิ่มได้อีก {MaxRegions - page.Regions.Length:N0} กรอบ");

    private bool CanAddTexts(PageDocument page, int count) => count <= MaxTexts - page.Texts.Length ||
        ReportLimit($"หน้านี้รองรับ {MaxTexts:N0} ข้อความ · เพิ่มได้อีก {MaxTexts - page.Texts.Length:N0} ข้อความ");

    private bool ReportLimit(string message)
    {
        LimitReached?.Invoke(message);
        return false;
    }

    public event Action? HistoryRestored;

    public ProjectSnapshot CaptureSnapshot(bool commitEdit = true)
    {
        if (commitEdit) EndEdit();
        return new(DocumentId, Revision, Pages) { Story = Story, Workflow = Workflow, Dialogue = Dialogue };
    }

    public bool MarkSaved(ProjectSnapshot snapshot)
    {
        if (snapshot.DocumentId != DocumentId) return false;
        _savedPages = snapshot.Pages;
        _savedStory = snapshot.Story;
        _savedWorkflow = snapshot.Workflow;
        _savedDialogue = snapshot.Dialogue;
        Changed?.Invoke();
        return true;
    }

    public void LoadProject(ImmutableArray<PageDocument> pages, StoryContext? story = null, bool recovered = false, WorkflowRecipe? workflow = null, Guid? initialPage = null, DialogueScale? dialogue = null)
    {
        story ??= new();
        story.Validate();
        workflow?.Validate();
        _editStart = null;
        _undo.Clear();
        _redo.Clear();
        Pages = pages; _savedPages = recovered ? [] : pages;
        Story = story; _savedStory = recovered ? new() : story;
        Workflow = workflow; _savedWorkflow = recovered ? null : workflow;
        Dialogue = _savedDialogue = dialogue;
        _frames = null; _style = null;
        DocumentId = Guid.NewGuid();
        Revision = 0;
        SetPageSelection(initialPage is not null && pages.Any(p => p.Id == initialPage) ? initialPage : pages.FirstOrDefault()?.Id);
        Changed?.Invoke();
    }

    public void UpdateStory(StoryContext story)
    {
        story.Validate();
        if (story == Story) return;
        Apply(Pages, new(EditKind.Story), story);
    }

    public void AddPages(IEnumerable<PageDocument> pages, Guid? beforePageId = null)
    {
        var added = pages.ToImmutableArray();
        if (added.IsEmpty || !CanAddPages(added.Length)) return;
        EndEdit();
        if (added.Any(p => p.PixelWidth <= 0 || p.PixelHeight <= 0 || p.Artwork.IsEmpty) ||
            Pages.Select(p => p.Id).Concat(added.Select(p => p.Id)).Distinct().Count() != Pages.Length + added.Length)
            throw new ArgumentException("Pages must have valid artwork, dimensions and unique identities.", nameof(pages));
        var index = beforePageId is null ? Pages.Length : Pages.IndexOf(Pages.FirstOrDefault(p => p.Id == beforePageId)!);
        if (index < 0) throw new ArgumentException("The insertion page no longer exists.", nameof(beforePageId));
        Apply(Pages.InsertRange(index, added), new(beforePageId is null ? EditKind.Import : EditKind.Insert, Count: added.Length), selectPageAt: index);
    }

    public void MovePage(Guid id, int index)
    {
        var previous = Pages.IndexOf(Pages.FirstOrDefault(p => p.Id == id)!);
        if (previous < 0 || index < 0 || index >= Pages.Length || previous == index) return;
        EndEdit();
        Apply(Pages.RemoveAt(previous).Insert(index, Pages[previous]), new(EditKind.MovePage, id));
    }

    internal void ShiftPages(IReadOnlySet<Guid> ids, int direction)
    {
        if (direction is not (-1 or 1) || ids.Count == 0 || Pages.IsEmpty ||
            ids.Contains(direction < 0 ? Pages[0].Id : Pages[^1].Id)) return;
        var next = Pages.ToArray();
        for (int i = direction < 0 ? 1 : next.Length - 2; i >= 0 && i < next.Length; i -= direction)
            if (ids.Contains(next[i].Id))
                (next[i], next[i + direction]) = (next[i + direction], next[i]);
        ApplyPageOrder(ids, [.. next]);
    }

    internal void MovePagesBefore(IReadOnlySet<Guid> ids, Guid? before)
    {
        if (ids.Count == 0 || before is { } anchor && !Pages.Any(p => p.Id == anchor)) return;
        var moved = Pages.Where(p => ids.Contains(p.Id)).ToArray();
        var index = Pages.TakeWhile(p => p.Id != before).Count(p => !ids.Contains(p.Id));
        var rest = Pages.RemoveAll(p => ids.Contains(p.Id));
        ApplyPageOrder(ids, rest.InsertRange(index, moved));
    }

    private void ApplyPageOrder(IReadOnlySet<Guid> ids, ImmutableArray<PageDocument> next)
    {
        if (Pages.SequenceEqual(next) || Pages.Count(p => ids.Contains(p.Id)) != ids.Count) return;
        EndEdit();
        Apply(next, new(EditKind.MovePage, SelectedPageId, ids.Count));
    }

    public void RemovePage(Guid id) => RemovePages(new HashSet<Guid> { id });

    internal void RemovePages(IReadOnlySet<Guid> ids)
    {
        var next = Pages.RemoveAll(p => ids.Contains(p.Id));
        if (ids.Count == 0 || Pages.Length - next.Length != ids.Count) return;
        var first = Pages.TakeWhile(p => !ids.Contains(p.Id)).Count();
        EndEdit();
        Apply(next, new(EditKind.RemovePage, Pages[first].Id, ids.Count),
            selectPageAt: SelectedPageId is { } id && ids.Contains(id) ? first : null);
    }

    internal bool ReplaceArtwork(PageDocument original, PageDocument imported, bool resetPage)
    {
        if (!ReferenceEquals(SelectedPage, original) || imported.Artwork.IsEmpty || imported.PixelWidth <= 0 ||
            imported.PixelHeight <= 0 || Pages.Any(p => p.Id == imported.Id)) return false;
        var sameSize = original.PixelWidth == imported.PixelWidth && original.PixelHeight == imported.PixelHeight;
        if (!sameSize && !resetPage) return false;
        if (sameSize && original.Name == imported.Name && original.Artwork.Span.SequenceEqual(imported.Artwork.Span)) return false;
        var replacement = sameSize ? original with { Artwork = imported.Artwork, Name = imported.Name } : imported;
        var index = Pages.IndexOf(original);
        EndEdit();
        Apply(Pages.SetItem(index, replacement), new(EditKind.ReplaceArtwork, replacement.Id),
            selectPageAt: sameSize ? null : index);
        return true;
    }

    public void SelectPage(Guid id)
    {
        if (id == SelectedPageId || !Pages.Any(p => p.Id == id)) return;
        EndEdit();
        SetPageSelection(id);
        Changed?.Invoke();
    }

    private void SetPageSelection(Guid? id)
    {
        SelectedPageId = id;
        SelectedTextId = SelectedRegionId = null;
        _regionGroup = [];
        _additionalTextIds = [];
    }

    public void SelectText(Guid? id)
    {
        if (id == SelectedTextId && SelectedRegionId is null && !HasRegionGroup && !HasMultipleTexts) return;
        if (id is not null && SelectedPage?.Texts.Any(t => t.Id == id) != true) return;
        EndEdit();
        SelectedTextId = id;
        SelectedRegionId = null;
        _regionGroup = [];
        _additionalTextIds = [];
        Changed?.Invoke();
    }

    public void SelectTexts(IEnumerable<Guid> ids, Guid? primary = null)
    {
        var requested = ids.ToHashSet();
        var valid = SelectedPage?.Texts.Where(t => requested.Contains(t.Id)).Select(t => t.Id).ToArray() ?? [];
        primary = primary is { } id && valid.Contains(id) ? id : valid.Contains(SelectedTextId ?? Guid.Empty) ? SelectedTextId : valid.LastOrDefault();
        if (valid.Length == 0) primary = null;
        var additional = valid.Where(id => id != primary).ToImmutableHashSet();
        if (!HasRegionGroup && SelectedRegionId is null && SelectedTextId == primary && _additionalTextIds.SetEquals(additional)) return;
        EndEdit();
        SelectedTextId = primary;
        SelectedRegionId = null;
        _regionGroup = [];
        _additionalTextIds = additional;
        Changed?.Invoke();
    }

    public void ToggleTextSelection(Guid id)
    {
        if (SelectedPage?.Texts.Any(t => t.Id == id) != true) return;
        var ids = SelectedRegionId is null ? SelectedTexts.Select(t => t.Id).ToHashSet() : [];
        var added = ids.Add(id);
        if (!added) ids.Remove(id);
        SelectTexts(ids, added ? id : SelectedTextId);
    }

    public void SelectRegion(Guid id)
    {
        if (SelectedPage?.Regions.FirstOrDefault(r => r.Id == id) is not { } region) return;
        if (SelectedRegionId == id) return;
        EndEdit();
        SelectedRegionId = id;
        SelectedTextId = region.TextId;
        _regionGroup = [];
        _additionalTextIds = [];
        Changed?.Invoke();
    }

    public bool AddRegion(double x, double y, double width, double height)
    {
        if (SelectedPage is not { } page || !CanAddRegions(page, 1)) return false;
        ValidateRegionBounds(page, x, y, width, height);
        EndEdit();
        var region = new SourceRegion(Guid.NewGuid(), x, y, width, height);
        SelectedRegionId = region.Id;
        SelectedTextId = null;
        _regionGroup = [];
        _additionalTextIds = [];
        ReplacePage(page with { Regions = page.Regions.Add(region) }, EditKind.AddRegion);
        return true;
    }

    public void UpdateRegion(SourceRegion region)
    {
        if (SelectedPage is not { } page || SelectedRegion is not { } previous || previous.Id != region.Id || previous == region) return;
        ValidateRegionBounds(page, region.X, region.Y, region.Width, region.Height);
        if (region.TextId != previous.TextId) throw new ArgumentException("Change lettering through document commands.", nameof(region));
        if (region.Balloon is { } balloon && !balloon.Contains(region.X, region.Y, region.X + region.Width, region.Y + region.Height))
            region = region with { Balloon = null };
        if ((region.TextShape is not null || region.LineAngle.HasValue) && (region.X != previous.X || region.Y != previous.Y ||
            region.Width != previous.Width || region.Height != previous.Height))
            region = region with { TextShape = null, LineAngle = null };
        ReplacePage(page with { Regions = page.Regions.Replace(previous, region) }, EditKind.EditRegion);
    }

    public bool TrySetRegionKind(Guid pageId, Guid regionId, TextRegionKind kind)
    {
        if (!Enum.IsDefined(kind)) return false;
        if (Pages.FirstOrDefault(p => p.Id == pageId) is not { } page) return false;
        if (page.Regions.FirstOrDefault(r => r.Id == regionId) is not { } region) return false;
        if (region.Kind == kind) return false;
        var updated = region.WithKind(kind);
        EndEdit();
        var next = Pages.Replace(page, page with { Regions = page.Regions.Replace(region, updated) });
        _undo.Push(new(new(EditKind.EditRegion, page.Id), Pages, next, page.Id, SelectedTextId, SelectedRegionId, Story, Story));
        _redo.Clear();
        Pages = next;
        Revision++;
        Changed?.Invoke();
        return true;
    }

    public bool TryRestorePreservedRegion(Guid pageId, Guid regionId)
    {
        if (Pages.FirstOrDefault(p => p.Id == pageId) is not { } page) return false;
        if (page.Regions.FirstOrDefault(r => r.Id == regionId) is not { } region) return false;
        if (region.Kind != TextRegionKind.BackgroundText) return false;
        return TrySetRegionKind(pageId, regionId, TextRegionKind.Aside);
    }

    public bool IsCurrentDetectionTarget(DetectionTarget target) => target.DocumentId == DocumentId &&
        Pages.FirstOrDefault(p => p.Id == target.Page.Id) is { } page && page.Artwork.Equals(target.Page.Artwork) &&
        page.PixelWidth == target.Page.PixelWidth && page.PixelHeight == target.Page.PixelHeight &&
        page.Regions.Select(r => (r.Id, r.X, r.Y, r.Width, r.Height)).SequenceEqual(target.Page.Regions.Select(r => (r.Id, r.X, r.Y, r.Width, r.Height)));

    internal void MarkDetectionComplete(PageDocument page)
    {
        if (page.Evidence.Detected || !Pages.Contains(page)) return;
        EndEdit();
        Apply(Pages.Replace(page, page with { Evidence = page.Evidence with { Detected = true } }), new(EditKind.Detect, page.Id));
    }

    public bool TryAddDetectedRegions(DetectionTarget target, ImmutableArray<SourceRegion> regions)
    {
        if (!IsCurrentDetectionTarget(target) || regions.IsDefaultOrEmpty || regions.Length > 256 ||
            regions.Any(r => r.Id == Guid.Empty || r.Source != "" || r.TextId is not null) || regions.Select(r => r.Id).Distinct().Count() != regions.Length) return false;
        var ids = Pages.SelectMany(p => p.Texts.Select(t => t.Id).Concat(p.Regions.Select(r => r.Id)).Concat(p.Patches.Select(v => v.Id)).Append(p.Id)).ToHashSet();
        if (regions.Any(r => ids.Contains(r.Id))) return false;
        var page = Pages.First(p => p.Id == target.Page.Id);
        if (!CanAddRegions(page, regions.Length)) return false;
        if (regions.Any(r => !Enum.IsDefined(r.Kind) || r.Balloon is { } balloon && !balloon.IsInside(page) ||
            r.TextShape is { } shape && (!r.Kind.IsOutsideBalloon() || !shape.IsInside(r)))) return false;
        try { foreach (var region in regions) ValidateRegionBounds(page, region.X, region.Y, region.Width, region.Height); }
        catch (ArgumentOutOfRangeException) { return false; }
        EndEdit();
        var next = Pages.Replace(page, page with { Regions = page.Regions.AddRange(regions), Evidence = page.Evidence with { Detected = true } });
        _undo.Push(new(new(EditKind.Detect, page.Id), Pages, next, page.Id, null, regions[0].Id, Story, Story));
        _redo.Clear(); Pages = next; Revision++; Changed?.Invoke(); return true;
    }

    public void UpdateSource(string source)
    {
        if (HasMultipleTexts) return;
        if (SelectedPage is not { } page || source == SelectedSource) return;
        if (SourceOfSelection is { } region)
            ReplacePage(page with { Regions = page.Regions.Replace(region, region with { Source = source }) }, EditKind.EditSource);
        else if (SelectedText is { } text) UpdateText(text with { Source = source });
    }

    private static void ValidateRegionBounds(PageDocument page, double x, double y, double width, double height)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height) ||
            x < 0 || y < 0 || width < 1 || height < 1 || x + width > page.PixelWidth + .001 || y + height > page.PixelHeight + .001)
            throw new ArgumentOutOfRangeException(nameof(width), "Source region must stay within the artwork.");
    }

    public void DeleteSelection()
    {
        EndEdit();
        if (SelectedPage is not { } page) return;
        if (SelectedRegionId is null && !HasRegionGroup) { DeleteText(); return; }
        // Removing crops keeps their lettering and accepted sources as standalone text objects.
        var sources = SelectedRegions.Where(r => r.TextId.HasValue).ToDictionary(r => r.TextId!.Value, r => r.Source);
        var texts = page.Texts.Select(t => sources.TryGetValue(t.Id, out var source) ? t with { Source = source } : t).ToImmutableArray();
        var removed = SelectedRegions.Select(r => r.Id).ToArray();
        ReplacePage(page with
        {
            Regions = page.Regions.RemoveAll(r => IsRegionSelected(r.Id)), Texts = texts,
            Evidence = page.Evidence with { Clean = page.Evidence.Clean.RemoveRange(removed), Read = page.Evidence.Read.RemoveRange(removed) }
        }, EditKind.RemoveRegion);
        _regionGroup = [];
        SelectedRegionId = null;
        Changed?.Invoke();
    }

    public bool AddText(double x, double y, string fontFamily = TextObject.DefaultFontFamily)
    {
        if (SelectedPage is not { } page || !CanAddTexts(page, 1)) return false;
        if (!TextObject.IsValidFontFamily(fontFamily)) throw new ArgumentException("Invalid font family.", nameof(fontFamily));
        EndEdit();
        var width = Math.Min(260, page.PixelWidth);
        var height = Math.Min(140, page.PixelHeight);
        var text = new TextObject(Guid.NewGuid(), Math.Clamp(x, 0, page.PixelWidth - width),
            Math.Clamp(y, 0, page.PixelHeight - height), width, height,
            FontFamily: fontFamily, FontSize: TextObject.InitialFontSize(page.PixelWidth));
        SelectedTextId = text.Id;
        SelectedRegionId = null;
        _regionGroup = [];
        _additionalTextIds = [];
        ReplacePage(page with { Texts = page.Texts.Add(text) }, EditKind.AddText);
        return true;
    }

    public void UpdateText(TextObject text)
    {
        if (HasMultipleTexts) return;
        if (SelectedPage is not { } page || SelectedText is not { } previous || previous.Id != text.Id || previous == text)
            return;
        if (text.Angle is { } angle) text = text with { Angle = Imaging.LetteringAngle.Normalize(angle) };
        if (previous == text) return;
        ValidateText(page, text);
        var action = DescribeTextChange(previous, text);
        var regions = page.Regions;
        if (page.Regions.FirstOrDefault(r => r.TextId == text.Id) is { } region && text.Source != previous.Source)
        {
            regions = regions.Replace(region, region with { Source = text.Source });
            text = text with { Source = "" };
        }
        ReplacePage(page with { Texts = page.Texts.Replace(previous, text), Regions = regions }, action);
    }

    private static void ValidateText(PageDocument page, TextObject text)
    {
        if (!double.IsFinite(text.X) || !double.IsFinite(text.Y) || !double.IsFinite(text.Width) ||
            !double.IsFinite(text.Height) || !double.IsFinite(text.FontSize) || !double.IsFinite(text.LineSpacing) ||
            text.Width <= 0 || text.Height <= 0 || text.X < 0 || text.Y < 0 ||
            text.X + text.Width > page.PixelWidth + .001 || text.Y + text.Height > page.PixelHeight + .001 ||
            text.FontSize is < 1 or > 999 || text.LineSpacing is < 50 or > 300 ||
            !double.IsFinite(text.OutlineWidth) || text.OutlineWidth < 0 || text.OutlineWidth > TextObject.MaximumOutlineWidth)
            throw new ArgumentOutOfRangeException(nameof(text));
    }

    public int ApplySelectedTypography(bool wholeProject)
    {
        if (HasMultipleTexts || SelectedText is not { } source) return 0;
        var style = TypographyChange.From(source);
        var changed = 0;
        var pages = Pages.Select(page =>
        {
            if (!wholeProject && page.Id != SelectedPageId) return page;
            var before = changed;
            var texts = page.Texts.Select(text =>
            {
                var next = style.Apply(text);
                if (next == text) return text;
                changed++;
                return next;
            }).ToImmutableArray();
            return changed == before ? page : (page with { Texts = texts }).RecordFit(texts.Where(t => !page.Texts.Contains(t)), true);
        }).ToImmutableArray();
        if (changed == 0) return 0;
        EndEdit();
        Apply(pages, new(EditKind.ApplyTypography, wholeProject ? null : SelectedPageId));
        return changed;
    }

    public void DeleteText()
    {
        EndEdit();
        if (SelectedPage is not { } page) return;
        var ids = SelectedTexts.Select(t => t.Id).ToHashSet();
        if (ids.Count == 0) return;
        ReplacePage(page with
        {
            TranslationSources = page.TranslationSources.RemoveRange(ids),
            Texts = page.Texts.Where(t => !ids.Contains(t.Id)).ToImmutableArray(),
            Regions = page.Regions.Select(r => r.TextId is { } id && ids.Contains(id) ? r with { TextId = null } : r).ToImmutableArray()
        }, EditKind.RemoveText);
        SelectedTextId = null;
        _regionGroup = [];
        _additionalTextIds = [];
        Changed?.Invoke();
    }

    public TranslationTarget? CaptureTranslationTarget() => !HasMultipleTexts && SelectedPage is { } page &&
        (SelectedText is not null || SelectedRegion is not null) && !string.IsNullOrWhiteSpace(SelectedSource)
        ? new(DocumentId, page.Id, SelectedTextId, SelectedSource, SelectedText?.Text ?? "", SourceOfSelection?.Id,
            SourceOfSelection is { } r ? FrameWork.Geometry(r) : null) : null;

    public ImmutableArray<TranslationTarget> CaptureTranslationTargets(IReadOnlySet<Guid> pageIds, bool replaceExisting = false) =>
        [.. Pages.Where(p => pageIds.Contains(p.Id)).SelectMany(page => PageTranslation.Frames(DocumentId, page, replaceExisting: replaceExisting))
            .Where(frame => frame.Translate).Select(frame => frame.Target)];

    public bool IsCurrentTranslationTarget(TranslationTarget target)
    {
        if (target.DocumentId != DocumentId) return false;
        var page = Pages.FirstOrDefault(p => p.Id == target.PageId);
        var text = page?.Texts.FirstOrDefault(t => t.Id == target.TextId);
        var region = page?.Regions.FirstOrDefault(r => r.Id == target.RegionId);
        return page is not null && (target.RegionId is null || region is not null &&
            region.TextId == target.TextId && target.RegionStamp == FrameWork.Geometry(region)) &&
            (target.TextId is null || text is not null) && (region?.Source ?? text?.Source) == target.Source && (text?.Text ?? "") == target.Text;
    }

    public OcrTarget? CaptureOcrTarget() => !HasMultipleTexts && SelectedPage is { } page && SourceOfSelection is { } region
        ? new(DocumentId, page.Id, region.Id, region.X, region.Y, region.Width, region.Height, region.Source) { Artwork = page.Artwork } : null;

    public ImmutableArray<OcrTarget> CaptureUnreadTargets(IReadOnlySet<Guid> pageIds) => Pages.Where(p => pageIds.Contains(p.Id))
        .SelectMany(page => page.Regions.Where(region => string.IsNullOrWhiteSpace(region.Source))
            .Select(region => new OcrTarget(DocumentId, page.Id, region.Id, region.X, region.Y, region.Width, region.Height, region.Source) { Artwork = page.Artwork })).ToImmutableArray();

    public CleanTarget? CaptureCleanTarget() => !HasMultipleTexts && SelectedPage is { } page && SourceOfSelection is { } region ? new(DocumentId, page, region) : null;

    public bool IsCurrentCleanTarget(CleanTarget target) => target.DocumentId == DocumentId &&
        Pages.FirstOrDefault(p => p.Id == target.Page.Id) is { } page && page.Artwork.Equals(target.Page.Artwork) && page.Patches == target.Page.Patches &&
        page.Regions.FirstOrDefault(r => r.Id == target.Region.Id) is { } region &&
        region.X == target.Region.X && region.Y == target.Region.Y && region.Width == target.Region.Width && region.Height == target.Region.Height;

    public bool TryApplyClean(CleanTarget target, CleanPatch patch) => TryApplyCleanBatch([(target, patch)]);

    public bool TryApplyCleanBatch(IReadOnlyList<(CleanTarget Target, CleanPatch Patch)> results)
    {
        if (results.Count is < 1 or > 128) return false;
        var ids = Pages.SelectMany(p => p.Patches.Select(v => v.Id).Concat(p.Texts.Select(v => v.Id)).Concat(p.Regions.Select(v => v.Id))).ToHashSet();
        foreach (var (target, patch) in results)
        {
            if (!IsCurrentCleanTarget(target)) return false;
            var page = Pages.First(p => p.Id == target.Page.Id);
            if (page.Patches.Length + results.Count(r => r.Target.Page.Id == page.Id) > 128 || !ids.Add(patch.Id) || patch.Id == Guid.Empty ||
                patch.X < 0 || patch.Y < 0 || patch.Width is < 1 or > 1024 || patch.Height is < 1 or > 1024 ||
                patch.X + (long)patch.Width > page.PixelWidth || patch.Y + (long)patch.Height > page.PixelHeight || patch.Image.IsEmpty || patch.Image.Length > 4 * 1024 * 1024) return false;
        }
        EndEdit();
        var next = Pages;
        foreach (var group in results.GroupBy(r => r.Target.Page.Id))
        {
            var page = next.First(p => p.Id == group.Key);
            var clean = page.Evidence.Clean;
            foreach (var parts in group.GroupBy(r => r.Target.Region.Id))
                clean = clean.SetItem(parts.Key, new(FrameWork.Geometry(parts.First().Target.Region),
                    parts.ToImmutableDictionary(v => v.Patch.Id, v => FrameWork.Part(v.Patch))));
            next = next.Replace(page, page with { Patches = page.Patches.AddRange(group.Select(r => r.Patch)),
                Evidence = page.Evidence with { Clean = clean } });
        }
        var first = results[0].Target;
        var pageId = results.All(r => r.Target.Page.Id == first.Page.Id) ? first.Page.Id : (Guid?)null;
        _undo.Push(new(new(EditKind.Clean, pageId), Pages, next, first.Page.Id, null, first.Region.Id, Story, Story));
        _redo.Clear(); Pages = next; Revision++; Changed?.Invoke(); return true;
    }

    public bool IsCurrentOcrTarget(OcrTarget target) => target.DocumentId == DocumentId &&
        Pages.FirstOrDefault(p => p.Id == target.PageId) is { } page &&
        (target.Artwork.IsEmpty || target.Artwork.Equals(page.Artwork)) &&
        page.Regions.FirstOrDefault(r => r.Id == target.RegionId) is { } region &&
        region.X == target.X && region.Y == target.Y && region.Width == target.Width && region.Height == target.Height && region.Source == target.Source;

    public bool TryApplyOcr(OcrTarget target, string source)
    {
        if (string.IsNullOrWhiteSpace(source) || source.Length > 20_000 || !IsCurrentOcrTarget(target)) return false;
        EndEdit();
        var page = Pages.First(p => p.Id == target.PageId);
        var region = page.Regions.First(r => r.Id == target.RegionId);
        var updated = page.AcceptReadings(new Dictionary<Guid, string> { [region.Id] = source });
        if (updated == page) return true;
        var next = Pages.Replace(page, updated);
        _undo.Push(new(new(EditKind.Read, page.Id), Pages, next, page.Id, region.TextId, region.Id, Story, Story));
        _redo.Clear();
        Pages = next;
        Revision++;
        Changed?.Invoke();
        return true;
    }

    public bool TryApplyTranslation(TranslationTarget target, string translation, double? initialFontSize = null)
    {
        if (string.IsNullOrWhiteSpace(translation) || !IsCurrentTranslationTarget(target)) return false;
        if (initialFontSize is { } size && (!double.IsFinite(size) || size is < 1 or > 999))
            throw new ArgumentOutOfRangeException(nameof(initialFontSize));
        var page = Pages.First(p => p.Id == target.PageId);
        var text = page.Texts.FirstOrDefault(t => t.Id == target.TextId);
        var region = page.Regions.FirstOrDefault(r => r.Id == target.RegionId);
        if (text is null && !CanAddTexts(page, 1)) return false;
        EndEdit();
        if (text?.Text == translation && !TranslationBasis.Changed(page, text, target.Source) && page.TranslationSources.ContainsKey(text.Id)) return true;
        PageDocument updated;
        if (text is not null) updated = page with { Texts = page.Texts.Replace(text, text with { Text = translation, Wrap = null }) };
        else if (region is not null)
        {
            var output = new TextObject(Guid.NewGuid(), region.X, region.Y, region.Width, region.Height,
                Text: translation, FontSize: initialFontSize ?? TextObject.InitialFontSize(page.PixelWidth));
            updated = page with { Texts = page.Texts.Add(output), Regions = page.Regions.Replace(region, region with { TextId = output.Id }) };
            if (SelectedPageId == page.Id && SelectedRegionId == region.Id) SelectedTextId = output.Id;
        }
        else return false;
        updated = updated.Accept(text?.Id ?? updated.Texts[^1].Id, target.Source);
        var next = Pages.Replace(page, updated);
        _undo.Push(new(new(EditKind.Translate, page.Id), Pages, next, page.Id, target.TextId, target.RegionId, Story, Story));
        _redo.Clear();
        Pages = next;
        Revision++;
        Changed?.Invoke();
        return true;
    }

    public void BeginEdit()
    {
        if (_editStart is not null) return;
        _editStart = Pages;
        _groupedAction = null;
        _editStory = Story;
        _editPage = SelectedPageId;
        _editText = SelectedTextId;
        _editRegion = SelectedRegionId;
        _editAdditionalTextIds = _additionalTextIds;
    }

    public bool EndEdit()
    {
        if (_editStart is not { } before) return false;
        _editStart = null;
        if (_editStory != Story || before != Pages && !SameContent(before, Pages))
            _undo.Push(new(_groupedAction ?? new(EditKind.GroupedEdit, _editPage), before, Pages,
                _editPage, _editText, _editRegion, _editStory, Story, _editAdditionalTextIds));
        return true;
    }

    public void Undo()
    {
        EndEdit();
        RestoreHistory(_undo.Count - 1);
    }

    public void Redo()
    {
        EndEdit();
        RestoreHistory(_undo.Count + 1);
    }

    private void ReplacePage(PageDocument page, EditKind kind)
    {
        var previous = SelectedPage!;
        if (kind is EditKind.EditSource or EditKind.EditText or EditKind.EditRegion or EditKind.GroupedEdit)
            page = page.TrackEdits(previous);
        if (kind == EditKind.RemoveText)
            page = page with { Evidence = page.Evidence with { Fit = page.Evidence.Fit.RemoveRange(
                previous.Texts.Select(t => t.Id).Except(page.Texts.Select(t => t.Id))) } };
        if (kind is EditKind.RotateText or EditKind.MoveText or EditKind.ResizeText or EditKind.Typography or EditKind.FontSize or EditKind.LineSpacing
            or EditKind.OutlineWidth or EditKind.TextColor or EditKind.OutlineColor or EditKind.Fit)
            page = page.RecordFit(page.Texts.Where(t => !previous.Texts.Contains(t)), kind != EditKind.Fit);
        Apply(Pages.Replace(previous, page), new(kind, page.Id));
    }

    internal bool TryRestoreClean(Guid documentId, long revision, PageDocument original, ImmutableArray<CleanPatch> patches)
    {
        if (documentId != DocumentId || revision != Revision || !ReferenceEquals(SelectedPage, original) ||
            patches.Length != original.Patches.Length || patches == original.Patches) return false;
        for (int i = 0; i < patches.Length; i++)
            if ((patches[i] with { Image = original.Patches[i].Image }) != original.Patches[i]) return false;
        EndEdit();
        ReplacePage(original with { Patches = patches }, EditKind.RestoreClean);
        return true;
    }

    internal bool TryApplyPaint(Guid documentId, PageDocument original, ImmutableArray<PaintTile> paint, bool erase)
    {
        if (documentId != DocumentId || SelectedPage is not { } page || page.Id != original.Id ||
            !page.Artwork.Equals(original.Artwork) || page.Paint != original.Paint || page.Patches != original.Patches ||
            page.Paint.SequenceEqual(paint)) return false;
        EndEdit();
        ReplacePage(page with { Paint = paint }, erase ? EditKind.ErasePaint : EditKind.Paint);
        return true;
    }

    private static bool SameContent(ImmutableArray<PageDocument> before, ImmutableArray<PageDocument> after)
    {
        if (before.Length != after.Length) return false;
        for (var i = 0; i < before.Length; i++)
        {
            var previous = before[i];
            var current = after[i];
            if (previous == current) continue;
            // ImmutableArray equality uses backing storage; history needs the final text values.
            if ((previous with { Texts = current.Texts, Regions = current.Regions, Patches = current.Patches, Paint = current.Paint,
                    TranslationSources = current.TranslationSources, Evidence = current.Evidence }) != current ||
                previous.TranslationSources.Count != current.TranslationSources.Count ||
                previous.TranslationSources.Any(p => !current.TranslationSources.TryGetValue(p.Key, out var value) || value != p.Value) ||
                previous.Evidence != current.Evidence && PageTranslation.Hash(previous.Evidence) != PageTranslation.Hash(current.Evidence) ||
                !previous.Texts.SequenceEqual(current.Texts) || !previous.Regions.SequenceEqual(current.Regions) ||
                !SameLayers(previous, current))
                return false;
        }
        return true;
    }

    private static bool SameLayers(PageDocument a, PageDocument b)
    {
        if (a.Patches.Length != b.Patches.Length || a.Paint.Length != b.Paint.Length) return false;
        if (a.Patches != b.Patches)
            for (int i = 0; i < a.Patches.Length; i++)
            {
                var x = a.Patches[i];
                var y = b.Patches[i];
                if (x.Id != y.Id || x.X != y.X || x.Y != y.Y || x.Width != y.Width || x.Height != y.Height ||
                    !x.Image.Span.SequenceEqual(y.Image.Span)) return false;
            }
        // Tile extents are determined by the page dimensions and tile origin.
        if (a.Paint != b.Paint)
            for (int i = 0; i < a.Paint.Length; i++)
            {
                var x = a.Paint[i];
                var y = b.Paint[i];
                if (x.X != y.X || x.Y != y.Y || !x.Image.Span.SequenceEqual(y.Image.Span)) return false;
            }
        return true;
    }

    private void Apply(ImmutableArray<PageDocument> next, EditAction action, StoryContext? story = null, int? selectPageAt = null)
    {
        story ??= Story;
        if (story.Memories.Any(m => !next.Any(p => p.Id == m.PageId)))
            story = story with { Memories = [.. story.Memories.Where(m => next.Any(p => p.Id == m.PageId))] };
        if (_editStart is null)
            _undo.Push(new(action, Pages, next, SelectedPageId, SelectedTextId, SelectedRegionId, Story, story, _additionalTextIds, RegionGroup: _regionGroup));
        else if (_groupedAction is not { } preceding) _groupedAction = action;
        else if (preceding != action) _groupedAction = new(EditKind.GroupedEdit, preceding.PageId == action.PageId ? action.PageId : null);
        _redo.Clear();
        Pages = next;
        Story = story;
        if (selectPageAt is { } index) SetPageSelection(next.IsEmpty ? null : next[Math.Min(index, next.Length - 1)].Id);
        Revision++;
        Changed?.Invoke();
    }

    private void Restore(ImmutableArray<PageDocument> pages, StoryContext story, History edit)
    {
        Pages = pages;
        Story = story;
        SelectedPageId = pages.Any(p => p.Id == edit.PageId) ? edit.PageId : pages.FirstOrDefault()?.Id;
        SelectedTextId = SelectedPage?.Texts.Any(t => t.Id == edit.TextId) == true ? edit.TextId : null;
        SelectedRegionId = SelectedPage?.Regions.Any(r => r.Id == edit.RegionId) == true ? edit.RegionId : null;
        _regionGroup = edit.RegionGroup is { Count: > 0 } group && SelectedPage is { } page
            ? group.Intersect(page.Regions.Select(r => r.Id)) : [];
        if (SelectedRegion is { } region) SelectedTextId = region.TextId;
        _additionalTextIds = SelectedRegionId is null && SelectedTextId is not null
            ? (edit.AdditionalTextIds ?? []).Where(id => id != SelectedTextId && SelectedPage!.Texts.Any(t => t.Id == id)).ToImmutableHashSet() : [];
        Revision++;
        Changed?.Invoke();
    }
}
