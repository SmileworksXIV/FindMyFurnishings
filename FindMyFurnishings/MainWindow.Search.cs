using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FindMyFurnishings;

/// <summary>The Search tab: the sidebar, the view options, and finding what matches.</summary>
public sealed partial class MainWindow
{
    /// <summary>The search box and view options on the left; the Remembered list and the results beside them.</summary>
    private void DrawSearch() => WithSidebar("search", DrawSearchSide, DrawSearchMain);

    /// <summary>The search box and, under it, what is in the index or what was found.</summary>
    private void DrawSearchSide()
    {
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##q", "Search furnishings...", ref search, 100);

        var searching = !string.IsNullOrWhiteSpace(search);

        // Cached: this runs on every frame the window is open.
        Refresh(searching ? search : string.Empty);

        if (!searching)
        {
            var places = Cfg.Properties.Count;
            var pieces = Cfg.Properties.Values.Sum(p => p.Pieces.Count)
                       + Cfg.Holdings.Values.Sum(h => h.Pieces.Count);

            ImGui.TextWrapped($"{pieces:N0} {(pieces == 1 ? "furnishing" : "furnishings")} indexed across {places} " +
                              $"{(places == 1 ? "property" : "properties")} and " +
                              $"{Cfg.Holdings.Count} other " +
                              $"{(Cfg.Holdings.Count == 1 ? "container" : "containers")}.");
            WrappedDisabled("Type above to search for furnishings across all recorded estates " +
                            "and containers.");
        }
        else
        {
            var hits = cachedHits;
            var hidden = cachedHidden;
            var line = $"{hits.Count:N0} {(hits.Count == 1 ? "match" : "matches")}.";

            if (hidden > 0)
                WrappedColored(Warn,
                    line + $" {hidden:N0} placed {(hidden == 1 ? "furnishing is" : "furnishings are")} " +
                           "hidden by \"View stored items only\".");
            else
                ImGui.TextDisabled(line);
        }

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.Spacing();
    }

    private void DrawSearchMain()
    {
        DrawRemembered();

        if (string.IsNullOrWhiteSpace(search)) return;

        var hits = cachedHits;
        var hidden = cachedHidden;

        // Said whether or not anything else matched: the copy someone is looking for may
        // be the one in a character they unticked last week.
        if (cachedOutOfScope > 0)
            WrappedColored(Warn,
                $"{cachedOutOfScope:N0} more {(cachedOutOfScope == 1 ? "match is" : "matches are")} " +
                "hidden by what is unticked under \"Search in\" on the left.");

        if (hits.Count == 0)
        {
            if (hidden > 0)
                WrappedColored(Warn,
                    (hidden == 1 ? "The only match is placed." : $"All {hidden:N0} matches are placed.") +
                    " Untick \"View stored items only\" to see where.");
            else
                WrappedDisabled(Cfg.SearchStoredOnly
                    ? "Nothing stored matching that, and nothing placed either."
                    : "No matches in anything recorded so far.");

            return;
        }

        DrawTable("##hits", () => hits, showLocation: true);
    }

    /// <summary>Case-insensitive substring match over every snapshot. Prefix matches sort first: "bed" lists beds first.</summary>
    private List<Hit> cachedHits = new();
    private int cachedHidden;

    /// <summary>Matches in a character or kind of estate that "Search in" has switched off.</summary>
    private int cachedOutOfScope;
    private string cachedQuery = "\u0000";
    private bool cachedFilter;
    private int cachedRevision = -1;

    // The "Sort by" choices, as stored in the config.
    private const int SortStoredFirst = 0;
    private const int SortQuantityHigh = 1;
    private const int SortQuantityLow = 2;

    private static readonly string[] SortNames =
    [
        "Stored Items First",
        "Quantity (High -> Low)",
        "Quantity (Low -> High)",
    ];

    /// <summary>Which of a furnishing's places comes first. Furnishings themselves are always listed by name.</summary>
    private int Sort => Cfg.SortWithin >= 0 && Cfg.SortWithin < SortNames.Length ? Cfg.SortWithin : SortStoredFirst;

    private void Refresh(string q)
    {
        if (cachedQuery == q && cachedFilter == Cfg.SearchStoredOnly
            && cachedRevision == Configuration.Revision)
            return;

        cachedQuery = q;
        cachedFilter = Cfg.SearchStoredOnly;
        cachedRevision = Configuration.Revision;

        cachedOutOfScope = 0;
        searchEpoch++;
        cachedHits = q.Length == 0 ? new List<Hit>() : Find(q, out cachedHidden, out cachedOutOfScope);
        if (q.Length == 0) cachedHidden = 0;
    }

