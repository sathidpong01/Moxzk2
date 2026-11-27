using Avalonia.Controls;
using Avalonia.Interactivity;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Views;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private sealed record GuidedNoteEntry(Guid Id, string Label);
    private Guid? _focusedGuidedNote;
    private ListBox GuidedNotesList => (ListBox)((Flyout)GuidedOpenNotes.Flyout!).Content!;

    private IEnumerable<WorkflowNote> AvailableGuidedNotes(WorkflowRun run)
    {
        var pages = Document.Pages.ToDictionary(p => p.Id);
        return run.Notes.Where(n => !n.Reviewed && pages.TryGetValue(n.PageId, out var page) &&
            (n.RegionId is not { } regionId || page.Regions.Any(r => r.Id == regionId)));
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

    private void RefreshGuidedNotes(WorkflowRun? run, WorkflowNote[] notes, WorkflowNote? current, bool blocked)
    {
        var marks = run?.Notes.Where(n => !n.Reviewed && n.Step == WorkflowStep.Read && n.PageId == Document.SelectedPageId)
            .Select(n => n.RegionId).OfType<Guid>() ?? [];
        Canvas.SetReadingIssues(marks);
        GuidedOpenNotes.IsVisible = notes.Length > 0;
        GuidedOpenNotes.IsEnabled = !blocked;
        GuidedOpenNotes.Content = $"จุดที่ต้องตรวจ ({notes.Length})";
        var pageNumbers = Document.Pages.Select((page, i) => (page.Id, Number: i + 1)).ToDictionary(p => p.Id, p => p.Number);
        var entries = notes.Select(n => new GuidedNoteEntry(n.Id,
            $"หน้า {pageNumbers[n.PageId]} · {WorkflowWindow.Step(n.Step)} · {WorkflowWindow.DisplayMessage(n.Message)}")).ToArray();
        if (!GuidedNotesList.Items.OfType<GuidedNoteEntry>().SequenceEqual(entries)) GuidedNotesList.ItemsSource = entries;
        GuidedSkipNote.IsVisible = current is not null;
        GuidedSkipNote.Content = current is { Step: WorkflowStep.Read, RegionId: not null, Candidate.Length: 0 } ? "เก็บต้นฉบับ" : "ข้าม";
        GuidedDeleteNoteRegion.IsVisible = current?.RegionId is not null;
        GuidedSkipNote.IsEnabled = GuidedDeleteNoteRegion.IsEnabled = !blocked;
        GuidedUseSource.IsVisible = GuidedNoteCandidate.IsVisible = current is { Candidate.Length: > 0 };
        if (current is null) return;
        GuidedNoteCandidate.Text = current.Candidate;
        GuidedReviewHint.Text = WorkflowWindow.DisplayMessage(current.Message);
        GuidedUseSource.IsEnabled = !blocked && current.Target is { } target &&
            Document.IsCurrentOcrTarget(target with { DocumentId = Document.DocumentId });
        if (current.Step == WorkflowStep.Read && current.RegionId is not null)
            GuidedReviewPage.IsEnabled &= !string.IsNullOrWhiteSpace(Document.SelectedSource) || GuidedUseSource.IsEnabled;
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

    private void RevealGuidedNote(WorkflowNote note)
    {
        CommitPendingEdits();
        _focusedGuidedNote = note.Id;
        Document.SelectPage(note.PageId);
        if (note.RegionId is { } id && Document.SelectedPage!.Regions.FirstOrDefault(r => r.Id == id) is { } region)
        {
            if (note.Step is WorkflowStep.Translate or WorkflowStep.Fit && region.TextId is { } textId)
            {
                Canvas.RegionMode = false;
                Document.SelectText(textId);
            }
            else { Canvas.RegionMode = true; Document.SelectRegion(id); }
            Canvas.Reveal(new(region.X, region.Y, region.Width, region.Height), zoomIn: true);
        }
        ShowProperties();
        Canvas.Focus();
        RefreshGuidedWorkflow();
    }

    private async Task MarkGuidedNoteReviewedAsync(WorkflowRun run, WorkflowNote note)
    {
        for (var i = 0; i < run.Notes.Count; i++)
        {
            var item = run.Notes[i];
            if (item.Id == note.Id || (note.Step == WorkflowStep.Read && note.RegionId is not null &&
                item.Step == note.Step && item.PageId == note.PageId && item.RegionId == note.RegionId))
                run.Notes[i] = item with { Reviewed = true };
        }
        _focusedGuidedNote = null;
        await CheckpointAutomationAsync();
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
