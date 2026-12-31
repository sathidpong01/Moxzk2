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
    private Guid? _searchedPage;
    private Guid? SearchPage => SearchScopeInput.SelectedIndex == 1 ? Document.SelectedPageId : null;
    private bool _searchReady, _refreshingSearch, _replacingText;
    private int _searchOffset;
    private sealed record SearchContinuation(TextMatch Match, int Row, int Offset);

    private void SearchClicked(object? sender, RoutedEventArgs e)
    {
        ChooseInspector("search");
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
        if (!_searchReady || _replacingText) return;
        if (_searchedDocument == Document.DocumentId && _searchedPages == Document.Pages && _searchedPage == SearchPage) return;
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
        SearchStatus.Text = "พิมพ์คำหรือข้อความที่ต้องการค้นหา";
        _searchReady = true;
        RefreshSearchHighlight();
    }

    private async void StartSearch(SearchContinuation? continuation = null)
    {
        _searchCancellation?.Cancel();
        using var cancellation = new CancellationTokenSource();
        _searchCancellation = cancellation;
        var token = cancellation.Token;
        var snapshot = new ProjectSnapshot(Document.DocumentId, Document.Revision, Document.Pages) { Story = Document.Story };
        var pageId = _searchedPage = SearchPage;
        _searchedPages = snapshot.Pages; _searchedDocument = snapshot.DocumentId;
        _searchSnapshot = null; RefreshSearchActions();
        var query = SearchQuery.Text ?? "";
        var field = (SearchField)SearchFieldInput.SelectedIndex;
        var matchCase = SearchMatchCase.IsChecked == true;
        var selected = SearchResultsList.SelectedItem as TextMatch;
        _refreshingSearch = true; SearchResultsList.ItemsSource = null; _refreshingSearch = false;
        RefreshSearchHighlight();
        SearchStatus.Text = query.Length == 0 ? "พิมพ์คำหรือข้อความที่ต้องการค้นหา" : "กำลังค้นหา…";
        try
        {
            if (query.Length == 0) return;
            await Task.Delay(180, token);
            var results = await Task.Run(() => TextSearch.Find(snapshot, query, field, matchCase, token, pageId), token);
            if (_closed || token.IsCancellationRequested || pageId != SearchPage || snapshot.DocumentId != Document.DocumentId || snapshot.Pages != Document.Pages) return;
            _searchSnapshot = snapshot;
            _refreshingSearch = true;
            SearchResultsList.ItemsSource = results.Matches;
            var prior = continuation?.Match ?? selected;
            var match = results.Matches.FirstOrDefault(m => m.PageId == prior?.PageId && m.ObjectId == prior.ObjectId && m.IsRegion == prior.IsRegion && m.Field == prior.Field);
            _searchOffset = match?.FirstOffset ?? 0;
            if (continuation is not null && !results.Matches.IsEmpty)
            {
                var offset = match is null ? -1 : TextSearch.NextOffset(snapshot.Pages.First(p => p.Id == match.PageId), match,
                    query, matchCase, continuation.Offset);
                if (offset >= 0) _searchOffset = offset;
                else
                {
                    var next = match is null ? continuation.Row : results.Matches.IndexOf(match) + 1;
                    match = results.Matches[next % results.Matches.Length];
                    _searchOffset = match.FirstOffset;
                }
            }
            SearchResultsList.SelectedItem = match;
            _refreshingSearch = false;
            RefreshSearchHighlight();
            if (continuation is not null && match is not null && SearchPane.IsVisible)
            {
                SearchResultsList.ScrollIntoView(match);
                RevealSearchMatch(match);
            }
            var unit = field == SearchField.Both ? "รายการ" : "กรอบ";
            SearchStatus.Text = $"พบ {results.Occurrences} จุด ใน {results.Frames} {unit}" +
                (results.Frames > TextSearch.DisplayLimit ? $" · แสดง {TextSearch.DisplayLimit} {unit}แรก · แทนที่ทั้งหมดรวมผลที่ไม่แสดง" : "");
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
        ReplaceOneButton.IsEnabled = ReplaceNextButton.IsEnabled = ready && SearchResultsList.SelectedItem is TextMatch;
        ReplaceAllButton.IsEnabled = ready && ReplaceAllButton.Tag is int count && count > 0;
        SearchPreviousButton.IsEnabled = SearchNextButton.IsEnabled = ready && SearchResultsList.ItemCount > 0;
        SearchScopeInput.IsEnabled = SearchQuery.IsEnabled = SearchFieldInput.IsEnabled = SearchMatchCase.IsEnabled = SearchReplacement.IsEnabled = !_replacingText;
    }

    private void SearchReplacementChanged(object? sender, TextChangedEventArgs e) => RefreshSearchActions();
    private void SearchResultSelected(object? sender, SelectionChangedEventArgs e)
    {
        RefreshSearchActions();
        if (_refreshingSearch) return;
        var match = SearchResultsList.SelectedItem as TextMatch;
        _searchOffset = match?.FirstOffset ?? 0;
        RefreshSearchHighlight();
        if (match is not null) RevealSearchMatch(match);
    }

    private void RefreshSearchHighlight()
    {
        var match = SearchResultsList.SelectedItem as TextMatch;
        SearchHint.Text = "เลือกผลเพื่อไปยังกรอบ · F3 ถัดไป · Shift+F3 ย้อนกลับ";
        if (match is not null && _searchSnapshot is { } snapshot && SearchQuery.Text is { Length: > 0 } query)
        {
            var page = snapshot.Pages.First(p => p.Id == match.PageId);
            var value = TextSearch.MatchValue(page, match);
            if (value is not null && _searchOffset + query.Length <= value.Length)
            {
                var start = Math.Max(0, _searchOffset - 16);
                var end = _searchOffset + query.Length;
                var before = value[start.._searchOffset];
                var after = value[end..Math.Min(end + 16, value.Length)];
                SearchHint.Text = $"{before}【{value[_searchOffset..end]}】{after}".Replace('\n', ' ').Replace('\r', ' ');
            }
        }
        Canvas.SetSearchHighlight(SearchPane.IsVisible ? SearchQuery.Text ?? "" : "", (SearchField)SearchFieldInput.SelectedIndex,
            SearchMatchCase.IsChecked == true, match?.ObjectId, _searchOffset, match?.Field);
    }

    private void RevealSearchMatch(TextMatch match)
    {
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
        var rows = SearchResultsList.Items;
        var query = SearchQuery.Text ?? "";
        if (query.Length == 0 || _searchSnapshot is not { } snapshot) return;
        var backwards = direction < 0;
        int Offset(TextMatch row, int start) => TextSearch.NextOffset(snapshot.Pages.First(p => p.Id == row.PageId),
            row, query, SearchMatchCase.IsChecked == true, start, backwards);

        var offset = index < 0 ? -1 : Offset((TextMatch)rows[index]!, backwards ? _searchOffset : _searchOffset + query.Length);
        if (offset < 0)
            index = index < 0 ? (backwards ? rows.Count - 1 : 0) : (index + direction + rows.Count) % rows.Count;
        var match = (TextMatch)rows[index]!;
        _searchOffset = offset >= 0 ? offset : backwards ? Offset(match, int.MaxValue) : match.FirstOffset;
        _refreshingSearch = true;
        SearchResultsList.SelectedIndex = index;
        _refreshingSearch = false;
        SearchResultsList.ScrollIntoView(match);
        RefreshSearchHighlight();
        RevealSearchMatch(match);
    }

    private async void ReplaceOneClicked(object? sender, RoutedEventArgs e)
    { if (ReplaceOneButton.IsEnabled && SearchResultsList.SelectedItem is TextMatch match) await ReplaceSearchAsync(match); }
    private async void ReplaceAllClicked(object? sender, RoutedEventArgs e)
    { if (ReplaceAllButton.IsEnabled) await ReplaceSearchAsync(null); }
    private async void ReplaceNextClicked(object? sender, RoutedEventArgs e)
    {
        if (ReplaceNextButton.IsEnabled && SearchResultsList.SelectedItem is TextMatch match)
            await ReplaceSearchAsync(match, _searchOffset);
    }

    private async Task ReplaceSearchAsync(TextMatch? only, int? singleOffset = null)
    {
        if (_replacingText || _searchSnapshot is not { } snapshot) return;
        CommitPendingEdits();
        var query = SearchQuery.Text ?? ""; var replacement = SearchReplacement.Text ?? "";
        var field = (SearchField)SearchFieldInput.SelectedIndex; var matchCase = SearchMatchCase.IsChecked == true;
        var pageId = _searchedPage;
        var row = SearchResultsList.SelectedIndex;
        SearchContinuation? continuation = null;
        _replacingText = true; RefreshSearchActions();
        try
        {
            var plan = await Task.Run(() => TextSearch.PrepareReplacement(snapshot, query, replacement, field, matchCase, only, singleOffset: singleOffset, pageId: pageId));
            if (_closed || snapshot.DocumentId != Document.DocumentId) return;
            if (_fileOperation || _importing || Canvas.IsEditingSelection || !WorkspaceSurface.IsEffectivelyEnabled ||
                snapshot.Pages != Document.Pages || pageId != SearchPage)
                NotifyObsolete(Controls.ToastActivity.Replace, "ยังไม่ได้แทนที่ข้อความ", "งานเปลี่ยนระหว่างเตรียมแทนที่ ค้นหาแล้วลองใหม่");
            else if (plan.Frames == 0)
            {
                if (only is not null && singleOffset is { } unchanged && replacement.Equals(query, TextSearch.Comparison(matchCase)))
                    continuation = new(only, row, unchanged + query.Length);
                else Notify(Controls.ToastActivity.Replace, Controls.ToastKind.Information, "ไม่มีข้อความที่ต้องเปลี่ยน");
            }
            else if (Document.TryApplyTextReplacement(plan))
            {
                if (only is not null && singleOffset is { } offset) continuation = new(only, row, offset + replacement.Length);
                Notify(Controls.ToastActivity.Replace, Controls.ToastKind.Success, $"แทนที่ข้อความ {plan.Occurrences} จุดแล้ว",
                    $"ใน {plan.Frames} กรอบ · Ctrl+Z ย้อนทั้งชุด");
            }
        }
        catch (InvalidOperationException)
        { if (!_closed) Notify(Controls.ToastActivity.Replace, Controls.ToastKind.Error, "แทนที่ข้อความไม่สำเร็จ", details: "ค้นหาข้อความและลองใหม่"); }
        finally
        {
            _replacingText = false;
            if (!_closed) { StartSearch(continuation); RefreshSearchActions(); }
        }
    }
}
