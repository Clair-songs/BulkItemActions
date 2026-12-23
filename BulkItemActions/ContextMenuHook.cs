using System;
using Dalamud.Game.Gui.ContextMenu;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace BulkItemActions;

/// <summary>
/// Adds "Add to Bulk Selection" (or "Remove from Bulk Selection") to the item menu of anything in your
/// bags, armoury chest, saddlebag or an open retainer. It isn't added while a run is in progress, since the run opens those menus itself.
/// </summary>
public sealed class ContextMenuHook : IDisposable
{
    private readonly Selection selection;
    private readonly Runner runner;
    private readonly Configuration config;
    private readonly Action openWindow;

    public ContextMenuHook(Selection selection, Runner runner, Configuration config, Action openWindow)
    {
        this.selection = selection;
        this.runner = runner;
        this.config = config;
        this.openWindow = openWindow;
        Services.ContextMenu.OnMenuOpened += OnMenuOpened;
    }

    private void OnMenuOpened(IMenuOpenedArgs args)
    {
        if (runner.Running || args.MenuType != ContextMenuType.Inventory) return;
        if (args.Target is not MenuTargetInventory { TargetItem: { } item } || item.IsEmpty) return;
        var container = (InventoryType)(uint)item.ContainerType;
        if (!Bags.IsListed(container)) return;

        var key = new ItemKey(container, (int)item.InventorySlot, item.BaseItemId, item.IsHq);
        var selected = selection.Contains(key);
        args.AddMenuItem(new MenuItem
        {
            Name = selected ? "Remove from Bulk Selection" : "Add to Bulk Selection",
            PrefixChar = 'B',
            PrefixColor = 37,
            OnClicked = _ =>
            {
                selection.Toggle(key);
                if (!selected && config.OpenOnAdd) openWindow();
            },
        });
    }

    public void Dispose() => Services.ContextMenu.OnMenuOpened -= OnMenuOpened;
}
