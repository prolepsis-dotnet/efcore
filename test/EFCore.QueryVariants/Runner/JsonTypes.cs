// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.QueryVariants;

// Types that are mapped to JSON columns.

/// <summary>A complex type in a JSON column, with primitive and complex collections.</summary>
public class Profile
{
    public string Theme { get; set; } = "";
    public int Size { get; set; }
    public int? Level { get; set; }
    public List<int> Marks { get; set; } = [];
    public string[] Words { get; set; } = [];
    public Spot? Origin { get; set; }
    public List<Entry> Entries { get; set; } = [];

    public override bool Equals(object? obj)
        => obj is Profile other && Theme == other.Theme && Size == other.Size && Level == other.Level && Marks.SequenceEqual(other.Marks)
            && Words.SequenceEqual(other.Words) && Equals(Origin, other.Origin) && Entries.SequenceEqual(other.Entries);

    public override int GetHashCode()
        => HashCode.Combine(Theme, Size, Level, Marks.Count, Words.Length, Origin, Entries.Count);
}

/// <summary>A complex type inside a JSON column.</summary>
public class Spot
{
    public int X { get; set; }
    public int? Y { get; set; }

    public override bool Equals(object? obj)
        => obj is Spot other && X == other.X && Y == other.Y;

    public override int GetHashCode()
        => HashCode.Combine(X, Y);
}

/// <summary>An element of a complex collection.</summary>
public class Entry
{
    public string Key { get; set; } = "";
    public int Value { get; set; }
    public int? Extra { get; set; }

    public override bool Equals(object? obj)
        => obj is Entry other && Key == other.Key && Value == other.Value && Extra == other.Extra;

    public override int GetHashCode()
        => HashCode.Combine(Key, Value, Extra);
}

/// <summary>An owned type in a JSON column.</summary>
public class Meta
{
    public int Version { get; set; }
    public string? Source { get; set; }
    public Tag? Main { get; set; }
    public List<Tag> Tags { get; set; } = [];
    public List<int> Numbers { get; set; } = [];
}

/// <summary>An owned type inside a JSON column.</summary>
public class Tag
{
    public string Name { get; set; } = "";
    public int Weight { get; set; }
}

/// <summary>An element of an owned collection in a JSON column.</summary>
public class Alert
{
    public int Severity { get; set; }
    public string? Text { get; set; }
    public List<int> Codes { get; set; } = [];
}
