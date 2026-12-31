using Avalonia.Controls;
using Avalonia.Interactivity;
using Moxzk.Desktop.Editing;

namespace Moxzk.Desktop;

public sealed partial class MainWindow
{
    private StoryBible? _displayedBible;
    private Guid _bibleDocument;
    private bool _loadingCharacter;

    private void RefreshBible()
    {
        var bible = Document.Story.EffectiveBible;
        var reset = _bibleDocument != Document.DocumentId;
        if (!reset && bible == _displayedBible) return;
        var previous = _displayedBible;
        _bibleDocument = Document.DocumentId;
        _displayedBible = bible;
        if (BibleSetting.Text != bible.SettingAndArcs) BibleSetting.Text = bible.SettingAndArcs;
        BibleClear.IsEnabled = !bible.IsEmpty;
        if (reset || previous?.Characters != bible.Characters)
        {
            var index = reset ? 0 : Math.Max(0, BibleCharacters.SelectedIndex);
            BibleCharacters.ItemsSource = bible.Characters.Select(c => c.Name).ToArray();
            BibleCharacters.SelectedIndex = Math.Min(index, bible.Characters.Length - 1);
            BibleCharacters.IsEnabled = !bible.Characters.IsEmpty;
            ShowCharacter();
        }
        if (reset || previous?.Glossary != bible.Glossary)
        {
            var index = reset ? 0 : Math.Max(0, BibleTerms.SelectedIndex);
            BibleTerms.ItemsSource = bible.Glossary.Select(t => $"{t.Source} → {t.Translation}").ToArray();
            BibleTerms.SelectedIndex = Math.Min(index, bible.Glossary.Length - 1);
            BibleTerms.IsEnabled = BiblePromoteTerm.IsEnabled = BibleDeleteTerm.IsEnabled = !bible.Glossary.IsEmpty;
            BibleTermError.IsVisible = false;
        }
        BibleBudget.Text = $"ฉาก {bible.SettingAndArcs.Length:N0} / 1,600 · รวม {bible.TotalLength:N0} / 4,000 ตัวอักษร";
        var available = StoryBible.MaxTotalCharacters - bible.TotalLength + bible.SettingAndArcs.Length;
        BibleSetting.IsReadOnly = available == 0;
        BibleSetting.MaxLength = Math.Clamp(available, 1, StoryBible.MaxSettingAndArcsLength);
    }

    private void BibleSettingChanged(object? sender, TextChangingEventArgs e)
    {
        if (_refreshing) return;
        var bible = Document.Story.EffectiveBible with { SettingAndArcs = BibleSetting.Text ?? "" };
        if (bible.TotalLength > StoryBible.MaxTotalCharacters || bible.SettingAndArcs.Length > StoryBible.MaxSettingAndArcsLength)
        {
            BibleSetting.Text = Document.Story.EffectiveBible.SettingAndArcs;
            return;
        }
        Document.BeginEdit();
        Document.UpdateStory(Document.Story with { Bible = StoryBible.Normalize(bible) });
    }

