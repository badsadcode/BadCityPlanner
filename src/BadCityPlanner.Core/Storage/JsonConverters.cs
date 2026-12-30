using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;
using BadCityPlanner.Core.Model;

namespace BadCityPlanner.Core.Storage;

/// <summary>Vectors are one-line arrays rounded to millimetres, which keeps files and git diffs small.</summary>
internal static class VectorJson
{
    public static void Write(Utf8JsonWriter writer, ReadOnlySpan<float> values)
    {
        var parts = new string[values.Length];
        for (var i = 0; i < values.Length; i++)
        {
            // Adding zero turns -0 into 0.
            var rounded = Math.Round((double)values[i], 3) + 0.0;
            parts[i] = rounded.ToString("0.###", CultureInfo.InvariantCulture);
        }
        writer.WriteRawValue($"[{string.Join(", ", parts)}]");
    }

    public static float[] Read(ref Utf8JsonReader reader, int count)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException($"Expected an array of {count} numbers.");
        var values = new List<float>(count);
        while (reader.Read() && reader.TokenType == JsonTokenType.Number) values.Add(reader.GetSingle());
        if (reader.TokenType != JsonTokenType.EndArray || values.Count != count)
            throw new JsonException($"Expected an array of {count} numbers.");
        return [.. values];
    }
}

internal sealed class Vector3Converter : JsonConverter<Vector3>
{
    public override Vector3 Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        new(VectorJson.Read(ref reader, 3));

    public override void Write(Utf8JsonWriter writer, Vector3 v, JsonSerializerOptions options) =>
        VectorJson.Write(writer, [v.X, v.Y, v.Z]);
}

internal sealed class Vector2Converter : JsonConverter<Vector2>
{
    public override Vector2 Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        new(VectorJson.Read(ref reader, 2));

    public override void Write(Utf8JsonWriter writer, Vector2 v, JsonSerializerOptions options) =>
        VectorJson.Write(writer, [v.X, v.Y]);
}

/// <summary>One west-to-east line of ground heights.</summary>
internal readonly record struct HeightRow(float[] Heights);

internal sealed class HeightRowConverter : JsonConverter<HeightRow>
{
    public override HeightRow Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) =>
        new(VectorJson.Read(ref reader, TerrainTile.Points));

    public override void Write(Utf8JsonWriter writer, HeightRow row, JsonSerializerOptions options) =>
        VectorJson.Write(writer, row.Heights);
}

/// <summary>Text, numbers and booleans are plain JSON. Colours and references are {"color": …} and {"ref": …}.</summary>
internal sealed class PropertyBagConverter : JsonConverter<ImmutableSortedDictionary<string, PropertyValue>>
{
    public override ImmutableSortedDictionary<string, PropertyValue> Read(
        ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        if (document.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("Properties must be an object.");
        var bag = ImmutableSortedDictionary.CreateBuilder<string, PropertyValue>();
        foreach (var property in document.RootElement.EnumerateObject())
            bag[property.Name] = ReadValue(property.Name, property.Value);
        return bag.ToImmutable();
    }

    private static PropertyValue ReadValue(string name, JsonElement json)
    {
        switch (json.ValueKind)
        {
            case JsonValueKind.String: return new TextValue(json.GetString()!);
            case JsonValueKind.Number: return new NumberValue(json.GetDouble());
            case JsonValueKind.True or JsonValueKind.False: return new BoolValue(json.GetBoolean());
            case JsonValueKind.Object when json.EnumerateObject().Count() == 1:
                var inner = json.EnumerateObject().First();
                if (inner.Value.ValueKind != JsonValueKind.String) break;
                if (inner.Name == "color") return new ColorValue(inner.Value.GetString()!);
                if (inner.Name == "ref") return new ReferenceValue(inner.Value.GetString()!);
                break;
        }
        throw new JsonException(
            $"Property '{name}' must be text, a number, true/false, {{\"color\": \"#rrggbb\"}} or {{\"ref\": \"id\"}}.");
    }

    public override void Write(
        Utf8JsonWriter writer, ImmutableSortedDictionary<string, PropertyValue> bag, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var (name, value) in bag)
        {
            writer.WritePropertyName(name);
            switch (value)
            {
                case TextValue v: writer.WriteStringValue(v.Value); break;
                case NumberValue v: writer.WriteNumberValue(v.Value); break;
                case BoolValue v: writer.WriteBooleanValue(v.Value); break;
                case ColorValue v: WriteWrapped(writer, "color", v.Hex); break;
                case ReferenceValue v: WriteWrapped(writer, "ref", v.Id); break;
                default: throw new NotSupportedException($"Unknown property kind {value.GetType().Name}");
            }
        }
        writer.WriteEndObject();
    }

    private static void WriteWrapped(Utf8JsonWriter writer, string key, string value)
    {
        writer.WriteStartObject();
        writer.WriteString(key, value);
        writer.WriteEndObject();
    }
}
