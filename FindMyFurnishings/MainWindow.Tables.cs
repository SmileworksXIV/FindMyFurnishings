using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FindMyFurnishings;

/// <summary>The table every list of furnishings is drawn with, and the pieces it shares.</summary>
public sealed partial class MainWindow
{
    /// <summary>The menu a furnishing's name opens: each saved list, to add or remove it, and "New list".</summary>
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

    /// <summary>Whether the Character column is drawn in the three lists that have one.</summary>
    private bool ShowWho => Cfg.ShowCharacterColumn;

    /// <summary>The Qty heading. Clicking sorts by quantity, largest first; again reverses. Same setting as "Sort by".</summary>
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

    /// <summary>The columns and heading row of the Remembered list and of a saved list.</summary>
    private void ListHeaders()
    {
        ImGui.TableSetupColumn("##rm", ImGuiTableColumnFlags.WidthFixed, ImGui.GetFrameHeight());
        ImGui.TableSetupColumn("Furnishing", ImGuiTableColumnFlags.WidthStretch, 5);
        ImGui.TableSetupColumn("Where", ImGuiTableColumnFlags.WidthStretch, 5);
        ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 44);
        if (ShowWho) ImGui.TableSetupColumn("Character", ImGuiTableColumnFlags.WidthStretch, 4);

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

    /// <summary>A character's place in the Settings order. Anyone not on it comes last.</summary>
    private int Rank(string owner)
    {
        var at = Cfg.CharacterOrder.IndexOf(Who(owner));
        return at < 0 ? int.MaxValue : at;
    }

    /// <summary>Where a line is. Bags and the saddlebag are "Inventory (Bag 1)"; the rest is the place, then the spot.</summary>
    private static string PlaceText(string label, PlaceKind kind, Spot where, string detail)
    {
        // A retainer is already called one - "Name (retainer)" - so only the page follows.
        if (kind == PlaceKind.Retainer)
            return string.IsNullOrEmpty(detail) ? label : $"{label} - {detail}";

        var spot = SpotNames.Label(where) + (string.IsNullOrEmpty(detail) ? string.Empty : $" ({detail})");
        return kind == PlaceKind.Carried ? spot : $"{label} - {spot}";
    }

    /// <summary>Alphabetical by name, so four Wooden Handrails sit together.</summary>
    private static List<Hit> Sorted(IEnumerable<Hit> rows) =>
        rows.OrderBy(h => h.Piece.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Rows as drawn, identical ones folded with a count: same item, spot, dye and detail in the same place.</summary>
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

    /// <summary>A table's rows, sorted, stacked and totalled. Kept until the index or the search changes.</summary>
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

            // Each row's place, then how many of each furnishing the list holds and over how many rows.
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

        // Search results are drawn the way a saved list is.
        var flags = showLocation
            ? ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerV | ImGuiTableFlags.PadOuterX
            : ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingStretchProp;

        // Search results get a button that unticks every row shown. The header box only
        // does that once everything is ticked.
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

        // A scroll region is only asked for once there is enough to scroll, and never smaller
        // than a dozen rows: past that the window scrolls instead.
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

        // The header row by hand, so its first cell can hold a tick box for the whole table.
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

            // Numbered by row. Ids built from item and location could collide: the same chair
            // placed and stored in one property.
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
}
