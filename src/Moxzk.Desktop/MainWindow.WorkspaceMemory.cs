using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.Interactivity;
using Moxzk.Desktop.Persistence;
using Moxzk.Desktop.Controls;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private sealed record Reading(string Key, Guid Page, double Scale, double X, double Y);
    private sealed record Placement(int X, int Y, double Width, double Height);
    private sealed class WorkspaceMemory
    {
        public bool Pages { get; set; } = true;
        public bool Inspector { get; set; } = true;
        public string Tab { get; set; } = "properties";
        public double LeftWidth { get; set; } = 200;
        public double RightWidth { get; set; } = 360;
        public bool Maximized { get; set; }
        public Placement? Normal { get; set; }
        public bool Typography { get; set; } = true;
        public bool Paint { get; set; } = true;
        public bool BrushOnRight { get; set; }
        public int Category { get; set; }
        public List<Reading> Projects { get; set; } = [];
        public List<string> RecentProjects { get; set; } = [];
    }

    private WorkspaceMemory _workspace = new();
    private string? _workspaceFile;
    private readonly DispatcherTimer _workspaceDelay = new() { Interval = TimeSpan.FromMilliseconds(450) };
    private readonly object _workspaceLock = new();
    private byte[]? _pendingWorkspaceBytes;
    private bool _workspaceWriterActive;
    private bool _workspaceClosing;
    private bool _workspaceFlushReady;
    private Task _workspaceWrite = Task.CompletedTask;

    private void InitializeWorkspaceMemory(string? file)
    {
        if (file is not null)
        {
            _workspaceFile = Path.GetFullPath(file);
            try
            {
                if (File.Exists(_workspaceFile))
                    _workspace = JsonSerializer.Deserialize<WorkspaceMemory>(File.ReadAllBytes(_workspaceFile)) ?? new();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                System.Diagnostics.Trace.WriteLine(ex.Message);
            }
            _workspace.Projects ??= [];
            _workspace.Projects.RemoveAll(item => item is null);
            _workspace.RecentProjects = (_workspace.RecentProjects ?? [])
                .Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) && ProjectFile.IsSupportedExtension(path))
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(12).ToList();
            RestorePlacement();
            _workspaceDelay.Tick += (_, _) => SaveWorkspace();
            Opened += (_, _) => TrackPlacement();
            PositionChanged += (_, _) => TrackPlacement();
            SizeChanged += (_, _) => TrackPlacement();
            PropertyChanged += (_, change) =>
            {
                if (change.Property == WindowStateProperty) TrackPlacement();
            };
            PagesPanel.SizeChanged += (_, _) => ScheduleWorkspaceSave();
            InspectorPanel.SizeChanged += (_, _) => ScheduleWorkspaceSave();
            Canvas.ViewportChanged += ScheduleWorkspaceSave;
            Document.Changed += ScheduleWorkspaceSave;
            Closed += (_, _) => _workspaceDelay.Stop();
        }
        EmptyRecentButton.IsVisible = _workspace.RecentProjects.Count > 0;
        foreach (var button in new[] { OpenProjectButton, EmptyRecentButton })
        {
            var menu = new ContextMenu { Items = { new MenuItem { Header = "โปรเจกต์ล่าสุด", IsEnabled = false } } };
            if (button == EmptyRecentButton) menu.Placement = PlacementMode.Bottom;
            menu.Opened += (_, _) => FillRecentProjects(menu);
            button.ContextMenu = menu;
        }
        WorkspaceColumns.ColumnDefinitions[0].Width = new GridLength(Math.Clamp(_workspace.LeftWidth, 160, 300));
        WorkspaceColumns.ColumnDefinitions[4].Width = new GridLength(Math.Clamp(_workspace.RightWidth, 348, 480));
        if (!_workspace.Pages) SetPagesDocked(false);
        if (!_workspace.Inspector) SetInspectorDocked(false);
        TypographySection.IsChecked = _workspace.Typography;
        PaintSection.IsChecked = _workspace.Paint;
        PositionBrushPanel();
        RefreshSections();
        RestoreInspectorTab();
    }

    private (bool Pages, bool Inspector)? _beforeFocus;

    private void FocusModeClicked(object? sender, RoutedEventArgs e)
    {
        if (Canvas.GestureActive || !WorkspaceSurface.IsEffectivelyEnabled || ClosePrompt.IsVisible) return;
        CommitPendingEdits();
        if (_beforeFocus is not null) ExitFocusMode();
        else
        {
            ClosePagePreview(false);
            _beforeFocus = (PagesDockToggle.IsChecked == true, InspectorPanel.IsVisible);
            if (_beforeFocus.Value.Pages) SetPagesDocked(false);
            SetInspectorDocked(false);
            InspectorDockToggle.IsVisible = false;
            CommandRail.IsVisible = false;
            WorkspaceSurface.ColumnDefinitions[0].Width = new GridLength(0);
            ExitFocusButton.IsVisible = true;
            RefreshGuidedWorkflow();
        }
        if (EmptyCanvas.IsVisible) EmptyImportButton.Focus();
        else Canvas.Focus();
    }

    private void ExitFocusMode()
    {
        if (_beforeFocus is not { } before) return;
        _beforeFocus = null;
        if (before.Pages) SetPagesDocked(true);
        if (before.Inspector) SetInspectorDocked(true);
        CommandRail.IsVisible = true;
        WorkspaceSurface.ColumnDefinitions[0].Width = new GridLength(44);
        InspectorDockToggle.IsVisible = true;
        ExitFocusButton.IsVisible = false;
        GuidedToolbarSurface.IsVisible = true;
    }

    private void SectionClicked(object? sender, RoutedEventArgs e)
    {
        CommitPendingEdits();
        _workspace.Typography = TypographySection.IsChecked == true;
        _workspace.Paint = PaintSection.IsChecked == true;
        RefreshSections();
        ScheduleWorkspaceSave();
    }

    private void RefreshSections()
    {
        TypographyControls.IsVisible = _workspace.Typography;
        PaintControls.IsVisible = _workspace.Paint;
        WorkspaceMotion.SetChevron(TypographyChevron, _workspace.Typography);
        WorkspaceMotion.SetChevron(PaintChevron, _workspace.Paint);
    }

    private void RestorePlacement()
    {
        if (_workspace.Normal is { } normal &&
            (Screens.ScreenFromPoint(new PixelPoint(normal.X, normal.Y)) ?? Screens.Primary) is { } screen)
        {
            var area = screen.WorkingArea;
            var scale = screen.Scaling;
            Width = Math.Clamp(normal.Width, MinWidth, Math.Max(MinWidth, area.Width / scale));
            Height = Math.Clamp(normal.Height, MinHeight, Math.Max(MinHeight, area.Height / scale));
            WindowStartupLocation = WindowStartupLocation.Manual;
            Position = new PixelPoint(Math.Clamp(normal.X, area.X, Math.Max(area.X, area.Right - (int)(Width * scale))),
                Math.Clamp(normal.Y, area.Y, Math.Max(area.Y, area.Bottom - (int)(Height * scale))));
        }
        if (_workspace.Maximized) WindowState = WindowState.Maximized;
    }

    private void TrackPlacement()
    {
        if (!IsVisible || WindowState == WindowState.Minimized) return;
        _workspace.Maximized = WindowState == WindowState.Maximized;
        if (WindowState == WindowState.Normal && ClientSize.Width >= MinWidth && ClientSize.Height >= MinHeight)
            _workspace.Normal = new(Position.X, Position.Y, ClientSize.Width, ClientSize.Height);
        ScheduleWorkspaceSave();
    }

    private bool _reviewOpenedInspector;
    private Guid? _editingInInspector;

    private void ShowInspectorForEdit()
    {
        _editingInInspector = Document.SelectedTextId ?? Document.SelectedRegionId;
        SetInspectorDocked(true);
        ShowProperties();
    }

    private void RestoreAfterEdit()
    {
        if (_editingInInspector is not { } id || id == Document.SelectedTextId ||
            id == Document.SelectedRegionId || _reviewOpenedInspector || Canvas.GestureActive) return;
        _editingInInspector = null;
        RestorePreferredInspector();
    }

    private void RestorePreferredInspector()
    {
        if (_beforeFocus is null) SetInspectorDocked(_workspace.Inspector);
        RestoreInspectorTab();
    }

    private void ChooseInspector(string tab)
    {
        _editingInInspector = null;
        _reviewOpenedInspector = false;
        _workspace.Tab = tab;
        _workspace.Inspector = true;
        ScheduleWorkspaceSave();
    }

    private void RestoreInspectorTab()
    {
        var tab = _workspace.Tab;
        if (tab is not ("layers" or "search" or "story")) tab = "properties";
        foreach (var (id, pane, button) in new (string, Control, Button)[]
        {
            ("properties", PropertiesPane, PropertiesTab), ("layers", LayersPane, LayersTab),
            ("search", SearchPane, SearchTab), ("story", StoryPane, StoryTab)
        })
        {
            pane.IsVisible = tab == id;
            button.Classes.Set("active", tab == id);
        }
    }

    private static string ReadingKey(string path) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(path).ToUpperInvariant())));

    private void RememberRecentProject(string path)
    {
        if (_workspaceFile is null) return;
        var recent = _workspace.RecentProjects;
        recent.RemoveAll(item => string.Equals(item, path, StringComparison.OrdinalIgnoreCase));
        recent.Insert(0, path);
        if (recent.Count > 12) recent.RemoveRange(12, recent.Count - 12);
        EmptyRecentButton.IsVisible = true;
        ScheduleWorkspaceSave();
    }

    private void RecentProjectsClicked(object? sender, RoutedEventArgs e) =>
        EmptyRecentButton.ContextMenu!.Open(EmptyRecentButton);

    private async void FillRecentProjects(ContextMenu menu)
    {
        var paths = _workspace.RecentProjects.ToArray();
        var heading = new MenuItem { Header = "โปรเจกต์ล่าสุด", IsEnabled = false };
        menu.Items.Clear();
        menu.Items.Add(heading);
        var available = await Task.Run(() => paths.Where(File.Exists).ToArray());
        if (_closed || !menu.Items.Contains(heading) || !paths.SequenceEqual(_workspace.RecentProjects)) return;
        foreach (var path in available)
        {
            var item = new MenuItem { Header = Path.GetFileName(path), Tag = path };
            ToolTip.SetTip(item, path);
            item.Click += async (_, _) => await OpenLocalProjectAsync(path);
            menu.Items.Add(item);
        }
        if (available.Length == 0) menu.Items.Add(new MenuItem { Header = "ไม่มีโปรเจกต์ที่เปิดได้", IsEnabled = false });
        if (paths.Length == 0) return;
        menu.Items.Add(new Separator());
        var clear = new MenuItem { Header = "ล้างประวัติโปรเจกต์ล่าสุด" };
        clear.Click += async (_, _) =>
        {
            _workspace.RecentProjects.Clear();
            EmptyRecentButton.IsVisible = false;
            await SaveWorkspace();
        };
        menu.Items.Add(clear);
    }

    private void RememberReading()
    {
        if (_workspaceFile is null || _projectPath is null || Document.SelectedPageId is not { } page ||
            Canvas.Bounds.Width <= 0 || Canvas.Bounds.Height <= 0) return;
        var key = ReadingKey(_projectPath);
        var center = Canvas.ScreenToPage(new Rect(Canvas.Bounds.Size).Center);
        var items = _workspace.Projects;
        items.RemoveAll(item => item.Key == key);
        items.Insert(0, new(key, page, Canvas.FollowsPageSize ? 0 : Canvas.Scale, center.X, center.Y));
        if (items.Count > 100) items.RemoveRange(100, items.Count - 100);
    }

    private void RestoreReading()
    {
        if (_workspaceFile is null || _projectPath is null) return;
        var key = ReadingKey(_projectPath);
        if (_workspace.Projects.FirstOrDefault(item => item.Key == key) is not { } reading ||
            !Document.Pages.Any(page => page.Id == reading.Page)) return;
        Document.SelectPage(reading.Page);
        if (reading.Scale > 0) Canvas.RestoreReadingPosition(reading.Scale, new Point(reading.X, reading.Y));
    }

    private void ScheduleWorkspaceSave()
    {
        if (_workspaceFile is null || _closed || _workspaceClosing || _workspaceFlushReady) return;
        _workspaceDelay.Stop();
        _workspaceDelay.Start();
    }

    private void OnWorkspaceClosing(object? sender, WindowClosingEventArgs e)
    {
        if (e.Cancel || _workspaceFile is not { } file || _workspaceFlushReady) return;
        if (e.CloseReason == WindowCloseReason.OSShutdown)
        {
            _ = SaveWorkspace();
            return;
        }
        e.Cancel = true;
        if (_workspaceClosing) return;
        _workspaceClosing = true;
        _workspaceDelay.Stop();
        var write = EnqueueWorkspaceWrite(file, CaptureWorkspaceBytes());
        _ = CompleteWorkspaceCloseAsync(write);
    }

    private async Task CompleteWorkspaceCloseAsync(Task write)
    {
        try
        {
            await write;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine(ex.Message);
        }
        finally
        {
            _workspaceClosing = false;
            _workspaceFlushReady = true;
            if (!_closed) Close();
            _workspaceFlushReady = false;
        }
    }

    private byte[] CaptureWorkspaceBytes()
    {
        RememberReading();
        if (PagesDockToggle.IsChecked == true && PagesPanel.Bounds.Width >= 160)
            _workspace.LeftWidth = PagesPanel.Bounds.Width;
        if (InspectorPanel.IsVisible && InspectorPanel.Bounds.Width >= 348)
            _workspace.RightWidth = InspectorPanel.Bounds.Width;
        return JsonSerializer.SerializeToUtf8Bytes(_workspace);
    }

    private Task SaveWorkspace()
    {
        _workspaceDelay.Stop();
        if (_workspaceFile is not { } file) return Task.CompletedTask;
        return EnqueueWorkspaceWrite(file, CaptureWorkspaceBytes());
    }

    private Task EnqueueWorkspaceWrite(string file, byte[] bytes)
    {
        lock (_workspaceLock)
        {
            _pendingWorkspaceBytes = bytes;
            if (!_workspaceWriterActive)
            {
                _workspaceWriterActive = true;
                _workspaceWrite = Task.Run(() => DrainWorkspaceWritesAsync(file));
            }
            return _workspaceWrite;
        }
    }

    private async Task DrainWorkspaceWritesAsync(string file)
    {
        while (true)
        {
            byte[]? bytes;
            lock (_workspaceLock)
            {
                bytes = _pendingWorkspaceBytes;
                _pendingWorkspaceBytes = null;
                if (bytes is null)
                {
                    _workspaceWriterActive = false;
                    return;
                }
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                await AtomicFile.WriteAsync(file, (stream, token) => stream.WriteAsync(bytes, token).AsTask(), default);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.WriteLine(ex.Message);
            }
        }
    }
}
