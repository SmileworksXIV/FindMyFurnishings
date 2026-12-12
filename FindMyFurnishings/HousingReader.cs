using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Info;
using Lumina.Excel.Sheets;

namespace FindMyFurnishings;

/// <summary>Reads the property you are standing in, the only one the client holds furnishing data for.</summary>
public sealed unsafe class HousingReader
{
    // The property's containers, found by name in the game's own enum, so a page added by
    // a later patch is picked up without a change here.

    /// <summary>Interior storerooms, in page order. The exterior ones are separate.</summary>
    private static readonly InventoryType[] InteriorStore = Pages("HousingInteriorStoreroom");

    private static readonly InventoryType[] ExteriorStore = Pages("HousingExteriorStoreroom");

    /// <summary>
    /// Items placed here, from the property's own containers. The furniture manager's table is
    /// not scoped to your estate: in a yard it holds every plot rendered around you.
    /// </summary>
    private static readonly InventoryType[] InteriorPlaced = Pages("HousingInteriorPlacedItems");

    private static readonly InventoryType[] ExteriorPlaced = Pages("HousingExteriorPlacedItems");

    /// <summary>Containers named this prefix plus a page number, in page order. An unnumbered first page is page one.</summary>
    private static InventoryType[] Pages(string prefix)
    {
        var found = new List<(int Page, InventoryType Type)>();

        foreach (var name in Enum.GetNames<InventoryType>())
        {
            if (!name.StartsWith(prefix, StringComparison.Ordinal)) continue;

            var tail = name[prefix.Length..];
            var page = 1;

            // Anything else after the prefix is a different container that merely starts
            // the same way, not a page of this one.
            if (tail.Length > 0 && !int.TryParse(tail, out page)) continue;

            found.Add((page, Enum.Parse<InventoryType>(name)));
        }

        found.Sort((x, y) => x.Page.CompareTo(y.Page));
        return found.ConvertAll(f => f.Type).ToArray();
    }

    private readonly FurnitureSheet sheet;
    private readonly IDataManager data;
    private readonly IPluginLog log;

    public HousingReader(FurnitureSheet sheet, IDataManager data, IPluginLog log)
    {
        this.sheet = sheet;
        this.data = data;
        this.log = log;
    }

    /// <summary>True in a property whose contents may be recorded. A house you are only visiting never is.</summary>
    public static bool CanIndexHere() => CanIndexHere(false, out _);

    /// <summary>
    /// Whether this property may be recorded, and why. The teleport list decides when it can:
    /// it lists the estates you hold and names a shared one as such. When it cannot place you,
    /// an open Housing window (opened only where you may edit) and then the game's permission
    /// check (indoors only) stand in.
    /// </summary>
    public static bool CanIndexHere(bool housingWindowOpen, out string why,
                                    bool allowShared = false)
    {
        why = "not in a property";

        var mgr = HousingManager.Instance();
        if (mgr == null) return false;
        if (!mgr->IsInside() && !mgr->IsOutside()) return false;

        var estate = EstateOf(mgr->GetCurrentHouseId().Id, out var diagnosis);

        if (estate == EstateType.SharedEstate && !allowShared)
        {
            why = "a shared estate - only estates you own are recorded";
            return false;
        }

        if (estate != null)
        {
            why = $"{estate} (teleport list)";
            return true;
        }

        if (housingWindowOpen)
        {
            why = "the Housing window is open, which the game allows only where you can edit";
            return true;
        }

        if (mgr->HasHousePermissions())
        {
            why = $"estate editing rights ({diagnosis})";
            return true;
        }

        why = $"not identified as yours ({diagnosis})";
        return false;
    }

    /// <summary>The identity of the property underfoot, without reading its contents.</summary>
    public static string CurrentKeyId(bool housingWindowOpen = false)
    {
        var mgr = HousingManager.Instance();
        // Identity only, so a shared estate is let through. The capture path does its own
        // gating and needs to know where you are standing.
        if (mgr == null || !CanIndexHere(housingWindowOpen, out _, allowShared: true))
            return string.Empty;

        return KeyOf(mgr).Id;
    }

