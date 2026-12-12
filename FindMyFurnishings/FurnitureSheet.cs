using System;
using System.Collections.Generic;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace FindMyFurnishings;

/// <summary>
/// Knows which items are furnishings, and gives their names, icons and dye names. The game's
/// indoor and yard furnishing tables are walked once at load.
/// </summary>
public sealed class FurnitureSheet
{
    private readonly Dictionary<uint, Piece> byItemId = new();
    private readonly Dictionary<byte, string> stains = new();

    /// <summary>Items that are outdoor furnishings: those the yard sheet lists and the indoor one does not.</summary>
    private readonly HashSet<uint> outdoorItems = new();

    public bool Ready { get; private set; }

    public void Load(IDataManager data, IPluginLog log)
    {
        byItemId.Clear();
        stains.Clear();
        outdoorItems.Clear();

        // Item first: everything else resolves into it.
        var items = new Dictionary<uint, (string Name, uint Icon)>();
        foreach (var row in data.GetExcelSheet<Item>())
        {
            var name = row.Name.ExtractText();
            if (string.IsNullOrEmpty(name)) continue;
            items[row.RowId] = (name, row.Icon);
        }

        // The furnishing tables. A row with no item attached is a gap in the sheet, of
        // which there are many - skip rather than record an entry with a blank name.
        foreach (var row in data.GetExcelSheet<HousingFurniture>())
        {
            var itemId = row.Item.RowId;
            if (itemId == 0 || !items.TryGetValue(itemId, out var it)) continue;

            byItemId.TryAdd(itemId, new Piece { ItemId = itemId, Name = it.Name, IconId = it.Icon });
        }

        // Yard furnishings live in their own sheet and are what you find on a plot
        // exterior. Without this, outdoor pieces resolve to nothing.
        try
        {
            foreach (var row in data.GetExcelSheet<HousingYardObject>())
            {
                var itemId = row.Item.RowId;
                if (itemId == 0 || !items.TryGetValue(itemId, out var it)) continue;

                // Only a new entry counts as outdoor: one the indoor sheet already had
                // stays an indoor furnishing.
                if (byItemId.TryAdd(itemId, new Piece { ItemId = itemId, Name = it.Name, IconId = it.Icon }))
                    outdoorItems.Add(itemId);
            }
        }
        catch (Exception ex)
        {
            log.Warning($"[FMF] Yard furnishing sheet unavailable: {ex.Message}");
        }

        foreach (var row in data.GetExcelSheet<Stain>())
        {
            var name = row.Name.ExtractText();
            if (!string.IsNullOrEmpty(name) && row.RowId <= byte.MaxValue)
                stains[(byte)row.RowId] = name;
        }

        Ready = byItemId.Count > 0;
        log.Information($"[FMF] Indexed {byItemId.Count:N0} furnishings, " +
                        $"{outdoorItems.Count:N0} of them outdoor, {stains.Count:N0} dyes.");
    }

    /// <summary>True if this item is a furnishing at all - the filter for scanning bags.</summary>
    public bool IsFurnishing(uint itemId) => byItemId.ContainsKey(itemId);

    /// <summary>Whether this is an outdoor furnishing. Anything else recorded is an indoor one.</summary>
    public bool IsOutdoor(uint itemId) => outdoorItems.Contains(itemId);

    public string NameOf(uint itemId) =>
        byItemId.TryGetValue(itemId, out var p) ? p.Name : string.Empty;

    public uint IconOf(uint itemId) =>
        byItemId.TryGetValue(itemId, out var p) ? p.IconId : 0;

    public string StainName(byte stain) =>
        stain == 0 ? string.Empty : stains.GetValueOrDefault(stain, $"Dye {stain}");

    /// <summary>Builds a result row, resolving name and icon from the item id.</summary>
    public Piece Make(uint itemId, Spot where, int quantity = 1, byte stain = 0, string detail = "")
        => new()
        {
            ItemId = itemId,
            Name = NameOf(itemId),
            IconId = IconOf(itemId),
            Quantity = quantity,
            Where = where,
            Stain = stain,
            StainName = StainName(stain),
            Detail = detail,
        };
}
