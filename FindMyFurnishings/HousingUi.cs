using System;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace FindMyFurnishings;

/// <summary>
/// Whether a housing window is open. This is the gate on recording a property.
/// 
/// The housing containers keep the last estate's contents and still report themselves
/// as loaded. They are only trustworthy for the property you are in once the game has
/// opened a housing window for it.
/// 
/// Only windows the game opens for somebody who may edit the property belong here,
/// because this list is also the access check. A name that does not exist never
/// matches, which fails safe by recording nothing.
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

    /// <summary>
    /// Every housing-related window /fmf dump reports on, including the ones that prove
    /// nothing about editing rights. For diagnosis only; never a reason to record.
    /// </summary>
    public static readonly string[] Diagnostics =
    [
        .. Candidates,
        "HousingSelectBlock",
        "HousingSelectRoom",
        "HousingPortal",
        "HousingConfig",
        "HousingSignBoard",
        "InventoryBuddy",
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
