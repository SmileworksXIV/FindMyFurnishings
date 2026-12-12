using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FindMyFurnishings;

/// <summary>The Saved Lists tab.</summary>
public sealed partial class MainWindow
{
    private DateTime savedListUntil = DateTime.MinValue;
    private string savedListNote = string.Empty;

    /// <summary>The list whose Delete has been pressed once and is waiting for the second.</summary>
    private string deleteListId = string.Empty;

    private readonly Dictionary<uint, List<(string Text, string Who, bool Stored, PlaceKind Kind, int Count)>> savedWhere = new();
    private int savedRevision = -1;

    /// <summary>How many copies of each saved furnishing exist before the view options are applied.</summary>
    private readonly Dictionary<uint, int> savedBeforeFilters = new();

    /// <summary>Where every copy of every saved furnishing is now, in one walk of the index.</summary>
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

                if (!inScope || !TypeShown(piece.ItemId)) continue;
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

    /// <summary>Saves a list's new name and starts the "Name saved." note. Called on click-away and at each frame's end.</summary>
    private void SaveRename()
    {
        if (!renameUnsaved) return;

        renameUnsaved = false;
        renameSavedUntil = DateTime.UtcNow.AddSeconds(4);
        Cfg.Save(Plugin.PluginInterface);
    }

    /// <summary>A saved list's furnishings by name. Sorted once and kept until the index is next saved.</summary>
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

    /// <summary>A saved list as one table: a row per place, the furnishing named on its first row only.</summary>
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

        ListHeaders();

        var shade = false;
        var filtered = 0;

        foreach (var item in Ordered(list))
        {
            where.TryGetValue(item.ItemId, out var lines);

            // Recorded, but every copy is somewhere the options on the left leave out. Left off
            // the list and counted underneath it.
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
}
