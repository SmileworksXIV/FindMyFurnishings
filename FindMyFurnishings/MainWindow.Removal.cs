using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FindMyFurnishings;

/// <summary>The Removal tab: forgetting what has been recorded.</summary>
public sealed partial class MainWindow
{
    /// <summary>Deleting has its own tab. Forgetting a property discards a record only a visit can rebuild.</summary>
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

        // Laid out as the Furnishings tab is, from the same arrangement.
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

        // Two presses: the only way back is a visit to every estate and every retainer.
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

    /// <param name="scope">Whose section the row is in. Company property appears under several characters.</param>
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
}
