using System.Collections.Immutable;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Moxzk.Desktop.Processing;
using Moxzk.Desktop.Settings;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private readonly List<GoogleApiProfile> _googleProfileDrafts = [];
    private readonly HashSet<Guid> _deletedKeyProfiles = [];
    private readonly Dictionary<Guid, string> _googleKeyDrafts = [];
    private readonly Dictionary<Guid, string[]> _googleModelLists = [];
    private Guid _draftGoogleProfileId;
    private bool _updatingGoogleProfilePicker;

    private Guid ActiveGoogleProfileId => _translationStore.EffectiveProfileId(_applicationPreferences.ActiveGoogleProfileId);
    private bool DraftUsesDevelopmentKey => _draftGoogleProfileId == GoogleApiProfile.Development.Id;
    private string? ReadActiveGoogleKey() => _translationStore.ReadKey(ActiveGoogleProfileId);
    private string? ReadRunGoogleKey(WorkflowRun run) => _translationStore.ReadKey(
        run.CredentialProfileId ?? _translationStore.EffectiveProfileId(run.Settings.ActiveGoogleProfileId));
    private string? ReadDraftGoogleKey() => !DraftUsesDevelopmentKey && !string.IsNullOrWhiteSpace(CloudKeyInput.Text)
        ? CloudKeyInput.Text.Trim() : _deletedKeyProfiles.Contains(_draftGoogleProfileId) ? null : _translationStore.ReadKey(_draftGoogleProfileId);

    private void RefreshActiveGoogleProfile()
    {
        var id = ActiveGoogleProfileId;
        var name = id == GoogleApiProfile.Development.Id ? GoogleApiProfile.Development.Name
            : _applicationPreferences.GoogleProfiles.Single(p => p.Id == id).Name;
        GoogleProfileLabel.Text = "API · " + name;
        ToolTip.SetTip(GoogleProfileButton, "โปรไฟล์ API · " + name);
        AutomationProperties.SetName(GoogleProfileButton, "เปิดการตั้งค่าโปรไฟล์ API " + name);
    }

    private void OpenGoogleProfileDraft()
    {
        _googleProfileDrafts.Clear();
        _googleProfileDrafts.AddRange(_applicationPreferences.GoogleProfiles);
        _googleKeyDrafts.Clear();
        _deletedKeyProfiles.Clear();
        _googleModelLists.Clear();
        _googleModelLists[ActiveGoogleProfileId] = _cloudModels;
        SelectGoogleProfileDraft(ActiveGoogleProfileId);
    }

    private void SelectGoogleProfileDraft(Guid id)
    {
        CloudKeyDeleteConfirmation.IsVisible = false;
        _draftGoogleProfileId = id;
        _updatingGoogleProfilePicker = true;
        try
        {
            var choices = _translationStore.UsesDevelopmentKey ? [.. _googleProfileDrafts, GoogleApiProfile.Development]
                : _googleProfileDrafts.ToArray();
            CloudProfileInput.ItemsSource = choices;
            CloudProfileInput.SelectedItem = choices.Single(p => p.Id == id);
        }
        finally { _updatingGoogleProfilePicker = false; }
        CloudProfileName.IsVisible = false;
        CloudProfileName.Text = "";
        CloudKeyInput.Text = _googleKeyDrafts.GetValueOrDefault(id, "");
        var selected = CloudModelInput.SelectedItem as string ?? _translationPreferences.Model;
        var models = _googleModelLists.GetValueOrDefault(id, []);
        CloudModelInput.ItemsSource = models.Concat(string.IsNullOrEmpty(selected) ? [] : new[] { selected })
            .Distinct(StringComparer.Ordinal).ToArray();
        CloudModelInput.SelectedItem = selected;
        _applicationSettingsWindow?.SetModels(models, selected);
        try { UpdateKeyState(); }
        catch (Exception ex) when (IsSettingsError(ex))
        {
            CloudKeyInput.PlaceholderText = "วาง Google API key";
            CloudKeyState.Text = "อ่าน API key ไม่สำเร็จ · ตรวจ Windows Credential Manager";
            DeleteCloudKeyButton.IsEnabled = false;
        }
    }

    private void CaptureGoogleProfileDraft()
    {
        if (DraftUsesDevelopmentKey) return;
        var index = _googleProfileDrafts.FindIndex(p => p.Id == _draftGoogleProfileId);
        if (CloudProfileName.IsVisible && index >= 0)
            _googleProfileDrafts[index] = _googleProfileDrafts[index] with { Name = CloudProfileName.Text?.Trim() ?? "" };
        if (string.IsNullOrWhiteSpace(CloudKeyInput.Text)) _googleKeyDrafts.Remove(_draftGoogleProfileId);
        else _googleKeyDrafts[_draftGoogleProfileId] = CloudKeyInput.Text;
    }

    private void GoogleProfileChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_updatingGoogleProfilePicker || _settingsCancellation is not null || _settingsSaving ||
            CloudProfileInput.SelectedItem is not GoogleApiProfile profile || profile.Id == _draftGoogleProfileId) return;
        CaptureGoogleProfileDraft();
        CloudSettingsStatus.Text = "";
        SelectGoogleProfileDraft(profile.Id);
    }

    private void AddGoogleProfileClicked(object? sender, RoutedEventArgs e)
    {
        if (!AddGoogleProfileButton.IsEnabled) return;
        CaptureGoogleProfileDraft();
        var number = _googleProfileDrafts.Count + 1;
        while (_googleProfileDrafts.Any(p => p.Name == $"โปรไฟล์ {number}")) number++;
        var profile = new GoogleApiProfile(Guid.NewGuid(), $"โปรไฟล์ {number}");
        _googleProfileDrafts.Add(profile);
        CloudSettingsStatus.Text = "";
        SelectGoogleProfileDraft(profile.Id);
        RenameGoogleProfileClicked(sender, e);
    }

    private void RenameGoogleProfileClicked(object? sender, RoutedEventArgs e)
    {
        if (!RenameGoogleProfileButton.IsEnabled) return;
        if (!CloudProfileName.IsVisible)
            CloudProfileName.Text = _googleProfileDrafts.Single(p => p.Id == _draftGoogleProfileId).Name;
        CloudProfileName.IsVisible = true;
        CloudProfileName.Focus();
        CloudProfileName.SelectAll();
    }

    private void GoogleProfileNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape) || !CloudProfileName.IsVisible) return;
        e.Handled = true;
        if (e.Key == Key.Enter)
        {
            var name = CloudProfileName.Text?.Trim();
            if (string.IsNullOrEmpty(name) || name.Any(char.IsControl) || _googleProfileDrafts.Any(p =>
                p.Id != _draftGoogleProfileId && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                CloudSettingsStatus.Text = "กรอกชื่อโปรไฟล์ที่ไม่ซ้ำกัน";
                return;
            }
            CaptureGoogleProfileDraft();
            SelectGoogleProfileDraft(_draftGoogleProfileId);
        }
        else CloudProfileName.IsVisible = false;
        CloudSettingsStatus.Text = "";
        CloudProfileInput.Focus();
    }

    private void DeleteGoogleProfileClicked(object? sender, RoutedEventArgs e)
    {
        if (!DeleteGoogleProfileButton.IsEnabled || IsProcessing || DraftUsesDevelopmentKey || _googleProfileDrafts.Count <= 1) return;
        var index = _googleProfileDrafts.FindIndex(p => p.Id == _draftGoogleProfileId);
        var removed = _googleProfileDrafts[index];
        _googleProfileDrafts.RemoveAt(index);
        _googleKeyDrafts.Remove(removed.Id);
        _googleModelLists.Remove(removed.Id);
        var saved = _applicationPreferences.GoogleProfiles.Any(p => p.Id == removed.Id);
        if (saved) _deletedKeyProfiles.Add(removed.Id);
        SelectGoogleProfileDraft(_googleProfileDrafts[Math.Min(index, _googleProfileDrafts.Count - 1)].Id);
        CloudSettingsStatus.Text = saved ? $"จะลบโปรไฟล์ “{removed.Name}” และคีย์เมื่อบันทึก" : "";
    }

    private AppPreferences ReadGoogleProfileDraft(AppPreferences settings)
    {
        CaptureGoogleProfileDraft();
        return settings with
        {
            GoogleProfiles = _googleProfileDrafts.ToImmutableArray(),
            ActiveGoogleProfileId = !DraftUsesDevelopmentKey ? _draftGoogleProfileId
                : _googleProfileDrafts.Any(p => p.Id == settings.ActiveGoogleProfileId) ? settings.ActiveGoogleProfileId
                : _googleProfileDrafts[0].Id
        };
    }
}
