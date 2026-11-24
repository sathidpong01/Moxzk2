using Avalonia.Controls;
using Avalonia.Interactivity;
using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private sealed record GuidedNoteEntry(Guid Id, string Label) { public override string ToString() => Label; }
    private WorkflowNote? SelectedGuidedNote => _automationRun?.Notes.FirstOrDefault(n => n.Id == (GuidedNotePicker.SelectedItem as GuidedNoteEntry)?.Id);
    private bool HasFinishedNotes(WorkflowRun? run, bool busy) => !busy && run is { Ended: false } && run.Notes.Any(n => !n.Reviewed) &&
        run.Jobs.All(j => !j.WorkspaceReview && j.State is not (WorkflowJobState.Waiting or WorkflowJobState.Running or WorkflowJobState.Review));
    private void RefreshGuidedNotes(WorkflowRun? run, bool visible)
    {
        GuidedNotePicker.IsVisible = visible; GuidedNoteCandidate.IsVisible = GuidedUseSource.IsVisible = false;
        if (!visible || run is null) return;
        var entries = run.Notes.Where(n => !n.Reviewed).Select(n => new GuidedNoteEntry(n.Id,
            $"หน้า {Array.IndexOf(run.Pages, n.PageId) + 1} · {GuidedStep(n.Step).Split(" /")[0]} · {n.Message}")).ToArray();
        var selected = (GuidedNotePicker.SelectedItem as GuidedNoteEntry)?.Id;
        if (!GuidedNotePicker.Items.OfType<GuidedNoteEntry>().SequenceEqual(entries))
        { GuidedNotePicker.ItemsSource = entries; GuidedNotePicker.SelectedIndex = Math.Max(0, Array.FindIndex(entries, e => e.Id == selected)); }
        var note = SelectedGuidedNote;
        GuidedReviewHint.Text = note is null ? "" : $"ทำขั้นตอนที่เลือกครบแล้ว · เหลือให้ตรวจ {entries.Length} จุด · แก้บนภาพหรือด้านล่าง / Processing finished; review results here.\n{note.Message}";
        if (note is { Candidate.Length: > 0, Target: not null })
        {
            GuidedNoteCandidate.Text = note.Candidate; GuidedNoteCandidate.IsVisible = GuidedUseSource.IsVisible = true;
            GuidedUseSource.IsEnabled = Document.IsCurrentOcrTarget(note.Target with { DocumentId = Document.DocumentId });
        }
    }
    private void RevealGuidedNote()
    {
        if (SelectedGuidedNote is not { } note || !Document.Pages.Any(p => p.Id == note.PageId)) return;
        Document.SelectPage(note.PageId);
        if (note.RegionId is { } id && Document.SelectedPage!.Regions.Any(r => r.Id == id))
        {
            var region = Document.SelectedPage.Regions.First(r => r.Id == id);
            if (note.Step is WorkflowStep.Translate or WorkflowStep.Fit && region.TextId is { } textId) Document.SelectText(textId);
            else { Canvas.RegionMode = true; Document.SelectRegion(id); }
            Canvas.Reveal(new(region.X, region.Y, region.Width, region.Height));
        }
    }
    private void GuidedNoteChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_guidedSync || IsProcessing) return;
        RevealGuidedNote(); RefreshGuidedWorkflow();
    }
    private async Task MarkGuidedNoteReviewedAsync()
    {
        if (_automationRun is not { } run || SelectedGuidedNote is not { } note) return;
        CommitPendingEdits();
        var index = run.Notes.FindIndex(n => n.Id == note.Id); run.Notes[index] = note with { Reviewed = true };
        await CheckpointAutomationAsync(); RefreshGuidedWorkflow(); RevealGuidedNote();
    }
    private async void GuidedUseSourceClicked(object? sender, RoutedEventArgs e) => await GuidedCommandAsync(async () =>
    {
        if (SelectedGuidedNote is not { Target: { } target, Candidate.Length: > 0 } note) return;
        CommitPendingEdits();
        if (!Document.TryApplyOcr(target with { DocumentId = Document.DocumentId }, note.Candidate))
        { GuidedReviewHint.Text = "ต้นฉบับเปลี่ยนแล้ว · เก็บข้อความที่แก้ไว้ / Source changed; manual edits kept."; return; }
        await MarkGuidedNoteReviewedAsync(); TranslationStatus.Text = "ใช้ต้นฉบับใหม่แล้ว · เลือกแปลกรอบนี้เพื่อปรับคำแปล / Source updated; translate this region to update lettering.";
    });
}
