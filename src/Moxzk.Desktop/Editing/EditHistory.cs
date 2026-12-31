using System.Collections.Immutable;

namespace Moxzk.Desktop.Editing;

internal enum EditKind
{
    Import, Insert, MovePage, RemovePage, ReplaceArtwork, AddRegion, EditRegion, RemoveRegion, Detect,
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

    private sealed class HistoryStack(long budget)
    {
        private readonly LinkedList<(History Edit, long Bytes)> _entries = new();
        private long _bytes;
        public int Count => _entries.Count;
        public IEnumerable<History> Items => _entries.Select(e => e.Edit);

        public void Clear() { _entries.Clear(); _bytes = 0; }

        public History Pop()
        {
            var (edit, bytes) = _entries.First!.Value;
            _entries.RemoveFirst();
            _bytes -= bytes;
            return edit;
        }

        public void Push(History edit)
        {
            var bytes = budget == long.MaxValue ? 0 : ImageDelta(edit);
            _entries.AddFirst((edit, bytes));
            _bytes += bytes;
            // Keep the most recent gesture undoable even for one exceptionally large edit.
            while (_bytes > budget && Count > 1)
            {
                _bytes -= _entries.Last!.Value.Bytes;
                _entries.RemoveLast();
            }
        }

        private static long ImageDelta(History edit)
        {
            if (edit.Before == edit.After) return 0;
            // ReadOnlyMemory equality compares backing storage. Shared tiles cost no
            // extra bytes, and both sides of a replacement can survive in Redo.
            static IEnumerable<ReadOnlyMemory<byte>> Images(PageDocument page) =>
                page.Paint.Select(t => t.Image).Concat(page.Patches.Select(p => p.Image));

            if (edit.Before.Length != edit.After.Length || edit.Action.Kind == EditKind.MovePage)
            {
                var changed = edit.Before.SelectMany(Images).ToHashSet();
                changed.SymmetricExceptWith(edit.After.SelectMany(Images));
                return changed.Sum(image => (long)image.Length);
            }
            long bytes = 0;
            for (int i = 0; i < edit.Before.Length; i++)
            {
                var a = edit.Before[i];
                var b = edit.After[i];
                if (!a.Artwork.Equals(b.Artwork)) bytes += (long)a.Artwork.Length + b.Artwork.Length;
                if (a.Paint == b.Paint && a.Patches == b.Patches) continue;
                var changed = Images(a).ToHashSet();
                changed.SymmetricExceptWith(Images(b));
                bytes += changed.Sum(image => (long)image.Length);
            }
            return bytes;
        }
    }

    internal EditHistoryView CaptureEditHistory()
    {
        EndEdit();
        var currentNumbers = Pages.Select((page, index) => (page.Id, Number: index + 1))
            .ToDictionary(page => page.Id, page => page.Number);
        var edits = _redo.Items.Reverse().Concat(_undo.Items).Select(edit =>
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
