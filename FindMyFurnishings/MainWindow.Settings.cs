using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FindMyFurnishings;

/// <summary>The Settings tab.</summary>
public sealed partial class MainWindow
{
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
    }

    /// <summary>The characters, each with buttons to move it. Until one is moved: logged-in first, then by name.</summary>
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

    /// <summary>The colours on offer, as 0xRRGGBB, eight to a row. All read against a dark window.</summary>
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

    /// <summary>One colour setting: a swatch showing the current choice, which opens the palette.</summary>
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
}
