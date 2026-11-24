using System.Collections.Immutable;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private CancellationTokenSource? _searchCancellation;
    private ProjectSnapshot? _searchSnapshot;
    private ImmutableArray<PageDocument> _searchedPages;
    private Guid _searchedDocument;
    private bool _searchReady, _refreshingSearch, _replacingText;

    private void SearchClicked(object? sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        SetInspectorDocked(true);
        HideStory();
        PropertiesPane.IsVisible = LayersPane.IsVisible = false;
        PropertiesTab.Classes.Set("active", false); LayersTab.Classes.Set("active", false);
        SearchPane.IsVisible = true; SearchTab.Classes.Set("active", true);
        StartSearch();
        SearchQuery.Focus(); SearchQuery.SelectAll();
    }

    private void SearchOptionsChanged(object? sender, RoutedEventArgs e)
    {
        if (!_searchReady || _replacingText) return;
        StartSearch();
    }

    private void RefreshSearchDocument()
    {
        if (!_searchReady) return;
        if (_searchedDocument == Document.DocumentId && _searchedPages == Document.Pages) return;
        if (_searchedDocument != Document.DocumentId)
        {
            SearchReplacement.Text = "";
            _searchSnapshot = null;
        }
        if (SearchPane.IsVisible) StartSearch();
        else
        {
            _searchCancellation?.Cancel(); _searchSnapshot = null;
            _searchedDocument = Document.DocumentId; _searchedPages = Document.Pages;
            _refreshingSearch = true; SearchResultsList.ItemsSource = null; _refreshingSearch = false;
        }
    }

    private void ResetSearch()
    {
        _searchCancellation?.Cancel(); _searchSnapshot = null;
        _searchReady = false;
        SearchQuery.Text = SearchReplacement.Text = "";
        SearchResultsList.ItemsSource = null;
        SearchStatus.Text = "ใส่คำค้นหา · ข้อความธรรมดา ไม่ใช้ regex";
        _searchReady = true;
    }

    private async void StartSearch()
    {
        _searchCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        var token = cancellation.Token;
        var snapshot = new ProjectSnapshot(Document.DocumentId, Document.Revision, Document.Pages) { Story = Document.Story };
        _searchedPages = snapshot.Pages; _searchedDocument = snapshot.DocumentId;
        _searchSnapshot = null; RefreshSearchActions();
        var query = SearchQuery.Text ?? "";
        var field = (SearchField)SearchFieldInput.SelectedIndex;
        var matchCase = SearchMatchCase.IsChecked == true;
        var selected = SearchResultsList.SelectedItem as TextMatch;
        _refreshingSearch = true; SearchResultsList.ItemsSource = null; _refreshingSearch = false;
        SearchStatus.Text = query.Length == 0 ? "ใส่คำค้นหา · ข้อความธรรมดา ไม่ใช้ regex" : "กำลังค้นหา…";
        try
        {
            if (query.Length == 0) return;
            await Task.Delay(180, token);
            var results = await Task.Run(() => TextSearch.Find(snapshot, query, field, matchCase, token), token);
            if (_closed || token.IsCancellationRequested || snapshot.DocumentId != Document.DocumentId || snapshot.Pages != Document.Pages) return;
            _searchSnapshot = snapshot;
            _refreshingSearch = true;
            SearchResultsList.ItemsSource = results.Matches;
            SearchResultsList.SelectedItem = results.Matches.FirstOrDefault(m => m.PageId == selected?.PageId && m.ObjectId == selected.ObjectId);
            _refreshingSearch = false;
            SearchStatus.Text = $"พบ {results.Occurrences} จุด ใน {results.Frames} กรอบ" +
                (results.Frames > TextSearch.DisplayLimit ? $" · แสดง {TextSearch.DisplayLimit} กรอบแรก · แทนที่ทั้งหมดรวมผลที่ไม่แสดง" : "");
            ReplaceAllButton.Tag = results.Frames;
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_searchCancellation, cancellation)) { _searchCancellation = null; RefreshSearchActions(); }
        }
    }

    private void RefreshSearchActions()
    {
        if (!_searchReady) return;
        var ready = !_replacingText && !_fileOperation && !_importing && !Canvas.IsEditingSelection &&
            _searchSnapshot is { } snapshot && snapshot.DocumentId == Document.DocumentId && snapshot.Pages == Document.Pages;
        ReplaceOneButton.IsEnabled = ready && SearchResultsList.SelectedItem is TextMatch;
        ReplaceAllButton.IsEnabled = ready && ReplaceAllButton.Tag is int count && count > 0;
        SearchPreviousButton.IsEnabled = SearchNextButton.IsEnabled = ready && SearchResultsList.ItemCount > 0;
        SearchQuery.IsEnabled = SearchFieldInput.IsEnabled = SearchMatchCase.IsEnabled = SearchReplacement.IsEnabled = !_replacingText;
    }

    private void SearchReplacementChanged(object? sender, TextChangedEventArgs e) => RefreshSearchActions();
    private void SearchResultSelected(object? sender, SelectionChangedEventArgs e)
    {
        RefreshSearchActions();
        if (_refreshingSearch || SearchResultsList.SelectedItem is not TextMatch match) return;
        if (_searchSnapshot?.DocumentId != Document.DocumentId || _searchSnapshot.Pages != Document.Pages) { StartSearch(); return; }
        CommitPendingEdits(); Document.SelectPage(match.PageId);
        Rect bounds;
        if (match.IsRegion && Document.SelectedPage?.Regions.FirstOrDefault(r => r.Id == match.ObjectId) is { } region)
        { Canvas.RegionMode = true; Document.SelectRegion(region.Id); bounds = new(region.X, region.Y, region.Width, region.Height); }
        else if (!match.IsRegion && Document.SelectedPage?.Texts.FirstOrDefault(t => t.Id == match.ObjectId) is { } text)
        { Canvas.RegionMode = false; Document.SelectText(text.Id); bounds = new(text.X, text.Y, text.Width, text.Height); }
        else { StartSearch(); return; }
        Canvas.Reveal(bounds);
    }

    private void SearchPreviousClicked(object? sender, RoutedEventArgs e) => MoveSearchResult(-1);
    private void SearchNextClicked(object? sender, RoutedEventArgs e) => MoveSearchResult(1);
    private void MoveSearchResult(int direction)
    {
        if (!SearchNextButton.IsEnabled || SearchResultsList.ItemCount == 0) return;
        var index = SearchResultsList.SelectedIndex;
        SearchResultsList.SelectedIndex = index < 0 ? (direction > 0 ? 0 : SearchResultsList.ItemCount - 1)
            : (index + direction + SearchResultsList.ItemCount) % SearchResultsList.ItemCount;
        SearchResultsList.ScrollIntoView(SearchResultsList.SelectedItem!);
    }

    private async void ReplaceOneClicked(object? sender, RoutedEventArgs e)
    { if (ReplaceOneButton.IsEnabled && SearchResultsList.SelectedItem is TextMatch match) await ReplaceSearchAsync(match); }
    private async void ReplaceAllClicked(object? sender, RoutedEventArgs e)
    { if (ReplaceAllButton.IsEnabled) await ReplaceSearchAsync(null); }

    private async Task ReplaceSearchAsync(TextMatch? only)
    {
        if (_replacingText || _searchSnapshot is not { } snapshot) return;
        CommitPendingEdits();
        var query = SearchQuery.Text ?? ""; var replacement = SearchReplacement.Text ?? "";
        var field = (SearchField)SearchFieldInput.SelectedIndex; var matchCase = SearchMatchCase.IsChecked == true;
        _replacingText = true; RefreshSearchActions();
        try
        {
            var plan = await Task.Run(() => TextSearch.PrepareReplacement(snapshot, query, replacement, field, matchCase, only));
            if (_closed || snapshot.DocumentId != Document.DocumentId) return;
            if (_fileOperation || _importing || Canvas.IsEditingSelection || !WorkspaceSurface.IsEffectivelyEnabled ||
                snapshot.Pages != Document.Pages)
                NotifyObsolete("ยังไม่ได้แทนที่ข้อความ / Replacement not applied", "งานเปลี่ยนระหว่างเตรียมแทนที่ ค้นหาแล้วลองใหม่");
            else if (plan.Frames == 0) Notify(Controls.ToastKind.Information, "ไม่มีข้อความที่ต้องเปลี่ยน / Nothing to replace");
            else if (Document.TryApplyTextReplacement(plan))
                Notify(Controls.ToastKind.Success, $"แทนที่ข้อความ {plan.Occurrences} จุดแล้ว / Text replaced",
                    $"ใน {plan.Frames} กรอบ · Ctrl+Z ย้อนทั้งชุด");
        }
        catch (InvalidOperationException)
        { if (!_closed) Notify(Controls.ToastKind.Error, "แทนที่ข้อความไม่สำเร็จ / Replacement failed", details: "ค้นหาข้อความและลองใหม่"); }
        finally
        {
            _replacingText = false;
            if (!_closed) { StartSearch(); RefreshSearchActions(); }
        }
    }
}