    /// <param name="hiddenByFilter">How many matches "View stored items only" held back.</param>
    /// <param name="outOfScope">How many matches sit somewhere "Search in" has switched off.</param>
    private List<Hit> Find(string q, out int hiddenByFilter, out int outOfScope)
    {
        var skipped = 0;

        var needle = q.Trim();
        var hits = new List<Hit>();
        var hiding = Cfg.SearchStoredOnly;
        var hidden = 0;

        void Consider(string source, string label, DateTime taken, bool partial, Piece piece,
                      bool inScope, PlaceKind kind, string owner)
        {
            if (!piece.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)) return;

            if (!inScope || !TypeShown(piece.ItemId))
            {
                skipped++;
                return;
            }

            if (hiding && SpotNames.IsPlaced(piece.Where))
            {
                hidden++;
                return;
            }

            hits.Add(new Hit(source, label, taken, partial, piece, kind, owner));
        }

        var companyEstates = SearchableCompanyEstates();

        foreach (var p in Cfg.Properties.Values)
        {
            var inScope = Searchable(p, companyEstates);

            var source = "p:" + p.Key.Id;
            foreach (var piece in p.Pieces)
                Consider(source, p.Label, p.TakenUtc, p.Partial, piece, inScope, KindOf(p), p.Owner);
        }

        foreach (var h in Cfg.Holdings.Values)
        {
            var inScope = Searchable(h);

            var source = "h:" + h.Id;
            foreach (var piece in h.Pieces)
                Consider(source, h.DisplayName, h.TakenUtc, h.Partial, piece, inScope, KindOf(h), h.Owner);
        }

        hiddenByFilter = hidden;
        outOfScope = skipped;

        // Always by name. The quantity orders are applied when the table is drawn, because
        // a row's count only exists once identical pieces are stacked.
        var byCharacter = Cfg.CharacterPriority;
        var storedFirst = Sort == SortStoredFirst;

