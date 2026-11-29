using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;

namespace FindMyFurnishings;

/// <summary>
/// Screenshot mode: every character and retainer name on screen swapped for a stand-in.
///
/// It works on a copy. The window is pointed at a duplicate of the index with the names
/// rewritten, and the real one is never touched - recording carries on into it as usual,
/// and nothing done to the copy is written to disk. Turning the mode off, or reloading
/// the plugin, throws the copy away.
///
/// Kept in one file on purpose, so it can be lifted out again in one piece.
/// </summary>
public sealed class Demo
{
    private const string CharacterKey = "c:";
    private const string RetainerKey = "r:";

    /// <summary>
    /// The stand-in a character starts with: the one logged in is "Sample Character", the
    /// next "Sample Alt", and any after that "Sample Alt 2", "Sample Alt 3".
    /// </summary>
    private static string CharacterDefault(int index) =>
        index == 0 ? "Sample Character" : index == 1 ? "Sample Alt" : $"Sample Alt {index}";

    /// <summary>
    /// The stand-in a retainer starts with, named for whose it is and numbered within
    /// that character: "Character Retainer 1", "Alt Retainer 2", "Alt 2 Retainer 1".
    /// </summary>
    private static string RetainerDefault(int ownerIndex, int number)
    {
        var whose = ownerIndex <= 0 ? "Character" : ownerIndex == 1 ? "Alt" : $"Alt {ownerIndex}";
        return $"{whose} Retainer {number}";
    }

    /// <summary>The stand-in for each real name. Kept between rebuilds so an edit sticks.</summary>
    public Dictionary<string, string> Aliases { get; } = new();

    /// <summary>Every name that has a stand-in, with the real name to label its box.</summary>
    public List<(string Key, string Real)> Names { get; private set; } = new();

    /// <summary>The rewritten copy the window reads from, or null when the mode is off.</summary>
    public Configuration? Config { get; private set; }

    /// <summary>The logged-in character, under their stand-in.</summary>
    public string Me { get; private set; } = string.Empty;

    public bool On => Config != null;

    public void Off()
    {
        Config = null;
        Configuration.Revision++;
    }

    public void Build(Configuration real, string me)
    {
        Collect(real, me);

        var copy = JsonSerializer.Deserialize<Configuration>(JsonSerializer.Serialize(real))
                   ?? throw new InvalidOperationException("The index could not be copied.");
        copy.MarkDemo();

        // An address is as good as a name for finding someone, so each one is swapped for
        // a made-up plot. A house and its yard share an address and get the same stand-in.
        var plots = new Dictionary<string, string>();

        foreach (var p in copy.Properties.Values.OrderBy(x => x.Key.Id, StringComparer.Ordinal))
        {
            var address = p.Address.Replace(" (yard)", string.Empty, StringComparison.Ordinal);
            if (address.Length == 0) continue;

            if (!plots.TryGetValue(address, out var fake))
            {
                fake = $"Mist, Ward {plots.Count + 1}, Plot {plots.Count + 1}";
                plots[address] = fake;
            }

            p.Address = p.Address.Replace(address, fake, StringComparison.Ordinal);
            p.DisplayName = p.DisplayName.Replace(address, fake, StringComparison.Ordinal);
        }

        foreach (var p in copy.Properties.Values)
        {
            p.Owner = Character(p.Owner);

            // A name typed in by hand could be anything, a person's included. The address
            // underneath is what the plugin recorded itself.
            p.CustomName = string.Empty;
        }

        var moved = new Dictionary<string, string>();
        var holdings = new Dictionary<string, HoldingSnapshot>();

        foreach (var h in copy.Holdings.Values)
        {
            var was = h.Id;
            var owner = Character(h.Owner);
            var retainer = RetainerOf(h);

            if (retainer.Length > 0)
            {
                var alias = Alias(RetainerKey + retainer);
                h.DisplayName = $"{alias} (retainer)";
                h.Id = InventoryScanner.RetainerId(alias, owner);
            }
            else
            {
                var bare = CharacterName.Bare(h.Owner);
                if (bare.Length > 0)
                {
                    var alias = Alias(CharacterKey + bare);
                    h.DisplayName = h.DisplayName.Replace(bare, alias, StringComparison.Ordinal);
                    h.Id = h.Id.Replace(bare, alias, StringComparison.Ordinal);
                }
            }

            h.Owner = owner;
            moved[was] = h.Id;
            holdings[h.Id] = h;
        }

        copy.Holdings = holdings;

        // Remembered lines point at a container by its id, which has just changed.
        foreach (var w in copy.WatchedLines)
            if (w.Source.StartsWith("h:", StringComparison.Ordinal)
                && moved.TryGetValue(w.Source[2..], out var to))
                w.Source = "h:" + to;

        copy.CompanyOf = copy.CompanyOf
            .GroupBy(k => Character(k.Key))
            .ToDictionary(g => g.Key, g => g.First().Value);

        copy.SearchExcluded = copy.SearchExcluded.Select(Character).Distinct().ToList();
        copy.CharacterOrder = copy.CharacterOrder.Select(Character).Distinct().ToList();

        Me = Character(me);
        Config = copy;
        Configuration.Revision++;
    }

