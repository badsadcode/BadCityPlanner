using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Editing;

/// <summary>The only way to change a <see cref="World"/>. Keeps the undo and redo stacks.</summary>
public sealed class EditHistory(World world)
{
    private readonly Stack<(Edit Edit, object? MergeKey)> _undo = [];
    private readonly Stack<Edit> _redo = [];
    private Edit? _savedAt;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoLabel => CanUndo ? _undo.Peek().Edit.Label : null;
    public string? RedoLabel => CanRedo ? _redo.Peek().Label : null;

    public bool HasUnsavedChanges => !ReferenceEquals(_savedAt, Top);
    /// <summary>The edit that undo would take back.</summary>
    public Edit? Top => CanUndo ? _undo.Peek().Edit : null;

    public void MarkSaved() => _savedAt = Top;

    /// <param name="edit">The change to make. Edits that change nothing are ignored.</param>
    /// <param name="mergeKey">
    /// Consecutive edits with an equal key become one undo step: a whole drag, or typing in one field.
    /// </param>
    public void Apply(Edit edit, object? mergeKey = null)
    {
        if (edit.IsEmpty) return;
        var merge = mergeKey is not null && CanUndo && !CanRedo
                    && Equals(_undo.Peek().MergeKey, mergeKey) && !ReferenceEquals(_savedAt, Top);
        _undo.Push((merge ? Merge(_undo.Pop().Edit, edit) : edit, mergeKey));
        _redo.Clear();
        world.Replace(edit.Changes.Select(c => (c.Id, c.After)), edit.Info.After);
    }

    public void Undo()
    {
        if (!CanUndo) return;
        var edit = _undo.Pop().Edit;
        _redo.Push(edit);
        world.Replace(edit.Changes.Select(c => (c.Id, c.Before)), edit.Info.Before);
    }

    public void Redo()
    {
        if (!CanRedo) return;
        var edit = _redo.Pop();
        _undo.Push((edit, null));
        world.Replace(edit.Changes.Select(c => (c.Id, c.After)), edit.Info.After);
    }

    private static Edit Merge(Edit first, Edit second)
    {
        var changes = first.Changes.ToDictionary(c => c.Id);
        foreach (var change in second.Changes)
            changes[change.Id] = changes.TryGetValue(change.Id, out var earlier)
                ? earlier with { After = change.After }
                : change;
        return first with
        {
            Changes = [.. changes.Values],
            Info = (first.Info.Before ?? second.Info.Before, second.Info.After ?? first.Info.After)
        };
    }
}
