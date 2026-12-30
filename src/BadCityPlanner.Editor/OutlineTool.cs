using System.Collections.Immutable;
using System.Numerics;
using BadCityPlanner.Core.Editing;

namespace BadCityPlanner.Editor;

/// <summary>
/// Builds something inside an outline. The last result can still be adjusted: until something else is changed, new
/// settings replace it, and it stays a single step to undo.
/// </summary>
public abstract class OutlineTool(EditorSession session, string label)
{
    private Edit? _applied, _topAfterwards;

    protected EditorSession Session => session;
    /// <summary>What is being worked on. Empty when there is nothing to adjust.</summary>
    public ImmutableArray<Vector2> Outline { get; private set; } = [];
    public bool CanAdjust => !Outline.IsEmpty && ReferenceEquals(session.History.Top, _topAfterwards);

    /// <summary>Makes the next result different.</summary>
    protected abstract void Reseed();
    protected abstract void Build(WorldEdit edit);

    public void Start(IEnumerable<Vector2> outline)
    {
        Stop();
        Outline = [.. outline];
        Reseed();
        Apply();
    }

    public void Shuffle()
    {
        Reseed();
        Update();
    }

    /// <summary>Takes over changed settings: builds again when that is still possible.</summary>
    public void Update()
    {
        if (!CanAdjust)
        {
            session.NotifyChanged();
            return;
        }
        if (_applied is not null) session.History.Undo();
        Apply();
    }

    /// <summary>What was built stays as it is.</summary>
    public void Stop() => (Outline, _applied, _topAfterwards) = ([], null, null);

    private void Apply()
    {
        var edit = new WorldEdit(session.World);
        Build(edit);
        var before = session.History.Top;
        var built = edit.Build(label);
        // Known beforehand, because everyone who hears of the change may ask whether it can be adjusted.
        (_applied, _topAfterwards) = built.IsEmpty ? (null, before) : (built, built);
        session.History.Apply(built);
        session.NotifyChanged();
    }
}