    /// <summary>Finds every name in the index and gives a stand-in to any without one.</summary>
    private void Collect(Configuration real, string me)
    {
        var characters = real.Properties.Values.Select(p => p.Owner)
            .Concat(real.Holdings.Values.Select(h => h.Owner))
            .Concat(real.CompanyOf.Keys)
            .Append(me)
            .Select(CharacterName.Bare)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct()
            .OrderByDescending(n => n == CharacterName.Bare(me))
            .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        // Each retainer once, with whose it is: grouped by character in the order above,
        // then by name, so the numbering is the same every time.
        var retainers = real.Holdings.Values
            .Select(h => (Name: RetainerOf(h), Owner: characters.IndexOf(CharacterName.Bare(h.Owner))))
            .Where(r => r.Name.Length > 0)
            .GroupBy(r => r.Name)
            .Select(g => g.First())
            .OrderBy(r => r.Owner < 0 ? int.MaxValue : r.Owner)
            .ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var names = new List<(string, string)>();

        for (var i = 0; i < characters.Count; i++)
        {
            var key = CharacterKey + characters[i];
            Aliases.TryAdd(key, CharacterDefault(i));
            names.Add((key, characters[i]));
        }

        var numbered = new Dictionary<int, int>();

        foreach (var (name, owner) in retainers)
        {
            var number = numbered.GetValueOrDefault(owner) + 1;
            numbered[owner] = number;

            var key = RetainerKey + name;
            Aliases.TryAdd(key, RetainerDefault(owner, number));
            names.Add((key, $"{name} (retainer)"));
        }

        Names = names;
    }

    /// <summary>A box left empty must not fall back to the real name.</summary>
    private string Alias(string key) =>
        Aliases.TryGetValue(key, out var a) && !string.IsNullOrWhiteSpace(a) ? a.Trim() : "Name";

    /// <summary>"Real Name (World)" under its stand-in, keeping the world.</summary>
    private string Character(string label)
    {
        if (string.IsNullOrWhiteSpace(label)) return label;

        var bare = CharacterName.Bare(label);
        return CharacterName.With(Alias(CharacterKey + bare), CharacterName.World(label));
    }

    /// <summary>A retainer's name out of its id, "retainer.Name@Owner". Empty for anything else.</summary>
    private static string RetainerOf(HoldingSnapshot h)
    {
        const string prefix = "retainer.";
        if (!h.Id.StartsWith(prefix, StringComparison.Ordinal)) return string.Empty;

        var rest = h.Id[prefix.Length..];
        var at = rest.IndexOf('@');
        return at >= 0 ? rest[..at] : rest;
    }
}
