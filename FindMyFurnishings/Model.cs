using System;
using System.Collections.Generic;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FindMyFurnishings;

/// <summary>
/// Top-level grouping of an entry. Stored per entry.
/// </summary>
public enum Section
{
    PrivateEstate = 0,
    FreeCompany = 1,

    // 2 was SharedEstate, removed once shared estates stopped being indexed at all.
    // Inventory keeps its number so configs written before that still load correctly.
    Inventory = 3,
    Retainers = 4,
}

public static class SectionNames
{
    public static readonly Section[] All =
        [Section.PrivateEstate, Section.FreeCompany, Section.Inventory, Section.Retainers];

    public static string Label(Section s) => s switch
    {
        Section.PrivateEstate => "Private Estates",
        Section.FreeCompany   => "Free Company",
        Section.Inventory     => "Inventory",
        Section.Retainers     => "Retainers",
        _                     => "Other",
    };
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

/// <summary>
/// One furnishing in one place. Quantity matters for stored items - a storeroom slot can
/// hold several of the same chair - while a placed item is always a single object.
/// </summary>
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

/// <summary>
/// Identity of a property. Stored rather than recomputed, because the whole point of the
/// index is to describe places you are not currently standing in.
/// </summary>
public sealed class PropertyKey
{
    public ushort WorldId { get; set; }
    public ushort TerritoryTypeId { get; set; }
    public sbyte Ward { get; set; }
    public sbyte Plot { get; set; }
    public byte Division { get; set; }
    public short Room { get; set; }
    public bool IsApartment { get; set; }

    /// <summary>
    /// Stable identity for dictionary storage. Deliberately not the display name: place
    /// names are localised and can change, whereas these numbers address the plot itself.
    /// </summary>
    public string Id =>
        $"w{WorldId}.t{TerritoryTypeId}.d{Division}.ward{Ward}.plot{Plot}.room{Room}";
}

/// <summary>
/// Everything one property held the last time it was looked at. Dated, because the
/// game only holds furnishing data for the property you are standing in.
/// </summary>
public sealed class PropertySnapshot
{
    public PropertyKey Key { get; set; } = new();

    /// <summary>The default friendly name - "Apartment", "Personal Estate - Mist, ...".</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// The full address. Several properties can share a name, and this tells them apart.
    /// </summary>
    public string Address { get; set; } = string.Empty;

    /// <summary>
    /// The yard rather than the interior. They are separate places with separate
    /// furnishings, so they are separate entries and have to be told apart by name.
    /// </summary>
    public bool Outdoors { get; set; }

    public Section Section { get; set; } = Section.PrivateEstate;

    /// <summary>
    /// Set once you choose a section yourself. Automatic filing then leaves it alone -
    /// without this, relabelling on startup quietly undid the choice on every launch.
    /// </summary>
    public bool SectionPinned { get; set; }

    /// <summary>
    /// What the game calls this kind of estate, once a teleport entry has confirmed it.
    /// Kept so a later visit cannot undo a correct name just because the teleport list
    /// happened to be empty at that moment.
    /// </summary>
    public EstateType? Estate { get; set; }

    /// <summary>
    /// A name you gave it. Survives re-capture - the address is what identifies the
    /// property, so a rename is yours to keep however many times the contents change.
    /// </summary>
    public string CustomName { get; set; } = string.Empty;

    /// <summary>
    /// The character who recorded this. Stored, because relabelling runs at startup across
    /// every property and must not use whoever is logged in then.
    /// </summary>
    public string Owner { get; set; } = string.Empty;

    /// <summary>
    /// The Free Company this belongs to, for company property. Stored at capture time for
    /// the same reason as <see cref="Owner"/>.
    /// </summary>
    public string FreeCompany { get; set; } = string.Empty;

    /// <summary>The rename if there is one, otherwise the address.</summary>
    public string Label => string.IsNullOrWhiteSpace(CustomName) ? DisplayName : CustomName;

    public DateTime TakenUtc { get; set; }
    public List<Piece> Pieces { get; set; } = new();

    /// <summary>
    /// How many storeroom pages had arrived when this was taken. Kept so that opening the
    /// storeroom later can be recognised as new information rather than a repeat visit.
    /// </summary>
    public int StoreroomPagesLoaded { get; set; }

    /// <summary>
    /// Whether the placed-furniture containers had loaded. A snapshot without them is
    /// missing the furniture itself, not merely incomplete.
    /// </summary>
    public bool PlacedLoaded { get; set; }

    /// <summary>Whether the storeroom containers had loaded. Separate from placed: they arrive later.</summary>
    public bool StoreroomLoaded { get; set; }

    /// <summary>
    /// How many furnishings this property's containers have room for, counted from the
    /// containers themselves. Zero means the pages had not loaded.
    /// </summary>
    public int PlacedCapacity { get; set; }

    public int StoredCapacity { get; set; }

    /// <summary>
    /// Set when some storeroom pages had not loaded at snapshot time. The counts are then
    /// known to be incomplete, and the UI says so rather than implying the room is empty.
    /// </summary>
    public bool Partial { get; set; }
}

/// <summary>A non-housing container: your bags, saddlebag, or a retainer.</summary>
public sealed class HoldingSnapshot
{
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// The character this belongs to. Recorded at read time, because a retainer's id does
    /// not say who hired them.
    /// </summary>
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
/// How a character is written down: "Character Name (World)".
/// 
/// The same name can exist on every world, so the home world is part of what
/// everything is filed under. Character names cannot contain brackets, which makes the
/// world safe to append and to take off again.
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

    /// <summary>
    /// Whether two characters could be on the same world. Unknown counts as possible, so
    /// a record made before worlds were kept is not hidden from anybody.
    /// </summary>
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
/// The one housing limit the plugin has to be told.
/// 
/// Private Chambers and apartments share their containers with whatever estate was
/// loaded before them, and the pages past their own allowance hold that estate's
/// furniture. Nothing readable says where a room's share ends. If a patch raises what
/// a chamber or apartment holds, this is the only line to change.
/// </summary>
public static class RoomLimits
{
    public const int Slots = 150;
}

/// <summary>One row in the search results: a piece plus where it was found.</summary>
/// <param name="Source">
/// Which snapshot the piece came from: "p:" plus a property's id, or "h:" plus a
/// container's. A remembered line is tied to this, not to the name on screen.
/// </param>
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

/// <summary>
/// A text colour, as three plain numbers from 0 to 1. Not a vector: those are written to
/// the config file as fields, which not everything that reads the file back understands.
/// </summary>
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

/// <summary>
/// One ticked line: an item in one spot of one place. The same item somewhere else is a
/// different line, and has a tick box of its own.
/// </summary>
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

/// <summary>
/// A named set of furnishings, kept for later. It holds which furnishings, never where
/// they were - the places are looked up fresh every time the list is shown, so a list
/// cannot go out of date when something is moved.
/// </summary>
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
