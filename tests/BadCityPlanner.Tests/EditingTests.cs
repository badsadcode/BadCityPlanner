using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Tests;

public class EditingTests
{
    private readonly TestWorld _t = new();

    [Fact]
    public void Undo_and_redo_restore_the_exact_state()
    {
        _t.Build(new(-50, 0, 0), new(50, 0, 0));
        var before = _t.World.Entities.ToHashSet();
        _t.Build(new(0, 0, -50), new(0, 0, 50));
        var after = _t.World.Entities.ToHashSet();

        _t.History.Undo();
        Assert.True(before.SetEquals(_t.World.Entities));
        _t.History.Redo();
        Assert.True(after.SetEquals(_t.World.Entities));
    }

    [Fact]
    public void A_drag_is_one_undo_step()
    {
        var house = _t.Place("building.house", Vector3.Zero);
        for (var i = 0; i < 5; i++) _t.Do(e => e.Move([house.Id], Vector3.UnitX), "drag 1");
        Assert.Equal(5, _t.World.Get<WorldObject>(house.Id).Position.X);

        _t.History.Undo();
        Assert.Equal(0, _t.World.Get<WorldObject>(house.Id).Position.X);
    }

    [Fact]
    public void Unsaved_changes_are_tracked_through_undo_redo_and_merging()
    {
        Assert.False(_t.History.HasUnsavedChanges);
        var house = _t.Place("building.house", Vector3.Zero);
        _t.Do(e => e.Move([house.Id], Vector3.UnitX), "drag");
        _t.History.MarkSaved();
        Assert.False(_t.History.HasUnsavedChanges);

        // Same merge key as before the save: must not disappear into the saved step.
        _t.Do(e => e.Move([house.Id], Vector3.UnitX), "drag");
        Assert.True(_t.History.HasUnsavedChanges);
        _t.History.Undo();
        Assert.False(_t.History.HasUnsavedChanges);
        _t.History.Undo();
        Assert.True(_t.History.HasUnsavedChanges);
        _t.History.Redo();
        Assert.False(_t.History.HasUnsavedChanges);
    }

    [Fact]
    public void World_settings_can_be_undone()
    {
        _t.Do(e => e.Info = e.Info with { Name = "V" }, "name");
        _t.Do(e => e.Info = e.Info with { Name = "Vice" }, "name");
        Assert.Equal("Vice", _t.World.Info.Name);
        _t.History.Undo();
        Assert.Equal("Untitled world", _t.World.Info.Name);
        Assert.False(_t.History.CanUndo);
    }

    [Fact]
    public void Attached_notes_follow_their_target_and_survive_its_deletion()
    {
        var light = _t.Place("prop.streetlight", new(5, 0, 5));
        var note = _t.Pin("Make it purple", light);

        // Also selecting the note must not move it twice.
        _t.Do(e => e.Move([light.Id, note.Id], new(10, 0, 0)));
        Assert.Equal(new Vector3(15, 0, 5), _t.World.Get<Note>(note.Id).Position);

        _t.Do(e => e.Delete([light.Id]));
        Assert.Null(_t.World.Get<Note>(note.Id).Target);

        _t.History.Undo();
        Assert.Equal(light.Id, _t.World.Get<Note>(note.Id).Target);
    }

    [Fact]
    public void Deleting_a_road_removes_only_nodes_nobody_else_uses()
    {
        _t.Build(new(0, 0, 0), new(50, 0, 0));
        _t.Build(new(50, 0, 0), new(50, 0, 50));
        var first = _t.World.All<Road>().First();
        _t.Do(e => e.Delete([first.Id]));

        var left = Assert.Single(_t.World.All<Road>());
        Assert.Equal(new[] { left.StartNode, left.EndNode }.Order(), _t.World.All<RoadNode>().Select(n => n.Id).Order());
    }

    [Fact]
    public void Deleting_a_junction_removes_its_roads()
    {
        _t.Build(new(-50, 0, 0), new(50, 0, 0));
        _t.Build(new(0, 0, -50), new(0, 0, 50));
        var junction = _t.World.All<RoadNode>().Single(n => n.Position.Length() < 0.01f);
        _t.Do(e => e.Delete([junction.Id]));
        Assert.Empty(_t.World.Entities);
    }

    [Fact]
    public void Duplicated_roads_share_their_copied_junction()
    {
        _t.Build(new(0, 0, 0), new(50, 0, 0));
        _t.Build(new(50, 0, 0), new(50, 0, 50));
        List<string> copies = [];
        _t.Do(e => copies = e.Duplicate(_t.World.All<Road>().Select(r => r.Id), new(200, 0, 0)));

        Assert.Equal(2, copies.Count);
        Assert.Equal(6, _t.World.All<RoadNode>().Count());
    }
}
