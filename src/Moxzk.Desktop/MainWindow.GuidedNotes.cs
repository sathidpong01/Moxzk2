using Avalonia.Controls;
using Avalonia.Interactivity;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Views;

namespace Moxzk.Desktop;

internal sealed record GuidedNoteEntry(Guid Id, string Label);
internal sealed record PreservedRegionSummary(int Translated, int Untranslated, int Preserved);

public sealed partial class MainWindow
{
    private Guid? _focusedGuidedNote;
    private ListBox GuidedNotesList => (ListBox)((Flyout)GuidedOpenNotes.Flyout!).Content!;

    internal static PreservedRegionSummary CountRegionStatuses(IEnumerable<PageDocument> pages)
    {
        var translated = 0;
        var untranslated = 0;
        var preserved = 0;
        foreach (var page in pages)
        {
            Dictionary<Guid, TextObject>? textsById = null;
            if (!page.Texts.IsEmpty)
                textsById = page.Texts.ToDictionary(t => t.Id);
            foreach (var region in page.Regions)
            {
                if (region.Kind == TextRegionKind.BackgroundText)
                {
                    preserved++;
                    continue;
                }
                var hasTranslation = region.TextId is { } textId &&
                    textsById is not null &&
                    textsById.TryGetValue(textId, out var text) &&
                    !string.IsNullOrWhiteSpace(text.Text);
                if (hasTranslation) translated++;
                else untranslated++;
            }
        }
        return new PreservedRegionSummary(translated, untranslated, preserved);
    }

    internal static string FormatRegionStatusSummary(PreservedRegionSummary summary)
    {
        var parts = new List<string>(3);
        if (summary.Translated > 0) parts.Add($"แปลสำเร็จ {summary.Translated} กรอบ");
        if (summary.Untranslated > 0) parts.Add($"ยังไม่ได้แปล {summary.Untranslated} กรอบ");
        if (summary.Preserved > 0) parts.Add($"เก็บภาพต้นฉบับ {summary.Preserved} กรอบ");
        return string.Join(" · ", parts);
    }

    private IEnumerable<WorkflowNote> AvailableGuidedNotes(WorkflowRun run)
    {
        var pages = Document.Pages.ToDictionary(p => p.Id);
        return run.Notes.Where(n => !n.Reviewed &&
            !(run.Recipe.Read == StepPolicy.Automatic && n is { Step: WorkflowStep.Read, RegionId: not null, Candidate.Length: 0 }) &&
            pages.TryGetValue(n.PageId, out var page) &&
            (n.Step != WorkflowStep.Read || n.Target is not { } target ||
             Document.IsCurrentOcrTarget(target with { DocumentId = Document.DocumentId })) &&
            (n.RegionId is not { } regionId || page.Regions.Any(r => r.Id == regionId &&
                (n.CleanStamp is null || n.CleanStamp == WorkflowRun.CleanRevision(page, r)))));
    }

    private bool HasFinishedNotes(WorkflowRun? run, bool busy) => !busy && run is not null &&
        run.Jobs.All(j => !j.WorkspaceReview && j.State is not (WorkflowJobState.Waiting or WorkflowJobState.Running or WorkflowJobState.Review)) &&
        AvailableGuidedNotes(run).Any();

    private WorkflowNote? ActiveGuidedNote(IEnumerable<WorkflowNote> notes)
    {
        var region = Document.SourceOfSelection;
        var selectedPage = Document.SelectedPageId;
        bool MatchesSelection(WorkflowNote note) => note.PageId == selectedPage &&
            (note.RegionId is null || note.RegionId == region?.Id);
        return notes.FirstOrDefault(n => n.Id == _focusedGuidedNote && MatchesSelection(n))
            ?? notes.FirstOrDefault(n => n.Step == WorkflowStep.Read && n.RegionId is not null && MatchesSelection(n));
    }

