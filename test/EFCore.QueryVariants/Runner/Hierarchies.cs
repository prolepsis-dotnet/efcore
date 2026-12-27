// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.EntityFrameworkCore.QueryVariants;

// Three hierarchies, one for each way to map them. Columns are never shared between sibling types: a cast to the wrong type would then give
// the other type's value, which C# can't.

/// <summary>The root of a TPH hierarchy.</summary>
public class Asset
{
    public int Id { get; set; }
    public int Cost { get; set; }
    public string? Label { get; set; }
    public bool Retired { get; set; }
    public int? OwnerId { get; set; }
    public Agent? Owner { get; set; }

    /// <summary>A complex type in a TPH hierarchy.</summary>
    public Geo? Place { get; set; }
}

public class Device : Asset
{
    public List<int> Ports { get; set; } = [];
    public int Memory { get; set; }
    public string? Serial { get; set; }
}

public class Laptop : Device
{
    public int Battery { get; set; }
    public bool IsDocked { get; set; }
}

public class Licence : Asset
{
    public int Seats { get; set; }
    public int? Expires { get; set; }

    /// <summary>From a type in one hierarchy to a type in another.</summary>
    public int? VendorId { get; set; }

    public Company? Vendor { get; set; }

    /// <summary>An owned type on a derived type.</summary>
    public Stamp? Terms { get; set; }
}

/// <summary>The root of a TPT hierarchy.</summary>
public class Party
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int Rating { get; set; }
}

public class Person : Party
{
    public List<string> Hobbies { get; set; } = [];
    public int Age { get; set; }
    public string? Nickname { get; set; }
    public int? EmployerId { get; set; }
    public Company? Employer { get; set; }

    /// <summary>A complex type on a derived type of a TPT hierarchy.</summary>
    public Address? Home { get; set; }
}

public class Company : Party
{
    public int Employees { get; set; }
    public List<Person> Staff { get; set; } = [];

    /// <summary>A collection of a derived type.</summary>
    public List<Licence> Licences { get; set; } = [];

    public List<Note> Offices { get; set; } = [];
}

/// <summary>The abstract root of a TPC hierarchy.</summary>
public abstract class Payment
{
    public int Id { get; set; }
    public int TicketId { get; set; }
    public int Amount { get; set; }
    public string? Note { get; set; }
}

public class Card : Payment
{
    public int Last { get; set; }
    public int? Fee { get; set; }

    /// <summary>A complex type on a derived type of a TPC hierarchy.</summary>
    public Geo? Limit { get; set; }
}

public class Transfer : Payment
{
    public string? Reference { get; set; }
    public int? PayerId { get; set; }
    public Party? Payer { get; set; }
}
