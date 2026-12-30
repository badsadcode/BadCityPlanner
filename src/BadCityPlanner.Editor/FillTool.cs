using BadCityPlanner.Core.Editing;

namespace BadCityPlanner.Editor;

/// <summary>Fills outlines with objects.</summary>
public sealed class FillTool(EditorSession session) : OutlineTool(session, "Fill area")
{
    /// <summary>How often each type is chosen, by its key. Types that are not in here are not used.</summary>
    public Dictionary<string, float> Shares { get; } = [];
    /// <summary>Everything but the mix, which depends on the library.</summary>
    public FillSettings Settings { get; private set; } = new([]) { SizeVariation = 0.15f, RandomTurn = true };
    /// <summary>About the last fill.</summary>
    public FillResult Result { get; private set; }

    public FillSettings FullSettings => Settings with
    {
        Mix = [.. Session.Library.Objects.Where(t => Shares.GetValueOrDefault(t.Key) > 0).Select(t => (t, Shares[t.Key]))]
    };

    /// <summary>Changes the settings, and the last fill with them.</summary>
    public void Change(FillSettings settings)
    {
        Settings = settings;
        Update();
    }

    protected override void Reseed() => Settings = Settings with { Seed = Random.Shared.Next() };
    protected override void Build(WorldEdit edit) => Result = edit.Fill(Outline, FullSettings, Session.LevelGround);
}