    /// <summary>How many of this property's containers are loaded. They arrive once a housing window opens.</summary>
    public static int LoadedStoreroomPages(bool indoors)
    {
        var inv = InventoryManager.Instance();
        if (inv == null) return 0;

        var n = 0;
        foreach (var set in new[]
                 {
                     indoors ? InteriorPlaced : ExteriorPlaced,
                     indoors ? InteriorStore : ExteriorStore,
                 })
        {
            foreach (var t in set)
            {
                var c = inv->GetInventoryContainer(t);
                if (c != null && c->IsLoaded) n++;
            }
        }
        return n;
    }

    /// <summary>
    /// A cheap value that changes when the housing containers do. It reads only raw slot ids,
    /// so it can run several times a second. Unloaded pages count: one arriving is a change.
    /// </summary>
    public static long RawSignature(bool indoors)
    {
        var inv = InventoryManager.Instance();
        if (inv == null) return 0;

        long sig = 17;

        foreach (var set in new[]
                 {
                     indoors ? InteriorPlaced : ExteriorPlaced,
                     indoors ? InteriorStore : ExteriorStore,
                 })
        {
            foreach (var t in set)
            {
                var c = inv->GetInventoryContainer(t);
                if (c == null || !c->IsLoaded)
                {
                    sig = (sig * 31) + 1;
                    continue;
                }

                sig = (sig * 31) + c->Size + 2;

                for (var slot = 0; slot < c->Size; slot++)
                {
                    var item = c->GetInventorySlot(slot);
                    if (item == null || item->ItemId == 0) continue;

                    // Slot index included, so moving a piece from one page to another is a
                    // change even when the set of ids is identical.
                    sig += ((long)item->ItemId * 31) + ((long)slot << 17);
                }
            }
        }

        return sig;
    }

    /// <summary>Refuses to walk a list longer than this. A bad pointer should not hang the game.</summary>
    private const int MaxTeleportEntries = 512;

    /// <summary>Ward index, bits 0-5 of the packed house id's Data2 field.</summary>
    private static ushort WardOf(HouseId id) => (ushort)(id.Data2 & 0x3F);

    private static bool Filled(TeleportInfo* e) =>
        e->HouseId.Id != ulong.MaxValue && (byte)e->EstateType != 0xFF;

    /// <summary>
    /// The kind of estate, by the game's teleport list. Null when the list is missing or
    /// unfilled, which is common; naming then falls back to the address.
    /// </summary>
    public static EstateType? EstateHere() => EstateOf(CurrentHouseIdOrZero(), out _);

    private static ulong CurrentHouseIdOrZero()
    {
        var mgr = HousingManager.Instance();
        return mgr == null ? 0UL : mgr->GetCurrentHouseId().Id;
    }

    /// <summary>The last estate read, kept so the same house is not identified twice.</summary>
    private static ulong estateCacheId;
    private static short estateCacheRoom;
    private static EstateType? estateCacheValue;
    private static string estateCacheDiagnosis = string.Empty;
    private static DateTime estateCacheAt = DateTime.MinValue;

    /// <summary>
    /// The kind of estate a house id is, kept for a few seconds. The uncached lookup crashed
    /// the client mid-transition, and a property does not change what it is.
    /// </summary>
    public static EstateType? EstateOf(ulong houseId, out string diagnosis)
    {
        // Nowhere, so nothing to ask. A zero id was never cached, which had the game function
        // called from places with no property under them.
        if (houseId == 0)
        {
            diagnosis = "not in a property";
            return null;
        }

        // The room is part of the question: an answer worked out in the hall must not be
        // handed back a moment later in a chamber off it.
        var room = CurrentRoomOrZero();

        if (houseId == estateCacheId && room == estateCacheRoom
            && DateTime.UtcNow - estateCacheAt < TimeSpan.FromSeconds(10))
        {
            diagnosis = estateCacheDiagnosis;
            return estateCacheValue;
        }

        var answer = EstateOfUncached(houseId, room, out diagnosis);

        estateCacheId = houseId;
        estateCacheRoom = room;
        estateCacheValue = answer;
        estateCacheDiagnosis = diagnosis;
        estateCacheAt = DateTime.UtcNow;

        return answer;
    }

    private static short CurrentRoomOrZero()
    {
        var mgr = HousingManager.Instance();
        return mgr == null ? (short)0 : mgr->GetCurrentRoom();
    }

