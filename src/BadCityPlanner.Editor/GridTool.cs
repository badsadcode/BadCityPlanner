using BadCityPlanner.Core.Editing;

namespace BadCityPlanner.Editor;

/// <summary>Builds grids of roads inside outlines, of the kind that is chosen for the road tool.</summary>
public sealed class GridTool(EditorSession session) : OutlineTool(session, "Build road grid")
{
    public GridSettings Settings { get; private set; } = new();
    /// <summary>About the last grid.</summary>
    public GridResult Result { get; private set; }

    /// <summary>Changes the settings, and the last grid with them.</summary>
    public void Change(GridSettings settings)
    {
        Settings = settings;
        Update();
    }

    protected override void Reseed() => Settings = Settings with { Seed = Random.Shared.Next() };
    protected override void Build(WorldEdit edit) =>
        Result = edit.BuildGrid(Outline, Session.RoadType.Create(), Settings, Session.LevelGround);
}
