using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FindMyFurnishings;

/// <summary>The Remembered list: lines ticked in a search, kept until unticked.</summary>
public sealed partial class MainWindow
{
    private readonly List<(string? Location, string Who, PlaceKind Kind, int Count)> remembered = new();
    private readonly List<int> rememberedOrder = new();
    private int rememberedRevision = -1;

    /// <summary>
    /// Where each remembered line is now and how many are there, in one walk of the index. A line
    /// whose place or piece has gone keeps a null location. Not narrowed by the view options.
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

    /// <summary>The Remembered list: lines ticked in the results collect here.</summary>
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

            // A long list scrolls in a box of its own. Left to grow, it pushed the results off
            // the window, and a row that vanishes when ticked looks removed.
            var boxed = lines.Count > 9;

            var flags = ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerV |
                        ImGuiTableFlags.PadOuterX;
            if (boxed) flags |= ImGuiTableFlags.ScrollY;

            var outer = boxed
                ? new Vector2(0, ImGui.GetTextLineHeightWithSpacing() * 11)
                : Vector2.Zero;

            // The two lists differ in length only on the frame something was ticked and not yet
            // saved; that frame is skipped. One table id per shape, so column widths are not shared.
            var showWho = ShowWho;

            if (found.Count == lines.Count &&
                ImGui.BeginTable(showWho ? "##rememberedtable" : "##rememberedtable4", showWho ? 5 : 4, flags, outer))
            {
                if (boxed) ImGui.TableSetupScrollFreeze(0, 1);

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
}