    private static EstateType? EstateOfUncached(ulong houseId, short room, out string diagnosis)
    {
        diagnosis = "no telepo";

        try
        {
            var telepo = Telepo.Instance();
            if (telepo == null) return null;

            // The vector this hands back, not the field: reading the field directly gave
            // a list of entries that were uniformly unset.
            var list = telepo->UpdateAetheryteList();
            if (list == null) { diagnosis = "update returned null"; return null; }

            var first = list->First;
            var last = list->Last;

            if (first == null || last == null || last < first)
            {
                diagnosis = "bad list bounds";
                return null;
            }

            var count = (int)(last - first);
            if (count <= 0) { diagnosis = "list empty"; return null; }
            if (count > MaxTeleportEntries) { diagnosis = $"list implausibly long ({count})"; return null; }

            var filled = 0;
            for (var i = 0; i < count; i++)
                if (Filled(first + i)) filled++;

            diagnosis = $"{count} entries, {filled} filled";
            if (filled == 0) return null;

            var here = new HouseId { Id = houseId };

            for (var i = 0; i < count; i++)
            {
                var e = first + i;
                if (!Filled(e)) continue;
                if (e->HouseId.Id == houseId) { diagnosis += ", exact match"; return e->EstateType; }
            }

            // Indoors the id carries the interior's territory, which no teleport entry has, so it
            // is compared again with the territory left out. Only a single match counts.
            var territoryBits = new HouseId { TerritoryTypeId = ushort.MaxValue }.Id;
            EstateType? loose = null;
            var looseMatches = 0;

            for (var i = 0; i < count; i++)
            {
                var e = first + i;
                if (!Filled(e)) continue;
                if ((e->HouseId.Id & ~territoryBits) != (houseId & ~territoryBits)) continue;

                loose = e->EstateType;
                looseMatches++;
            }

            if (looseMatches == 1)
            {
                diagnosis += ", match ignoring territory";
                return loose;
            }

            // A chamber is a numbered room that is not an apartment. Anything else unmatched is
            // simply not identified.
            if (room <= 0 || here.IsApartment)
            {
                diagnosis += ", no entry for this property and not in a chamber";
                return null;
            }

            // A chamber has no teleport entry. An unmatched room in the same world and ward as
            // exactly one estate you own is a chamber in it. Shared estates have no chambers.
            var candidates = 0;

            for (var i = 0; i < count; i++)
            {
                var e = first + i;
                if (!Filled(e)) continue;
                if (e->EstateType == EstateType.SharedEstate) continue;
                if (e->HouseId.WorldId != here.WorldId) continue;
                if (WardOf(e->HouseId) != WardOf(here)) continue;

                candidates++;
            }

            diagnosis += $", {candidates} owned estate(s) in this ward";
            if (candidates == 1) return EstateType.PersonalChambers;
        }
        catch (Exception ex)
        {
            diagnosis = $"threw: {ex.Message}";
        }

        return null;
    }

    /// <summary>True when the player is a guest on this estate, not an owner.</summary>
    public static bool IsSharedEstate() => EstateHere() == EstateType.SharedEstate;

    public static bool IsIndoors()
    {
        var mgr = HousingManager.Instance();
        return mgr != null && mgr->IsInside();
    }

    public PropertySnapshot? Capture(bool housingWindowOpen, bool allowShared = false)
    {
        var mgr = HousingManager.Instance();
        if (mgr == null || !CanIndexHere(housingWindowOpen, out _, allowShared)) return null;
        if (!allowShared && IsSharedEstate()) return null;

        var indoors = mgr->IsInside();
        var key = KeyOf(mgr);

        var snap = new PropertySnapshot
        {
            Key = key,
            Outdoors = !indoors,
            TakenUtc = DateTime.UtcNow,

            // Taken here, at the one moment it is certainly right: the character standing
            // in the room is the character whose room it is.
            Owner = Plugin.LocalPlayerName,
            FreeCompany = FreeCompanyName(),
        };
        Describe(snap, probeGame: true);

        // Only as many pages as this property can fill. The containers are shared across an
        // estate and its chambers, and pages past a chamber's allocation hold the hall's.
        var pages = PagesFor(snap.Estate);

        snap.PlacedLoaded = ReadContainers(indoors ? InteriorPlaced : ExteriorPlaced,
                                           indoors ? Spot.IndoorPlaced : Spot.OutdoorPlaced,
                                           snap, pages, out var placedSlots);
        snap.StoreroomLoaded = ReadContainers(indoors ? InteriorStore : ExteriorStore,
                                              indoors ? Spot.IndoorStoreroom
                                                      : Spot.OutdoorStoreroom, snap, pages,
                                              out var storedSlots);

        // Only when the pages actually answered. A capacity taken from containers that had
        // not loaded would read as zero room, which is worse than saying nothing.
        if (snap.PlacedLoaded) snap.PlacedCapacity = placedSlots;
        if (snap.StoreroomLoaded) snap.StoredCapacity = storedSlots;

        snap.Partial = !snap.PlacedLoaded || !snap.StoreroomLoaded;
        snap.StoreroomPagesLoaded = LoadedStoreroomPages(indoors);

        log.Debug($"[FMF] Container capacity at {snap.Address}: " +
                        $"{snap.PlacedCapacity} placed slots, {snap.StoredCapacity} stored slots " +
                        $"(estate={snap.Estate?.ToString() ?? "unknown"}).");

        log.Debug($"[FMF] Captured {snap.Pieces.Count:N0} pieces at {snap.Address} " +
                  $"(placed loaded: {snap.PlacedLoaded}, storeroom loaded: " +
                  $"{snap.StoreroomLoaded}).");
        return snap;
    }

