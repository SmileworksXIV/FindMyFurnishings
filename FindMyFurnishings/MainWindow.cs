using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FindMyFurnishings;

public sealed class MainWindow : Window
{
    private const float IconSize = 24f;

    private readonly Plugin plugin;
    private string search = string.Empty;

    /// <summary>The furnishing whose name was clicked, while its "Add to list" menu is up.</summary>
    private Piece? addToList;

    /// <summary>
    /// The menu a furnishing's name opens: every saved list, to put it on or take it off,
    /// and a way to start a new list with it.
    /// </summary>
    private void DrawAddToList(string popup)
    {
        if (!ImGui.BeginPopup(popup)) return;

        var piece = addToList;
        if (piece == null)
        {
            ImGui.EndPopup();
            return;
        }

        ImGui.TextDisabled($"Add {piece.Name} to:");
        ImGui.Separator();

        foreach (var list in Cfg.SavedLists)
        {
            var on = list.Items.Any(i => i.ItemId == piece.ItemId);
            var name = string.IsNullOrWhiteSpace(list.Name) ? "Unnamed list" : list.Name;

            // Already on it: shown as chosen, and choosing it again takes it back off.
            if (!ImGui.Selectable($"{name}{(on ? "  (added)" : string.Empty)}###addto{list.Id}", on))
                continue;

            Cfg.ToggleOnList(list, piece);
            Cfg.Save(Plugin.PluginInterface);
        }

        if (Cfg.SavedLists.Count > 0) ImGui.Separator();

        if (ImGui.Selectable("New list"))
        {
            Cfg.NewListWith(piece);
            Cfg.Save(Plugin.PluginInterface);
        }

        ImGui.EndPopup();
    }

    /// <summary>The index, or the stand-in copy of it while screenshot mode is on.</summary>
    private Configuration Cfg => plugin.Demo.Config ?? plugin.Config;

    private string Me => plugin.Demo.On ? plugin.Demo.Me : Plugin.LocalPlayerName;

    public MainWindow(Plugin plugin)
        : base("Find My Furnishings###FmfMain")
    {
        this.plugin = plugin;
        SizeConstraints = new WindowSizeConstraints
        {
            MinimumSize = new Vector2(520, 360),
            MaximumSize = new Vector2(1600, 1200),
        };
    }

    /// <summary>Set by /fmf &lt;text&gt;, so the Search tab comes forward once.</summary>
    private bool selectSearch;

