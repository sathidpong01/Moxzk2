using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop;

internal sealed record EditHistoryRow(int Position, string Title, Geometry Icon, string Page, string Section, bool IsCurrent, bool IsRedo)
{
    public bool HasSection => Section.Length > 0;
    public string AccessibleName => string.Join(" · ", new[] { Title, Page, IsCurrent ? "ปัจจุบัน" : IsRedo ? "ทำซ้ำได้" : "" }
        .Where(part => part.Length > 0));
}

public sealed partial class MainWindow
{
    private EditHistoryView? _openEditHistory;

    private void EditHistoryClicked(object? sender, RoutedEventArgs e)
    {
        if (EditHistoryPopup.IsOpen) { CloseEditHistory(restoreFocus: true); return; }
        CommitPendingEdits();
        var view = Document.CaptureEditHistory();
        UpdateEditHistoryButton();
        if (view.NewestFirst.IsEmpty) return;

        var count = view.NewestFirst.Length;
        var rows = new EditHistoryRow[count + 1];
        for (var i = 0; i < count; i++)
        {
            var item = view.NewestFirst[i];
            var position = count - i;
            var section = i == 0 && position > view.Position ? "ทำซ้ำได้" : position == view.Position - 1 ? "ทำแล้ว" : "";
            var (title, iconKey) = DescribeEditHistory(item.Action);
            rows[i] = new(position, title, (Geometry)this.FindResource(iconKey)!,
                item.PageNumber > 0 ? $"หน้า {item.PageNumber}" : "", section, position == view.Position, position > view.Position);
        }
        var startingIcon = _projectPath is null ? "IconNew" : "IconOpen";
        rows[^1] = new(0, _projectPath is null ? "เริ่มต้นโปรเจกต์" : "ตอนเปิดโปรเจกต์",
            (Geometry)this.FindResource(startingIcon)!, "", "", view.Position == 0, false);
        _openEditHistory = view;
        EditHistoryList.ItemsSource = rows;
        EditHistoryList.SelectedIndex = count - view.Position;
        EditHistoryPopup.IsOpen = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (_openEditHistory != view || !EditHistoryPopup.IsOpen) return;
            EditHistoryList.ScrollIntoView(EditHistoryList.SelectedItem!);
            EditHistoryList.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void UpdateEditHistoryButton()
    {
        EditHistoryButton.IsEnabled = Document.CanUndo || Document.CanRedo;
        if (_openEditHistory is { } view && (Document.DocumentId != view.DocumentId || Document.Revision != view.Revision))
            CloseEditHistory(restoreFocus: EditHistoryList.IsKeyboardFocusWithin);
    }

    private void EditHistoryPopupClosed(object? sender, EventArgs e)
    {
        _openEditHistory = null;
        EditHistoryList.ItemsSource = null;
    }

    private void CloseEditHistory(bool restoreFocus)
    {
        EditHistoryPopup.IsOpen = false;
        if (restoreFocus) EditHistoryButton.Focus();
    }

    private void EditHistoryRowTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { DataContext: EditHistoryRow row }) return;
        GoToEditHistoryRow(row);
        e.Handled = true;
    }

    private void EditHistoryKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) CloseEditHistory(restoreFocus: true);
        else if (e.Key == Key.Enter && EditHistoryList.SelectedItem is EditHistoryRow row) GoToEditHistoryRow(row);
        else if (e.Key is Key.Up or Key.Down)
        {
            var step = e.Key == Key.Up ? -1 : 1;
            EditHistoryList.SelectedIndex = Math.Clamp(EditHistoryList.SelectedIndex + step, 0, EditHistoryList.ItemCount - 1);
            EditHistoryList.ScrollIntoView(EditHistoryList.SelectedItem!);
        }
        else return;
        e.Handled = true;
    }

    private void GoToEditHistoryRow(EditHistoryRow row)
    {
        if (_openEditHistory is not { } view) return;
        CloseEditHistory(restoreFocus: true);
        Document.TryNavigateEditHistory(view, row.Position);
    }

    internal static (string Title, string IconKey) DescribeEditHistory(EditAction action) => action.Kind switch
    {
        EditKind.Import => ($"นำเข้าภาพ {action.Count} หน้า", "IconImport"),
        EditKind.Insert => ($"แทรกภาพ {action.Count} หน้า", "IconInsertPage"),
        EditKind.MovePage => (action.Count > 1 ? $"ย้าย {action.Count} หน้า" : "ย้ายหน้า", "IconMovePage"),
        EditKind.RemovePage => (action.Count > 1 ? $"นำออก {action.Count} หน้า" : "ลบหน้า", "IconRemovePage"),
        EditKind.ReplaceArtwork => ("เปลี่ยนภาพต้นฉบับ", "IconRefresh"),
        EditKind.AddRegion => ("เพิ่มกรอบต้นฉบับ", "IconAddRegion"),
        EditKind.EditRegion => ("ปรับกรอบต้นฉบับ", "IconFit"),
        EditKind.RemoveRegion => ("ลบกรอบต้นฉบับ", "IconRemoveRegion"),
        EditKind.Detect => ("ใช้ผลตรวจกรอบ", "IconDetect"),
        EditKind.AddText => ("เพิ่มกรอบข้อความ", "IconAddText"),
        EditKind.AssistantLettering => ($"ผู้ช่วยปรับข้อความ {action.Count} จุด", "IconAssistantLettering"),
        EditKind.EditText => ("แก้ข้อความ", "IconEditText"),
        EditKind.EditSource => ("แก้ต้นฉบับ", "IconEditSource"),
        EditKind.MoveText => ("ย้ายกรอบข้อความ", "IconMove"),
        EditKind.ResizeText => ("ปรับขนาดกรอบข้อความ", "IconResize"),
        EditKind.RemoveText => ("ลบกรอบข้อความ", "IconDelete"),
        EditKind.ArrangeText => ("จัดลำดับชั้นข้อความ", "IconLayers"),
        EditKind.Typography => ("ปรับรูปแบบตัวอักษร", "IconText"),
        EditKind.FontSize => ("ปรับขนาดตัวอักษร", "IconFontSize"),
        EditKind.LineSpacing => ("ปรับระยะบรรทัด", "IconSpacing"),
        EditKind.OutlineWidth => ("ปรับความหนาขอบ", "IconOutline"),
        EditKind.TextColor => ("เปลี่ยนสีตัวอักษร", "IconTextColor"),
        EditKind.OutlineColor => ("เปลี่ยนสีขอบตัวอักษร", "IconOutlineColor"),
        EditKind.ApplyTypography => (action.PageId is null ? "ใช้รูปแบบทั้งโปรเจกต์" : "ใช้รูปแบบทั้งหน้า", "IconCopyStyle"),
        EditKind.Fit => ("ปรับข้อความให้พอดี", "IconTextFit"),
        EditKind.ReplaceText => ($"แทนที่ข้อความ {action.Count} กรอบ", "IconSearch"),
        EditKind.Read => ("รับผลอ่าน", "IconOcr"),
        EditKind.RotateText => ("หมุนข้อความ", "IconRotateText"),
        EditKind.KeepTranslation => ("ใช้คำแปลเดิม", "IconKeepTranslation"),
        EditKind.Translate => ("ใช้คำแปล", "IconTranslate"),
        EditKind.Clean => ("ใช้ผลลบข้อความ", "IconClean"),
        EditKind.Paint => ("ระบายแก้ภาพ", "IconPaintBrush"),
        EditKind.RestoreClean => ("คืนภาพจาก Clean", "IconRestoreClean"),
        EditKind.ErasePaint => ("ลบรอยแปรง", "IconErasePaint"),
        EditKind.Story => ("แก้บริบทเรื่อง", "IconStory"),
        EditKind.Workflow => ("ปรับขั้นตอนงาน", "IconProperties"),
        EditKind.GroupedEdit => ("แก้ไขหลายรายการ", "IconReport"),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };
}
