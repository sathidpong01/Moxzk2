using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Moxzk.Desktop.Cleaning;
using Moxzk.Desktop.Controls;
using Moxzk.Desktop.Processing;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private void BuildAutomationCleanReview(WorkflowPayload payload)
    {
        var window = _automationWindow!; var version = _automationReviewVersion;
        var choice = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, ItemsSource = payload.Clean.Select((_, i) => $"กรอบ {i + 1} / Region {i + 1}").ToArray() };
        var include = new CheckBox { Content = "ใช้ patch ของกรอบนี้ / Include this patch" };
        var images = new Grid { ColumnDefinitions = new ColumnDefinitions("*,12,*"), Height = 320 };
        var mask = new CleanMaskCanvas { Focusable = true }; var preview = new Image { Stretch = Stretch.Uniform };
        images.Children.Add(mask); Grid.SetColumn(preview, 2); images.Children.Add(preview);
        if (_automationRun?.InWorkspace == true)
        {
            images.ColumnDefinitions = new("*"); images.RowDefinitions = new("220,220"); images.Height = 440;
            Grid.SetColumn(preview, 0); Grid.SetRow(preview, 1);
        }
        _automationReviewResources.Add(mask);
        Bitmap? previewBitmap = null; var changing = false;
        void SetPreview(WorkflowCleanDraft entry)
        {
            preview.Source = null;
            if (previewBitmap is not null) { _automationReviewResources.Remove(previewBitmap); previewBitmap.Dispose(); previewBitmap = null; }
            if (entry.PreviewHash.Length > 0)
            {
                previewBitmap = new Bitmap(new MemoryStream(_automationCache!.Read(entry.PreviewHash)));
                _automationReviewResources.Add(previewBitmap); preview.Source = previewBitmap;
            }
            else preview.Source = mask.Original;
        }
        void Select()
        {
            if (choice.SelectedIndex < 0 || _automationReviewPayload is not { } current) return;
            var entry = current.Clean[choice.SelectedIndex]; changing = true;
            mask.SetArea(new(entry.X, entry.Y, entry.Width, entry.Height, _automationCache!.Read(entry.ImageHash)));
            var bytes = _automationCache.Read(entry.MaskHash);
            if (bytes.Length != entry.Width * entry.Height) throw new InvalidDataException("ร่าง mask เสียหาย");
            mask.AddMask(bytes); include.IsChecked = entry.Included; changing = false; SetPreview(entry);
        }
        choice.SelectionChanged += (_, _) => Select();
        include.IsCheckedChanged += (_, _) =>
        {
            if (changing || choice.SelectedIndex < 0 || _automationReviewPayload is not { } current) return;
            var entries = current.Clean.ToArray(); entries[choice.SelectedIndex] = entries[choice.SelectedIndex] with { Included = include.IsChecked == true };
            ChangeAutomationDraft(current with { Clean = entries });
        };
        mask.MaskChanged += async () =>
        {
            if (changing || choice.SelectedIndex < 0 || _automationReviewPayload is not { } current) return;
            var index = choice.SelectedIndex; var revision = mask.Revision;
            var entries = current.Clean.ToArray(); entries[index] = entries[index] with { PatchHash = "", PreviewHash = "" };
            ChangeAutomationDraft(current with { Clean = entries }); SetPreview(entries[index]);
            try
            {
                var hash = await _automationCache!.PutAsync(mask.CaptureMask());
                if (version != _automationReviewVersion || mask.Revision != revision || _automationReviewPayload is not { } latest) return;
                entries = latest.Clean.ToArray(); entries[index] = entries[index] with { MaskHash = hash };
                ChangeAutomationDraft(latest with { Clean = entries });
                window.Hint("mask เปลี่ยนแล้ว · สร้างตัวอย่างใหม่ก่อนรับ / Generate a new preview after editing the mask.");
            }
            catch (IOException) { window.Hint("เก็บ mask ไม่สำเร็จ · งานในโปรเจกต์ยังอยู่"); }
        };
        var tools = new WrapPanel();
        var erase = new CheckBox { Content = "ลบ mask / Erase" }; erase.IsCheckedChanged += (_, _) => mask.Erase = erase.IsChecked == true;
        var brush = new NumericUpDown { Minimum = 1, Maximum = 256, Value = 24, Width = 100 };
        brush.ValueChanged += (_, _) => mask.BrushSize = (double)(brush.Value ?? 24);
        var clear = new Button { Content = "ล้าง mask / Clear" }; clear.Click += (_, _) => mask.ClearMask();
        tools.Children.Add(erase); tools.Children.Add(brush); tools.Children.Add(clear);
        var generate = new Button { Content = "สร้างตัวอย่าง / Preview", Classes = { "primary" } };
        var suggest = new Button { Content = "ช่วยสร้าง mask / Suggest" };
        var compare = new CheckBox { Content = "ดูภาพก่อน Clean / Original" };
        compare.IsCheckedChanged += (_, _) => { if (compare.IsChecked == true) preview.Source = mask.Original; else if (_automationReviewPayload is { } current && choice.SelectedIndex >= 0) SetPreview(current.Clean[choice.SelectedIndex]); };
        var actions = new WrapPanel();
        actions.Children.Add(suggest); actions.Children.Add(generate); actions.Children.Add(compare);
        async Task Process(bool suggestOnly)
        {
            if (_automationCancellation is not null || choice.SelectedIndex < 0 || _automationReviewPayload is not { } current || _automationReviewJob is not { } job) return;
            var index = choice.SelectedIndex; var entry = current.Clean[index]; var revision = mask.Revision;
            var area = new CleanArea(entry.X, entry.Y, entry.Width, entry.Height, _automationCache!.Read(entry.ImageHash));
            var capturedMask = mask.CaptureMask();
            using var cancellation = new CancellationTokenSource(); _automationCancellation = cancellation; _automationActive = job;
            void Changed() { if (Document.Pages.FirstOrDefault(p => p.Id == job.PageId) is not { } page || AutomationStamp(job.Step, page) != job.InputStamp) cancellation.Cancel(); }
            Document.Changed += Changed; RefreshTranslationState(); choice.IsEnabled = false; tools.IsEnabled = false; mask.IsEnabled = false; actions.IsEnabled = false;
            try
            {
                if (suggestOnly)
                {
                    var suggested = await CleanMaskSuggestion.CreateAsync(area, entry.Region, cancellation.Token);
                    if (!_closed && version == _automationReviewVersion && mask.Revision == revision) mask.AddMask(suggested);
                }
                else
                {
                    var result = await LocalClean.GenerateAsync(area, capturedMask, cancellation.Token);
                    cancellation.Token.ThrowIfCancellationRequested();
                    if (_closed || version != _automationReviewVersion || mask.Revision != revision) return;
                    var maskHash = await _automationCache.PutAsync(capturedMask, cancellation.Token);
                    var patchHash = await _automationCache.PutAsync(result.Patch.Image.ToArray(), cancellation.Token);
                    var previewHash = await _automationCache.PutAsync(result.Preview, cancellation.Token);
                    var latest = _automationReviewPayload!; var entries = latest.Clean.ToArray();
                    entries[index] = entries[index] with { MaskHash = maskHash, PatchHash = patchHash, PreviewHash = previewHash, PatchId = result.Patch.Id };
                    ChangeAutomationDraft(latest with { Clean = entries }); SetPreview(entries[index]);
                    window.Hint("ตัวอย่างพร้อม · ตรวจภาพแล้วรับผลหน้านี้ / Preview ready");
                }
                await FlushAutomationDraftAsync();
            }
            catch (OperationCanceledException) { window.Hint("หยุดแล้ว · งานเดิมยังอยู่ / Cancelled"); }
            catch (Exception ex) when (ex is CleanException || IsSettingsError(ex)) { window.Hint("สร้างตัวอย่างไม่สำเร็จ · ตรวจ mask และลองใหม่ / Preview failed"); }
            finally
            {
                Document.Changed -= Changed; _automationCancellation = null; _automationActive = null;
                choice.IsEnabled = tools.IsEnabled = mask.IsEnabled = actions.IsEnabled = true; RefreshTranslationState(); RefreshAutomation();
            }
        }
        generate.Click += async (_, _) => await Process(false); suggest.Click += async (_, _) => await Process(true);
        window.ReviewBody.Children.Add(choice); window.ReviewBody.Children.Add(include); window.ReviewBody.Children.Add(tools);
        window.ReviewBody.Children.Add(images); window.ReviewBody.Children.Add(actions); choice.SelectedIndex = payload.Clean.Length > 0 ? 0 : -1;
    }
}
