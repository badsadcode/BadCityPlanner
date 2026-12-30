using System.Numerics;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Editing;

public static class LibraryOperations
{
    /// <summary>
    /// Gives the world another library. Objects follow their type in everything that nobody changed on the object
    /// itself, stay as much larger or smaller than it as they were, and disappear together with a type that was deleted.
    /// </summary>
    public static void ChangeLibrary(this WorldEdit edit, Library library)
    {
        var before = edit.Info.Library;
        edit.Info = edit.Info with { Library = library };
        var orphans = new List<string>();
        foreach (var obj in edit.All<WorldObject>())
        {
            // A type that was unknown already is none of our business.
            if (before.FindObject(obj.Type) is not { } old) continue;
            if (library.FindObject(obj.Type) is not { } now) orphans.Add(obj.Id);
            else if (now != old) edit.Put(obj.Follow(old, now));
        }
        edit.Delete(orphans);
    }

    /// <summary>Turns an object into another type. It keeps what was changed on the object itself.</summary>
    public static WorldObject Follow(this WorldObject obj, ObjectType old, ObjectType now)
    {
        var properties = obj.Properties;
        foreach (var name in old.Properties.Keys.Union(now.Properties.Keys))
        {
            var had = old.Properties.GetValueOrDefault(name);
            if (properties.GetValueOrDefault(name) != had) continue;
            properties = now.Properties.TryGetValue(name, out var value) ? properties.SetItem(name, value) : properties.Remove(name);
        }
        return obj with
        {
            Type = now.Key, Properties = properties,
            Size = Scale(obj.Size, old.Size) is { } scale ? now.Size * scale : obj.Size,
            Color = obj.Color == old.Color ? now.Color : obj.Color
        };
    }

    /// <summary>How many times larger one size is than the other, or null when the proportions differ.</summary>
    private static float? Scale(Vector3 size, Vector3 original)
    {
        if (size == original) return 1;
        var scale = size.Y / original.Y;
        return Vector3.Distance(size, original * scale) < 0.003f ? scale : null;
    }
}
