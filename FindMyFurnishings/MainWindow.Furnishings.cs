using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Interface.Windowing;
using Dalamud.Bindings.ImGui;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace FindMyFurnishings;

/// <summary>The Furnishings tab: everything recorded, grouped by character and place.</summary>
public sealed partial class MainWindow
{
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
    /// Everything indexed, arranged as shown: by character, then by kind. Company property sits
    /// under each character in that company, matched by company, never by who recorded it. A hall
    /// whose company nobody here belongs to comes back in <paramref name="orphans"/>.
    /// </summary>
    private List<CharacterSection>? sectionsCache;
    private List<PropertySnapshot> orphansCache = new();
    private int sectionsRevision = -1;
    private string sectionsMe = string.Empty;

    /// <summary>Cached until the index or the character changes. The lists are reused between frames: read only.</summary>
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

        // Company property belongs to the company, so it is held back here and placed under
        // each character who belongs to it.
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

            // Estates you can edit but do not own. Kept apart: somebody else can empty one between
            // visits, and a count you cannot account for is worse than none.
            var guests = mine.Where(IsGuest).ToList();

            // A chamber is the character's own room in the company's house, so it is listed
            // with the company's property.
            var chambers = mine.Where(IsChamber).ToList();
            var owned = mine.Except(guests).Except(chambers).ToList();

            var retainers = held.Where(h => h.Section == Section.Retainers).ToList();
            var carried = held.Except(retainers).ToList();

            var theirFcProps = company.Length == 0
                ? new List<PropertySnapshot>()
                // By world as well as name. Company names are only unique within a world, so
                // two alts in same-named companies would otherwise see each other's hall.
                : fcProps.Where(p => p.FreeCompany == company
                                     && CharacterName.SameWorld(p.Owner, who)).ToList();

            foreach (var p in theirFcProps) claimed.Add(p.Key.Id);

            var total = mine.Sum(p => p.Pieces.Count) + held.Sum(h => h.Pieces.Count)
                      + theirFcProps.Sum(p => p.Pieces.Count);

            // Named for the character's company, or failing that the one the chamber was recorded under.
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

    /// <summary>A labelled run of rows in a character's section. Drawn only when it has something in it.</summary>
    private void Group<T>(string title, List<T> rows, Action<T> draw)
    {
        if (rows.Count == 0) return;

        ImGui.TextColored(Heading, title);
        foreach (var row in rows) draw(row);
    }

    /// <summary>A property header that explains its number: how much is placed and how much is stored.</summary>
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

        // The address is always shown: several properties can share a name (two apartments
        // are both "Apartment"), and this tells them apart.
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

        // A guest estate is listed by address because the plugin never reads whose it is.
        // What is typed here is your own note, kept locally, and replaces the address everywhere.
        var hint = IsGuest(p) ? "Name this estate..." : "Call it something else...";

        if (ImGui.InputTextWithHint($"##name{p.Key.Id}", hint, ref name, 60))
            p.CustomName = name;

        // Written when you finish typing, not on every key: a save serialises the whole index.
        if (ImGui.IsItemDeactivatedAfterEdit())
            Cfg.Save(Plugin.PluginInterface);

        DrawTable($"##t{p.Key.Id}", () => Sorted(Visible(p.Pieces).Select(x =>
            new Hit("p:" + p.Key.Id, p.Label, p.TakenUtc, p.Partial, x, KindOf(p)))), showLocation: false);

        ImGui.Unindent();
        ImGui.Spacing();
    }

    /// <summary>A container's name under its own character's heading: "Inventory" and "Saddlebag".</summary>
    private static string ShortName(HoldingSnapshot h) =>
        h.Id.StartsWith("bags.", StringComparison.Ordinal) ? "Inventory"
        : h.Id.StartsWith("saddle.", StringComparison.Ordinal) ? "Saddlebag"
        : h.DisplayName;

    private void DrawHolding(HoldingSnapshot h)
    {
        // A container just says how many furnishings it holds, and names what it is counting.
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
}