    /// <summary>Slots per housing container page.</summary>
    private const int PageSize = 50;

    /// <summary>How many container pages are a property's own. A chamber holds 150, which is three.</summary>
    private static int PagesFor(EstateType? estate) => estate switch
    {
        // Rounded up, so an allowance that is not a whole number of pages still has its
        // last, partly-used page read.
        EstateType.PersonalChambers => (RoomLimits.Slots + PageSize - 1) / PageSize,
        EstateType.ApartmentRoom or EstateType.ApartmentBuilding
            => (RoomLimits.Slots + PageSize - 1) / PageSize,
        _ => int.MaxValue,
    };

    /// <returns>True if at least one of these containers had loaded.</returns>
    /// <param name="slots">Total room across the pages that answered.</param>
    private bool ReadContainers(InventoryType[] pages, Spot spot, PropertySnapshot snap,
                                int maxPages, out int slots)
    {
        slots = 0;

        var inv = InventoryManager.Instance();
        if (inv == null) return false;

        var any = false;
        var read = 0;

        foreach (var page in pages)
        {
            if (read >= maxPages) break;
            read++;

            var c = inv->GetInventoryContainer(page);
            // An unused page simply never loads; only whether ANY page answered matters.
            if (c == null || !c->IsLoaded) continue;

            any = true;
            slots += c->Size;

            for (var slot = 0; slot < c->Size; slot++)
            {
                var item = c->GetInventorySlot(slot);
                if (item == null || item->ItemId == 0) continue;
                if (!sheet.IsFurnishing(item->ItemId)) continue;

                snap.Pieces.Add(sheet.Make(item->ItemId, spot));
            }
        }

        return any;
    }

    private static PropertyKey KeyOf(HousingManager* mgr)
    {
        var id = mgr->GetCurrentHouseId();
        return new PropertyKey
        {
            WorldId = id.WorldId,
            TerritoryTypeId = id.TerritoryTypeId,
            Ward = mgr->GetCurrentWard(),
            Plot = mgr->GetCurrentPlot(),
            Division = mgr->GetCurrentDivision(),
            Room = mgr->GetCurrentRoom(),
            IsApartment = id.IsApartment,
        };
    }