    /// <summary>
    /// Opens the window on the Search tab with this already typed in. What "/fmf oak bed"
    /// was always described as doing.
    /// </summary>
    /// <summary>
    /// Writes what the search box is doing to the log: what is typed, what is switched
    /// off, and for every place recorded whether it is searched and how many of its
    /// pieces match. For working out why something recorded does not come up.
    /// </summary>
    public void DumpSearch(Dalamud.Plugin.Services.IPluginLog log, string me)
    {
        static string Plain(string s) =>
            string.Concat(s.Select(c => c is >= ' ' and <= '~' ? c.ToString() : $"\\u{(int)c:X4}"));

        var needle = search.Trim();

        log.Information("[FMF] ---- search ----");
        log.Information($"[FMF] typed=\"{Plain(search)}\" me=\"{Plain(me)}\" " +
                        $"demo={plugin.Demo.On} storedOnly={Cfg.SearchStoredOnly} " +
                        $"owned={Cfg.SearchOwnedEstates} guest={Cfg.SearchGuestEstates} " +
                        $"company={Cfg.SearchCompanyEstates}");
        log.Information($"[FMF] last result: {cachedHits.Count} shown, {cachedHidden} hidden as " +
                        $"placed, {cachedOutOfScope} out of scope");
        log.Information("[FMF] unticked: " + (Cfg.SearchExcluded.Count == 0
            ? "(none)"
            : string.Join(", ", Cfg.SearchExcluded.Select(x => $"\"{Plain(x)}\""))));

        var companyEstates = SearchableCompanyEstates();

        void Line(string kind, string id, string owner, bool searched, List<Piece> pieces)
        {
            var matches = needle.Length == 0
                ? new List<Piece>()
                : pieces.Where(x => x.Name.Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();

            log.Information($"[FMF]   {kind} {Plain(id)} owner=\"{Plain(owner)}\" " +
                            $"searched={searched} pieces={pieces.Count} matches={matches.Count}");

            // Spelled out character by character, so a name that only looks like it
            // contains the search text shows what it really holds.
            foreach (var x in (matches.Count > 0 ? matches : pieces).Take(4))
                log.Information($"[FMF]       \"{Plain(x.Name)}\" where={x.Where}");
        }

        foreach (var p in Cfg.Properties.Values)
            Line("property", p.Key.Id, p.Owner, Searchable(p, companyEstates), p.Pieces);

        foreach (var h in Cfg.Holdings.Values)
            Line("holding", h.Id, h.Owner, Searchable(h), h.Pieces);
    }

    /// <summary>Set once the window has been drawn for the first time this session.</summary>
    private bool firstDrawDone;

    /// <summary>
    /// True until a single furnishing has been recorded anywhere. Bags are scanned at
    /// login and can be on record with nothing in them, so it is pieces that are counted,
    /// not places.
    /// </summary>
    private bool NothingRecorded()
    {
        foreach (var p in Cfg.Properties.Values)
            if (p.Pieces.Count > 0) return false;

        foreach (var h in Cfg.Holdings.Values)
            if (h.Pieces.Count > 0) return false;

        return true;
    }

    public void SearchFor(string text)
    {
        search = text.Length > 100 ? text[..100] : text;
        selectSearch = true;
        IsOpen = true;
    }

    public override void Draw()
    {
        if (ImGui.BeginTabBar("##fmftabs"))
        {
            // Only on the frame it was asked for: left set, the tab would snap back to
            // Search every time another one was clicked.
            var searchFlags = selectSearch ? ImGuiTabItemFlags.SetSelected : ImGuiTabItemFlags.None;

            // A fresh install has nothing to search, so the first time the window is drawn
            // it opens on Support, where the steps for recording are. Once any furnishing
            // has been recorded this never applies again and Search comes first as usual.
            // A search typed as a command still wins.
            var supportFlags = ImGuiTabItemFlags.None;

            if (!firstDrawDone)
            {
                firstDrawDone = true;

                if (!selectSearch && NothingRecorded()) supportFlags = ImGuiTabItemFlags.SetSelected;
            }

            selectSearch = false;

            if (ImGui.BeginTabItem("Search", searchFlags)) { DrawSearch(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Furnishings")) { DrawPlaces(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Saved Lists")) { DrawSavedLists(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Settings")) { DrawSettings(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Removal")) { DrawRemoval(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Support", supportFlags)) { DrawHelp(); ImGui.EndTabItem(); }
            ImGui.EndTabBar();
        }

        // A name being typed when its box stopped being drawn. See SaveRename.
        if (renameUnsaved && !ImGui.IsAnyItemActive()) SaveRename();
    }

    // ---------- search ----------

    /// <summary>
    /// The view options down the left, and the tab's own content beside them.
    ///
    /// They used to sit above the results, where five rows of tick boxes pushed the list
    /// they were filtering halfway down the window.
    /// </summary>
    private void WithSidebar(string id, Action? top, Action body)
    {
        var width = ImGui.GetFontSize() * 14.5f;

        if (ImGui.BeginChild($"##side{id}", new Vector2(width, 0)))
        {
            top?.Invoke();
            DrawViewOptions();
        }

        ImGui.EndChild();

        ImGui.SameLine();

        if (ImGui.BeginChild($"##main{id}", Vector2.Zero))
            body();
        ImGui.EndChild();
    }

    /// <summary>Disabled text that wraps, for a column too narrow for a sentence.</summary>
    private static void WrappedDisabled(string text)
    {
        ImGui.PushTextWrapPos(0f);
        ImGui.TextDisabled(text);
        ImGui.PopTextWrapPos();
    }

    private static void WrappedColored(Vector4 colour, string text)
    {
        ImGui.PushTextWrapPos(0f);
        ImGui.TextColored(colour, text);
        ImGui.PopTextWrapPos();
    }

    /// <summary>
    /// The search box and view options down the left; the Remembered list and the results
    /// beside them, one above the other.
    /// </summary>
    private void DrawSearch() => WithSidebar("search", DrawSearchSide, DrawSearchMain);

    /// <summary>The search box and, under it, what is in the index or what was found.</summary>
    private void DrawSearchSide()
    {
        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##q", "Search furnishings...", ref search, 100);

        var searching = !string.IsNullOrWhiteSpace(search);

        // Cached, because this runs on every frame the window is open. Rebuilding it from
        // every piece in every property sixty times a second - twice over, since the
        // hidden count used to be a second full search - was the window's whole cost.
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
                "in a character or estate type that is unticked under \"Search in\".");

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

    /// <summary>
    /// Case-insensitive substring match over every snapshot. Exact prefix matches sort
    /// first, so searching "bed" puts beds above "Riviera Bedside Table".
    /// </summary>
    private List<Hit> cachedHits = new();
    private int cachedHidden;

    /// <summary>Matches in a character or kind of estate that "Search in" has switched off.</summary>
    private int cachedOutOfScope;
    private string cachedQuery = "\u0000";
    private bool cachedFilter;
    private int cachedRevision = -1;

    /// <summary>
    /// Rebuilds the search results, but only when the question or the answer could have
    /// changed: a different query, a different filter, or an index that has been written
    /// to since. Otherwise the previous results stand and the frame costs nothing.
    /// </summary>
    private const int SortStoredFirst = 0;
    private const int SortQuantityHigh = 1;
    private const int SortQuantityLow = 2;

    private static readonly string[] SortNames =
    [
        "Stored Items First",
        "Quantity (High -> Low)",
        "Quantity (Low -> High)",
    ];

    /// <summary>Whether the Character column is drawn in the three lists that have one.</summary>
    private bool ShowWho => Cfg.ShowCharacterColumn;

    /// <summary>
    /// The Qty heading. Clicking it sorts by quantity, largest first; clicking again
    /// turns it round. It sets the same choice the "Sort by" box does.
    /// </summary>
    private void QtyHeader()
    {
        ImGui.TableHeader("Qty");

        if (ImGui.IsItemClicked())
        {
            Cfg.SortWithin = Sort == SortQuantityHigh ? SortQuantityLow : SortQuantityHigh;
            Cfg.Save(Plugin.PluginInterface);
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Click to sort by quantity. Click again to reverse it.");
    }

    /// <summary>The heading row of the Remembered list and of a saved list.</summary>
    private void ListHeaders()
    {
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);

        ImGui.TableNextColumn();
        ImGui.TableHeader("##rm");
        ImGui.TableNextColumn();
        ImGui.TableHeader("Furnishing");
        ImGui.TableNextColumn();
        ImGui.TableHeader("Where");
        ImGui.TableNextColumn();
        QtyHeader();

        if (!ShowWho) return;

        ImGui.TableNextColumn();
        ImGui.TableHeader("Character");
    }

    /// <summary>
    /// Where a character comes in the order set in Settings. Anyone not on that list
    /// comes after everyone who is.
    /// </summary>
    private int Rank(string owner)
    {
        var at = Cfg.CharacterOrder.IndexOf(Who(owner));
        return at < 0 ? int.MaxValue : at;
    }

    /// <summary>
    /// Where a line is, written for a list that also has a Character column. Bags and the
    /// saddlebag are just "Inventory (Bag 1)" - the column says whose - and everything
    /// else is the place and then the spot in it.
    /// </summary>
    private static string PlaceText(string label, PlaceKind kind, Spot where, string detail)
    {
        // A retainer is already called one - "Name (retainer)" - so only the page follows.
        if (kind == PlaceKind.Retainer)
            return string.IsNullOrEmpty(detail) ? label : $"{label} - {detail}";

        var spot = SpotNames.Label(where) + (string.IsNullOrEmpty(detail) ? string.Empty : $" ({detail})");
        return kind == PlaceKind.Carried ? spot : $"{label} - {spot}";
    }

    /// <summary>
    /// How the places one furnishing is found in are ordered. Furnishings themselves are
    /// always listed by name; this only decides which of a furnishing's places comes first.
    /// </summary>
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

    /// <param name="hiddenByFilter">
    /// How many matches "View stored items only" held back. Counted on the way past
    /// rather than by searching a second time - a search that finds three things and
    /// shows none of them looks exactly like a search that found nothing, so the number
    /// is needed, but it is not worth a second walk of the whole index for.
    /// </param>
    /// <param name="outOfScope">
    /// How many matches sit somewhere "Search in" has switched off. Counted for the same
    /// reason: an unticked character with the only copy looks exactly like owning none.
    /// </param>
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

            if (!inScope)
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

        // Always by name. Within one furnishing, storerooms first when that is the
        // chosen order. The two quantity orders are applied when the table is drawn
        // instead, because a row's count only exists once identical pieces are stacked.
        var byCharacter = Cfg.CharacterPriority;
        var storedFirst = Sort == SortStoredFirst;

        return hits
            .OrderBy(h => h.Piece.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(h => byCharacter ? Rank(h.Owner) : 0)
            .ThenByDescending(h => storedFirst && IsStored(h.Piece.Where))
            .ThenBy(h => h.Location, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ---------- what a search looks through ----------

    /// <summary>
    /// Stored-only, the sort order and the "Search in" tick boxes. Drawn on the Search tab
    /// and on Saved Lists with the same settings behind both, so a choice made on one
    /// holds on the other.
    /// </summary>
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
    }

    /// <summary>True when any character or kind of estate is switched off.</summary>
    private bool SearchIsNarrowed =>
        Cfg.SearchExcluded.Count > 0 || !Cfg.SearchOwnedEstates
        || !Cfg.SearchGuestEstates || !Cfg.SearchCompanyEstates;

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
    /// Tick boxes for whose things, and which kinds of estate, a search looks through.
    ///
    /// Three kinds of estate, split the way ownership splits them rather than the way the
    /// game's menus do: what is yours (a private estate, an apartment, your Private
    /// Chambers), what you are a guest in, and what belongs to the company. The chambers
    /// are in the company's house but they are your room, so they go with what is yours.
    /// </summary>
    private void DrawSearchFilters()
    {
        ImGui.Spacing();
        ImGui.TextDisabled("Search in:");

        var people = SearchCharacters();

        // One tick box to a line, here and for anything added to this sidebar later. There
        // is room down the side, and a box that shares a line is easy to miss.
        //
        // Each group folds away. With several alts the list of characters is the long
        // part, and someone who never changes it should not have to look at it.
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
    /// Starts a new line if the next tick box would not fit on this one. Called with the
    /// cursor already moved along the line by SameLine, or at the start of one.
    /// </summary>
    private static void Flow(string label)
    {
        var needed = ImGui.CalcTextSize(label).X + ImGui.GetFrameHeight() + 12f;
        if (ImGui.GetContentRegionAvail().X < needed) ImGui.NewLine();
    }

    /// <summary>
    /// The company estates a search may look in, by property id.
    ///
    /// A hall belongs to no single character, so a character's tick box cannot be read
    /// straight off it. It is searched when somebody ticked belongs to its company - the
    /// same matching that decides whose section it is listed under - and a hall nobody
    /// here belongs to is searched whenever company estates are on at all.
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

    private readonly List<(string? Location, string Who, PlaceKind Kind, int Count)> remembered = new();
    private readonly List<int> rememberedOrder = new();
    private int rememberedRevision = -1;

    /// <summary>
    /// Where each remembered line is now and how many are there, in one walk of the index
    /// rather than one per line per frame. A line whose place or piece has gone keeps a
    /// null location, and says so on screen.
    ///
    /// Not narrowed by "Search in" or "View stored items only": a line is on this list
    /// because it was ticked by hand, and a filter changed afterwards should not hide it.
    /// </summary>
    private List<(string? Location, string Who, PlaceKind Kind, int Count)> Remembered()
    {
        if (rememberedRevision == Configuration.Revision) return remembered;

        rememberedRevision = Configuration.Revision;
        remembered.Clear();
        rememberedOrder.Clear();

        var lines = Cfg.WatchedLines;
        for (var i = 0; i < lines.Count; i++) remembered.Add((null, string.Empty, PlaceKind.Carried, 0));
        if (lines.Count == 0) return remembered;

        foreach (var p in Cfg.Properties.Values)
            Tally("p:" + p.Key.Id, p.Label, p.Owner, KindOf(p), p.Pieces);

        foreach (var h in Cfg.Holdings.Values)
            Tally("h:" + h.Id, h.DisplayName, h.Owner, KindOf(h), h.Pieces);

        // Lines for the same item sit together, items in the order they were first ticked.
        var firstSeen = new Dictionary<uint, int>();
        for (var i = 0; i < lines.Count; i++) firstSeen.TryAdd(lines[i].ItemId, i);

        var byCharacter = Cfg.CharacterPriority;
        var sort = Sort;

        rememberedOrder.AddRange(Enumerable.Range(0, lines.Count)
                                           .OrderBy(i => firstSeen[lines[i].ItemId])
                                           .ThenBy(i => byCharacter ? Rank(remembered[i].Who) : 0)
                                           .ThenBy(i => sort == SortQuantityHigh ? -remembered[i].Count
                                                      : sort == SortQuantityLow ? remembered[i].Count
                                                      : 0)
                                           .ThenBy(i => i));

        return remembered;
    }

    private void Tally(string source, string label, string who, PlaceKind kind,
                       IEnumerable<Piece> pieces)
    {
        var wanted = false;
        foreach (var w in Cfg.WatchedLines)
            if (w.Source == source) { wanted = true; break; }

        if (!wanted) return;

        foreach (var piece in pieces)
        {
            var at = Cfg.FindWatched(source, piece);
            if (at < 0) continue;

            remembered[at] = (label, who, kind, remembered[at].Count + Math.Max(1, piece.Quantity));
        }
    }

    /// <summary>
    /// The shopping list. Tick lines anywhere in the plugin and they collect here, so a
    /// run to fetch six things is one list rather than six searches and a memory test.
    /// </summary>
    private void DrawRemembered()
    {
        if (Cfg.WatchedLines.Count == 0) return;

        var header = $"Remembered ({Cfg.WatchedLines.Count})###remembered";
        if (ImGui.CollapsingHeader(header, ImGuiTreeNodeFlags.DefaultOpen))
        {
            WrappedDisabled("Ticking the checkbox records that line's location to a remembered " +
                            "list. Useful if you're gathering multiple items in one trip.");

            var clear = ImGui.Button("Clear All");

            ImGui.SameLine();
            Flow("Save as new list");
            if (ImGui.Button("Save as new list"))
            {
                var made = Cfg.SaveWatchedAsList();
                if (made != null)
                {
                    Cfg.Save(Plugin.PluginInterface);
                    savedListNote = $"Saved as \"{made.Name}\" on the Saved Lists tab.";
                    savedListUntil = DateTime.UtcNow.AddSeconds(5);
                }
            }

            ImGui.SameLine();
            Flow("Add to existing list");
            if (ImGui.Button("Add to existing list")) ImGui.OpenPopup("addremembered");

            if (ImGui.BeginPopup("addremembered"))
            {
                if (Cfg.SavedLists.Count == 0)
                    ImGui.TextDisabled("No saved lists yet. Use \"Save as new list\" first.");

                foreach (var list in Cfg.SavedLists)
                {
                    var name = string.IsNullOrWhiteSpace(list.Name) ? "Unnamed list" : list.Name;
                    if (!ImGui.Selectable($"{name}###addrem{list.Id}")) continue;

                    var added = Cfg.AddWatchedToList(list);
                    Cfg.Save(Plugin.PluginInterface);

                    // Says how many went in, because adding things a list already holds
                    // changes nothing and would otherwise look like the button failed.
                    savedListNote = added == 0
                        ? $"\"{name}\" already has all of these."
                        : $"Added {added:N0} to \"{name}\".";
                    savedListUntil = DateTime.UtcNow.AddSeconds(5);
                }

                ImGui.EndPopup();
            }

            if (DateTime.UtcNow < savedListUntil) WrappedDisabled(savedListNote);

            ImGui.Spacing();

            var found = Remembered();
            var lines = Cfg.WatchedLines;
            var forget = -1;

            // A long list gets a box of its own to scroll in. Left to grow, it pushed the
            // search results off the bottom of the window as rows were ticked - and a row
            // that drops out of sight the moment it is ticked looks like it was removed.
            var boxed = lines.Count > 9;

            var flags = ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerV |
                        ImGuiTableFlags.PadOuterX;
            if (boxed) flags |= ImGuiTableFlags.ScrollY;

            var outer = boxed
                ? new Vector2(0, ImGui.GetTextLineHeightWithSpacing() * 11)
                : Vector2.Zero;

            // The two lists are rebuilt together, so they only differ in length on the
            // frame something was ticked elsewhere and not yet saved. Skip that frame.
            //
            // Drawn the way search results and saved lists are: a furnishing named once,
            // a row under it for each remembered place, every second furnishing shaded.
            // A table of its own for each shape, so one with four columns never inherits
            // the widths of one with five.
            var showWho = ShowWho;

            if (found.Count == lines.Count &&
                ImGui.BeginTable(showWho ? "##rememberedtable" : "##rememberedtable4", showWho ? 5 : 4, flags, outer))
            {
                if (boxed) ImGui.TableSetupScrollFreeze(0, 1);

                ImGui.TableSetupColumn("##rm", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight());
                ImGui.TableSetupColumn("Furnishing", ImGuiTableColumnFlags.WidthStretch, 5);
                ImGui.TableSetupColumn("Where", ImGuiTableColumnFlags.WidthStretch, 5);
                ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 44);
                if (showWho) ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch, 4);
                ListHeaders();

                var smallIcon = ImGui.GetTextLineHeight();
                var band = ImGui.GetColorU32(Band);
                var shade = false;
                var any = false;
                uint last = 0;

                foreach (var i in rememberedOrder)
                {
                    var w = lines[i];

                    var named = !any || w.ItemId != last;
                    if (any && w.ItemId != last) shade = !shade;
                    any = true;
                    last = w.ItemId;

                    ImGui.TableNextRow();
                    if (shade) ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, band);

                    ImGui.TableNextColumn();
                    HoverRow(smallIcon);
                    if (CrossButton($"###unwatch{i}")) forget = i;
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Forget this line.");

                    ImGui.TableNextColumn();
                    if (named)
                    {
                        Icons.Draw(w.IconId, smallIcon);
                        ImGui.SameLine();
                        ImGui.TextUnformatted(string.IsNullOrEmpty(w.Name) ? $"Item {w.ItemId}" : w.Name);
                    }

                    var (location, who, kind, count) = found[i];
                    ImGui.TableNextColumn();

                    // Null when it has moved, been taken out, or the place was removed
                    // since it was ticked.
                    if (location == null)
                        ImGui.TextDisabled($"{PlaceText(string.Empty, PlaceKind.Carried, w.Where, w.Detail)} " +
                                           "- no longer recorded there.");
                    else
                        Colored(Tint(IsStored(w.Where), kind), PlaceText(location, kind, w.Where, w.Detail));

                    ImGui.TableNextColumn();
                    if (location != null) ImGui.TextUnformatted($"{count:N0}");

                    if (!showWho) continue;

                    ImGui.TableNextColumn();
                    if (who.Length > 0) ImGui.TextDisabled(who);
                }

                ImGui.EndTable();
            }

            if (clear)
            {
                lines.Clear();
                Cfg.Save(Plugin.PluginInterface);
            }
            else if (forget >= 0 && forget < lines.Count)
            {
                lines.RemoveAt(forget);
                Cfg.Save(Plugin.PluginInterface);
            }
        }

        ImGui.Separator();
    }

    // ---------- saved lists ----------

    private DateTime savedListUntil = DateTime.MinValue;
    private string savedListNote = string.Empty;

    /// <summary>The list whose Delete has been pressed once and is waiting for the second.</summary>
    private string deleteListId = string.Empty;

    private readonly Dictionary<uint, List<(string Text, string Who, bool Stored, PlaceKind Kind, int Count)>> savedWhere = new();
    private int savedRevision = -1;

    /// <summary>How many copies of each saved furnishing exist before the view options are applied.</summary>
    private readonly Dictionary<uint, int> savedBeforeFilters = new();

    /// <summary>
    /// Where every copy of every saved furnishing is right now, in one walk of the index.
    /// Read from the current records each time they change, which is the whole point: a
    /// saved list names furnishings, and this is what says where they are today.
    /// </summary>
    private Dictionary<uint, List<(string Text, string Who, bool Stored, PlaceKind Kind, int Count)>> SavedWhere()
    {
        if (savedRevision == Configuration.Revision) return savedWhere;

        savedRevision = Configuration.Revision;
        savedWhere.Clear();
        savedBeforeFilters.Clear();

        foreach (var list in Cfg.SavedLists)
            foreach (var item in list.Items)
                savedWhere.TryAdd(item.ItemId, new List<(string, string, bool, PlaceKind, int)>());

        if (savedWhere.Count == 0) return savedWhere;

        var companyEstates = SearchableCompanyEstates();
        var storedOnly = Cfg.SearchStoredOnly;

        void Add(string label, string who, PlaceKind kind, bool inScope, IEnumerable<Piece> pieces)
        {
            foreach (var piece in pieces)
            {
                if (!savedWhere.TryGetValue(piece.ItemId, out var into)) continue;

                savedBeforeFilters[piece.ItemId] = savedBeforeFilters.GetValueOrDefault(piece.ItemId) + 1;

                if (!inScope) continue;
                if (storedOnly && SpotNames.IsPlaced(piece.Where)) continue;

                var stored = IsStored(piece.Where);
                var text = PlaceText(label, kind, piece.Where, piece.Detail);
                var n = Math.Max(1, piece.Quantity);

                var at = into.FindIndex(l => l.Text == text && l.Who == who && l.Stored == stored);
                if (at >= 0) into[at] = (text, who, stored, kind, into[at].Count + n);
                else into.Add((text, who, stored, kind, n));
            }
        }

        foreach (var p in Cfg.Properties.Values)
            Add(p.Label, p.Owner, KindOf(p), Searchable(p, companyEstates), p.Pieces);

        foreach (var h in Cfg.Holdings.Values)
            Add(h.DisplayName, h.Owner, KindOf(h), Searchable(h), h.Pieces);

        // The chosen order first, then by character, so one character's places still sit
        // together under each furnishing.
        var sort = Sort;
        var byCharacter = Cfg.CharacterPriority;

        foreach (var lines in savedWhere.Values)
            lines.Sort((a, b) =>
            {
                if (byCharacter)
                {
                    var byRank = Rank(a.Who).CompareTo(Rank(b.Who));
                    if (byRank != 0) return byRank;
                }

                var first = sort switch
                {
                    SortStoredFirst => b.Stored.CompareTo(a.Stored),
                    SortQuantityHigh => b.Count.CompareTo(a.Count),
                    SortQuantityLow => a.Count.CompareTo(b.Count),
                    _ => 0,
                };
                if (first != 0) return first;

                var byWho = string.Compare(a.Who, b.Who, StringComparison.OrdinalIgnoreCase);
                return byWho != 0 ? byWho
                    : string.Compare(a.Text, b.Text, StringComparison.OrdinalIgnoreCase);
            });

        return savedWhere;
    }

    private bool renameUnsaved;
    private string renameListId = string.Empty;
    private DateTime renameSavedUntil = DateTime.MinValue;

    /// <summary>
    /// Writes a list's new name to disk and starts the "Name saved." note.
    ///
    /// Called when the name box is clicked away from, and again from the end of every
    /// frame in case it never was: switch tabs or close the window mid-word and the box
    /// simply stops being drawn, which used to leave the new name unwritten until
    /// something else happened to save.
    /// </summary>
    private void SaveRename()
    {
        if (!renameUnsaved) return;

        renameUnsaved = false;
        renameSavedUntil = DateTime.UtcNow.AddSeconds(4);
        Cfg.Save(Plugin.PluginInterface);
    }

    public override void OnClose()
    {
        SaveRename();
        base.OnClose();
    }

    /// <summary>The furnishings of a saved list, by name. Always by name.</summary>
    ///
    /// Sorted once and kept until the index is next saved. An open list used to be sorted
    /// again on every frame it was on screen.
    private List<SavedItem> Ordered(SavedList list)
    {
        if (orderedRevision != Configuration.Revision)
        {
            ordered.Clear();
            orderedRevision = Configuration.Revision;
        }

        if (ordered.TryGetValue(list.Id, out var kept) && kept.Count == list.Items.Count) return kept;

        var made = list.Items.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        ordered[list.Id] = made;
        return made;
    }

    private readonly Dictionary<string, List<SavedItem>> ordered = new();
    private int orderedRevision = -1;

    private static readonly Vector4 Band = new(1f, 1f, 1f, 0.045f);
    private static readonly Vector4 Hover = new(1f, 1f, 1f, 0.13f);

    /// <summary>
    /// A small square button with a cross drawn in its exact centre.
    ///
    /// Drawn, not written: a lower-case x sits on the text baseline, which left it low and
    /// to one side in a button made to fit it.
    /// </summary>
    private static bool CrossButton(string id)
    {
        var size = ImGui.GetTextLineHeight();
        var min = ImGui.GetCursorScreenPos();
        var max = min + new Vector2(size, size);

        var clicked = ImGui.InvisibleButton(id, new Vector2(size, size));

        var fill = ImGui.GetColorU32(ImGui.IsItemActive() ? ImGuiCol.ButtonActive
            : ImGui.IsItemHovered() ? ImGuiCol.ButtonHovered
            : ImGuiCol.Button);

        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(min, max, fill, ImGui.GetStyle().FrameRounding);

        var centre = new Vector2(MathF.Floor(min.X + (size / 2f)) + 0.5f, MathF.Floor(min.Y + (size / 2f)) + 0.5f);
        var arm = MathF.Round(size * 0.22f);
        var ink = ImGui.GetColorU32(ImGuiCol.Text);

        draw.AddLine(centre - new Vector2(arm, arm), centre + new Vector2(arm, arm), ink, 1.5f);
        draw.AddLine(centre + new Vector2(-arm, arm), centre + new Vector2(arm, -arm), ink, 1.5f);

        return clicked;
    }

    /// <summary>
    /// Greys the table row the mouse is over. Called in a row's first cell, with the
    /// height of the tallest thing the row holds.
    /// </summary>
    private static void HoverRow(float contentHeight)
    {
        // Not while a menu is open over the table, or the mouse is on another window.
        if (!ImGui.IsWindowHovered()) return;

        var pad = ImGui.GetStyle().CellPadding.Y;
        var top = ImGui.GetCursorScreenPos().Y - pad;
        var y = ImGui.GetMousePos().Y;

        if (y < top || y >= top + contentHeight + (pad * 2)) return;

        // The second background layer, so it shows over a shaded band too.
        ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg1, ImGui.GetColorU32(Hover));
    }

    /// <summary>
    /// A saved list as one table: a row for each place a furnishing is in, with the
    /// furnishing named on its first row only. Every second furnishing is shaded, so the
    /// rows that belong to one read as a block.
    /// </summary>
    /// <returns>The furnishing whose remove button was pressed, if one was.</returns>
    private SavedItem? DrawSavedTable(
        SavedList list,
        Dictionary<uint, List<(string Text, string Who, bool Stored, PlaceKind Kind, int Count)>> where)
    {
        SavedItem? remove = null;

        var showWho = ShowWho;

        if (!ImGui.BeginTable($"##savedtable{(showWho ? 5 : 4)}{list.Id}", showWho ? 5 : 4,
                              ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerV |
                              ImGuiTableFlags.PadOuterX))
            return null;

        var icon = ImGui.GetTextLineHeight();
        var band = ImGui.GetColorU32(Band);

        ImGui.TableSetupColumn("##rm", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight());
        ImGui.TableSetupColumn("Furnishing", ImGuiTableColumnFlags.WidthStretch, 5);
        ImGui.TableSetupColumn("Where", ImGuiTableColumnFlags.WidthStretch, 5);
        ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 44);
        if (showWho) ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch, 4);
        ListHeaders();

