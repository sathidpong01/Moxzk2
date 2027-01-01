using Avalonia.Controls;
using Moxzk.Desktop.Settings;
using Moxzk.Desktop.Ocr;

namespace Moxzk.Desktop.Views;

public sealed partial class SettingsWindow
{
    internal event Action<StorageItem>? RemoveStorageRequested;
    private readonly Dictionary<StorageItem, (Button Button, TextBlock Size, string Question)> _storageRows = [];
    private Dictionary<StorageItem, long?> _sizes = [];
    private StorageItem? _pendingRemoval;
    private int _measurement;

    private void InitializeStorage()
    {
        _storageRows.Add(StorageItem.Detector, (DeleteDetector, DetectorSize, "ลบโมเดลตรวจกรอบทันทีหรือไม่? ต้องดาวน์โหลดใหม่ก่อนใช้งาน"));
        _storageRows.Add(StorageItem.Clean, (DeleteClean, CleanSize, "ลบโมเดล LaMa ทันทีหรือไม่? ต้องดาวน์โหลดใหม่ก่อนใช้งาน"));
        _storageRows.Add(StorageItem.AutoOcr, (DeleteAutoOcr, AutoOcrSize, "ลบโมเดล Auto OCR ที่ดาวน์โหลดไว้ทันทีหรือไม่? ต้องดาวน์โหลดใหม่ก่อนใช้งาน"));
        _storageRows.Add(StorageItem.Gpu, (DeleteGpu, GpuSize, "ถอนชุด GPU ทันทีและกลับไปใช้ CPU หรือไม่?"));
        _storageRows.Add(StorageItem.Workflows, (ClearWorkflowCache, WorkflowSize,
            "ล้างแคชงานที่ยังไม่บันทึกและเก่ากว่า 7 วันทันทีหรือไม่? เก็บงานที่เปิดอยู่ งานรอบันทึก และสำเนากู้คืนไว้"));
        foreach (var (item, row) in _storageRows)
        {
            row.Button.IsEnabled = false;
            row.Button.Click += (_, _) =>
            {
                if (!row.Button.IsEffectivelyEnabled || _pendingRemoval is not null) return;
                _pendingRemoval = item;
                StorageQuestion.Text = row.Question;
                SettingsBody.IsEnabled = SettingsFooter.IsVisible = false;
                StorageConfirmation.IsVisible = true;
                CancelStorage.Focus();
            };
        }
        CancelStorage.Click += (_, _) => CancelStorageConfirmation();
        ConfirmStorage.Click += (_, _) =>
        {
            if (_pendingRemoval is not { } item || !_storageRows[item].Button.IsEnabled) return;
            CancelStorageConfirmation();
            RemoveStorageRequested?.Invoke(item);
        };
    }

    internal bool CancelStorageConfirmation()
    {
        if (_pendingRemoval is not { } item) return false;
        _pendingRemoval = null;
        StorageConfirmation.IsVisible = false;
        SettingsBody.IsEnabled = SettingsFooter.IsVisible = true;
        _storageRows[item].Button.Focus();
        return true;
    }

    internal async Task RefreshStorageAsync(string directory)
    {
        int version = ++_measurement;
        _sizes.Clear();
        UpdateStorageButtons();
        foreach (var row in _storageRows.Values) row.Size.Text = "กำลังคำนวณ…";
        var (sizes, ocrFiles) = await Task.Run(() => new LocalStorage(directory).Measure());
        if (_destroy || version != _measurement) return;
        _sizes = sizes;
        DetectorStatus.Text = sizes[StorageItem.Detector] > 0 ? "พร้อม" : "ยังไม่ติดตั้ง";
        var cleanModelSize = sizes[StorageItem.Clean] ?? 0;
        var hasBothClean = cleanModelSize >= Moxzk.Desktop.Cleaning.LocalClean.ModelSize + Moxzk.Desktop.Cleaning.TextSegmenter.ModelSize ||
            (File.Exists(Moxzk.Desktop.Cleaning.LocalClean.ModelPath) && File.Exists(Moxzk.Desktop.Cleaning.TextSegmenter.ModelPath));
        CleanModelStatus.Text = cleanModelSize <= 0 ? "ยังไม่ติดตั้ง" : hasBothClean ? "พร้อม" : "พร้อมบางส่วน · เตรียมเพิ่มได้";
        var ocrReady = ocrFiles == AutoOcrModels.Assets.Length;
        AutoOcrStatus.Text = ocrReady ? "พร้อม · เลือกภาษาให้อัตโนมัติ" : $"พร้อม {ocrFiles}/{AutoOcrModels.Assets.Length} ไฟล์";
        InstallAutoOcr.Content = ocrReady ? "ตรวจไฟล์ตัวอ่าน" : "เตรียมตัวอ่าน";
        foreach (var (item, row) in _storageRows)
            row.Size.Text = sizes[item] switch
            {
                null => "อ่านขนาดไม่ได้",
                >= 1_000_000_000 => $"{sizes[item] / 1e9:N2} GB",
                > 0 and < 100_000 => "< 0.1 MB",
                _ => $"{sizes[item] / 1e6:N1} MB"
            };
        UpdateStorageButtons();
    }

    internal void SetProcessing(bool processing)
    {
        if (_processing != processing) SetBusy(_busy, processing);
    }

    private void UpdateStorageButtons()
    {
        foreach (var (item, row) in _storageRows)
            row.Button.IsEnabled = !_busy && !_processing && (item == StorageItem.Workflows || !_gpuChecking) &&
                _sizes.GetValueOrDefault(item) > 0;
        if (_pendingRemoval is { } pending && !_storageRows[pending].Button.IsEnabled)
            CancelStorageConfirmation();
    }
}
