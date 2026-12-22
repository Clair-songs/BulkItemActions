using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace BulkItemActions;

/// <summary>
/// Reading and clicking the game's windows (framework thread only). Clicking is done the way automation
/// plugins do it (ECommons' Callback.Fire): firing the window's callback with the values a click sends.
/// The values for each window are in <see cref="Windows"/>.
/// </summary>
public static unsafe class GameUi
{
    /// <summary>A window that's open, shown and finished loading, or null.</summary>
    public static AtkUnitBase* Ready(string name)
    {
        var a = Services.GameGui.GetAddonByName<AtkUnitBase>(name);
        return a != null && a->IsVisible && a->IsReady && a->IsFullyLoaded() ? a : null;
    }

    public static bool IsOpen(string name) => Ready(name) != null;

    /// <summary>
    /// Fires a window's callback (what a click in it does): each value an int, uint, bool, or null for an
    /// empty value. Does nothing when the window isn't open.
    /// </summary>
    public static void Fire(string name, bool close, params object?[] values)
    {
        var addon = Ready(name);
        if (addon == null) return;
        var size = sizeof(AtkValue) * Math.Max(1, values.Length);
        var ptr = (AtkValue*)Marshal.AllocHGlobal(size);
        try
        {
            new Span<byte>(ptr, size).Clear();
            for (var i = 0; i < values.Length; i++)
            {
                switch (values[i])
                {
                    case int n:
                        ptr[i].Type = AtkValueType.Int;
                        ptr[i].Int = n;
                        break;
                    case uint u:
                        ptr[i].Type = AtkValueType.UInt;
                        ptr[i].UInt = u;
                        break;
                    case bool b:
                        ptr[i].Type = AtkValueType.Bool;
                        ptr[i].Byte = (byte)(b ? 1 : 0);
                        break;
                    default:
                        ptr[i].Type = AtkValueType.Undefined;
                        break;
                }
            }
            addon->FireCallback((uint)values.Length, ptr, close);
        }
        finally
        {
            Marshal.FreeHGlobal((nint)ptr);
        }
    }

    /// <summary>Closes a window the way its close button does, if it's open.</summary>
    public static void Close(string name)
    {
        var a = Ready(name);
        if (a != null) a->Close(true);
    }

    /// <summary>The id of the first of these windows that's open, or 0.</summary>
    public static uint WindowId(IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            var a = Ready(name);
            if (a != null) return a->Id;
        }
        return 0;
    }

    /// <summary>The entries of the open item menu, as text (count in AtkValues[0], texts from AtkValues[8]).</summary>
    public static List<string>? MenuEntries()
    {
        var a = Ready(Windows.ContextMenu);
        if (a == null || a->AtkValues == null || a->AtkValuesCount == 0) return null;
        var count = (int)a->AtkValues[0].UInt;
        var list = new List<string>();
        for (var i = 0; i < count && 8 + i < a->AtkValuesCount; i++)
        {
            var v = a->AtkValues[8 + i];
            list.Add(IsText(v.Type) && v.String.Value != null ? Text(v.String.Value) : string.Empty);
        }
        return list;
    }

    /// <summary>Opens the item menu on a slot, "from" the window showing it (as a right-click does).</summary>
    public static void OpenItemMenu(FFXIVClientStructs.FFXIV.Client.Game.InventoryType container, int slot, uint ownerWindowId)
    {
        var agent = AgentInventoryContext.Instance();
        if (agent != null && ownerWindowId != 0) agent->OpenForItemSlot(container, slot, 0, ownerWindowId);
    }

    /// <summary>
    /// Discards the item in a slot the way the item menu's Discard does (the game's own checks and its
    /// "Discard?" yes/no box), without opening the menu. False if the slot is empty or nothing's open to own it.
    /// </summary>
    public static bool DiscardItem(FFXIVClientStructs.FFXIV.Client.Game.InventoryType container, int slot, uint ownerWindowId)
    {
        var agent = AgentInventoryContext.Instance();
        var item = Bags.Slot(container, slot);
        if (agent == null || item == null || ownerWindowId == 0) return false;
        agent->DiscardItem(item, container, slot, ownerWindowId);
        return true;
    }

    /// <summary>
    /// Offers an item in the open trade the way a right-click on it does, when the trade window has taken
    /// over right-clicks (the game then skips the item menu). False if it hasn't: its menu has "Trade".
    /// </summary>
    public static bool OfferInTrade(FFXIVClientStructs.FFXIV.Client.Game.InventoryType container, int slot)
    {
        var menu = AgentInventoryContext.Instance();
        var trade = AgentTrade.Instance();
        if (menu == null || trade == null) return false;
        var info = menu->ContextCallbackInfos;
        if (info == null || !info->IsCustomItemContextMenu || info->Handler != &trade->InventoryContextEvent) return false;
        info->Handler->HandleCallback((uint)slot, container, default, info->CallbackParam);
        return true;
    }

    /// <summary>
    /// Does the open "how many?" box go up to exactly this many (so it's asking about this stack, not about
    /// gil or anything else)? The highest number a box takes is among its first values.
    /// </summary>
    public static bool AsksUpTo(int quantity)
    {
        var a = Ready(Windows.Quantity);
        if (a == null || a->AtkValues == null) return false;
        for (var i = 0; i < Math.Min(8, (int)a->AtkValuesCount); i++)
        {
            var v = a->AtkValues[i];
            if (v.Type is AtkValueType.Int or AtkValueType.UInt && v.UInt == (uint)quantity) return true;
        }
        return false;
    }

    /// <summary>Opens a game window through its agent (the bags, the armoury chest).</summary>
    public static void ShowAgent(AgentId id)
    {
        var module = AgentModule.Instance();
        if (module == null) return;
        var agent = module->GetAgentByInternalId(id);
        // Show() only when the caller found its window shut: an agent can be "active" with its window closed.
        if (agent != null) agent->Show();
    }

    /// <summary>
    /// Sends a text command as if typed in chat (framework thread). Only the plugin's own fixed commands
    /// are ever sent: /itemsort, /inventory, /armourychest and /saddlebag.
    /// </summary>
    public static void SendCommand(string command)
    {
        var ui = UIModule.Instance();
        if (ui == null) return;
        var str = Utf8String.FromString(command);
        try
        {
            ui->ProcessChatBoxEntry(str);
        }
        finally
        {
            str->Dtor(true);
        }
    }

    private static bool IsText(AtkValueType type) => ((int)type & 0xF) is 8 or 0xA;

    private static string Text(byte* ptr)
    {
        try
        {
            return new Lumina.Text.ReadOnly.ReadOnlySeStringSpan(ptr).ExtractText().Trim();
        }
        catch
        {
            return Marshal.PtrToStringUTF8((nint)ptr) ?? string.Empty;
        }
    }
}