    /// <summary>Names a property and files it under a section. Re-runnable, so old entries relabel without a visit.</summary>
    public void Describe(PropertySnapshot snap, bool probeGame = false)
    {
        var k = snap.Key;
        snap.Address = Address(k) + (snap.Outdoors ? " (yard)" : string.Empty);

        // Only the property underfoot may be probed. Stored entries rely on what was already
        // resolved, or each would inherit the estate type of wherever you stand.
        var estate = snap.Estate ?? (probeGame ? EstateHere() : null);
        if (estate != null) snap.Estate = estate;

        switch (estate)
        {
            case EstateType.PersonalEstate:
                // "Owned" is said outright. A guest estate is a private estate too, just
                // not yours, and in a flat list the word is what tells the two apart.
                snap.DisplayName = snap.Outdoors ? "Private Estate Yard (Owned)" : "Private Estate (Owned)";
                if (!snap.SectionPinned) snap.Section = Section.PrivateEstate;
                return;

            case EstateType.FreeCompanyEstate:
                // No company name: the address says which house it is. "Free Company" is not
                // repeated either, since it sits under that heading wherever it is listed.
                snap.DisplayName = snap.Outdoors ? "Estate Yard" : "Estate Hall";
                if (!snap.SectionPinned) snap.Section = Section.FreeCompany;
                return;

            case EstateType.PersonalChambers:
                // What the game calls them, and no name: they sit in their owner's section.
                snap.DisplayName = "Private Chambers";
                if (!snap.SectionPinned) snap.Section = Section.FreeCompany;
                return;

            case EstateType.SharedEstate:
                // Somebody else's house, named for where it is and nothing more. The owner's name
                // is deliberately never recorded.
                snap.DisplayName = snap.Address;
                if (!snap.SectionPinned) snap.Section = Section.PrivateEstate;
                return;

            case EstateType.ApartmentRoom:
            case EstateType.ApartmentBuilding:
                // No name on it. It already sits inside its owner's section of the list.
                snap.DisplayName = "Apartment";
                if (!snap.SectionPinned) snap.Section = Section.PrivateEstate;
                return;
        }

        // No teleport entry matched. What the address alone can still settle:
        if (k.IsApartment)
        {
            snap.DisplayName = "Apartment";
            if (!snap.SectionPinned) snap.Section = Section.PrivateEstate;
            return;
        }

        // A room that is not an apartment is a chamber inside a Free Company house.
        if (k.Room > 0)
        {
            snap.DisplayName = "Private Chambers";
            if (!snap.SectionPinned) snap.Section = Section.FreeCompany;
            return;
        }

        // Without the teleport list nothing says whether a plot is personal, Free Company or
        // shared. Personal is the common case; the section is editable because this is a guess.
        snap.DisplayName = snap.Outdoors ? "Estate Yard" : "Estate Hall";
        if (!snap.SectionPinned) snap.Section = Section.PrivateEstate;
    }

    /// <summary>The logged-in character's Free Company. Empty when not loaded or none: "do not claim to know".</summary>
    public static string FreeCompanyName() => Company(out var name, out _) ? name : string.Empty;

    private static bool Company(out string name, out ulong id)
    {
        name = string.Empty;
        id = 0;

        try
        {
            var info = InfoModule.Instance();
            if (info == null) return false;

            var proxy = (InfoProxyFreeCompany*)info->GetInfoProxyById(InfoProxyId.FreeCompany);
            if (proxy == null || proxy->Id == 0) return false;

            name = proxy->NameString;
            id = proxy->Id;
            return !string.IsNullOrWhiteSpace(name);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>District, ward, and whichever of plot or room applies.</summary>
    private string Address(PropertyKey k)
    {
        var parts = new List<string> { District(k.TerritoryTypeId) };

        // The game counts wards and plots from zero and its windows from one, so both are
        // shifted for display. The stored key keeps the game's numbers. Negative means "not on one".
        if (k.Ward >= 0) parts.Add($"Ward {k.Ward + 1}");
        if (k.Division == 2) parts.Add("Subdivision");

        if (k.IsApartment)
            parts.Add(k.Room > 0 ? $"Apartment {k.Room}" : "Apartment");
        else if (k.Room > 0)
            parts.Add($"Room {k.Room}");
        else if (k.Plot >= 0)
            parts.Add($"Plot {k.Plot + 1}");

        return string.Join(", ", parts);
    }

    /// <summary>The name of a world, or empty if the sheet has nothing for that id.</summary>
    public string WorldName(ushort worldId)
    {
        try
        {
            if (data.GetExcelSheet<World>().TryGetRow(worldId, out var row))
                return row.Name.ExtractText();
        }
        catch (Exception ex)
        {
            log.Warning($"[FMF] Could not name world {worldId}: {ex.Message}");
        }

        return string.Empty;
    }

    private string District(ushort territoryTypeId)
    {
        try
        {
            if (data.GetExcelSheet<TerritoryType>().TryGetRow(territoryTypeId, out var row))
            {
                var name = row.PlaceName.Value.Name.ExtractText();
                if (!string.IsNullOrEmpty(name)) return name;
            }
        }
        catch (Exception ex)
        {
            log.Warning($"[FMF] Could not name territory {territoryTypeId}: {ex.Message}");
        }

        return $"Territory {territoryTypeId}";
    }
}
