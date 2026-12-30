using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Tests;

/// <summary>A world with its history and a few shortcuts.</summary>
internal sealed class TestWorld
{
    public static readonly Road Street = new() { Id = "", StartNode = "", EndNode = "" };

    public TestWorld() => History = new EditHistory(World);

    public World World { get; } = new();
    public EditHistory History { get; }

    public void Do(Action<WorldEdit> change, object? mergeKey = null)
    {
        var edit = new WorldEdit(World);
        change(edit);
        History.Apply(edit.Build("Test"), mergeKey);
    }

    public void Build(Vector3 from, Vector3 to, float snap = 1) =>
        Do(e => e.Connect(e.NodeAt(from, snap), e.NodeAt(to, snap), Street));

    public WorldObject Place(string type, Vector3 position)
    {
        var obj = Library.Standard.FindObject(type)!.Create(position);
        Do(e => e.Put(obj));
        return obj;
    }

    public Note Pin(string text, WorldObject target)
    {
        var note = new Note { Id = EntityId.New<Note>(), Text = text, Target = target.Id, Position = target.Position };
        Do(e => e.Put(note));
        return note;
    }
}
