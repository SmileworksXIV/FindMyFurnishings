using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FindMyFurnishings;

/// <summary>Top-level grouping of an entry. Stored per entry.</summary>
public enum Section
{
    PrivateEstate = 0,
    FreeCompany = 1,

    // 2 was SharedEstate, removed once shared estates stopped being indexed at all.
    // Inventory keeps its number so configs written before that still load correctly.
    Inventory = 3,
    Retainers = 4,
}

/// <summary>Where a furnishing was found. Ordered roughly by "how placed" it is.</summary>
public enum Spot
{
    IndoorPlaced,
    OutdoorPlaced,
    IndoorStoreroom,
    OutdoorStoreroom,
    Inventory,
    Saddlebag,
    Retainer,
    FreeCompanyChest,
}

public static class SpotNames
{
    /// <summary>Set down in the room or the yard, as opposed to sitting in storage.</summary>
    public static bool IsPlaced(Spot s) => s is Spot.IndoorPlaced or Spot.OutdoorPlaced;

    public static string Label(Spot s) => s switch
    {
        // One word for both, like the storeroom below: the house and its yard are
        // separate entries, so the heading already says which.
        Spot.IndoorPlaced     => "Placed",
        Spot.OutdoorPlaced    => "Placed",
        // One name for both. Interior and exterior are separate property entries already,
        // so repeating it on every row said nothing the heading had not.
        Spot.IndoorStoreroom  => "Storeroom",
        Spot.OutdoorStoreroom => "Storeroom",
        Spot.Inventory        => "Inventory",
        Spot.Saddlebag        => "Saddlebag",
        Spot.Retainer         => "Retainer",
        Spot.FreeCompanyChest => "FC chest",
        _                     => "Unknown",
    };
}

/// <summary>One furnishing in one place. A stored slot can hold several; a placed item is always one.</summary>
public sealed class Piece
{
    public uint ItemId { get; set; }
    public string Name { get; set; } = string.Empty;
    public uint IconId { get; set; }
    public int Quantity { get; set; } = 1;
    public Spot Where { get; set; }

    /// <summary>Dye applied to a placed piece. 0 means undyed; only placed items carry one.</summary>
    public byte Stain { get; set; }
    public string StainName { get; set; } = string.Empty;

    /// <summary>Free text for the container page, e.g. "Storeroom 3". Empty for placed items.</summary>
    public string Detail { get; set; } = string.Empty;
}

/// <summary>Identity of a property. Stored, because the index describes places you are not standing in.</summary>
public sealed class PropertyKey
{
    public ushort WorldId { get; set; }
    public ushort TerritoryTypeId { get; set; }
    public sbyte Ward { get; set; }
    public sbyte Plot { get; set; }
    public byte Division { get; set; }
    public short Room { get; set; }
    public bool IsApartment { get; set; }

    /// <summary>Stable key for storage. Not the display name: place names are localised, these numbers are not.</summary>
    public string Id =>
        $"w{WorldId}.t{TerritoryTypeId}.d{Division}.ward{Ward}.plot{Plot}.room{Room}";
}

/// <summary>What one property held when last looked at, and when.</summary>
public sealed class PropertySnapshot
{
    public PropertyKey Key { get; set; } = new();

    /// <summary>The default friendly name - "Apartment", "Personal Estate - Mist, ...".</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>The full address, which tells properties sharing a name apart.</summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>The yard, not the interior. Each has its own furnishings and its own entry.</summary>
    public bool Outdoors { get; set; }

    public Section Section { get; set; } = Section.PrivateEstate;

    /// <summary>Set once you choose a section yourself, so automatic filing leaves it alone.</summary>
    public bool SectionPinned { get; set; }

    /// <summary>The kind of estate, once a teleport entry confirmed it. Kept so an empty list later cannot undo it.</summary>
    public EstateType? Estate { get; set; }

    /// <summary>A name you gave it. Survives re-capture, since the address is what identifies the property.</summary>
    public string CustomName { get; set; } = string.Empty;

    /// <summary>The character who recorded this. Stored: relabelling at startup must not use whoever is logged in.</summary>
    public string Owner { get; set; } = string.Empty;

    /// <summary>The Free Company this belongs to. Stored for the same reason as <see cref="Owner"/>.</summary>
    public string FreeCompany { get; set; } = string.Empty;

    /// <summary>The rename if there is one, otherwise the address.</summary>
    public string Label => string.IsNullOrWhiteSpace(CustomName) ? DisplayName : CustomName;

    public DateTime TakenUtc { get; set; }
    public List<Piece> Pieces { get; set; } = new();

    /// <summary>Storeroom pages loaded when this was taken, so opening the storeroom later counts as new.</summary>
    public int StoreroomPagesLoaded { get; set; }

    /// <summary>Whether the placed-furniture containers had loaded. Without them the furniture itself is missing.</summary>
    public bool PlacedLoaded { get; set; }

