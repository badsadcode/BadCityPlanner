using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Storage;

/// <summary>
/// Reads and writes library.json and the models folder next to it. A world folder contains them, and a folder
/// with nothing else is a library to share between worlds.
/// </summary>
public static class LibraryStore
{
    public const string FileName = "library.json";
    public const string ModelsFolder = "models";

    private sealed record LibraryFile
    {
        public required int FormatVersion { get; init; }
        public List<ObjectType> Objects { get; init; } = [];
        public List<SurfaceType> Surfaces { get; init; } = [];
        public List<RoadType> Roads { get; init; } = [];
        public List<Group> Groups { get; init; } = [];
    }

    public static bool Exists(string folder) => File.Exists(Path.Combine(folder, FileName));

    /// <summary>Every file that belongs to the library in a folder.</summary>
    public static IEnumerable<string> PathsIn(string folder)
    {
        var models = Path.Combine(folder, ModelsFolder);
        string[] files = Directory.Exists(models) ? Directory.GetFiles(models, "*.glb") : [];
        return files.Order(StringComparer.Ordinal).Prepend(Path.Combine(folder, FileName));
    }

    /// <summary>Models that nothing uses any more stay in the folder: they may be someone's only copy.</summary>
    public static void Save(Library library, string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var (name, file) in library.Models)
        {
            Directory.CreateDirectory(Path.Combine(folder, ModelsFolder));
            var path = Path.Combine(folder, ModelsFolder, name);
            if (File.Exists(path) && new FileInfo(path).Length == file.Bytes.Length && new ModelFile(File.ReadAllBytes(path)).SameAs(file)) continue;
            WorldStore.Replace(path, temporary => File.WriteAllBytes(temporary, file.Bytes));
        }
        WorldStore.WriteFile(Path.Combine(folder, FileName), new LibraryFile
        {
            FormatVersion = WorldStore.FormatVersion,
            Objects = [.. library.Objects], Surfaces = [.. library.Surfaces], Roads = [.. library.Roads], Groups = [.. library.Groups]
        });
    }

    public static Library Load(string folder)
    {
        var file = WorldStore.ReadFile<LibraryFile>(Path.Combine(folder, FileName));
        WorldStore.CheckVersion(file.FormatVersion);
        CheckKeys("object type", file.Objects.Select(t => t.Key));
        CheckKeys("surface", file.Surfaces.Select(t => t.Key));
        CheckKeys("road type", file.Roads.Select(t => t.Key));
        CheckKeys("group", file.Groups.Select(t => t.Key));
        foreach (var group in file.Groups)
            try
            {
                WorldStore.CheckEntities(group.Entities.ToList());
            }
            catch (WorldFormatException e)
            {
                throw new WorldFormatException($"{FileName}: group '{group.Key}': {e.Message}", e);
            }

        var library = new Library { Objects = [.. file.Objects], Surfaces = [.. file.Surfaces], Roads = [.. file.Roads], Groups = [.. file.Groups] };
        foreach (var type in library.Objects)
        {
            if (type.Size.X <= 0 || type.Size.Y <= 0 || type.Size.Z <= 0) throw new WorldFormatException($"{FileName}: the size of '{type.Key}' must be above zero.");
            if (type.ModelTurn % 90 != 0) throw new WorldFormatException($"{FileName}: modelTurn of '{type.Key}' must be a multiple of 90.");
            if (type.Building?.FindProblem() is { } problem) throw new WorldFormatException($"{FileName}: '{type.Key}': {problem}.");
            if (type.Model is not { } model) continue;
            if (model.IndexOfAny(['/', '\\', ':']) >= 0 || !model.EndsWith(".glb", StringComparison.OrdinalIgnoreCase))
                throw new WorldFormatException($"{FileName}: the model of '{type.Key}' must be the name of a .glb file in the {ModelsFolder} folder.");
            var path = Path.Combine(folder, ModelsFolder, model);
            if (!library.Models.ContainsKey(model) && File.Exists(path))
                library = library with { Models = library.Models.Add(model, new ModelFile(File.ReadAllBytes(path))) };
        }
        foreach (var road in library.Roads)
            if (road.Lanes < 1 || road.LaneWidth <= 0 || road.SidewalkWidth < 0)
                throw new WorldFormatException($"{FileName}: road type '{road.Key}' needs at least one lane and positive widths.");
        return library;
    }

    private static void CheckKeys(string kind, IEnumerable<string> keys)
    {
        foreach (var group in keys.GroupBy(k => k))
        {
            if (string.IsNullOrWhiteSpace(group.Key)) throw new WorldFormatException($"{FileName}: a {kind} has an empty key.");
            if (group.Count() > 1) throw new WorldFormatException($"{FileName}: there is more than one {kind} with the key '{group.Key}'.");
        }
    }

    /// <summary>Parts of a world that its library does not know.</summary>
    internal static IEnumerable<string> FindMissing(World world)
    {
        var library = world.Info.Library;
        foreach (var type in world.All<WorldObject>().Select(o => o.Type).Distinct().Where(t => library.FindObject(t) is null))
            yield return $"Object type '{type}' is not in the library. Its objects are drawn as boxes.";
        foreach (var surface in world.All<Area>().Select(a => a.Surface).Concat(world.All<Road>().Select(r => r.Surface))
                     .Append(world.Info.BaseSurface).Distinct().Where(s => library.FindSurface(s) is null))
            yield return $"Surface '{surface}' is not in the library. It is drawn in pink.";
        foreach (var group in library.Groups)
            foreach (var missing in group.Objects.Where(o => library.FindObject(o.Type) is null).Select(o => o.Type)
                         .Concat(group.Areas.Select(a => a.Surface).Concat(group.Roads.Select(r => r.Surface)).Where(s => library.FindSurface(s) is null)).Distinct())
                yield return $"The group '{group.Name}' uses '{missing}', which is not in the library.";
        foreach (var type in library.Objects)
            if (type.Model is not null && !library.Models.ContainsKey(type.Model))
                yield return $"The model '{type.Model}' of '{type.Name}' is missing from the {ModelsFolder} folder.";
    }
}