    private void BibleCharacterSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (!_refreshing) ShowCharacter();
    }

    private void ShowCharacter()
    {
        var bible = Document.Story.EffectiveBible;
        var profile = bible.Characters.ElementAtOrDefault(BibleCharacters.SelectedIndex);
        _loadingCharacter = true;
        try
        {
            BibleName.Text = profile?.Name ?? "";
            BibleAliases.Text = profile is null ? "" : string.Join('\n', profile.Aliases);
            BibleGender.Text = profile?.Gender ?? "";
            BibleSelfPronoun.Text = profile?.SelfPronoun ?? "";
            BibleAddressRules.Text = profile?.AddressRules ?? "";
            BibleSpeechStyle.Text = profile?.SpeechStyle ?? "";
            BiblePersonality.Text = profile?.Personality ?? "";
            BibleSaveCharacter.Content = profile is null ? "เพิ่มตัวละคร" : "บันทึกตัวละคร";
            BibleNewCharacter.IsVisible = BibleDeleteCharacter.IsVisible = profile is not null;
            BibleNewCharacter.IsEnabled = bible.Characters.Length < StoryBible.MaxCharacters;
            BibleCharacterError.IsVisible = false;
        }
        finally { _loadingCharacter = false; }
    }

    private void CharacterDraftChanged(object? sender, TextChangingEventArgs e)
    {
        if (_loadingCharacter || _refreshing || _displayedBible is null) return;
        BibleCharacterError.Text = "กดบันทึกหรือเพิ่มตัวละครก่อนเปลี่ยนรายการ";
        BibleCharacterError.IsVisible = true;
    }

    private void NewCharacterClicked(object? sender, RoutedEventArgs e)
    {
        BibleCharacters.SelectedIndex = -1;
        BibleName.Focus();
    }

    private void SaveCharacterClicked(object? sender, RoutedEventArgs e)
    {
        var bible = Document.Story.EffectiveBible;
        var index = BibleCharacters.SelectedIndex;
        var character = new CharacterProfile((BibleName.Text ?? "").Trim(),
            [.. (BibleAliases.Text ?? "").Split(['\r','\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)],
            BibleGender.Text ?? "", BiblePersonality.Text ?? "", BibleSpeechStyle.Text ?? "",
            BibleSelfPronoun.Text ?? "", BibleAddressRules.Text ?? "");
        if (!character.IsValid())
        {
            BibleCharacterError.Text = "ระบุชื่อและชื่ออื่นไม่ซ้ำกัน · ชื่ออื่นได้ 8 ชื่อ ชื่อละไม่เกิน 80 ตัวอักษร";
            BibleCharacterError.IsVisible = true;
            return;
        }
        var characters = index < 0 ? bible.Characters.Add(character) : bible.Characters.SetItem(index, character);
        if (ApplyBible(bible with { Characters = characters }, BibleCharacterError))
            BibleCharacters.SelectedIndex = index < 0 ? characters.Length - 1 : index;
    }

    private void DeleteCharacterClicked(object? sender, RoutedEventArgs e)
    {
        var bible = Document.Story.EffectiveBible;
        var index = BibleCharacters.SelectedIndex;
        if (index >= 0) ApplyBible(bible with { Characters = bible.Characters.RemoveAt(index) }, BibleCharacterError);
    }

    private void BibleTermClicked(object? sender, RoutedEventArgs e)
    {
        var bible = Document.Story.EffectiveBible;
        var index = BibleTerms.SelectedIndex;
        if (index < 0) return;
        var glossary = Document.Story.Glossary;
        if (sender == BiblePromoteTerm)
        {
            var term = bible.Glossary[index];
            if (glossary.Split('\n').Any(line => line.Split('→')[0].Trim().Equals(term.Source.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                BibleTermError.Text = "มีคำนี้ในคลังแล้ว · ตรวจคำแปลเดิมก่อนย้าย";
                BibleTermError.IsVisible = true;
                return;
            }
            if (glossary.Length > 0 && !glossary.EndsWith('\n')) glossary += "\n";
            glossary += $"{term.Source} → {term.Translation}";
        }
        ApplyBible(bible with { Glossary = bible.Glossary.RemoveAt(index) }, BibleTermError, glossary);
    }

    private bool ApplyBible(StoryBible bible, TextBlock error, string? glossary = null)
    {
        var story = Document.Story with { Bible = StoryBible.Normalize(bible), Glossary = glossary ?? Document.Story.Glossary };
        try
        {
            story.Validate();
            Document.EndEdit();
            Document.UpdateStory(story);
            error.IsVisible = false;
            return true;
        }
        catch (InvalidDataException ex)
        {
            error.Text = ex.Message;
            error.IsVisible = true;
            return false;
        }
    }

    private async void ClearBibleClicked(object? sender, RoutedEventArgs e)
    {
        var documentId = Document.DocumentId;
        var bible = Document.Story.Bible;
        if (bible is null || !await ConfirmWorkspaceActionAsync("ล้าง StoryBible?",
            "ลบฉาก ตัวละคร และคำศัพท์อัตโนมัติทั้งหมด เก็บบริบทและคลังคำศัพท์ที่คุณเขียนกับสรุปรายหน้าไว้ · Ctrl+Z ย้อนกลับได้", "ล้าง StoryBible")) return;
        if (documentId == Document.DocumentId && bible == Document.Story.Bible)
            ApplyBible(StoryBible.Empty, BibleTermError);
    }
}
