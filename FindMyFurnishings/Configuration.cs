using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Configuration;
using Dalamud.Plugin;

namespace FindMyFurnishings;

public class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 3;

    /// <summary>Every property ever visited, keyed by PropertyKey.Id.</summary>
    public Dictionary<string, PropertySnapshot> Properties { get; set; } = new();

    /// <summary>Bags, saddlebags and retainers, keyed by their own id.</summary>
    public Dictionary<string, HoldingSnapshot> Holdings { get; set; } = new();

    /// <summary>Hide anything already placed. Remembered between sessions.</summary>
    public bool SearchStoredOnly { get; set; }

    /// <summary>The old sort setting. Read once by <see cref="MigrateSort"/>, then left at -1.</summary>
    public int SearchSort { get; set; }

    /// <summary>How one furnishing's places are ordered: 0 stored first, 1 quantity high to low, 2 low to high.</summary>
    public int SortWithin { get; set; }

    /// <summary>Carries the old sort setting over, once.</summary>
    /// <returns>True when something changed and the config wants saving.</returns>
    public bool MigrateSort()
    {
        if (SearchSort < 0) return false;

        SortWithin = SearchSort switch { 3 => 1, 4 => 2, _ => 0 };
        SearchSort = -1;
        return true;
    }

    /// <summary>List each furnishing's places in the Settings character order, before "Sort by" applies.</summary>
    public bool CharacterPriority { get; set; }

    /// <summary>Show the Character column in search results, Remembered and saved lists.</summary>
    public bool ShowCharacterColumn { get; set; } = true;

    /// <summary>Characters left out of a search. Stored as the ones switched off, so a new character is included.</summary>
    public List<string> SearchExcluded { get; set; } = new();

    /// <summary>Private estates, apartments and Private Chambers.</summary>
    public bool SearchOwnedEstates { get; set; } = true;

    /// <summary>Estates you have editing rights to but do not own.</summary>
    public bool SearchGuestEstates { get; set; } = true;

    /// <summary>The Free Company's hall and yard. Not its chambers - those are yours.</summary>
    public bool SearchCompanyEstates { get; set; } = true;

    /// <summary>Show indoor furnishings in search results and saved lists.</summary>
    public bool ShowIndoorItems { get; set; } = true;

    /// <summary>Show outdoor furnishings in search results and saved lists.</summary>
    public bool ShowOutdoorItems { get; set; } = true;

    /// <summary>Collapse identical rows into one with a count.</summary>
    public bool StackIdentical { get; set; } = true;

    /// <summary>Characters in the player's chosen order, as "Name (World)". Orders the Furnishings tab and sidebar.</summary>
    public List<string> CharacterOrder { get; set; } = new();

    /// <summary>The old remembered list, by item id. Made into lines once by <see cref="MigrateWatched"/>, then left empty.</summary>
    public List<uint> Watched { get; set; } = new();

    /// <summary>Lines you are collecting: the copies you have ticked to fetch.</summary>
    public List<WatchedLine> WatchedLines { get; set; } = new();

    /// <summary>How many lines the list holds.</summary>
    public const int WatchLimit = 50;

    // --- Row colours. Storeroom wins: a stored piece is written in the storeroom colour
    // --- wherever it is, and the other four apply to pieces that are not stored.
    public TextColor ColorStoreroom { get; set; } = new() { R = 1f, G = 1f, B = 0f };
    public TextColor ColorInventory { get; set; } = new();
    public TextColor ColorRetainers { get; set; } = new();
    public TextColor ColorOwned { get; set; } = new();
    public TextColor ColorCompany { get; set; } = new();
    public TextColor ColorGuest { get; set; } = new();

    /// <summary>Stored yellow, the rest white.</summary>
    public void ResetColors()
    {
        ColorStoreroom.Set(1f, 1f, 0f);
        ColorInventory.Set(1f, 1f, 1f);
        ColorRetainers.Set(1f, 1f, 1f);
        ColorOwned.Set(1f, 1f, 1f);
        ColorCompany.Set(1f, 1f, 1f);
        ColorGuest.Set(1f, 1f, 1f);
    }

    /// <summary>Remembered lists kept by name, on the Saved Lists tab.</summary>
    public List<SavedList> SavedLists { get; set; } = new();

    /// <summary>Keeps the remembered list as a new saved list.</summary>
    /// <returns>The new list, or null when nothing is ticked.</returns>
    public SavedList? SaveWatchedAsList()
    {
        if (WatchedLines.Count == 0) return null;

        var list = NewList();

        foreach (var w in WatchedLines)
            if (list.Items.All(i => i.ItemId != w.ItemId))
                list.Items.Add(new SavedItem { ItemId = w.ItemId, Name = w.Name, IconId = w.IconId });

        SavedLists.Add(list);
        return list;
    }

    /// <summary>Adds the remembered list to an existing saved list, skipping what it already holds.</summary>
    /// <returns>How many were new to the list.</returns>
    public int AddWatchedToList(SavedList list)
    {
        var added = 0;

        foreach (var w in WatchedLines)
        {
            if (list.Items.Any(i => i.ItemId == w.ItemId)) continue;

            list.Items.Add(new SavedItem { ItemId = w.ItemId, Name = w.Name, IconId = w.IconId });
            added++;
        }

        return added;
    }

    /// <summary>An empty list under the next free "List N" name. Not added to the saved lists.</summary>
    private SavedList NewList()
    {
        var n = SavedLists.Count + 1;
        while (SavedLists.Any(l => l.Name == $"List {n}")) n++;

        return new SavedList { Id = Guid.NewGuid().ToString("N"), Name = $"List {n}" };
    }

    /// <summary>A new saved list holding one furnishing.</summary>
    public SavedList NewListWith(Piece piece)
    {
        var list = NewList();
        list.Items.Add(new SavedItem { ItemId = piece.ItemId, Name = piece.Name, IconId = piece.IconId });
        SavedLists.Add(list);
        return list;
    }

    /// <summary>Puts a furnishing on a saved list, or takes it off if it is already there.</summary>
    public void ToggleOnList(SavedList list, Piece piece)
    {
        if (list.Items.RemoveAll(i => i.ItemId == piece.ItemId) > 0) return;

        list.Items.Add(new SavedItem { ItemId = piece.ItemId, Name = piece.Name, IconId = piece.IconId });
    }

    /// <summary>Where this piece sits in the list, or -1. Compared field by field: it is asked once per row.</summary>
    public int FindWatched(string source, Piece p)
    {
        for (var i = 0; i < WatchedLines.Count; i++)
        {
            var w = WatchedLines[i];
            if (w.ItemId == p.ItemId && w.Where == p.Where && w.Stain == p.Stain
                && w.Detail == p.Detail && w.Source == source)
                return i;
        }

        return -1;
    }

    public bool IsWatched(string source, Piece p) => FindWatched(source, p) >= 0;

    /// <returns>False when the list is full and the line was not added.</returns>
    public bool ToggleWatched(string source, Piece p)
    {
        var at = FindWatched(source, p);
        if (at >= 0)
        {
            WatchedLines.RemoveAt(at);
            return true;
        }

        if (WatchedLines.Count >= WatchLimit) return false;

        AddWatched(source, p);
        return true;
    }

    private void AddWatched(string source, Piece p) =>
        WatchedLines.Add(new WatchedLine
        {
            Source = source,
            ItemId = p.ItemId,
            Where = p.Where,
            Stain = p.Stain,
            Detail = p.Detail,
            Name = p.Name,
            IconId = p.IconId,
        });

    /// <summary>Turns an old item-id list into lines: every place each item currently sits.</summary>
    public bool MigrateWatched()
    {
        if (Watched.Count == 0) return false;

        var ids = new HashSet<uint>(Watched);

        foreach (var p in Properties.Values)
        {
            var source = "p:" + p.Key.Id;
            foreach (var piece in p.Pieces)
                if (ids.Contains(piece.ItemId) && !IsWatched(source, piece))
                    AddWatched(source, piece);
        }

        foreach (var h in Holdings.Values)
        {
            var source = "h:" + h.Id;
            foreach (var piece in h.Pieces)
                if (ids.Contains(piece.ItemId) && !IsWatched(source, piece))
                    AddWatched(source, piece);
        }

        Watched.Clear();
        return true;
    }

    /// <summary>Confirm each automatic recording in chat. /fmf here and anything that went wrong still speak.</summary>
    public bool AnnounceCaptures { get; set; } = true;

    /// <summary>Also record estates you only have editing rights on. Never records whose estate it is.</summary>
    public bool RecordSharedEstates { get; set; } = true;

    /// <summary>Record the Free Company's hall and yard. Private Chambers are your own and always recorded.</summary>
    public bool RecordCompanyEstates { get; set; } = true;

    /// <summary>Which Free Company each character is in, so a hall appears under everyone in it. Local, never shown.</summary>
    public Dictionary<string, string> CompanyOf { get; set; } = new();

    /// <summary>Flag a snapshot as worth refreshing once it is this old. 0 disables the hint.</summary>
    public int StaleAfterDays { get; set; } = 30;

    /// <summary>Bumped on every write, so the window knows its cached work is out of date. Static, so never saved.</summary>
    public static int Revision;

    public void Save(IDalamudPluginInterface pi)
    {
        Revision++;

        pi.SavePluginConfig(this);
    }

    public void Forget(string propertyId) => Properties.Remove(propertyId);

    public void ForgetEverything()
    {
        Properties.Clear();
        Holdings.Clear();
    }

    public bool IsStale(DateTime takenUtc) =>
        StaleAfterDays > 0 && (DateTime.UtcNow - takenUtc).TotalDays >= StaleAfterDays;
}
