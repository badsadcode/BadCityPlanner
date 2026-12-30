using System.Numerics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Storage;

/// <summary>The world on disk cannot be loaded. The message says which file or entity is wrong.</summary>
public sealed class WorldFormatException(string message, Exception? inner = null) : Exception(message, inner);

/// <param name="World">The loaded world.</param>
/// <param name="Warnings">Problems that are kept as they are, such as references to missing entities.</param>
public sealed record LoadResult(World World, IReadOnlyList<string> Warnings);

/// <summary>Reads and writes a world folder. The layout is described in docs/world-format.md.</summary>
public static partial class WorldStore
{
    public const int FormatVersion = 6;
    private const int OldestFormatVersion = 1;
    public const string WorldFileName = "world.json";
    private const string NotesFileName = "notes.json";
    private const string TilesFolder = "tiles";
    private const string TerrainFolder = "terrain";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        NewLine = "\n",
        NumberHandling = JsonNumberHandling.Strict,
        PropertyNameCaseInsensitive = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // These files get edited by hand: a typo should be an error, not silently lost data.
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        // Keeps Polish letters, quotes and so on readable instead of \u-escaped.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase),
            new Vector2Converter(), new Vector3Converter(), new HeightRowConverter(), new PropertyBagConverter()
        }
    };

    /// <summary>An entity exactly as it looks in the files, e.g. for exporters.</summary>
    public static JsonObject ToJson(Entity entity) => JsonSerializer.SerializeToNode(entity, entity.GetType(), Json)!.AsObject();

    private sealed record WorldFile
    {
        public required int FormatVersion { get; init; }
        public required WorldInfo World { get; init; }
    }

    private sealed record TileFile
    {
        public List<WorldObject> Objects { get; init; } = [];
        public List<RoadNode> RoadNodes { get; init; } = [];
        public List<Road> Roads { get; init; } = [];
        public List<Area> Areas { get; init; } = [];
    }

    private sealed record TerrainFile
    {
        public required List<HeightRow> Heights { get; init; }
    }

    private sealed record NotesFile
    {
        public List<Note> Notes { get; init; } = [];
    }

    public static bool IsWorldFolder(string folder) => File.Exists(Path.Combine(folder, WorldFileName));

    /// <summary>Changes whenever a world file is written, by this program or any other.</summary>
    public static string Fingerprint(string folder)
    {
        string[] paths =
        [
            Path.Combine(folder, WorldFileName), Path.Combine(folder, NotesFileName),
            .. LibraryStore.PathsIn(folder), .. TilePaths(folder, TilesFolder), .. TilePaths(folder, TerrainFolder)
        ];
        return string.Join('\n', paths.Select(p => new FileInfo(p)).Where(f => f.Exists)
            .Select(f => $"{f.Name} {f.Length} {f.LastWriteTimeUtc.Ticks}"));
    }

    public static void Save(World world, string folder)
    {
        var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Directory.CreateDirectory(Path.Combine(folder, TilesFolder));
        foreach (var tile in world.Entities.Where(e => e is not (Note or TerrainTile)).GroupBy(e => TileOf(world, e)))
        {
            var path = Path.Combine(folder, TilesFolder, $"tile_{tile.Key.X}_{tile.Key.Z}.json");
            written.Add(path);
            WriteFile(path, new TileFile
            {
                Objects = Sorted<WorldObject>(tile), RoadNodes = Sorted<RoadNode>(tile),
                Roads = Sorted<Road>(tile), Areas = Sorted<Area>(tile)
            });
        }
        foreach (var terrain in world.All<TerrainTile>())
        {
            Directory.CreateDirectory(Path.Combine(folder, TerrainFolder));
            var path = Path.Combine(folder, TerrainFolder, $"terrain_{terrain.X}_{terrain.Z}.json");
            written.Add(path);
            WriteFile(path, new TerrainFile
            {
                Heights = [.. terrain.Heights.Chunk(TerrainTile.Points).Select(row => new HeightRow(row))]
            });
        }
        LibraryStore.Save(world.Info.Library, folder);
        WriteFile(Path.Combine(folder, NotesFileName), new NotesFile { Notes = Sorted<Note>(world.Entities) });
        WriteFile(Path.Combine(folder, WorldFileName), new WorldFile { FormatVersion = FormatVersion, World = world.Info });

        // Last, so that a crash during a save never loses entities that moved to another tile.
        foreach (var path in TilePaths(folder, TilesFolder).Concat(TilePaths(folder, TerrainFolder)))
            if (!written.Contains(path)) File.Delete(path);
    }

    public static LoadResult Load(string folder)
    {
        var file = ReadFile<WorldFile>(Path.Combine(folder, WorldFileName));
        CheckVersion(file.FormatVersion);
        if (file.World.TileSize <= 0) throw new WorldFormatException($"{WorldFileName}: tileSize must be above zero.");

        var entities = new List<Entity>();
        foreach (var path in TilePaths(folder, TilesFolder))
        {
            var tile = ReadFile<TileFile>(path);
            // Until version 3, lines were not a choice: dirt roads had none.
            var roads = file.FormatVersion > 3 ? tile.Roads : tile.Roads.Select(r => r with { Lines = r.Surface != "dirt" });
            entities.AddRange([.. tile.Objects, .. tile.RoadNodes, .. roads, .. tile.Areas]);
        }
        entities.AddRange(TilePaths(folder, TerrainFolder).Select(ReadTerrain));
        var notesPath = Path.Combine(folder, NotesFileName);
        if (File.Exists(notesPath)) entities.AddRange(ReadFile<NotesFile>(notesPath).Notes);

        CheckEntities(entities);
        var hasLibrary = LibraryStore.Exists(folder);
        var world = new World(hasLibrary ? file.World with { Library = LibraryStore.Load(folder) } : file.World, entities);
        List<string> warnings = [.. LibraryStore.FindMissing(world), .. FindBrokenReferences(world)];
        // Older worlds never had one: they were made with what is now the standard library.
        if (!hasLibrary && file.FormatVersion > 3) warnings.Insert(0, $"{LibraryStore.FileName} is missing. The standard library is used instead.");
        return new LoadResult(world, warnings);
    }

    internal static void CheckVersion(int version)
    {
        if (version is < OldestFormatVersion or > FormatVersion)
            throw new WorldFormatException($"This uses format version {version}; this editor reads versions {OldestFormatVersion} to {FormatVersion}.");
    }

    private static TerrainTile ReadTerrain(string path)
    {
        var rows = ReadFile<TerrainFile>(path).Heights;
        if (rows.Count != TerrainTile.Points)
            throw new WorldFormatException($"{Path.GetFileName(path)} needs {TerrainTile.Points} rows of heights, but has {rows.Count}.");
        var position = TileName().Match(Path.GetFileName(path));
        return TerrainTile.Create(int.Parse(position.Groups[1].Value), int.Parse(position.Groups[2].Value),
            [.. rows.SelectMany(r => r.Heights)]);
    }

    internal static void CheckEntities(List<Entity> entities)
    {
        var duplicate = entities.GroupBy(e => e.Id).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null) throw new WorldFormatException($"ID '{duplicate.Key}' is used more than once.");
        var world = new World(entities: entities);
        foreach (var road in world.All<Road>())
        {
            foreach (var node in new[] { road.StartNode, road.EndNode })
                if (!world.TryGet<RoadNode>(node, out _))
                    throw new WorldFormatException($"Road '{road.Id}' uses road node '{node}', which does not exist.");
            if (road.Lanes < 1 || road.LaneWidth <= 0 || road.SidewalkWidth < 0)
                throw new WorldFormatException($"Road '{road.Id}' needs at least one lane and positive widths.");
        }
        foreach (var area in world.All<Area>())
            if (area.Points.IsDefault || area.Points.Length < 3)
                throw new WorldFormatException($"Area '{area.Id}' needs at least three points.");
    }

    private static List<string> FindBrokenReferences(World world)
    {
        var warnings = new List<string>();
        foreach (var note in world.All<Note>())
            if (note.Target is not null && !world.TryGet<Entity>(note.Target, out _))
                warnings.Add($"Note '{note.Id}' is about '{note.Target}', which does not exist.");
        foreach (var entity in world.Entities)
            foreach (var (name, value) in entity.Properties)
                if (value is ReferenceValue { Id: not "" } reference && !world.TryGet<Entity>(reference.Id, out _))
                    warnings.Add($"Property '{name}' of '{entity.Id}' refers to '{reference.Id}', which does not exist.");
        return warnings;
    }

    private static (int X, int Z) TileOf(World world, Entity entity)
    {
        var position = entity switch
        {
            WorldObject o => o.Position,
            RoadNode n => n.Position,
            Road r => world.Get<RoadNode>(r.StartNode).Position,
            Area a => new Vector3(a.Points[0].X, 0, a.Points[0].Y),
            _ => throw new NotSupportedException($"{entity.GetType().Name} is not stored in tiles")
        };
        return ((int)MathF.Floor(position.X / world.Info.TileSize), (int)MathF.Floor(position.Z / world.Info.TileSize));
    }

    private static List<T> Sorted<T>(IEnumerable<Entity> entities) where T : Entity =>
        [.. entities.OfType<T>().OrderBy(e => e.Id, StringComparer.Ordinal)];

    private static IEnumerable<string> TilePaths(string folder, string subfolder)
    {
        var path = Path.Combine(folder, subfolder);
        return !Directory.Exists(path) ? [] :
            Directory.GetFiles(path).Where(p => TileName().IsMatch(Path.GetFileName(p))).Order(StringComparer.Ordinal);
    }

    [GeneratedRegex(@"^(?:tile|terrain)_(-?\d+)_(-?\d+)\.json$", RegexOptions.IgnoreCase)]
    private static partial Regex TileName();

    internal static void WriteFile<T>(string path, T content)
    {
        var text = JsonSerializer.Serialize(content, Json) + "\n";
        if (File.Exists(path) && File.ReadAllText(path) == text) return;
        Replace(path, temporary => File.WriteAllText(temporary, text));
    }

    /// <summary>Writes next to the target and swaps, so that a crash cannot leave half a file.</summary>
    internal static void Replace(string path, Action<string> write)
    {
        var temporary = path + ".tmp";
        write(temporary);
        File.Move(temporary, path, overwrite: true);
    }

    internal static T ReadFile<T>(string path)
    {
        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json)
                   ?? throw new WorldFormatException($"{Path.GetFileName(path)} is empty.");
        }
        catch (JsonException e)
        {
            throw new WorldFormatException($"{Path.GetFileName(path)}: {e.Message}", e);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new WorldFormatException($"{Path.GetFileName(path)} is missing. Is this the right folder?", e);
        }
    }
}
