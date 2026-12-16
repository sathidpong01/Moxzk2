"""Freeze the Avalonia source locations used by the Rust clone acceptance checklist."""

import argparse
import csv
import io
import re
from pathlib import Path
from xml.parsers import expat


ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "src" / "Moxzk.Desktop"
INVENTORY = ROOT / "docs" / "reference" / "rust-clone" / "avalonia-controls.tsv"

INPUTS = set("""
    AutoCompleteBox Button CheckBox CleanMaskCanvas ColorPickerPanel ColorView ComboBox ComboBoxItem
    ContentControl ContextMenu DetectionPreview DialogTitleBar DropDownButton Expander Flyout
    GridSplitter HyperlinkButton KeyBinding ListBox ListBoxItem Menu MenuFlyout MenuItem NumericUpDown
    PageCanvas Popup RadioButton RepeatButton ScrollBar ScrollViewer Slider SplitButton TabControl
    TabItem TextBox ToggleButton ToggleSplitButton ToggleSwitch ToastHistoryView Window
""".split())
EVENTS = set("""
    Click Closed Closing ContextRequested DoubleTapped DragEnter DragLeave DragOver Drop
    GotFocus IsCheckedChanged KeyDown KeyUp LostFocus Opened PointerCaptureLost PointerEntered
    PointerExited PointerMoved PointerPressed PointerReleased PointerWheelChanged SelectionChanged
    SizeChanged Tapped TextChanged TextInput ValueChanged
""".split())
FIELDS = {
    "AutomationProperties.Name", "AutomationProperties.HelpText", "ToolTip.Tip", "ToolTip.ShowOnDisabled",
    "Content", "Header", "Text", "Watermark", "PlaceholderText", "KeyGesture", "Gesture", "HotKey",
    "Command", "CommandParameter", "InputGesture", "Focusable", "IsEnabled", "IsVisible",
    "IsChecked", "IsExpanded", "TabIndex", "IsTabStop", "IsDefault", "IsCancel", "ItemsSource",
    "Minimum", "Maximum", "Value", "Increment", "SelectedIndex", "SelectedItem", "SelectionMode",
    "Grid.Row", "Grid.Column", "DockPanel.Dock", "Width", "Height", "MinWidth", "MaxWidth",
    "MinHeight", "MaxHeight", "Margin", "HorizontalAlignment", "VerticalAlignment",
}
CREATION = re.compile(r"\bnew\s+(" + "|".join(sorted(INPUTS)) + r")\b")
KEY = re.compile(r"\b(?:Key|KeyModifiers)\.\w+|\b(?:KeyGesture|KeyBinding|OnKeyDown|OnKeyUp)\b")
EVENT = re.compile(r"\b(" + "|".join(sorted(EVENTS)) + r")\s*\+=|\bAddHandler\s*\(")
STATE = re.compile(r"\.(?:IsVisible|IsEnabled|IsChecked|IsExpanded|SelectedIndex|SelectedItem|IsTabStop|Focusable)\s*=(?!=)|\.Focus\(\)|\.ShowAt\(")
GESTURE = re.compile(r"\bOn(?:Pointer\w+|DoubleTapped|Tapped|TextInput)\s*\(")
FACTORY = re.compile(r"\b(?:AddMenuItem|MenuAction|ActionItem|ToolItem|AddItem|SettingsCategory|ReadingEngineChoice|ThinkingChoice)\b")


def inspect_axaml(path):
    parser = expat.ParserCreate(namespace_separator="}")
    stack = []
    rows = []
    source = path.relative_to(ROOT).as_posix()

    def start(tag, attributes):
        kind = tag.rsplit("}", 1)[-1]
        values = {key.rsplit("}", 1)[-1]: value for key, value in attributes.items()}
        name = values.get("Name", "")
        scope = "/".join(entry for entry in stack if entry)
        fields = [f"{key}={value}" for key, value in values.items() if key in FIELDS or key in EVENTS]
        if kind in INPUTS or bool(EVENTS.intersection(values)) or name:
            role = "markup-input" if kind in INPUTS or EVENTS.intersection(values) else "markup-layout"
            rows.append((role, source, parser.CurrentLineNumber, kind, name, scope, " | ".join(fields)))
        boundary = name or values.get("Class", "") or (kind if kind in {"DataTemplate", "ControlTemplate", "Flyout", "MenuFlyout", "ContextMenu", "Popup"} else "")
        stack.append(boundary)

    parser.StartElementHandler = start
    parser.EndElementHandler = lambda _tag: stack.pop()
    parser.Parse(path.read_bytes(), True)
    return rows


def inspect_csharp(path):
    # This index captures source candidates. Reachability and precedence are checked
    # in the acceptance scenarios and by driving the actual app.
    source = path.relative_to(ROOT).as_posix()
    rules = (
        ("code-input", CREATION), ("code-key", KEY), ("code-event", EVENT),
        ("code-state", STATE), ("code-gesture", GESTURE), ("code-factory", FACTORY),
    )
    if source.startswith("src/Moxzk.Desktop/") and any(
        part in path.relative_to(SOURCE).parts for part in ("Persistence", "Translation", "Detection", "Cleaning", "Ocr", "Editing", "Imaging", "Processing", "Settings")
    ):
        return []
    rows = []
    for number, line in enumerate(path.read_text(encoding="utf-8-sig").splitlines(), 1):
        line = line.strip()
        if not line or line.startswith("//"):
            continue
        matches = [role for role, pattern in rules if pattern.search(line)]
        if matches:
            rows.append(("+".join(matches), source, number, "", "", "", line))
    return rows


def generate():
    files = sorted((*SOURCE.rglob("*.axaml"), *SOURCE.rglob("*.cs")))
    output = io.StringIO(newline="")
    report = csv.writer(output, delimiter="\t", lineterminator="\n")
    report.writerow(("role", "source", "line", "type", "name", "markup_scope", "evidence"))
    categories = {}
    for path in files:
        if {"bin", "obj"}.intersection(path.relative_to(SOURCE).parts):
            continue
        rows = inspect_axaml(path) if path.suffix == ".axaml" else inspect_csharp(path)
        for row in rows:
            report.writerow(row)
            for role in row[0].split("+"):
                categories[role] = categories.get(role, 0) + 1
    assert categories.get("markup-input", 0) > 100
    assert categories.get("code-key", 0) > 20
    return output.getvalue(), categories


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--check", action="store_true", help="Fail if the committed inventory differs.")
    args = parser.parse_args()
    text, categories = generate()
    if args.check:
        if not INVENTORY.exists() or INVENTORY.read_text(encoding="utf-8") != text:
            raise SystemExit("Avalonia inventory changed. Regenerate and review the acceptance checklist.")
    else:
        INVENTORY.parent.mkdir(parents=True, exist_ok=True)
        INVENTORY.write_text(text, encoding="utf-8", newline="\n")
    print(", ".join(f"{role}={n}" for role, n in sorted(categories.items())))


if __name__ == "__main__":
    main()
