using System.Collections.Immutable;

namespace Moxzk.Desktop.Editing;

internal enum EditKind
{
    Import, Insert, MovePage, RemovePage, AddRegion, EditRegion, RemoveRegion, Detect,
    AddText, EditText, EditSource, MoveText, ResizeText, RemoveText, ArrangeText,
    Typography, FontSize, LineSpacing, OutlineWidth, TextColor, OutlineColor,
    ApplyTypography, Fit, ReplaceText, Read, Translate, Clean, Paint, ErasePaint, RestoreClean,
    Story, Workflow, GroupedEdit, AssistantLettering, KeepTranslation, RotateText
}

internal readonly record struct EditAction(EditKind Kind, Guid? PageId = null, int Count = 0);
internal readonly record struct EditHistoryItem(EditAction Action, int PageNumber);
internal sealed record EditHistoryView(Guid DocumentId, long Revision, int Position, ImmutableArray<EditHistoryItem> NewestFirst);

public sealed partial class EditorDocument
{
    private EditAction? _groupedAction;
    internal bool IsRestoringIntermediateHistory { get; private set; }

    internal EditHistoryView CaptureEditHistory()
    {
        EndEdit();
        var currentNumbers = Pages.Select((page, index) => (page.Id, Number: index + 1))
            .ToDictionary(page => page.Id, page => page.Number);
        var edits = _redo.Reverse().Concat(_undo).Select(edit =>
        {
            var pageNumber = 0;
            if (edit.Action.PageId is { } id && !currentNumbers.TryGetValue(id, out pageNumber))
            {
                var pages = edit.Action.Kind == EditKind.RemovePage ? edit.Before : edit.After;
                pageNumber = pages.IndexOf(pages.FirstOrDefault(page => page.Id == id)!) + 1;
            }
            return new EditHistoryItem(edit.Action, pageNumber);
        });
        return new(DocumentId, Revision, _undo.Count, [.. edits]);
    }

    internal bool TryNavigateEditHistory(EditHistoryView view, int position)
    {
        if (view.DocumentId != DocumentId || view.Revision != Revision || position < 0 ||
            position > view.NewestFirst.Length) return false;
        EndEdit();
        if (view.Position != _undo.Count) return false;
        RestoreHistory(position);
        return true;
    }

    private void RestoreHistory(int position)
    {
        if (position < 0 || position > _undo.Count + _redo.Count || position == _undo.Count) return;
        var undo = position < _undo.Count;
        var from = undo ? _undo : _redo;
        var to = undo ? _redo : _undo;
        HistoryRestored?.Invoke();
        try
        {
            while (position != _undo.Count)
            {
                var edit = from.Pop();
                to.Push(edit);
                IsRestoringIntermediateHistory = position != _undo.Count;
                if (edit.WorkflowEdit) Workflow = undo ? edit.BeforeWorkflow : edit.AfterWorkflow;
                if (edit.InstalledDialogue is { } scale) Dialogue = undo ? null : scale;
                // Observers that invalidate processing targets must see every state crossed by the jump.
                Restore(undo ? edit.Before : edit.After, undo ? edit.BeforeStory : edit.AfterStory, edit);
            }
        }
        finally { IsRestoringIntermediateHistory = false; }
    }

    private static EditKind DescribeTextChange(TextObject previous, TextObject next)
    {
        if (previous.Angle != next.Angle) return EditKind.RotateText;
        if (previous.Text != next.Text) return EditKind.EditText;
        if (previous.Source != next.Source) return EditKind.EditSource;
        if (previous.Width != next.Width || previous.Height != next.Height) return EditKind.ResizeText;
        if (previous.X != next.X || previous.Y != next.Y) return EditKind.MoveText;
        if (previous.Color != next.Color) return EditKind.TextColor;
        if (previous.OutlineColor != next.OutlineColor) return EditKind.OutlineColor;
        return EditKind.Typography;
    }
}