        var shade = false;
        var filtered = 0;

        foreach (var item in Ordered(list))
        {
            where.TryGetValue(item.ItemId, out var lines);

            // Recorded, but every copy is somewhere the options on the left leave out -
            // placed with "View stored items only" ticked, or in an unticked character or
            // estate type. Left off the list, and counted underneath it instead.
            if ((lines == null || lines.Count == 0) && savedBeforeFilters.GetValueOrDefault(item.ItemId) > 0)
            {
                filtered++;
                continue;
            }

            var rows = Math.Max(1, lines?.Count ?? 0);

            for (var r = 0; r < rows; r++)
            {
                ImGui.TableNextRow();
                if (shade) ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, band);

                ImGui.TableNextColumn();
                HoverRow(icon);

                if (r == 0)
                {
                    if (CrossButton($"###savedrm{list.Id}{item.ItemId}")) remove = item;
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip("Remove from this list.");
                }

                ImGui.TableNextColumn();
                if (r == 0)
                {
                    Icons.Draw(item.IconId, icon);
                    ImGui.SameLine();
                    ImGui.TextUnformatted(string.IsNullOrEmpty(item.Name) ? $"Item {item.ItemId}" : item.Name);
                }

                ImGui.TableNextColumn();

                if (lines == null || lines.Count == 0)
                {
                    ImGui.TextDisabled("Not recorded anywhere right now.");
                    continue;
                }

                var (text, who, stored, kind, n) = lines[r];

                Colored(Tint(stored, kind), text);

                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{n:N0}");

                if (!showWho) continue;

                ImGui.TableNextColumn();
                if (who.Length > 0) ImGui.TextDisabled(who);
            }