        return hits
            .OrderBy(h => h.Piece.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(h => byCharacter ? Rank(h.Owner) : 0)
            .ThenByDescending(h => storedFirst && IsStored(h.Piece.Where))
            .ThenBy(h => h.Location, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The view options: stored-only, character priority, sort order and the "Search in" boxes.</summary>
    private void DrawViewOptions()
    {
        ImGui.TextUnformatted("View");

        var storedOnly = Cfg.SearchStoredOnly;
        if (ImGui.Checkbox("View stored items only", ref storedOnly))
        {
            Cfg.SearchStoredOnly = storedOnly;
            Cfg.Save(Plugin.PluginInterface);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Hides anything already placed, leaving what is in a storeroom, " +
                             "your bags or a retainer.");

        var priority = Cfg.CharacterPriority;
        if (ImGui.Checkbox("Character priority", ref priority))
        {
            Cfg.CharacterPriority = priority;
            Cfg.Save(Plugin.PluginInterface);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Lists each furnishing's places in your character order from " +
                             "Settings first, then by the \"Sort by\" choice.");

        var showWho = Cfg.ShowCharacterColumn;
        if (ImGui.Checkbox("Show Character column", ref showWho))
        {
            Cfg.ShowCharacterColumn = showWho;
            Cfg.Save(Plugin.PluginInterface);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Untick to hide the Character column and make room for a narrower window.");

        ImGui.Spacing();
        ImGui.TextUnformatted("Sort by");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Furnishings are always listed A to Z. This orders the places " +
                             "one furnishing is found in.");

        ImGui.SetNextItemWidth(-1);
        if (ImGui.BeginCombo("##sort", SortNames[Sort]))
        {
            for (var i = 0; i < SortNames.Length; i++)
            {
                if (!ImGui.Selectable(SortNames[i], i == Sort)) continue;

                Cfg.SortWithin = i;
                Cfg.Save(Plugin.PluginInterface);
            }

            ImGui.EndCombo();
        }

        DrawSearchFilters();
        DrawItemTypeFilters();
    }

    private List<string> searchCharacters = new();
    private int searchCharactersRevision = -1;

    /// <summary>The characters with anything recorded, in the order the list shows them.</summary>
    private List<string> SearchCharacters()
    {
        if (searchCharactersRevision == Configuration.Revision) return searchCharacters;

        searchCharactersRevision = Configuration.Revision;
        searchCharacters = Sections(out _).Select(s => s.Who).ToList();
        return searchCharacters;
    }

    /// <summary>
    /// Tick boxes for whose things, and which kinds of estate, a search looks through. Estates are
    /// split by ownership: yours, the company's, and those you are a guest in.
    /// </summary>
    private void DrawSearchFilters()
    {
        ImGui.Spacing();
        ImGui.TextDisabled("Search in:");

        var people = SearchCharacters();

        // One tick box to a line, and each group folds away.
        if (people.Count > 0 && ImGui.TreeNodeEx("Character###searchwhoGroup", ImGuiTreeNodeFlags.DefaultOpen))
        {
            foreach (var who in people)
            {
                var on = !Cfg.SearchExcluded.Contains(who);
                if (!ImGui.Checkbox($"{who}###searchwho{who}", ref on)) continue;

                if (on) Cfg.SearchExcluded.Remove(who);
                else Cfg.SearchExcluded.Add(who);

                Cfg.Save(Plugin.PluginInterface);
            }

            ImGui.TreePop();
        }

        if (!ImGui.TreeNodeEx("Estate Type###searchEstateGroup", ImGuiTreeNodeFlags.DefaultOpen)) return;

        var owned = Cfg.SearchOwnedEstates;
        if (ImGui.Checkbox("Owned Estates", ref owned))
        {
            Cfg.SearchOwnedEstates = owned;
            Cfg.Save(Plugin.PluginInterface);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Private estates, apartments and Private Chambers.");

        var company = Cfg.SearchCompanyEstates;
        if (ImGui.Checkbox("Free Company Estates", ref company))
        {
            Cfg.SearchCompanyEstates = company;
            Cfg.Save(Plugin.PluginInterface);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The Estate Hall and its yard. Private Chambers count as Owned Estates.");

        var guest = Cfg.SearchGuestEstates;
        if (ImGui.Checkbox("Guest Estates", ref guest))
        {
            Cfg.SearchGuestEstates = guest;
            Cfg.Save(Plugin.PluginInterface);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Estates you can edit but do not own.");

        ImGui.TreePop();
    }

    /// <summary>
    /// Tick boxes for indoor and outdoor furnishings. Both ticked shows everything; neither shows
    /// nothing. It goes by what the furnishing is, not where it is sitting.
    /// </summary>
    private void DrawItemTypeFilters()
    {
        if (!ImGui.TreeNodeEx("Furnishing Type###searchItemGroup", ImGuiTreeNodeFlags.DefaultOpen)) return;

        var indoor = Cfg.ShowIndoorItems;
        if (ImGui.Checkbox("Indoor", ref indoor))
        {
            Cfg.ShowIndoorItems = indoor;
            Cfg.Save(Plugin.PluginInterface);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Furnishings that go inside a house, apartment or chamber.");

        var outdoor = Cfg.ShowOutdoorItems;
        if (ImGui.Checkbox("Outdoor", ref outdoor))
        {
            Cfg.ShowOutdoorItems = outdoor;
            Cfg.Save(Plugin.PluginInterface);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Furnishings that go in a yard.");

        ImGui.TreePop();
    }

    /// <summary>Whether the Indoor and Outdoor tick boxes let this furnishing through.</summary>
    private bool TypeShown(uint itemId) =>
        plugin.IsOutdoorItem(itemId) ? Cfg.ShowOutdoorItems : Cfg.ShowIndoorItems;

    /// <summary>Starts a new line if the next tick box would not fit on this one.</summary>
    private static void Flow(string label)
    {
        var needed = ImGui.CalcTextSize(label).X + ImGui.GetFrameHeight() + 12f;
        if (ImGui.GetContentRegionAvail().X < needed) ImGui.NewLine();
    }

    /// <summary>
    /// The company estates a search may look in, by property id. A hall is searched when a ticked
    /// character belongs to its company, or when nobody here does and company estates are on.
    /// </summary>
    private HashSet<string> SearchableCompanyEstates()
    {
        var ids = new HashSet<string>();
        if (!Cfg.SearchCompanyEstates) return ids;

        var sections = Sections(out var orphans);

        foreach (var s in sections)
        {
            if (Cfg.SearchExcluded.Contains(s.Who)) continue;

            foreach (var p in s.CompanyRows)
                if (p.Estate == EstateType.FreeCompanyEstate) ids.Add(p.Key.Id);
        }

        foreach (var p in orphans) ids.Add(p.Key.Id);
        return ids;
    }

    private bool Searchable(PropertySnapshot p, HashSet<string> companyEstates)
    {
        if (p.Estate == EstateType.FreeCompanyEstate) return companyEstates.Contains(p.Key.Id);

        if (IsGuest(p) ? !Cfg.SearchGuestEstates : !Cfg.SearchOwnedEstates) return false;

        return !Cfg.SearchExcluded.Contains(Who(p.Owner));
    }

    private bool Searchable(HoldingSnapshot h) => !Cfg.SearchExcluded.Contains(Who(h.Owner));
}
