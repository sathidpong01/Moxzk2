using System.Collections.Immutable;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.LogicalTree;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Editing;
using Moxzk.Desktop.Imaging;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Translation;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private WorkflowJob? _automationReviewJob;
    private WorkflowPayload? _automationReviewPayload;
    private readonly List<IDisposable> _automationReviewResources = [];
    private void ClearAutomationReview()
    {
        if (_automationWindow is { } window)
        {
            foreach (var image in window.ReviewBody.GetLogicalDescendants().OfType<Image>()) image.Source = null;
            window.ReviewBody.Children.Clear();
        }
        foreach (var resource in _automationReviewResources) resource.Dispose();
        _automationReviewResources.Clear();
    }
    private readonly DispatcherTimer _automationDraftTimer = new() { Interval = TimeSpan.FromMilliseconds(300) };
    private bool _automationDraftDirty, _automationDraftTimerWired;
    private Task _automationDraftWrite = Task.CompletedTask;
    private int _automationReviewVersion;

    private void ChangeAutomationDraft(WorkflowPayload payload)
    {
        _automationReviewPayload = payload; _automationDraftDirty = true;
        if (!_automationDraftTimerWired)
        {
            _automationDraftTimerWired = true;
            _automationDraftTimer.Tick += async (_, _) => { _automationDraftTimer.Stop(); await FlushAutomationDraftAsync(); };
            Closed += (_, _) => _automationDraftTimer.Stop();
        }
        _automationDraftTimer.Stop(); _automationDraftTimer.Start();
    }
    private async Task FlushAutomationDraftAsync()
    {
        await _automationDraftWrite;
        if (!_automationDraftDirty || _automationReviewJob is not { } job || _automationReviewPayload is not { } payload) return;
        _automationDraftTimer.Stop(); _automationDraftDirty = false;
        async Task Save()
        {
            try { await SaveAutomationDraftAsync(job, payload); await CheckpointAutomationAsync(); }
            catch (Exception ex) when (IsSettingsError(ex)) { _automationWindow?.Hint("เก็บร่างไม่สำเร็จ · รับผลหรือบันทึกงานก่อนปิด"); _automationDraftDirty = true; }
        }
        _automationDraftWrite = Save(); await _automationDraftWrite;
    }
    private async Task ShowAutomationReviewAsync(int index)
    {
        if (_automationRun is not { } run || _automationWindow is not { } window || index < 0 || index >= run.Jobs.Count) return;
        await FlushAutomationDraftAsync();
        var job = run.Jobs[index]; _automationReviewJob = job; _automationReviewPayload = null; _automationReviewVersion++;
        ClearAutomationReview();
        window.Hint($"{Views.WorkflowWindow.Step(job.Step)} · {Views.WorkflowWindow.State(job.State)}\n{Views.WorkflowWindow.DisplayMessage(job.Error)}");
        window.ReviewBody.IsEnabled = job.State == WorkflowJobState.Review && _automationCancellation is null;
        window.SetReviewAvailable(window.ReviewBody.IsEnabled && !run.Ended);
        window.SetCoverageAvailable(job.State == WorkflowJobState.Applied && _automationCancellation is null && !run.Ended);
        if (job.DraftHash.Length == 0) return;
        try
        {
            var payload = LoadAutomationDraft(job); _automationReviewPayload = payload;
            var page = Document.Pages.FirstOrDefault(p => p.Id == job.PageId);
            if (page is null) { window.Hint("หน้าต้นทางถูกลบแล้ว"); return; }
            switch (job.Step)
            {
                case WorkflowStep.Detect: BuildAutomationDetectionReview(page, payload); break;
                case WorkflowStep.Read: BuildAutomationReadingReview(payload); break;
                case WorkflowStep.Translate: BuildAutomationTranslationReview(payload); break;
                case WorkflowStep.Clean: BuildAutomationCleanReview(payload); break;
                default:
                    foreach (var text in payload.FitTargets.Where(t => payload.BalloonLayouts.ContainsKey(t.Id)))
                    {
                        var proposed = payload.BalloonLayouts[text.Id].Apply(text);
                        window.ReviewBody.Children.Add(new TextBlock
                        {
                            Text = $"จัดไทยตามบอลลูน · {text.FontSize:0.##} → {proposed.FontSize:0.##} px\n{ThaiLineBreaking.ForLayout(proposed)}",
                            TextWrapping = TextWrapping.Wrap
                        });
                    }
                    foreach (var text in payload.FitTargets.Where(t => payload.FontSizes.ContainsKey(t.Id)))
                        window.ReviewBody.Children.Add(new TextBlock { Text = $"{text.Text}\n{text.FontSize:0.##} → {payload.FontSizes[text.Id]:0.##} px", TextWrapping = TextWrapping.Wrap });
                    break;
            }
            BuildAutomationCoverageReview(page, payload);
        }
        catch (Exception ex) when (IsSettingsError(ex) || ex is ArgumentException)
        { window.Hint("ร่างเสียหายหรือไม่ครบ · งานในโปรเจกต์ยังอยู่"); }
    }
    private void BuildAutomationDetectionReview(PageDocument page, WorkflowPayload payload)
    {
        var window = _automationWindow!;
        var preview = new DetectionPreview { Height = 330, Focusable = true }; preview.SetPage(page); _automationReviewResources.Add(preview);
        var list = new ListBox { MaxHeight = 130, ItemsSource = payload.Boxes.Select((b, i) => $"{i + 1} · {b.Width:0} × {b.Height:0} px").ToArray(), SelectedIndex = payload.Boxes.Length > 0 ? 0 : -1 };
        var include = new CheckBox { Content = "รวมกรอบที่เลือก" };
        var changing = false;
        void Refresh()
        {
            var current = _automationReviewPayload!; changing = true;
            preview.SetCandidates(current.Boxes.Select((b, i) => (b, current.Included.ElementAtOrDefault(i))).ToArray(), list.SelectedIndex);
            include.IsChecked = list.SelectedIndex >= 0 && current.Included.ElementAtOrDefault(list.SelectedIndex); changing = false;
        }
        preview.CandidateClicked += index =>
        {
            var current = _automationReviewPayload!; var included = current.Included.ToArray(); included[index] = !included[index];
            ChangeAutomationDraft(current with { Included = included }); list.SelectedIndex = index; Refresh();
        };
        list.SelectionChanged += (_, _) => Refresh();
        include.IsCheckedChanged += (_, _) =>
        {
            if (changing || list.SelectedIndex < 0) return;
            var current = _automationReviewPayload!; var included = current.Included.ToArray(); included[list.SelectedIndex] = include.IsChecked == true;
            ChangeAutomationDraft(current with { Included = included }); Refresh();
        };
        var order = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8 };
        foreach (var direction in new[] { -1, 1 })
        {
            var button = new Button { Content = direction < 0 ? "↑ อ่านก่อน" : "↓ อ่านถัดไป" };
            button.Click += (_, _) =>
            {
                var i = list.SelectedIndex; var j = i + direction; var current = _automationReviewPayload!;
                if (i < 0 || j < 0 || j >= current.Boxes.Length) return;
                var boxes = current.Boxes.ToArray(); var regions = current.Regions.ToArray(); var includes = current.Included.ToArray();
                (boxes[i], boxes[j]) = (boxes[j], boxes[i]); (regions[i], regions[j]) = (regions[j], regions[i]); (includes[i], includes[j]) = (includes[j], includes[i]);
                ChangeAutomationDraft(current with { Boxes = boxes, Regions = regions, Included = includes }); list.SelectedIndex = j; Refresh();
            };
            order.Children.Add(button);
        }
        window.ReviewBody.Children.Add(preview); window.ReviewBody.Children.Add(list); window.ReviewBody.Children.Add(include); window.ReviewBody.Children.Add(order);
        window.ReviewBody.Children.Add(new TextBlock { Text = "รับกรอบแล้วกลับหน้าทำงานเพื่อเพิ่ม/ลบ/ปรับขนาด ก่อนกดต่อขั้น", TextWrapping = TextWrapping.Wrap });
        Refresh();
    }
    private void BuildAutomationReadingReview(WorkflowPayload payload)
    {
        var window = _automationWindow!;
        var list = new ComboBox { Name = "WorkflowReadingRegionPicker", HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            ItemsSource = payload.Readings.Select((r, i) => $"{i + 1} · {Views.WorkflowWindow.ReadingStatus(r.Status)} · {Views.WorkflowWindow.ReadingLanguage(r.Language)}" +
                (r.Columns is null ? "" : r.Columns.Retry ? " · มีผลอ่านซ้ำ" : " · ตรวจคอลัมน์")).ToArray() };
        var source = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var preview = new Image { Height = 170, Stretch = Stretch.Uniform };
        Bitmap? readingBitmap = null;
        var editor = new TextBox { Name = "WorkflowReadText", AcceptsReturn = true, MinHeight = 110, MaxLength = 20000, TextWrapping = TextWrapping.Wrap };
        var actions = new WrapPanel();
        var accept = new Button { Content = "ใช้ข้อความนี้" }; var skip = new Button { Content = "ข้ามกรอบนี้" };
        accept.Margin = skip.Margin = new Avalonia.Thickness(0, 0, 6, 6);
        var columns = new Button { Name = "WorkflowColumnsButton", IsVisible = false, Margin = accept.Margin };
        actions.Children.Add(columns); actions.Children.Add(accept); actions.Children.Add(skip);
        bool Current(WorkflowReadDraft row) => Document.IsCurrentOcrTarget(row.Target with { DocumentId = Document.DocumentId });
        var changing = false;
        columns.Click += (_, _) =>
        {
            if (list.SelectedIndex < 0 || _automationReviewPayload is not { } current) return;
            var row = current.Readings[list.SelectedIndex];
            if (row.Columns is { } choice && Current(row))
            {
                SwitchColumnDraft(editor, choice.Original, choice.Alternative);
                SaveText();
            }
        };
        void Select()
        {
            var i = list.SelectedIndex; if (i < 0 || _automationReviewPayload is not { } current) return;
            var item = current.Readings[i]; changing = true; editor.Text = item.Text;
            if (_automationRun?.InWorkspace == true && Document.SelectedPageId == item.Target.PageId &&
                Document.SelectedPage!.Regions.Any(r => r.Id == item.Target.RegionId)) Document.SelectRegion(item.Target.RegionId);
            source.Text = "ต้นฉบับที่จับไว้ · " + item.Target.Source;
            editor.IsReadOnly = item.Applied || item.Skipped;
            RefreshColumnChoice(columns, editor, item.Columns?.Original, item.Columns?.Alternative, Current(item), item.Columns?.Retry == true);
            accept.IsEnabled = skip.IsEnabled = !item.Applied && !item.Skipped;
            if (item.PreviewHash.Length > 0)
            {
                if (readingBitmap is not null) { preview.Source = null; _automationReviewResources.Remove(readingBitmap); readingBitmap.Dispose(); }
                using var stream = new MemoryStream(_automationCache!.Read(item.PreviewHash));
                var bitmap = new Bitmap(stream);
                readingBitmap = bitmap;
                _automationReviewResources.Add(bitmap); preview.Source = bitmap;
            }
            changing = false;
        }
        void SaveText()
        {
            if (changing || list.SelectedIndex < 0 || _automationReviewPayload is not { } current) return;
            var rows = current.Readings.ToArray(); var i = list.SelectedIndex;
            var choice = rows[i].Columns;
            RefreshColumnChoice(columns, editor, choice?.Original, choice?.Alternative, Current(rows[i]), choice?.Retry == true);
            if (rows[i].Text == (editor.Text ?? "")) return;
            rows[i] = rows[i] with { Text = editor.Text ?? "", Status = string.IsNullOrWhiteSpace(editor.Text) ? "empty" : "readable", Edited = true };
            ChangeAutomationDraft(current with { Readings = rows });
        }
        editor.TextChanged += (_, _) => SaveText();
        list.SelectionChanged += (_, _) => Select();
        accept.Click += async (_, _) =>
        {
            if (_automationReviewPayload is not { } current || list.SelectedIndex < 0) return;
            var rows = current.Readings.ToArray(); var i = list.SelectedIndex; var row = rows[i];
            _applyingAutomation = true;
            try { if (!Document.TryApplyOcr(row.Target with { DocumentId = Document.DocumentId }, row.Text)) { window.Hint("ต้นฉบับเปลี่ยน · เก็บงานที่แก้ไว้"); return; } }
            finally { _applyingAutomation = false; }
            rows[i] = row with { Applied = true }; ChangeAutomationDraft(current with { Readings = rows });
            await FlushAutomationDraftAsync(); Select();
        };
        skip.Click += async (_, _) =>
        {
            if (_automationReviewPayload is not { } current || list.SelectedIndex < 0) return;
            var rows = current.Readings.ToArray(); rows[list.SelectedIndex] = rows[list.SelectedIndex] with { Skipped = true };
            ChangeAutomationDraft(current with { Readings = rows }); await FlushAutomationDraftAsync(); Select();
        };
        window.ReviewBody.Children.Add(list); window.ReviewBody.Children.Add(source); window.ReviewBody.Children.Add(preview); window.ReviewBody.Children.Add(editor); window.ReviewBody.Children.Add(actions);
        list.SelectedIndex = payload.Readings.Length > 0 ? 0 : -1;
    }
    private void BuildAutomationTranslationReview(WorkflowPayload payload)
    {
        if (payload.Translation is not { } reply || payload.TranslationTarget is not { } target) return;
        foreach (var output in reply.Translations)
        {
            var frame = target.Frames.First(f => f.Id == output.Id);
            _automationWindow!.ReviewBody.Children.Add(new TextBlock { Text = frame.Source, TextWrapping = TextWrapping.Wrap });
            var editor = new TextBox { Text = output.Text, AcceptsReturn = true, MinHeight = 70, MaxLength = 40000, TextWrapping = TextWrapping.Wrap };
            var version = _automationReviewVersion;
            editor.PropertyChanged += (_, change) =>
            {
                if (change.Property != TextBox.TextProperty || version != _automationReviewVersion ||
                    _automationReviewPayload?.Translation is not { } current) return;
                var translations = current.Translations.Select(t => t.Id == output.Id && t.Text != (editor.Text ?? "")
                    ? t with { Text = editor.Text ?? "", Speech = null } : t).ToImmutableArray();
                ChangeAutomationDraft(_automationReviewPayload with { TranslationEdited = true, Translation = current with { Translations = translations } });
            };
            _automationWindow.ReviewBody.Children.Add(editor);
        }
    }
    private async Task AcceptAutomationReviewAsync()
    {
        if (_automationCancellation is not null || _automationRun is not { } run || _automationWindow is not { } window) return;
        await FlushAutomationDraftAsync();
        var index = window.SelectedJobIndex;
        if (index < 0 || index >= run.Jobs.Count || run.Jobs[index].State != WorkflowJobState.Review) return;
        var job = run.Jobs[index]; var payload = LoadAutomationDraft(job);
        if (!ReferenceEquals(_automationReviewPayload, payload)) return;
        if (payload is { TranslationEdited: true, Translation: { } reply, Reference: { } reference } &&
            job.Step == WorkflowStep.Translate && Document.Pages.FirstOrDefault(p => p.Id == job.PageId) is { } page)
        {
            var geometry = PageTranslation.GeometryStamp(page);
            if (payload.LetteringAppearances.Values.Any(a => a.GeometryStamp is { } stamp && stamp != geometry))
            { window.Hint("กรอบเปลี่ยนแล้ว · สร้างร่างใหม่ก่อนยืนยัน"); return; }
            var styles = await AutomaticLettering.PrepareAsync(page, reply.Translations, default, run.Settings.DefaultFontFamily,
                McpLettering.ProtectedWords(reference, reply.Memory), autoSize: run.Recipe.Fit == StepPolicy.Automatic, context: Document.DialogueContext);
            if (_closed || _automationRun != run || _automationWindow != window || window.SelectedJobIndex != index ||
                job.State != WorkflowJobState.Review || !ReferenceEquals(_automationReviewPayload, payload) ||
                !ReferenceEquals(page, Document.Pages.FirstOrDefault(p => p.Id == job.PageId))) return;
            payload = payload with { LetteringAppearances = styles };
        }
        if (ApplyAutomationDraft(job, payload))
        {
            await CheckpointAutomationAsync();
            if (_closed || _automationRun != run || _automationWindow != window) return;
            RefreshAutomation();
            if (run.Complete || HasFinishedNotes(run, false)) NotifyWorkflowResult(run, false);
            if (window.SelectedJobIndex == index) await ShowAutomationReviewAsync(index);
        }
        else { window.Hint(job.Error); RefreshAutomation(); }
    }
}