    private void RefreshGuidedNotes(WorkflowNote[] notes, WorkflowNote? current, bool blocked)
    {
        GuidedOpenNotes.IsVisible = notes.Length > 0;
        GuidedOpenNotes.IsEnabled = !blocked;
        GuidedOpenNotes.Content = $"จุดที่ต้องตรวจ ({notes.Length})";
        var regionSummary = CountRegionStatuses(Document.Pages);
        var regionSummaryText = FormatRegionStatusSummary(regionSummary);
        ToolTip.SetTip(GuidedOpenNotes, regionSummaryText.Length > 0 ? regionSummaryText : null);
        GuidedPreservedCount.IsVisible = !Document.Pages.IsEmpty && regionSummary.Preserved > 0 && !IsProcessing;
        GuidedPreservedCount.Text = regionSummary.Preserved > 0 ? $"เก็บภาพต้นฉบับ {regionSummary.Preserved} กรอบ" : "";
        ToolTip.SetTip(GuidedPreservedCount, regionSummaryText.Length > 0 ? regionSummaryText : null);
        GuidedPreservedSummary.IsVisible = regionSummary.Preserved > 0;
        GuidedPreservedSummary.Text = regionSummary.Preserved > 0 ? regionSummaryText : "";
        var pageNumbers = Document.Pages.Select((page, i) => (page.Id, Number: i + 1)).ToDictionary(p => p.Id, p => p.Number);
        var entries = notes.Select(n => new GuidedNoteEntry(n.Id,
            $"หน้า {pageNumbers[n.PageId]} · {WorkflowWindow.Step(n.Step)} · {WorkflowWindow.DisplayMessage(n.Message)}")).ToArray();
        if (!GuidedNotesList.Items.OfType<GuidedNoteEntry>().SequenceEqual(entries)) GuidedNotesList.ItemsSource = entries;
        var residue = current?.CleanStamp is not null;
        GuidedEditMask.IsVisible = current is { Step: WorkflowStep.Clean, RegionId: not null };
        GuidedCompareClean.IsVisible = GuidedRestoreClean.IsVisible = residue;
        GuidedCompareClean.IsEnabled = GuidedRestoreClean.IsEnabled = GuidedEditMask.IsEnabled = !blocked;
        GuidedCompareClean.Content = Canvas.CompareOriginal ? "ดูผลลบ" : "ดูต้นฉบับ";
        if (residue) GuidedReviewPage.Content = "ยอมรับผล";
        GuidedSkipNote.IsVisible = current is not null && !residue;
        GuidedSkipNote.Content = current is { Step: WorkflowStep.Read, RegionId: not null, Candidate.Length: 0 } ? "เก็บต้นฉบับ" : "ข้าม";
        GuidedDeleteNoteRegion.IsVisible = current?.RegionId is not null && !residue;
        GuidedSkipNote.IsEnabled = GuidedDeleteNoteRegion.IsEnabled = !blocked;
        GuidedUseSource.IsVisible = GuidedNoteCandidate.IsVisible = current is { Candidate.Length: > 0 };
        var currentIndex = Array.FindIndex(notes, note => note.Id == current?.Id);
        GuidedPreviousNote.IsVisible = GuidedNextNote.IsVisible = current is not null && notes.Length > 1;
        GuidedPreviousNote.IsEnabled = !blocked && currentIndex > 0;
        GuidedNextNote.IsEnabled = !blocked && currentIndex >= 0 && currentIndex < notes.Length - 1;
        if (current is null) return;
        GuidedNoteCandidate.Text = current.Candidate;
        GuidedReviewHint.Text = WorkflowWindow.DisplayMessage(current.Message);
        GuidedUseSource.IsEnabled = !blocked && current.Target is { } target &&
            Document.IsCurrentOcrTarget(target with { DocumentId = Document.DocumentId });
        if (current.Step == WorkflowStep.Read && current.RegionId is not null)
            GuidedReviewPage.IsEnabled &= !string.IsNullOrWhiteSpace(Document.SelectedSource) || GuidedUseSource.IsEnabled;
    }

    private void GuidedCompareCleanClicked(object? sender, RoutedEventArgs e)
    {
        Canvas.CompareOriginal = !Canvas.CompareOriginal;
        RefreshPaintControls();
        Canvas.Focus();
    }

    private async void GuidedEditMaskClicked(object? sender, RoutedEventArgs e)
    {
        Canvas.CompareOriginal = false;
        RefreshPaintControls();
        await OpenCleanAsync();
    }

    private void GuidedRestoreCleanClicked(object? sender, RoutedEventArgs e)
    {
        Canvas.CompareOriginal = false;
        Canvas.SetPaintTool(PaintTool.Restore);
        Canvas.Focus();
    }