            shade = !shade;
        }

        ImGui.EndTable();

        if (filtered > 0)
            WrappedDisabled($"{filtered:N0} more on this list {(filtered == 1 ? "is" : "are")} not shown " +
                            "because of the options on the left.");

        return remove;
    }

    private void DrawSavedLists() => WithSidebar("saved", null, DrawSavedListsBody);

    private void DrawSavedListsBody()
    {
        if (Cfg.SavedLists.Count == 0)
        {
            ImGui.TextWrapped("No saved lists yet. Tick furnishings on the Search tab, then press " +
                              "\"Save as new list\" on the Remembered list.");
            return;
        }

        var where = SavedWhere();
        SavedList? delete = null;

        foreach (var list in Cfg.SavedLists)
        {
            var count = list.Items.Count;
            var title = string.IsNullOrWhiteSpace(list.Name) ? "Unnamed list" : list.Name;

            // The id after ### is the list's own, so the header stays open while its name
            // is being typed over.
            if (!ImGui.CollapsingHeader($"{title} ({count:N0} furnishing{(count == 1 ? "" : "s")})###saved{list.Id}"))
                continue;

            ImGui.Indent();

            var name = list.Name;
            ImGui.SetNextItemWidth(260);
            if (ImGui.InputTextWithHint($"##savedname{list.Id}", "Name this list...", ref name, 60))
            {
                list.Name = name;
                renameUnsaved = true;
                renameListId = list.Id;
            }

            // Written when you finish typing, not on every key.
            if (ImGui.IsItemDeactivatedAfterEdit()) SaveRename();

            ImGui.SameLine();

            // Two presses, because a list is something you built by hand and there is no
            // getting it back.
            if (deleteListId == list.Id)
            {
                if (ImGui.Button($"Confirm delete###saveddel{list.Id}")) delete = list;
                ImGui.SameLine();
                if (ImGui.Button($"Keep###savedkeep{list.Id}")) deleteListId = string.Empty;
            }
            else if (ImGui.Button($"Delete list###saveddel{list.Id}"))
            {
                deleteListId = list.Id;
            }

            if (renameListId == list.Id && DateTime.UtcNow < renameSavedUntil)
            {
                ImGui.SameLine();
                ImGui.TextDisabled("Name saved.");
            }

            ImGui.Spacing();

            var remove = DrawSavedTable(list, where);

            if (remove != null)
            {
                list.Items.Remove(remove);
                Cfg.Save(Plugin.PluginInterface);
            }

            ImGui.Unindent();
        }

        if (delete != null)
        {
            Cfg.SavedLists.Remove(delete);
            deleteListId = string.Empty;
            Cfg.Save(Plugin.PluginInterface);
        }
    }

    // ---------- places ----------

    private static readonly Vector4 Heading = new(0.85f, 0.78f, 0.55f, 1f);
    private static readonly Vector4 Warn = new(0.95f, 0.75f, 0.25f, 1f);

    private static PlaceKind KindOf(PropertySnapshot p) =>
        IsGuest(p) ? PlaceKind.Guest
        : p.Estate == EstateType.FreeCompanyEstate ? PlaceKind.Company
        : PlaceKind.Owned;

    private static PlaceKind KindOf(HoldingSnapshot h) =>
        h.Section == Section.Retainers ? PlaceKind.Retainer : PlaceKind.Carried;

    private static bool IsStored(Spot where) => where is Spot.IndoorStoreroom or Spot.OutdoorStoreroom;

    /// <summary>
    /// The colour a row is written in, from Settings. A stored piece takes the storeroom
    /// colour whatever kind of estate it is in - "is it out or put away" is the question
    /// the tint was first added to answer - and everything else goes by where it is.
    /// </summary>
    private Vector4? Tint(bool stored, PlaceKind kind)
    {
        var c = stored ? Cfg.ColorStoreroom : kind switch
        {
            PlaceKind.Retainer => Cfg.ColorRetainers,
            PlaceKind.Owned => Cfg.ColorOwned,
            PlaceKind.Company => Cfg.ColorCompany,
            PlaceKind.Guest => Cfg.ColorGuest,
            _ => Cfg.ColorInventory,
        };

        return new Vector4(c.R, c.G, c.B, 1f);
    }

    private static void Colored(Vector4? tint, string text)
    {
        if (tint is { } colour) ImGui.TextColored(colour, text);
        else ImGui.TextUnformatted(text);
    }

    private void DrawPlaces()
    {
        if (Cfg.Properties.Count == 0 && Cfg.Holdings.Count == 0)
        {
            ImGui.TextWrapped("Nothing recorded yet. The Support tab says how to record an " +
                              "estate, your bags and your retainers.");
            return;
        }

        // The same filter the Search tab offers, so the toggle means one thing wherever
        // you meet it.
        var storedOnly = Cfg.SearchStoredOnly;
        if (ImGui.Checkbox("View stored items only", ref storedOnly))
        {
            Cfg.SearchStoredOnly = storedOnly;
            Cfg.Save(Plugin.PluginInterface);
        }

        ImGui.Spacing();

        // Taken first, not inside the loop header: a variable declared there belongs to
        // the loop and is gone by the time the leftover company property is drawn below.
        var sections = Sections(out var orphans);

        foreach (var s in sections)
        {
            // The character you are on opens by default. Search reads everything whatever
            // is folded, so collapsing hides nothing from the index.
            var flags = s.IsMe ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;

            if (!ImGui.CollapsingHeader($"{s.Who} ({s.Total:N0})###who{s.Who}", flags)) continue;

            ImGui.Indent();

            // What the character is carrying themselves, named first and without a heading
            // of its own - the bags and saddlebag are the character.
            foreach (var h in s.Carried) DrawHolding(h);

            Group("Retainers", s.Retainers, DrawHolding);
            Group("Owned Estates", s.Owned, DrawProperty);
            Group("Guest Estates", s.Guests, DrawProperty);
            Group(CompanyHeading(s.Who), s.CompanyRows, DrawProperty);

            ImGui.Unindent();
            ImGui.Spacing();
        }

        // Anything whose company no character here belongs to.
        foreach (var group in orphans.GroupBy(p => p.FreeCompany)
                                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var rows = group.OrderBy(p => p.Label, StringComparer.OrdinalIgnoreCase).ToList();
            var sum = rows.Sum(p => p.Pieces.Count);

            if (!ImGui.CollapsingHeader($"Free Company ({sum:N0})###fc{group.Key}",
                                        ImGuiTreeNodeFlags.DefaultOpen)) continue;

            ImGui.Indent();
            foreach (var p in rows) DrawProperty(p);
            ImGui.Unindent();
            ImGui.Spacing();
        }
    }

    /// <summary>One character's part of the list, already sorted into its groups.</summary>
    private sealed record CharacterSection(
        string Who,
        bool IsMe,
        int Total,
        List<HoldingSnapshot> Carried,
        List<HoldingSnapshot> Retainers,
        List<PropertySnapshot> Owned,
        List<PropertySnapshot> Guests,
        string CompanyName,
        List<PropertySnapshot> CompanyRows);

    /// <summary>
    /// Everything indexed, arranged the way it is shown: by character, then by kind.
    ///
    /// One arrangement, used by both the Furnishings tab and the Removal tab, so the two
    /// can never disagree about where something belongs.
    ///
    /// Grouped by character rather than by kind. With alts, "Apartment" and "someone's
    /// inventory" repeated down the list with no way to tell whose was whose.
    ///
    /// Company property sits inside the sections of the characters who belong to that
    /// company - matched by company, never by who happened to record it. An alt in another
    /// company does not get somebody else's hall in their section, and a hall whose
    /// company nobody here belongs to comes back in <paramref name="orphans"/> rather than
    /// being filed under a guess.
    /// </summary>
    private List<CharacterSection>? sectionsCache;
    private List<PropertySnapshot> orphansCache = new();
    private int sectionsRevision = -1;
    private string sectionsMe = string.Empty;

    /// <summary>
    /// Kept until the index is next written to or a different character logs in. Working
    /// this out sorts and groups everything recorded, and it was being done on every
    /// frame the Furnishings or Removal tab was open. The lists it hands back are shared
    /// between frames, so nothing that receives them may change them.
    /// </summary>
    private List<CharacterSection> Sections(out List<PropertySnapshot> orphans)
    {
        var who = Me;

        if (sectionsCache == null || sectionsRevision != Configuration.Revision || sectionsMe != who)
        {
            sectionsCache = BuildSections(who, out orphansCache);
            sectionsRevision = Configuration.Revision;
            sectionsMe = who;
        }

        orphans = orphansCache;
        return sectionsCache;
    }

    private List<CharacterSection> BuildSections(string me, out List<PropertySnapshot> orphans)
    {

        // Company property - the hall and its yard - belongs to the company rather than to
        // any one character, so it is held back here and placed inside the sections of the
        // characters who belong to that company.
        var fcProps = Cfg.Properties.Values
            .Where(p => p.Estate == EstateType.FreeCompanyEstate)
            .OrderBy(p => p.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var props = Cfg.Properties.Values.Except(fcProps).ToList();
        var holds = Cfg.Holdings.Values.ToList();

        var characters = props.Select(p => Who(p.Owner))
            .Concat(holds.Select(h => Who(h.Owner)))
            .Concat(Cfg.CompanyOf.Keys)
            .Distinct()
            // The order set in Settings first. Anyone not on it follows: the character
            // logged in, then the rest by name.
            .OrderBy(Rank)
            .ThenByDescending(n => n == me)
            .ThenBy(n => n, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        var claimed = new HashSet<string>();
        var sections = new List<CharacterSection>();

        foreach (var who in characters)
        {
            var company = Cfg.CompanyOf.GetValueOrDefault(who, string.Empty);

            var mine = props.Where(p => Who(p.Owner) == who)
                            .OrderBy(p => p.Label, StringComparer.OrdinalIgnoreCase).ToList();
            var held = holds.Where(h => Who(h.Owner) == who)
                            .OrderBy(h => h.DisplayName, StringComparer.OrdinalIgnoreCase).ToList();

            // Estates you have editing rights to but do not own. Kept apart from your own,
            // because somebody else can empty one between visits and a count you cannot
            // account for is worse than no count.
            var guests = mine.Where(IsGuest).ToList();

            // A chamber is the character's own room, but it is a room in the company's
            // house - so it is listed with the company's property rather than beside an
            // apartment and a private estate, which it has nothing else in common with.
            var chambers = mine.Where(IsChamber).ToList();
            var owned = mine.Except(guests).Except(chambers).ToList();

            var retainers = held.Where(h => h.Section == Section.Retainers).ToList();
            var carried = held.Except(retainers).ToList();

            var theirFcProps = company.Length == 0
                ? new List<PropertySnapshot>()
                // By world as well as by name. Company names are only unique within a
                // world, so two alts in different companies that happen to share a name
                // would otherwise each be shown the other's hall. A hall is recorded by
                // someone on its own world, which is what its owner's world stands for.
                : fcProps.Where(p => p.FreeCompany == company
                                     && CharacterName.SameWorld(p.Owner, who)).ToList();

            foreach (var p in theirFcProps) claimed.Add(p.Key.Id);

            var total = mine.Sum(p => p.Pieces.Count) + held.Sum(h => h.Pieces.Count)
                      + theirFcProps.Sum(p => p.Pieces.Count);

            // Named for the character's company, or failing that for the one the chamber
            // itself was recorded under - a character not seen since company membership
            // was tracked still has a chamber that knows whose house it is in.
            var companyName = company.Length > 0
                ? company
                : chambers.Select(c => c.FreeCompany)
                          .FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? string.Empty;

            sections.Add(new CharacterSection(
                who, who == me, total, carried, retainers, owned, guests, companyName,
                theirFcProps.Concat(chambers).ToList()));
        }

        orphans = fcProps.Where(p => !claimed.Contains(p.Key.Id)).ToList();
        return sections;
    }

    /// <summary>
    /// A labelled run of rows inside a character's section. Drawn only when it has
    /// something in it - an empty "Guest Estates" is a question the window cannot answer.
    /// </summary>
    private void Group<T>(string title, List<T> rows, Action<T> draw)
    {
        if (rows.Count == 0) return;

        ImGui.TextColored(Heading, title);
        foreach (var row in rows) draw(row);
    }

    /// <summary>
    /// The heading over a character's company property. No name on it, the character's
    /// or the company's: it sits under that character's own heading.
    /// </summary>
    private static string CompanyHeading(string who) => "Free Company Estate";

    /// <summary>
    /// Whether a property is somebody else's that you merely have the run of.
    ///
    /// Only the teleport list can say so, and it only says so for estates explicitly
    /// shared with you. An estate it has nothing to say about is treated as your own,
    /// which is what it was before guest estates had a section at all.
    /// </summary>
    private static bool IsGuest(PropertySnapshot p) => p.Estate == EstateType.SharedEstate;

    /// <summary>
    /// A Free Company chamber: identified as one by the game, or, where the game had
    /// nothing to say, a numbered room that is not an apartment.
    /// </summary>
    private static bool IsChamber(PropertySnapshot p) =>
        p.Estate == EstateType.PersonalChambers
        || (p.Estate == null && p.Key.Room > 0 && !p.Key.IsApartment);

    /// <summary>A character's name, or Unknown for anything recorded before names were kept.</summary>
    private static string Who(string owner) =>
        string.IsNullOrWhiteSpace(owner) ? "Unknown" : owner;

    /// <summary>
    /// The pieces a list should show, after the stored-only filter.
    /// </summary>
    private List<Piece> Visible(List<Piece> pieces) =>
        Cfg.SearchStoredOnly
            ? pieces.Where(x => !SpotNames.IsPlaced(x.Where)).ToList()
            : pieces;

    /// <summary>
    /// A property header that explains its own number: how much is out in the room and how
    /// much is in the storeroom. The same wording for every kind of property, and no
    /// maximum - the game's own Furnishings window is the place for that.
    /// </summary>
    private static string Breakdown(PropertySnapshot p)
    {
        var placed = p.Pieces.Count(x => SpotNames.IsPlaced(x.Where));
        var stored = p.Pieces.Count - placed;

        return $"{placed:N0} placed, {stored:N0} stored";
    }

    private void DrawProperty(PropertySnapshot p)
    {
        if (!ImGui.CollapsingHeader($"{p.Label} ({Breakdown(p)})###prop{p.Key.Id}"))
            return;

        ImGui.Indent();

        // The address is always shown, never just on a rename: several properties can
        // share a name - two apartments are both "Apartment" - and this is what tells you
        // which one you are looking at.
        if (p.Label != p.Address) ImGui.TextDisabled(p.Address);
        Provenance(p.TakenUtc, p.Partial);

        // Worth saying loudly: this list is not merely incomplete, it is missing the
        // furniture itself.
        if (!p.PlacedLoaded)
            ImGui.TextColored(Warn,
                              "The furnishings here have not loaded. Open the housing menu while " +
                              "standing at this property and it records itself properly.");

        var name = p.CustomName;
        ImGui.SetNextItemWidth(240);

        // A guest estate is listed by its address because the plugin never reads whose it
        // is. This box is where you say so yourself: whatever is typed here is your own
        // note, kept locally, and it replaces the address as the name everywhere.
        var hint = IsGuest(p) ? "Name this estate..." : "Call it something else...";

        if (ImGui.InputTextWithHint($"##name{p.Key.Id}", hint, ref name, 60))
            p.CustomName = name;

        // Written when you finish typing, not on every key. A save serialises the whole
        // index, and a twelve-letter name used to do that twelve times.
        if (ImGui.IsItemDeactivatedAfterEdit())
            Cfg.Save(Plugin.PluginInterface);

        // There was a section picker here. The list is grouped by character now and reads
        // nothing from a property's section, so the picker changed a value that nothing
        // looked at.

        DrawTable($"##t{p.Key.Id}", () => Sorted(Visible(p.Pieces).Select(x =>
            new Hit("p:" + p.Key.Id, p.Label, p.TakenUtc, p.Partial, x, KindOf(p)))), showLocation: false);

        ImGui.Unindent();
        ImGui.Spacing();
    }

    /// <summary>
    /// What a container is called under its own character's heading: "Inventory" and
    /// "Saddlebag", with no name on them. The heading above already says whose they are.
    /// Search, the Remembered list and saved lists keep the full name, because there a
    /// line stands alone.
    /// </summary>
    private static string ShortName(HoldingSnapshot h) =>
        h.Id.StartsWith("bags.", StringComparison.Ordinal) ? "Inventory"
        : h.Id.StartsWith("saddle.", StringComparison.Ordinal) ? "Saddlebag"
        : h.DisplayName;

    private void DrawHolding(HoldingSnapshot h)
    {
        // A container has no placed-versus-stored to explain, so it just says how many -
        // and says what it is counting, because a bare "0 total" on a retainer reads like
        // the retainer was never read rather than like it holds no furniture.
        var held = h.Pieces.Count;
        var label = $"{held:N0} furnishing{(held == 1 ? "" : "s")}";

        if (!ImGui.CollapsingHeader($"{ShortName(h)} ({label})###hold{h.Id}"))
            return;

        ImGui.Indent();
        Provenance(h.TakenUtc, h.Partial);
        DrawTable($"##th{h.Id}", () => Sorted(Visible(h.Pieces).Select(x =>
            new Hit("h:" + h.Id, h.DisplayName, h.TakenUtc, h.Partial, x, KindOf(h)))), showLocation: false);
        ImGui.Unindent();
        ImGui.Spacing();
    }

    // ---------- removal ----------

    /// <summary>
    /// Deleting lives in its own tab, away from the lists you browse. Forgetting a
    /// property throws away a record that can only be rebuilt by travelling there.
    /// </summary>
    private void DrawRemoval()
    {
        ImGui.TextWrapped("Forgetting a property discards everything recorded about it. " +
                          "The only way to get it back is to go and stand in it again.");
        ImGui.TextDisabled("Bags and retainers rebuild themselves the next time they are open.");
        ImGui.Spacing();

        if (Cfg.Properties.Count == 0 && Cfg.Holdings.Count == 0)
        {
            ImGui.TextDisabled("Nothing indexed.");
            return;
        }

        ImGui.Separator();

        // Laid out exactly as the Furnishings tab is, from the same arrangement, so the
        // thing you are about to forget is found where you are used to seeing it.
        // Taken first, not inside the loop header: a variable declared there belongs to
        // the loop and is gone by the time the leftover company property is drawn below.
        var sections = Sections(out var orphans);

        foreach (var s in sections)
        {
            var flags = s.IsMe ? ImGuiTreeNodeFlags.DefaultOpen : ImGuiTreeNodeFlags.None;

            if (!ImGui.CollapsingHeader($"{s.Who}###rmwho{s.Who}", flags)) continue;

            ImGui.Indent();

            foreach (var h in s.Carried) ForgetHoldingRow(h);

            Group("Retainers", s.Retainers, ForgetHoldingRow);
            Group("Owned Estates", s.Owned, p => ForgetPropertyRow(p, s.Who));
            Group("Guest Estates", s.Guests, p => ForgetPropertyRow(p, s.Who));
            Group(CompanyHeading(s.Who), s.CompanyRows, p => ForgetPropertyRow(p, s.Who));

            ImGui.Unindent();
            ImGui.Spacing();
        }

        foreach (var group in orphans.GroupBy(p => p.FreeCompany)
                                     .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            if (!ImGui.CollapsingHeader($"Free Company###rmfc{group.Key}",
                                        ImGuiTreeNodeFlags.DefaultOpen)) continue;

            ImGui.Indent();
            foreach (var row in group.OrderBy(x => x.Label, StringComparer.OrdinalIgnoreCase).ToList())
                ForgetPropertyRow(row, "fc");
            ImGui.Unindent();
            ImGui.Spacing();
        }

        ImGui.Spacing();
        ImGui.Separator();

        // Two presses. One click here used to wipe the whole index, and the only way back
        // is a visit to every estate and a bell for every retainer.
        if (!confirmForgetAll)
        {
            if (ImGui.Button("Forget everything")) confirmForgetAll = true;
            ImGui.TextDisabled("Clears every property, bag and retainer above.");
        }
        else
        {
            ImGui.TextColored(Warn, "Clear every property, bag and retainer? This cannot be undone.");

            if (ImGui.Button("Yes, forget everything"))
            {
                Cfg.ForgetEverything();
                Cfg.Save(Plugin.PluginInterface);
                confirmForgetAll = false;
            }

            ImGui.SameLine();
            if (ImGui.Button("Keep everything")) confirmForgetAll = false;
        }
    }

    /// <param name="scope">
    /// Whose section the row is drawn in. Company property appears under every character
    /// in that company, so the button's id needs more than the property to be unique.
    /// </param>
    private void ForgetPropertyRow(PropertySnapshot p, string scope)
    {
        if (ImGui.Button($"Forget###rm{p.Key.Id}_{scope}"))
        {
            Cfg.Forget(p.Key.Id);
            Cfg.Save(Plugin.PluginInterface);
        }

        ImGui.SameLine();
        ImGui.TextUnformatted(IsGuest(p) ? $"{p.Label} (Guest Estate)" : p.Label);

        if (p.Label != p.Address)
        {
            ImGui.SameLine();
            ImGui.TextDisabled(p.Address);
        }
    }

    /// <summary>Set by the first press of "Forget everything", waiting for the second.</summary>
    private bool confirmForgetAll;

    private void ForgetHoldingRow(HoldingSnapshot h)
    {
        if (ImGui.Button($"Forget###rmh{h.Id}"))
        {
            Cfg.Holdings.Remove(h.Id);
            Cfg.Save(Plugin.PluginInterface);
        }

        ImGui.SameLine();
        ImGui.TextUnformatted(ShortName(h));
    }

    /// <summary>
    /// When this was recorded, and whether it was complete. Shown on every list rather
    /// than buried in settings: the plugin is answering from memory, and a reader who does
    /// not know how old the memory is cannot judge the answer.
    /// </summary>
    private void Provenance(DateTime takenUtc, bool partial)
    {
        var local = takenUtc.ToLocalTime();
        var age = DateTime.UtcNow - takenUtc;
        var when = age.TotalMinutes < 1 ? "just now"
                 : age.TotalMinutes < 90 ? $"{(int)age.TotalMinutes} min ago"
                 : age.TotalHours < 48 ? $"{(int)age.TotalHours} {((int)age.TotalHours == 1 ? "hour" : "hours")} ago"
                 : $"{(int)age.TotalDays} days ago";

        if (Cfg.IsStale(takenUtc))
            ImGui.TextColored(Warn,
                              $"Recorded {local:d MMM yyyy, HH:mm} ({when}) - worth revisiting.");
        else
            ImGui.TextDisabled($"Recorded {local:d MMM yyyy, HH:mm} ({when}).");

        if (partial)
            ImGui.TextColored(Warn,
                              "Recorded before the storeroom loaded, so anything stored there is " +
                              "missing. Open the storeroom while standing there and this fills in.");
    }

    /// <summary>Alphabetical by name, so four Wooden Handrails sit together.</summary>
    private static List<Hit> Sorted(IEnumerable<Hit> rows) =>
        rows.OrderBy(h => h.Piece.Name, StringComparer.OrdinalIgnoreCase).ToList();

    // ---------- shared table ----------

    /// <summary>
    /// Rows as they should be drawn, identical ones folded together with a count.
    ///
    /// "Identical" means the same item, in the same spot, with the same dye and detail, in
    /// the same place - anything that would otherwise have printed the same line twice.
    /// The count sums quantities, so a bag holding two stacks of five reads as ten rather
    /// than as two.
    /// </summary>
    private List<(Hit Row, int Count)> Grouped(List<Hit> rows)
    {
        if (!Cfg.StackIdentical)
            return rows.Select(r => (r, Math.Max(1, r.Piece.Quantity))).ToList();

        var grouped = new List<(Hit Row, int Count)>();
        var seen = new Dictionary<string, int>();

        foreach (var row in rows)
        {
            var p = row.Piece;
            var key = $"{p.ItemId}|{(int)p.Where}|{p.Detail}|{p.StainName}|{row.Location}";
            var n = Math.Max(1, p.Quantity);

            if (seen.TryGetValue(key, out var at))
                grouped[at] = (grouped[at].Row, grouped[at].Count + n);
            else
            {
                seen[key] = grouped.Count;
                grouped.Add((row, n));
            }
        }

        return grouped;
    }

    /// <summary>Rows a table may hold before it gets a scroll region of its own.</summary>
    private const int ScrollAfterRows = 25;

    private sealed class TableRows
    {
        public List<(Hit Row, int Count)> Rows = new();
        public Dictionary<uint, (int Total, int Rows)>? Totals;

        /// <summary>Search results only: each row's place, written out once.</summary>
        public List<string>? Places;
    }

    private readonly Dictionary<string, TableRows> tables = new();
    private int tablesRevision = -1;
    private int tablesEpoch = -1;

    /// <summary>Bumped whenever the search results are rebuilt, which a keystroke does without a save.</summary>
    private int searchEpoch;

    /// <summary>
    /// A table's rows, sorted, stacked and totalled - worked out once and kept until the
    /// index or the search changes.
    ///
    /// This used to be done on every frame for every open table. The Estate Hall alone is
    /// several hundred rows, and each frame made a new object for every one of them, a
    /// sort, and a text key per row to stack by: megabytes of throwaway memory a second
    /// for a list that had not changed.
    /// </summary>
    private TableRows RowsFor(string id, Func<List<Hit>> build, bool showLocation)
    {
        if (tablesRevision != Configuration.Revision || tablesEpoch != searchEpoch)
        {
            tables.Clear();
            tablesRevision = Configuration.Revision;
            tablesEpoch = searchEpoch;
        }

        if (tables.TryGetValue(id, out var kept)) return kept;

        var made = new TableRows { Rows = Grouped(build()) };

        if (showLocation)
        {
            // Search results only, and done after stacking: the count is the stacked
            // row's, which does not exist until Grouped has run.
            if (Sort is SortQuantityHigh or SortQuantityLow)
            {
                var byCharacter = Cfg.CharacterPriority;

                var byName = made.Rows
                    .OrderBy(r => r.Row.Piece.Name, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(r => byCharacter ? Rank(r.Row.Owner) : 0);

                made.Rows = (Sort == SortQuantityHigh
                        ? byName.ThenByDescending(r => r.Count)
                        : byName.ThenBy(r => r.Count))
                    .ThenBy(r => r.Row.Location, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }

            // How many of each furnishing the whole list holds, and over how many rows.
            // There the same item turns up in several places, and the sum across them is
            // the number someone is usually after.
            made.Places = made.Rows
                .Select(r => PlaceText(r.Row.Location, r.Row.Kind, r.Row.Piece.Where, r.Row.Piece.Detail))
                .ToList();

            made.Totals = new Dictionary<uint, (int, int)>();

            foreach (var (row, count) in made.Rows)
            {
                var had = made.Totals.GetValueOrDefault(row.Piece.ItemId);
                made.Totals[row.Piece.ItemId] = (had.Total + count, had.Rows + 1);
            }
        }

        tables[id] = made;
        return made;
    }

    private void DrawTable(string id, Func<List<Hit>> build, bool showLocation)
    {
        var showWho = showLocation && ShowWho;
        var cols = showWho ? 5 : 4;
        var kept = RowsFor(id, build, showLocation);
        var shown = kept.Rows;

        // A scrolling table claims the rest of the window whether it needs the room or
        // not, which left a short list - two things in your bags - sitting above a screen
        // of nothing. Only ask for a scroll region once there is enough to scroll; below
        // that the table hugs its rows and the window scrolls instead.
        //
        // Search results are drawn the way a saved list is: a furnishing named once, a
        // row under it for each place it is in, and every second furnishing shaded.
        var flags = showLocation
            ? ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.PadOuterX
            : ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp;

        // Search results get a button that unticks every row shown in one press. The
        // header box can do it too, but only once everything is ticked - with some rows
        // ticked it ticks the rest first, which is the opposite of what was wanted.
        if (showLocation)
        {
            var anyKept = false;
            foreach (var (row, _) in shown)
            {
                if (!Cfg.IsWatched(row.Source, row.Piece)) continue;
                anyKept = true;
                break;
            }

            ImGui.BeginDisabled(!anyKept);

            if (ImGui.SmallButton($"Uncheck All###uncheck{id}"))
            {
                foreach (var (row, _) in shown)
                    if (Cfg.IsWatched(row.Source, row.Piece))
                        Cfg.ToggleWatched(row.Source, row.Piece);

                Cfg.Save(Plugin.PluginInterface);
            }

            ImGui.EndDisabled();
        }

        // A scrolling table takes whatever height is left, and when little is left it
        // shrinks to almost nothing. Never smaller than a dozen rows: past that the window
        // scrolls instead, and the results stay on screen.
        var outer = Vector2.Zero;

        if (shown.Count > ScrollAfterRows)
        {
            flags |= ImGuiTableFlags.ScrollY;
            outer = new Vector2(0, Math.Max(ImGui.GetContentRegionAvail().Y,
                                            ImGui.GetTextLineHeightWithSpacing() * 14));
        }

        if (!ImGui.BeginTable(showLocation && !showWho ? id + "4" : id, cols, flags, outer)) return;

        ImGui.TableSetupColumn("##keep", ImGuiTableColumnFlags.WidthFixed, 26);
        if (!showLocation) ImGui.TableSetupColumn("##icon", ImGuiTableColumnFlags.WidthFixed, IconSize + 6);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch, showLocation ? 5 : 3);
        ImGui.TableSetupColumn("Where", ImGuiTableColumnFlags.WidthStretch, showLocation ? 5 : 2);

        // Search results carry the same columns as a saved list, in the same order.
        if (showLocation)
        {
            ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 44);
            if (showWho) ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch, 4);
        }

        // The header row by hand, so its first cell can hold a tick box for the whole
        // table. Ticked when every row shown is remembered; clicking it remembers them
        // all, or forgets them all if they already are.
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        ImGui.TableNextColumn();

        var allKept = shown.Count > 0;
        foreach (var (row, _) in shown)
        {
            if (Cfg.IsWatched(row.Source, row.Piece)) continue;
            allKept = false;
            break;
        }

        var keepAll = allKept;
        if (ImGui.Checkbox("##keepall", ref keepAll) && shown.Count > 0)
        {
            foreach (var (row, _) in shown)
            {
                // Asked first rather than toggled blind: with stacking off, identical
                // rows share one tick, and toggling it twice would undo itself.
                if (Cfg.IsWatched(row.Source, row.Piece) != allKept) continue;

                if (Cfg.ToggleWatched(row.Source, row.Piece)) continue;

                // The list is full. Keep what fitted and say so.
                listFullUntil = DateTime.UtcNow.AddSeconds(5);
                listFullTable = id;
                break;
            }

            Cfg.Save(Plugin.PluginInterface);
        }

        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(allKept ? "Untick every row shown." : "Tick every row shown.");

        if (!showLocation)
        {
            ImGui.TableNextColumn();
            ImGui.TableHeader("##icon");
        }

        ImGui.TableNextColumn();
        ImGui.TableHeader(showLocation ? "Furnishing" : "Item");
        ImGui.TableNextColumn();
        ImGui.TableHeader("Where");

        if (showLocation)
        {
            ImGui.TableNextColumn();
            QtyHeader();

            if (showWho)
            {
                ImGui.TableNextColumn();
                ImGui.TableHeader("Character");
            }
        }

        var index = 0;
        Piece? picked = null;
        var totals = kept.Totals;

        var smallIcon = ImGui.GetTextLineHeight();
        var band = ImGui.GetColorU32(Band);
        var shade = false;
        var any = false;
        uint lastItem = 0;
        var rowAt = -1;

        foreach (var (row, count) in shown)
        {
            var p = row.Piece;
            rowAt++;

            // Rows are in name order, so a furnishing's places sit together. The name is
            // written on the first of them only.
            var named = !showLocation || !any || p.ItemId != lastItem;
            if (showLocation && any && p.ItemId != lastItem) shade = !shade;
            any = true;
            lastItem = p.ItemId;

            ImGui.TableNextRow();
            if (showLocation && shade) ImGui.TableSetBgColor(ImGuiTableBgTarget.RowBg0, band);

            ImGui.TableNextColumn();
            HoverRow(showLocation ? ImGui.GetFrameHeight() : Math.Max(ImGui.GetFrameHeight(), IconSize));
            var keep = Cfg.IsWatched(row.Source, p);

            // Numbered by row. Built from the item and its location, two rows could share
            // an id - the same chair placed and stored in one property - and the two boxes
            // then behaved as one.
            if (ImGui.Checkbox($"##keep{index++}", ref keep))
            {
                if (!Cfg.ToggleWatched(row.Source, p))
                {
                    listFullUntil = DateTime.UtcNow.AddSeconds(5);
                    listFullTable = id;
                }
                else
                    Cfg.Save(Plugin.PluginInterface);
            }

            if (!showLocation)
            {
                ImGui.TableNextColumn();
                Icons.Draw(p.IconId, IconSize);
            }

            // Tinted so a list can be read at a glance for what is out in the room, what
            // is in the storeroom and whose place it is in. The colours are in Settings.
            var tint = Tint(IsStored(p.Where), row.Kind);

            // Plain "x" rather than the multiplication sign: the font atlas is not
            // guaranteed to carry it, and a missing glyph would look like a fault.
            var label = !showLocation && count > 1 ? $"{p.Name}  x{count:N0}" : p.Name;

            ImGui.TableNextColumn();

            if (named)
            {
                if (showLocation)
                {
                    Icons.Draw(p.IconId, smallIcon);
                    ImGui.SameLine();
                    ImGui.TextUnformatted(label);
                }
                else
                {
                    Colored(tint, label);
                }

                // The name is a link: click it for the menu that adds it to a saved list.
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    ImGui.SetTooltip("Click to add this furnishing to a saved list.");
                    if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) picked = p;
                }

                // Only where it adds something: one row already shows its own count.
                if (totals != null && totals.TryGetValue(p.ItemId, out var sum) && sum.Rows > 1)
                {
                    ImGui.SameLine();
                    ImGui.TextDisabled($"- {sum.Total:N0} total");
                }
            }

            ImGui.TableNextColumn();
            var where = kept.Places != null && rowAt < kept.Places.Count
                ? kept.Places[rowAt]
                : string.IsNullOrEmpty(p.Detail)
                    ? SpotNames.Label(p.Where)
                    : $"{SpotNames.Label(p.Where)} - {p.Detail}";

            Colored(tint, where);

            if (showLocation)
            {
                if (row.Partial || Cfg.IsStale(row.TakenUtc))
                {
                    ImGui.SameLine();
                    ImGui.TextColored(Warn, "*");
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip(row.Partial
                            ? "Recorded before the storeroom loaded, so stored items are missing " +
                              "from this property. Open the storeroom while standing there."
                            : "Recorded a while ago. Your own changes re-record themselves, so " +
                              "this only drifts if someone else rearranged the place.");
                }

                ImGui.TableNextColumn();
                ImGui.TextUnformatted($"{count:N0}");

                if (showWho)
                {
                    ImGui.TableNextColumn();
                    if (row.Owner.Length > 0) ImGui.TextDisabled(row.Owner);
                }
            }
        }

        ImGui.EndTable();

        // Opened and drawn out here, after the table: a popup has to be opened at the
        // same level it is drawn at, and inside the table is a level further in.
        var popup = "addto" + id;

        if (picked != null)
        {
            addToList = picked;
            ImGui.OpenPopup(popup);
        }

        DrawAddToList(popup);

        // Held on screen for a few seconds. Shown only on the frame of the click, it was
        // gone before it could be read.
        if (listFullTable == id && DateTime.UtcNow < listFullUntil)
            ImGui.TextColored(Warn, $"The remembered list holds {Configuration.WatchLimit} lines. " +
                                    "Clear something from it first.");
    }

    private DateTime listFullUntil = DateTime.MinValue;
    private string listFullTable = string.Empty;

    // ---------- instructions ----------

    private static void Point(string text)
    {
        ImGui.Bullet();
        ImGui.SameLine();
        ImGui.TextWrapped(text);
    }

    private void DrawHelp()
    {
        ImGui.TextColored(Heading, "Getting started");
        ImGui.Spacing();
        ImGui.TextWrapped("This tool creates a searchable index of your furnishings across all " +
                          "character inventories and estates that you have house editing " +
                          "privileges to.");
        ImGui.Spacing();
        ImGui.TextUnformatted("Estates");
        ImGui.TextWrapped("1. Stand inside the estate and open Housing -> Indoor Furnishings.");
        ImGui.TextWrapped("2. Click the Storeroom tab so stored items load too.");
        ImGui.TextWrapped("3. Step out to the yard and do the same with Outdoor Furnishings.");
        ImGui.Spacing();
        ImGui.TextWrapped("It may take several seconds to fully load items when the window is opened.");
        ImGui.Spacing();
        ImGui.TextWrapped("Each estate only needs this once. After that, FMF updates the record " +
                          "whenever you have the window open.");
        ImGui.Spacing();
        ImGui.TextUnformatted("Inventories");
        ImGui.TextWrapped("Open your inventory, saddlebag or retainer.");
        ImGui.Spacing();
        ImGui.TextWrapped("A message in chat confirms each recording:");
        ImGui.TextDisabled("    [FMF] Private Estate (Owned - Mist, Ward 1, Plot 1): 300 placed, 88 stored.");
        ImGui.TextDisabled("    [FMF] Retainer Name (retainer): 33 furnishings recorded.");
        ImGui.Spacing();
        ImGui.TextWrapped("Once everything is recorded, you can turn these messages off in Settings.");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(Heading, "Commands");
        ImGui.Spacing();
        Point("/fmf or /fsearch - open the window");
        Point("/fmf <text> - search");
        Point("/fmf here - record this property now");
        Point("/fmf bags - rescan bags, saddlebag and retainers");
        Point("/fmf dump - write diagnostics to the log, for reporting a problem");
    }

    // ---------- settings ----------

    private void DrawSettings()
    {
        ImGui.TextColored(Heading, "Recording");
        ImGui.Spacing();

        var guest = Cfg.RecordSharedEstates;
        if (ImGui.Checkbox("Record guest estates for which you have housing privileges", ref guest))
        {
            Cfg.RecordSharedEstates = guest;
            Cfg.Save(Plugin.PluginInterface);
        }

        var company = Cfg.RecordCompanyEstates;
        if (ImGui.Checkbox("Record Free Company estates for which you have housing privileges",
                           ref company))
        {
            Cfg.RecordCompanyEstates = company;
            Cfg.Save(Plugin.PluginInterface);
        }

        var say = Cfg.AnnounceCaptures;
        if (ImGui.Checkbox("Confirm each recording in chat", ref say))
        {
            Cfg.AnnounceCaptures = say;
            Cfg.Save(Plugin.PluginInterface);
        }

        var stale = Cfg.StaleAfterDays;
        ImGui.SetNextItemWidth(120);
        if (ImGui.InputInt("Mark recordings older than (days)", ref stale))
        {
            Cfg.StaleAfterDays = Math.Max(0, stale);
            Cfg.Save(Plugin.PluginInterface);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("An old recording gets a * beside it in search results. 0 turns this off.");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(Heading, "Lists");
        ImGui.Spacing();

        var stack = Cfg.StackIdentical;
        if (ImGui.Checkbox("Combine identical items into one row", ref stack))
        {
            Cfg.StackIdentical = stack;
            Cfg.Save(Plugin.PluginInterface);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Six of the same lamp in one room show as one row with 6 in the Qty column.");

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(Heading, "Character order");
        ImGui.Spacing();
        DrawCharacterOrder();

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(Heading, "Text colors");
        ImGui.Spacing();
        ImGui.TextDisabled("Colors apply to where a furnishing is located.");
        ImGui.Spacing();

        ColorBox("Storeroom", Cfg.ColorStoreroom);
        ColorBox("Inventory", Cfg.ColorInventory);
        ColorBox("Retainers", Cfg.ColorRetainers);
        ColorBox("Owned Estates (Placed)", Cfg.ColorOwned);
        ColorBox("Free Company Estates (Placed)", Cfg.ColorCompany);
        ColorBox("Guest Estates (Placed)", Cfg.ColorGuest);

        if (ImGui.Button("Reset colors"))
        {
            Cfg.ResetColors();
            Cfg.Save(Plugin.PluginInterface);
        }

        if (plugin.Demo.On) DrawDemoNames();
    }

    /// <summary>
    /// The characters, each with buttons to move it up or down. The order set here is the
    /// order of the Furnishings tab and the sidebar, and what "Character priority" follows
    /// by. Until something is moved, it is the logged-in character first and then by name.
    /// </summary>
    private void DrawCharacterOrder()
    {
        var people = SearchCharacters();

        if (people.Count < 2)
        {
            ImGui.TextDisabled("Shows here once more than one character has been recorded.");
            return;
        }

        ImGui.TextDisabled("Sets the order characters are listed in, and what \"Character priority\" follows.");

        var from = -1;
        var to = -1;

        for (var i = 0; i < people.Count; i++)
        {
            ImGui.BeginDisabled(i == 0);
            if (ImGui.SmallButton($"Up###orderup{i}")) { from = i; to = i - 1; }
            ImGui.EndDisabled();

            ImGui.SameLine();
            ImGui.BeginDisabled(i == people.Count - 1);
            if (ImGui.SmallButton($"Down###orderdown{i}")) { from = i; to = i + 1; }
            ImGui.EndDisabled();

            ImGui.SameLine();
            ImGui.TextUnformatted($"{i + 1}. {people[i]}");
        }

        if (from >= 0)
        {
            // The whole list is written down at the first move, so the order on screen
            // becomes the order kept and nobody is left unranked.
            var order = people.ToList();
            (order[from], order[to]) = (order[to], order[from]);

            Cfg.CharacterOrder = order;
            Cfg.Save(Plugin.PluginInterface);
        }

        if (Cfg.CharacterOrder.Count == 0) return;

        if (ImGui.SmallButton("Reset order"))
        {
            Cfg.CharacterOrder = new List<string>();
            Cfg.Save(Plugin.PluginInterface);
        }
    }

    private const int PaletteColumns = 8;

    /// <summary>
    /// The colours on offer, as 0xRRGGBB, eight to a row. A fixed set rather than a free
    /// picker: fifty-six that all read against a dark window are easier to choose from
    /// than sixteen million, most of which do not.
    /// </summary>
    private static readonly uint[] Palette =
    [
        0xFFFFFF, 0xFFBDBD, 0xFFDEC7, 0xFFF7B0, 0xE8FFE0, 0xE5FFFC, 0x9CCFF2, 0xFFDBFF,
        0xF7F7F7, 0xFF4040, 0xFF7F00, 0xFFFF00, 0x00FF00, 0x00FFFF, 0x0000FF, 0xFF00FF,
        0xDEDEDE, 0xFF4A4A, 0xFFA666, 0xFFFFB0, 0x7FFF00, 0xBAFFF0, 0x409EFF, 0xE05E8F,
        0xD6D6D6, 0xFF7D7D, 0xFFCCAB, 0xFFDE73, 0x7FF75E, 0x66E5FF, 0x94BFFF, 0xFF8AC4,
        0xCCCCCC, 0xFFBFBF, 0xFF6600, 0xF0C76B, 0xD4FF7D, 0xABDBE5, 0x7F7FFF, 0xFFB8DE,
        0xBDBDBD, 0xD6BFBF, 0xD6666B, 0xCCCC66, 0xABD647, 0xB0E5E5, 0xB28AFF, 0xDEA6BA,
        0xA6A6A6, 0xC4A1A1, 0xD6BDAB, 0xC7BF9E, 0x38E5B2, 0x3BE5E5, 0xDEBFF7, 0xDE87F2,
    ];

    private static Vector4 PaletteColor(uint rgb) =>
        new(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f, 1f);

    /// <summary>
    /// One colour setting: a swatch showing the current choice, which opens the palette.
    /// </summary>
    private void ColorBox(string label, TextColor color)
    {
        var current = new Vector4(color.R, color.G, color.B, 1f);
        var popup = "palette" + label;
        var swatch = new Vector2(ImGui.GetFrameHeight(), ImGui.GetFrameHeight());

        if (ImGui.ColorButton($"###color{label}", current, ImGuiColorEditFlags.NoTooltip, swatch))
            ImGui.OpenPopup(popup);

        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(label);

        if (!ImGui.BeginPopup(popup)) return;

        for (var i = 0; i < Palette.Length; i++)
        {
            if (i % PaletteColumns != 0) ImGui.SameLine();

            var choice = PaletteColor(Palette[i]);
            if (!ImGui.ColorButton($"###pal{label}{i}", choice, ImGuiColorEditFlags.NoTooltip, swatch))
                continue;

            color.Set(choice.X, choice.Y, choice.Z);
            Cfg.Save(Plugin.PluginInterface);
            ImGui.CloseCurrentPopup();
        }

        ImGui.EndPopup();
    }

    /// <summary>
    /// The stand-in for each name, while screenshot mode is on. The one place the real
    /// names still show, because a box has to say whose it is.
    /// </summary>
    private void DrawDemoNames()
    {
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextColored(Heading, "Demo names");
        ImGui.TextWrapped("For screenshots. These replace names in this window only and are " +
                          "not saved. /fmf demo turns it off. Keep this panel out of the " +
                          "shot - it shows the real names.");
        ImGui.TextDisabled("The character you are logged in as is \"Sample Character\". Retainers " +
                           "are numbered by whose they are.");
        ImGui.Spacing();

        var changed = false;

        foreach (var (key, real) in plugin.Demo.Names)
        {
            var alias = plugin.Demo.Aliases.GetValueOrDefault(key, string.Empty);

            ImGui.SetNextItemWidth(220);
            if (ImGui.InputTextWithHint($"{real}###demo{key}", "Stand-in name...", ref alias, 40))
                plugin.Demo.Aliases[key] = alias;

            // Applied when you finish typing: every change copies the whole index.
            if (ImGui.IsItemDeactivatedAfterEdit()) changed = true;
        }

        if (changed) plugin.RebuildDemo();
    }
}
