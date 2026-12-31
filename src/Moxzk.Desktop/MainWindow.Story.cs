using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop;

public sealed record MemoryPageEntry(Guid PageId, string Label);

public sealed partial class MainWindow
{
    private Guid _memoryDocument;
    private Guid? _memoryViewedPage;
    private bool _followMemory = true;
    private void StoryClicked(object? sender, RoutedEventArgs e)
    {
        ChooseInspector("story");
        _followMemory = true;
        CommitPendingEdits();
        SetInspectorDocked(true);
        PropertiesPane.IsVisible = LayersPane.IsVisible = SearchPane.IsVisible = false;
        PropertiesTab.Classes.Set("active", false); LayersTab.Classes.Set("active", false); SearchTab.Classes.Set("active", false);
        StoryPane.IsVisible = true; StoryTab.Classes.Set("active", true);
        Dispatcher.UIThread.Post(() =>
        {
            if (!_closed && StoryPane.IsVisible && StoryPane.IsEffectivelyEnabled) AccumulateContext.Focus();
        }, DispatcherPriority.Input);
    }

    private void HideStory()
    {
        StoryPane.IsVisible = false;
        StoryTab.Classes.Set("active", false);
    }

    private void StoryTextChanged(object? sender, TextChangingEventArgs e)
    {
        if (_refreshing) return;
        var story = Document.Story with { Notes = StoryNotes.Text ?? "", Glossary = StoryGlossary.Text ?? "" };
        if (story == Document.Story) return;
        Document.BeginEdit();
        Document.UpdateStory(story);
    }

    private void RefreshStory()
    {
        RefreshBible();
        if (StoryNotes.Text != Document.Story.Notes) StoryNotes.Text = Document.Story.Notes;
        if (StoryGlossary.Text != Document.Story.Glossary) StoryGlossary.Text = Document.Story.Glossary;
        if (AccumulateContext.IsChecked != Document.Story.Accumulate) AccumulateContext.IsChecked = Document.Story.Accumulate;
        var selected = (MemoryPagePicker.SelectedItem as MemoryPageEntry)?.PageId;
        if (_memoryDocument != Document.DocumentId || _memoryViewedPage != Document.SelectedPageId)
        { _followMemory = true; _memoryDocument = Document.DocumentId; _memoryViewedPage = Document.SelectedPageId; }
        var nextEntries = Document.Pages.Where(p => Document.Story.Memories.Any(m => m.PageId == p.Id))
            .Select(p => new MemoryPageEntry(p.Id, $"{Document.Pages.IndexOf(p) + 1}. {p.Name}")).ToArray();
        if (MemoryPagePicker.ItemsSource is not MemoryPageEntry[] existing || !existing.SequenceEqual(nextEntries))
            MemoryPagePicker.ItemsSource = nextEntries;
        MemoryPagePicker.IsEnabled = nextEntries.Length > 0;
        var currentIndex = Document.SelectedPage is { } page ? Document.Pages.IndexOf(page) : Document.Pages.Length;
        var current = nextEntries.LastOrDefault(entry => Document.Pages.IndexOf(Document.Pages.First(p => p.Id == entry.PageId)) <= currentIndex);
        var desired = _followMemory ? current : nextEntries.FirstOrDefault(p => p.PageId == selected) ?? current;
        if (!Equals(MemoryPagePicker.SelectedItem, desired)) MemoryPagePicker.SelectedItem = desired;
        RefreshMemoryPreview();
    }

    private void AccumulationChanged(object? sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        var enabled = AccumulateContext.IsChecked == true;
        CommitPendingEdits(); CancelTranslation();
        Document.UpdateStory(Document.Story with { Accumulate = enabled });
    }

    private void MemorySelected(object? sender, SelectionChangedEventArgs e)
    { if (!_refreshing) { _followMemory = false; RefreshMemoryPreview(); } }

    private void RefreshMemoryPreview()
    {
        var memory = Document.Story.Memories.FirstOrDefault(m => m.PageId == (MemoryPagePicker.SelectedItem as MemoryPageEntry)?.PageId);
        RemoveMemoryButton.IsEnabled = memory is not null;
        string preview;
        if (memory is null)
        {
            var available = Document.SelectedPage is { } selected
                ? PageTranslation.Reference(Document.Pages, Document.Story with { Accumulate = true }, selected.Id, _translationPreferences.Language).NeighboringDialogue : "";
            preview = available.Length > 0
                ? (Document.Story.Accumulate ? "ต้นฉบับก่อนหน้า\n\n" : "ต้นฉบับก่อนหน้า · ปิดใช้งาน\n\n") + available
                : "ยังไม่มีบริบทสะสม";
        }
        else
        {
            var reference = PageTranslation.Reference(Document.Pages, Document.Story with { Accumulate = true }, memory.PageId, _translationPreferences.Language);
            var compatible = memory.SourceStamp == PageTranslation.DialogueStamp(Document.Pages.First(p => p.Id == memory.PageId)) &&
                memory.OwnerStamp == reference.OwnerStamp && memory.PrefixStamp == reference.PrefixStamp;
            preview = (compatible ? "" : "สรุปนี้ใช้กับข้อมูลเดิม\n\n") + PageTranslation.Summaries([reference.Summary, $"หน้า {Document.Pages.IndexOf(Document.Pages.First(p => p.Id == memory.PageId)) + 1} · {Document.Pages.First(p => p.Id == memory.PageId).Name}\n{memory.Summary}"]) +
                (memory.Terms.IsEmpty ? "" : "\n\n" + string.Join('\n', memory.Terms.Select(t => $"{t.Source} → {t.Translation}")));
        }
        if (AutomaticMemoryText.Text != preview) AutomaticMemoryText.Text = preview;
    }

    private void RemoveMemoryClicked(object? sender, RoutedEventArgs e)
    {
        if (MemoryPagePicker.SelectedItem is not MemoryPageEntry selected) return;
        CommitPendingEdits(); CancelTranslation();
        Document.UpdateStory(Document.Story with { Memories = [.. Document.Story.Memories.Where(m => m.PageId != selected.PageId)] });
    }

}
