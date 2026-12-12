using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FindMyFurnishings;

/// <summary>The plugin window. This file holds what every tab shares; each tab has its own MainWindow.*.cs file.</summary>
public sealed partial class MainWindow : Window
{
    private const float IconSize = 24f;

    private readonly Plugin plugin;
    private string search = string.Empty;

    /// <summary>The furnishing whose name was clicked, while its "Add to list" menu is up.</summary>
    private Piece? addToList;

    private Configuration Cfg => plugin.Config;

    private static string Me => Plugin.LocalPlayerName;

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

    /// <summary>Set once the window has been drawn for the first time this session.</summary>
    private bool firstDrawDone;

    /// <summary>True until a furnishing is recorded anywhere. Pieces are counted, not places: bags can be on record empty.</summary>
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

            // A fresh install has nothing to search, so the first draw opens on Support. Once
            // any furnishing is recorded this never applies again. A typed search still wins.
            var supportFlags = ImGuiTabItemFlags.None;

            if (!firstDrawDone)
            {
                firstDrawDone = true;

                if (!selectSearch && NothingRecorded()) supportFlags = ImGuiTabItemFlags.SetSelected;
            }

            selectSearch = false;

            if (ImGui.BeginTabItem("Search", searchFlags)) { DrawSearch(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Saved Lists")) { DrawSavedLists(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Furnishings")) { DrawPlaces(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Settings")) { DrawSettings(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Removal")) { DrawRemoval(); ImGui.EndTabItem(); }
            if (ImGui.BeginTabItem("Support", supportFlags)) { DrawHelp(); ImGui.EndTabItem(); }
            ImGui.EndTabBar();
        }

        // A name being typed when its box stopped being drawn. See SaveRename.
        if (renameUnsaved && !ImGui.IsAnyItemActive()) SaveRename();
    }

    /// <summary>The view options down the left, and the tab's own content beside them.</summary>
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

    public override void OnClose()
    {
        SaveRename();
        base.OnClose();
    }

    private static readonly Vector4 Band = new(1f, 1f, 1f, 0.045f);
    private static readonly Vector4 Hover = new(1f, 1f, 1f, 0.13f);

    /// <summary>A small square button with a cross drawn in its centre. A typed x sits on the baseline, off-centre.</summary>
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

    /// <summary>Greys the row under the mouse. Called in a row's first cell, with the height of its tallest content.</summary>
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

    private static readonly Vector4 Heading = new(0.85f, 0.78f, 0.55f, 1f);
    private static readonly Vector4 Warn = new(0.95f, 0.75f, 0.25f, 1f);

    private static PlaceKind KindOf(PropertySnapshot p) =>
        IsGuest(p) ? PlaceKind.Guest
        : p.Estate == EstateType.FreeCompanyEstate ? PlaceKind.Company
        : PlaceKind.Owned;

    private static PlaceKind KindOf(HoldingSnapshot h) =>
        h.Section == Section.Retainers ? PlaceKind.Retainer : PlaceKind.Carried;

    private static bool IsStored(Spot where) => where is Spot.IndoorStoreroom or Spot.OutdoorStoreroom;

    /// <summary>The colour a row is written in, from Settings. A stored piece takes the storeroom colour wherever it is.</summary>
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

    /// <summary>The heading over a character's company property. No names: it sits under the character's own heading.</summary>
    private static string CompanyHeading(string who) => "Free Company Estate";

    /// <summary>Whether a property is somebody else's that you may edit. Only the teleport list says so; silence means yours.</summary>
    private static bool IsGuest(PropertySnapshot p) => p.Estate == EstateType.SharedEstate;

    /// <summary>A Free Company chamber: named one by the game, or a numbered room that is not an apartment.</summary>
    private static bool IsChamber(PropertySnapshot p) =>
        p.Estate == EstateType.PersonalChambers
        || (p.Estate == null && p.Key.Room > 0 && !p.Key.IsApartment);

    /// <summary>A character's name, or Unknown for anything recorded before names were kept.</summary>
    private static string Who(string owner) =>
        string.IsNullOrWhiteSpace(owner) ? "Unknown" : owner;

    /// <summary>The pieces a list should show, after the stored-only filter.</summary>
    private List<Piece> Visible(List<Piece> pieces) =>
        Cfg.SearchStoredOnly
            ? pieces.Where(x => !SpotNames.IsPlaced(x.Where)).ToList()
            : pieces;

    /// <summary>When this was recorded and whether it was complete. Every list says how old its record is.</summary>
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
}
