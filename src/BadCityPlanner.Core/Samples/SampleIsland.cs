using System.Collections.Immutable;
using System.Numerics;
using BadCityPlanner.Core.Editing;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Samples;

/// <summary>A small island that uses every feature. Handy for trying the editor and for tests.</summary>
public static class SampleIsland
{
    public static World Create()
    {
        var random = new Random(1986);
        var world = new World(new WorldInfo { Name = "Sample Island", BaseSurface = GroundSurface.Water });
        var edit = new WorldEdit(world);

        edit.Put(Blob("Beach", GroundSurface.Sand, 0, Vector2.Zero, new(250, 180)));
        edit.Put(Blob("Island", GroundSurface.Grass, 1, new(-8, -4), new(222, 152)));
        edit.Put(Blob("Park lake", GroundSurface.Water, 2, new(-112, 60), new(30, 20)));

        var street = new Road { Id = "", StartNode = "", EndNode = "" };
        float[] columns = [-60, 10, 80, 150], rows = [-80, -20, 40];
        Build(new(-170, -20), new(190, -20), street with { Name = "Ocean Avenue", Lanes = 4 });
        foreach (var z in new[] { -80f, 40f }) Build(new(-60, z), new(150, z), street);
        foreach (var x in columns) Build(new(x, -80), new(x, 40), street);
        Build(new(-60, 40), new(-60, 110), street with { Name = "Lake Road", Lanes = 2, SidewalkWidth = 0, Surface = RoadSurface.Dirt });
        var lakeRoad = edit.All<Road>().Single(r => r.Name == "Lake Road");
        edit.Put(lakeRoad with { StartHandle = new Vector3(0, 0, 30), EndHandle = new Vector3(35, 0, -10) });

        // A hill with a track to the top, and a real basin for the lake.
        edit.Raise(new(-114, -82), 56, 24);
        edit.Raise(new(-112, 60), 20, -5);
        edit.LevelUnder(edit.Connect(edit.NodeAt(new(-150, 0, -20), 1), edit.NodeAt(new(-120, 0, -76), 1),
            street with { Name = "Lookout Track", Lanes = 1, SidewalkWidth = 0, Surface = RoadSurface.Dirt }));

        // An islet to the east with an arched bridge, and a tunnel through the hill.
        edit.Raise(new(330, -20), 60, 9);
        edit.Put(Blob("Islet", GroundSurface.Grass, 3, new(330, -20), new(34, 30)));
        edit.Connect(edit.NodeAt(new(190, 0, -20), 1), edit.NodeAt(new(312, 0, -20), 1),
            street with { Name = "Starfish Bridge", Structure = RoadStructure.Bridge, Arch = 9 });
        edit.Connect(edit.NodeAt(new(-60, 0, -80), 1), edit.NodeAt(new(-172, 0, -80), 1),
            street with { Name = "Hill Tunnel", Structure = RoadStructure.Tunnel });
        edit.Connect(edit.NodeAt(new(-172, 0, -80), 1), edit.NodeAt(new(-150, 0, -20), 1), street with { Name = "Tunnel Road" });

        string[] kinds = ["building.shop", "building.apartments", "building.tower", "building.house"];
        string[] colors = ["#f2a7b5", "#8fd3cf", "#f6d08b", "#b9a5e0", "#e8e2d4"];
        for (var column = 0; column < columns.Length - 1; column++)
            for (var row = 0; row < rows.Length - 1; row++)
                foreach (var x in new[] { 20f, 50f })
                {
                    var type = ObjectCatalog.Find(kinds[random.Next(kinds.Length)])!;
                    var building = type.Create(new(columns[column] + x, 0, rows[row] + 31));
                    edit.Put(building with { Color = colors[random.Next(colors.Length)] });
                }

        WorldObject? firstLight = null;
        for (var x = -160; x <= 180; x += 24)
        {
            // Skip the junctions, where a lamp would stand in the middle of the crossing street.
            if (columns.Any(c => Math.Abs(c - x) < 7)) continue;
            var light = ObjectCatalog.Find("prop.streetlight")!.Create(new(x, 0, -12), 90);
            firstLight ??= light;
            edit.Put(light);
        }
        for (var i = 0; i < 46; i++)
        {
            var angle = i / 46f * MathF.Tau;
            var palm = ObjectCatalog.Find("nature.palm")!.Create(
                edit.Ground.Drop(new Vector2(-4 + 226 * MathF.Cos(angle), -2 + 158 * MathF.Sin(angle))), random.Next(360));
            // Not through the bridge.
            if (Math.Abs(palm.Position.Z + 20) < 12 && palm.Position.X > 0) continue;
            edit.Put(palm with { Size = palm.Size * (0.8f + random.NextSingle() * 0.4f) });
        }
        for (var i = 0; i < 26; i++)
        {
            var angle = i / 26f * MathF.Tau;
            edit.Put(ObjectCatalog.Find("nature.tree")!.Create(
                edit.Ground.Drop(new Vector2(-118 + (38 + random.Next(9)) * MathF.Cos(angle), 60 + (26 + random.Next(6)) * MathF.Sin(angle))),
                random.Next(360)));
        }
        edit.Put(ObjectCatalog.Find("marker.spawn")!.Create(edit.Ground.Drop(new Vector2(-114, -82))) with { Name = "Lookout" });
        // On the avenue, in the right lane, looking at the bridge.
        edit.Put(ObjectCatalog.Find("marker.spawn")!.Create(new(100, 0, -18.25f), 270) with { Name = "Start" });

        edit.Put(new Note
        {
            Id = EntityId.New<Note>(), Author = "Tom", Target = firstLight!.Id, Position = firstLight.Position,
            Text = "Mr Sage please make this streetlight purple"
        });
        edit.Put(new Note
        {
            Id = EntityId.New<Note>(), Author = "Tom", Position = new(-112, 0, 60), Text = "Area sound effect here: frogs and crickets"
        });

        new EditHistory(world).Apply(edit.Build("Sample island"));
        return world;

        void Build(Vector2 from, Vector2 to, Road style) => edit.Connect(
            edit.NodeAt(new(from.X, 0, from.Y), 1), edit.NodeAt(new(to.X, 0, to.Y), 1), style);

        Area Blob(string name, GroundSurface surface, int layer, Vector2 center, Vector2 radius) => new()
        {
            Id = EntityId.New<Area>(), Name = name, Surface = surface, Layer = layer,
            Points = Enumerable.Range(0, 28).Select(i =>
            {
                var angle = i / 28f * MathF.Tau;
                return center + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * radius * (0.96f + random.NextSingle() * 0.08f);
            }).ToImmutableArray()
        };
    }
}