/// <summary>
/// The game windows a run deals with, and the callback values that click them. Where each came from:
/// the item menu's from Gil Ledger (seen working in game), the rest as automation plugins send them
/// (ECommons, YesAlready, AutoDuty's desynthesis helper). Not every one is confirmed on this patch:
/// a run that stalls on a window logs it, so it's quick to fix here.
/// </summary>
public static class Windows
{
    public const string ContextMenu = "ContextMenu";
    public const string YesNo = "SelectYesno";

    /// <summary>Desynthesis: "Desynthesize this item?" (and its "Desynthesize"/"Cancel" buttons).</summary>
    public const string SalvageDialog = "SalvageDialog";
    /// <summary>Desynthesis results.</summary>
    public const string SalvageResult = "SalvageResult";
    /// <summary>The game's own bulk desynthesis progress window (its checkbox in SalvageDialog).</summary>
    public const string SalvageAuto = "SalvageAutoDialog";

    /// <summary>Materia extraction: "Extract materia from this item?"</summary>
    public const string MaterializeDialog = "MaterializeDialog";

    /// <summary>Aetherial reduction results, and the game's own bulk reduction window.</summary>
    public const string PurifyResult = "PurifyResult";
    public const string PurifyAuto = "PurifyAutoDialog";

    /// <summary>The trade with another player. A run never clicks anything in it: locking in and confirming are yours.</summary>
    public const string Trade = "Trade";
    /// <summary>"How many?", for part of a stack (and for gil).</summary>
    public const string Quantity = "InputNumeric";

    /// <summary>The bag windows, whichever layout you use; a bag item's menu opens "from" the open one.</summary>
    public static readonly string[] BagWindows = { "Inventory", "InventoryLarge", "InventoryExpansion" };
    public static readonly string[] ArmouryWindows = { "ArmouryBoard" };
    /// <summary>A retainer's inventory window (either layout); its items' menus open "from" it.</summary>
    public static readonly string[] RetainerWindows = { "InventoryRetainerLarge", "InventoryRetainer" };
    public static readonly string[] SaddlebagWindows = { "InventoryBuddy" };

    /// <summary>The window an item's menu opens "from", by where the item is.</summary>
    public static string[] For(FFXIVClientStructs.FFXIV.Client.Game.InventoryType t) =>
        Bags.IsBag(t) ? BagWindows : Bags.IsArmoury(t) ? ArmouryWindows : Bags.IsRetainer(t) ? RetainerWindows : SaddlebagWindows;

    /// <summary>Every window a run waits on or answers (none of them open means the game is ready).</summary>
    public static readonly string[] Dialogs =
    {
        ContextMenu, YesNo, Quantity, SalvageDialog, SalvageResult, SalvageAuto, MaterializeDialog, PurifyResult, PurifyAuto,
    };

    // Clicks: (window, close, values).
    public static void MenuChoose(int entry) => GameUi.Fire(ContextMenu, true, 0, entry, 0u, null, null);
    public static void MenuCancel() => GameUi.Fire(ContextMenu, true, 0, -1, 0u, null, null);
    public static void Yes() => GameUi.Fire(YesNo, true, 0);
    public static void No() => GameUi.Fire(YesNo, true, 1);
    public static void EnterQuantity(int quantity) => GameUi.Fire(Quantity, true, quantity);
    public static void Desynthesize() => GameUi.Fire(SalvageDialog, true, 0, false);
    public static void Extract() => GameUi.Fire(MaterializeDialog, true, 0);
}
