// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.QueryVariants;

// Complex types are values: two with the same content are equal, in C# as in the database.

/// <summary>A complex type.</summary>
public class Address
{
    public string City { get; set; } = "";
    public int Zip { get; set; }
    public string? Street { get; set; }

    /// <summary>A nested complex type that can be missing.</summary>
    public Geo? Geo { get; set; }

    public override bool Equals(object? obj)
        => obj is Address other && City == other.City && Zip == other.Zip && Street == other.Street && Equals(Geo, other.Geo);

    public override int GetHashCode()
        => HashCode.Combine(City, Zip, Street, Geo);
}

/// <summary>A complex type inside another.</summary>
public class Geo
{
    public int Lat { get; set; }
    public int? Lon { get; set; }

    public override bool Equals(object? obj)
        => obj is Geo other && Lat == other.Lat && Lon == other.Lon;

    public override int GetHashCode()
        => HashCode.Combine(Lat, Lon);
}

// Owned types are entities that belong to their owner, so they are equal only when they are the same.

/// <summary>An owned type in the columns of its owner.</summary>
public class Caller
{
    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public int Rank { get; set; }

    /// <summary>A nested owned type that can be missing.</summary>
    public Visit? Visit { get; set; }
}

/// <summary>An owned type inside another.</summary>
public class Visit
{
    public int Day { get; set; }
    public string? Purpose { get; set; }
}

/// <summary>An owned type that is always there.</summary>
public class Stamp
{
    public int By { get; set; }
    public string? Reason { get; set; }
}

/// <summary>An owned type in a table of its own.</summary>
public class Note
{
    public int Id { get; set; }
    public int Size { get; set; }
    public string? Text { get; set; }
    public bool IsPinned { get; set; }
}