    private void GuidedNoteChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_guidedSync || IsProcessing || _automationRun is not { } run ||
            GuidedNotesList.SelectedItem is not GuidedNoteEntry entry ||
            AvailableGuidedNotes(run).FirstOrDefault(n => n.Id == entry.Id) is not { } note) return;
        GuidedNotesList.SelectedIndex = -1;
        GuidedOpenNotes.Flyout?.Hide();
        RevealGuidedNote(note);
    }

    private void GuidedPreviousNoteClicked(object? sender, RoutedEventArgs e) => MoveGuidedNote(-1);
    private void GuidedNextNoteClicked(object? sender, RoutedEventArgs e) => MoveGuidedNote(1);

    private void MoveGuidedNote(int delta)
    {
        if (CurrentGuidedRun is not { } run || !HasFinishedNotes(run, IsProcessing)) return;
        var notes = AvailableGuidedNotes(run).ToArray();
        if (ActiveGuidedNote(notes) is not { } current) return;
        var index = Array.IndexOf(notes, current) + delta;
        if (index >= 0 && index < notes.Length) RevealGuidedNote(notes[index]);
    }

    private void RevealGuidedNote(WorkflowNote note)
    {
        CommitPendingEdits();
        if (GuidedCompareClean.IsVisible) Canvas.CompareOriginal = false;
        _focusedGuidedNote = note.Id;
        Document.SelectPage(note.PageId);
        _reviewOpenedInspector = true;
        SetInspectorDocked(true);
        ShowProperties();
        if (note.RegionId is { } id && Document.SelectedPage?.Regions.FirstOrDefault(r => r.Id == id) is { } region)
        {
            if (note.Step is WorkflowStep.Translate or WorkflowStep.Fit && region.TextId is { } textId)
            {
                Canvas.RegionMode = false;
                Document.SelectText(textId);
            }
            else { Canvas.RegionMode = true; Document.SelectRegion(id); }
            var bounds = new Avalonia.Rect(region.X, region.Y, region.Width, region.Height);
            Canvas.Reveal(bounds, zoomIn: true);
            ShowCanvasReviewCue(bounds);
        }
        Canvas.Focus();
        RefreshGuidedWorkflow();
    }

    private async Task MarkGuidedNoteReviewedAsync(WorkflowRun run, WorkflowNote note)
    {
        if (note.CleanStamp is not null) { Canvas.CompareOriginal = false; RefreshPaintControls(); }
        var visibleNotes = AvailableGuidedNotes(run).ToArray();
        var nextIndex = Array.IndexOf(visibleNotes, note) + 1;
        var selectedPage = Document.SelectedPageId;
        var selectedRegion = Document.SelectedRegionId;
        var selectedText = Document.SelectedTextId;
        for (var i = 0; i < run.Notes.Count; i++)
        {
            var item = run.Notes[i];
            if (item.Id == note.Id || (note.Step == WorkflowStep.Read && note.RegionId is not null &&
                item.Step == note.Step && item.PageId == note.PageId && item.RegionId == note.RegionId))
                run.Notes[i] = item with { Reviewed = true };
        }
        _focusedGuidedNote = null;
        await CheckpointAutomationAsync();
        if (_closed || run != CurrentGuidedRun || selectedPage != Document.SelectedPageId ||
            selectedRegion != Document.SelectedRegionId || selectedText != Document.SelectedTextId ||
            !HasFinishedNotes(run, IsProcessing)) return;
        var remaining = AvailableGuidedNotes(run).ToArray();
        var next = visibleNotes.Skip(nextIndex).FirstOrDefault(remaining.Contains) ?? remaining.LastOrDefault();
        if (next is not null) RevealGuidedNote(next);
    }

    private async Task ConfirmGuidedNoteAsync(bool useCandidate = false)
    {
        if (_automationRun is not { } run || ActiveGuidedNote(AvailableGuidedNotes(run)) is not { } note) return;
        CommitPendingEdits();
        if (note.Step == WorkflowStep.Read && note.RegionId is not null &&
            (useCandidate || string.IsNullOrWhiteSpace(Document.SelectedSource)))
        {
            if (note is not { Target: { } target, Candidate.Length: > 0 } ||
                !Document.TryApplyOcr(target with { DocumentId = Document.DocumentId }, note.Candidate)) return;
            TranslationStatus.Text = "ถอดข้อความแล้ว · กดแปลกรอบนี้เมื่อพร้อม";
        }
        if (note.Step == WorkflowStep.Read && note.RegionId is not null &&
            Document.SourceOfSelection is { TextId: null } source && !string.IsNullOrWhiteSpace(source.Source))
            run.QueueTranslationAfterSourceEdit(note.PageId);
        await MarkGuidedNoteReviewedAsync(run, note);
    }

    private async void GuidedUseSourceClicked(object? sender, RoutedEventArgs e) =>
        await GuidedCommandAsync(() => ConfirmGuidedNoteAsync(useCandidate: true));

    private async void GuidedSkipNoteClicked(object? sender, RoutedEventArgs e) => await GuidedCommandAsync(async () =>
    {
        if (_automationRun is not { } run || ActiveGuidedNote(AvailableGuidedNotes(run)) is not { } note) return;
        CommitPendingEdits();
        await MarkGuidedNoteReviewedAsync(run, note);
    });

    private void GuidedDeleteNoteRegionClicked(object? sender, RoutedEventArgs e)
    {
        if (_automationRun is not { } run || ActiveGuidedNote(AvailableGuidedNotes(run))?.RegionId is not { } id) return;
        CommitPendingEdits();
        Canvas.EndInteraction();
        Document.SelectRegion(id);
        Document.DeleteSelection();
    }
}
