using System.Collections.Immutable;
using System.Numerics;
using BadCityPlanner.Core.Editing;

namespace BadCityPlanner.Editor;

/// <summary>
/// Fills outlines with objects. The last fill can still be adjusted: until something else is changed, new
/// settings replace it, and it stays a single step to undo.
/// </summary>
public sealed class FillTool(EditorSession session)
{
    private Edit? _applied, _topAfterwards;

    /// <summary>How often each type is chosen, by its key. Types that are not in here are not used.</summary>
    public Dictionary<string, float> Shares { get; } = [];
    /// <summary>Everything but the mix, which depends on the library.</summary>
    public FillSettings Settings { get; private set; } = new([]) { SizeVariation = 0.15f, RandomTurn = true };
    /// <summary>What is being filled. Empty when there is nothing to adjust.</summary>
    public ImmutableArray<Vector2> Outline { get; private set; } = [];
    public FillResult Result { get; private set; }

    public bool CanAdjust => !Outline.IsEmpty && ReferenceEquals(session.History.Top, _topAfterwards);

    public FillSettings FullSettings => Settings with
    {
        Mix = [.. session.Library.Objects.Where(t => Shares.GetValueOrDefault(t.Key) > 0).Select(t => (t, Shares[t.Key]))]
    };

    public void Start(IEnumerable<Vector2> outline)
    {
        Stop();
        Outline = [.. outline];
        Settings = Settings with { Seed = Random.Shared.Next() };
        Apply();
    }

    /// <summary>Changes the settings, and the last fill with them.</summary>
    public void Change(FillSettings settings)
    {
        Settings = settings;
        Update();
    }

    public void Shuffle() => Change(Settings with { Seed = Random.Shared.Next() });

    /// <summary>Takes over changed settings: fills again when that is still possible.</summary>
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

    /// <summary>What was filled stays as it is.</summary>
    public void Stop()
    {
        (Outline, _applied, _topAfterwards, Result) = ([], null, null, default);
    }

    private void Apply()
    {
        var edit = new WorldEdit(session.World);
        Result = edit.Fill(Outline, FullSettings, session.LevelGround);
        var before = session.History.Top;
        var built = edit.Build("Fill area");
        // Known beforehand, because everyone who hears of the change may ask whether it can be adjusted.
        (_applied, _topAfterwards) = built.IsEmpty ? (null, before) : (built, built);
        session.History.Apply(built);
        session.NotifyChanged();
    }
}