    /// <summary>Whether the storeroom containers had loaded. Separate from placed: they arrive later.</summary>
    public bool StoreroomLoaded { get; set; }

    /// <summary>How many furnishings the containers have room for. Zero means the pages had not loaded.</summary>
    public int PlacedCapacity { get; set; }

    public int StoredCapacity { get; set; }

    /// <summary>Set when some storeroom pages had not loaded. The counts are incomplete and the window says so.</summary>
    public bool Partial { get; set; }
}

/// <summary>A non-housing container: your bags, saddlebag, or a retainer.</summary>
public sealed class HoldingSnapshot
{
    public string Id { get; set; } = string.Empty;

    /// <summary>The character this belongs to. Recorded at read time: a retainer's id does not say who hired them.</summary>
    public string Owner { get; set; } = string.Empty;

    /// <summary>Unused. Kept so older config files still load.</summary>
    public string FreeCompany { get; set; } = string.Empty;

    public string DisplayName { get; set; } = string.Empty;
    public Section Section { get; set; } = Section.Inventory;
    public DateTime TakenUtc { get; set; }
    public List<Piece> Pieces { get; set; } = new();
    public bool Partial { get; set; }
}

/// <summary>
/// How a character is written down: "Character Name (World)". The same name can exist on
/// every world, and names cannot contain brackets, so the world is safe to add and remove.
/// </summary>
public static class CharacterName
{
    public static string With(string name, string world) =>
        string.IsNullOrWhiteSpace(world) ? name : $"{name} ({world})";

    public static bool HasWorld(string label) =>
        label.EndsWith(')') && label.Contains(" (", System.StringComparison.Ordinal);

    /// <summary>The name without its world.</summary>
    public static string Bare(string label) =>
        HasWorld(label) ? label[..label.LastIndexOf(" (", System.StringComparison.Ordinal)] : label;

    /// <summary>The world, or empty where none was recorded.</summary>
    public static string World(string label) =>
        HasWorld(label)
            ? label[(label.LastIndexOf(" (", System.StringComparison.Ordinal) + 2)..^1]
            : string.Empty;

    /// <summary>Whether two characters could share a world. Unknown counts as possible, so old records stay visible.</summary>
    public static bool SameWorld(string a, string b)
    {
        var x = World(a);
        var y = World(b);
        return x.Length == 0 || y.Length == 0 || x == y;
    }

    /// <summary>"Character Name's inventory (World)" - the possessive goes on the name, not the world.</summary>
    public static string Owns(string label, string thing)
    {
        var world = World(label);
        return world.Length == 0 ? $"{label}'s {thing}" : $"{Bare(label)}'s {thing} ({world})";
    }
}

/// <summary>
/// The one housing limit the plugin has to be told. Chambers and apartments share their
/// containers with the estate loaded before them, and nothing readable says where a room's
/// share ends. If a patch raises what one holds, this is the only line to change.
/// </summary>
public static class RoomLimits
{
    public const int Slots = 150;
}

/// <summary>One row in the search results: a piece plus where it was found.</summary>
/// <param name="Source">"p:" plus a property's id, or "h:" plus a container's. A remembered line is tied to this.</param>
public sealed record Hit(string Source, string Location, DateTime TakenUtc, bool Partial, Piece Piece,
                         PlaceKind Kind = PlaceKind.Carried, string Owner = "");

/// <summary>What sort of place a row is in, which decides the colour it is written in.</summary>
public enum PlaceKind
{
    /// <summary>Bags and the saddlebag.</summary>
    Carried,
    Retainer,
    Owned,
    Company,
    Guest,
}

/// <summary>A text colour as three numbers from 0 to 1. A vector does not save to the config file reliably.</summary>
public sealed class TextColor
{
    public float R { get; set; } = 1f;
    public float G { get; set; } = 1f;
    public float B { get; set; } = 1f;

    public void Set(float r, float g, float b)
    {
        R = r;
        G = g;
        B = b;
    }
}

/// <summary>One ticked line: an item in one spot of one place. The same item elsewhere is a different line.</summary>
public sealed class WatchedLine
{
    public string Source { get; set; } = string.Empty;
    public uint ItemId { get; set; }
    public Spot Where { get; set; }
    public byte Stain { get; set; }
    public string Detail { get; set; } = string.Empty;

    /// <summary>Kept so the line can still be named after its snapshot has gone.</summary>
    public string Name { get; set; } = string.Empty;
    public uint IconId { get; set; }
}

/// <summary>A named set of furnishings. It holds which, never where: places are looked up each time it is shown.</summary>
public sealed class SavedList
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public List<SavedItem> Items { get; set; } = new();
}

/// <summary>Name and icon are kept so an item still reads properly with no copy recorded.</summary>
public sealed class SavedItem
{
    public uint ItemId { get; set; }
    public string Name { get; set; } = string.Empty;
    public uint IconId { get; set; }
}
