using System;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace FindMyFurnishings;

/// <summary>
/// Whether a housing window is open: the gate on recording a property. The housing containers
/// keep the last estate's contents and still report loaded, so they are only trusted once the
/// game has opened a housing window here. Only windows opened for someone who may edit belong
/// on this list, because it is also the access check. An unknown name never matches.
/// </summary>
public static class HousingUi
{
    public static readonly string[] Candidates =
    [
        "HousingGoods",
        "HousingFurniture",
        "HousingLayout",
        "HousingEditInterior",
        "HousingEditExterior",
        "HousingStoreroom",
    ];

    public static unsafe bool IsOpen(IGameGui gui, out string which)
    {
        which = string.Empty;

        foreach (var name in Candidates)
        {
            try
            {
                var ptr = gui.GetAddonByName(name);
                if (ptr == nint.Zero) continue;

                var addon = (AtkUnitBase*)ptr.Address;
                if (addon == null || !addon->IsVisible) continue;

                which = name;
                return true;
            }
            catch
            {
                // An unknown addon name is not an error; it just never matches.
            }
        }

        return false;
    }
}
