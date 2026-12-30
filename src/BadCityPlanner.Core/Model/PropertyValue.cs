namespace BadCityPlanner.Core.Model;

/// <summary>Value of a custom property. See docs/world-format.md for how each kind is saved.</summary>
public abstract record PropertyValue;
public sealed record TextValue(string Value) : PropertyValue;
public sealed record NumberValue(double Value) : PropertyValue;
public sealed record BoolValue(bool Value) : PropertyValue;
/// <summary>A "#rrggbb" colour.</summary>
public sealed record ColorValue(string Hex) : PropertyValue;
/// <summary>Points at another entity by ID.</summary>
public sealed record ReferenceValue(string Id) : PropertyValue;
