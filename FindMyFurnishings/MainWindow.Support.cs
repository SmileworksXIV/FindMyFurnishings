using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FindMyFurnishings;

/// <summary>The Support tab: getting started and the commands.</summary>
public sealed partial class MainWindow
{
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
    }
}
