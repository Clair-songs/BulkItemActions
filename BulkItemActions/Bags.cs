using System;
using System.Collections.Generic;
using System.Linq;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using Lumina.Excel.Sheets;

namespace BulkItemActions;

/// <summary>
/// An item in a slot, as the selection holds it. Slots change when items move, so a run checks the slot
/// still holds the same item (see <see cref="Bags.Resolve"/>).
/// </summary>
public readonly record struct ItemKey(InventoryType Container, int Slot, uint ItemId, bool Hq);

/// <summary>What the item sheet says about an item (read once per item).</summary>
/// <param name="CategoryId">Its item type (an ItemUICategory row: Head, Lumber, Ingredient...), 0 if none.</param>
/// <param name="CategoryOrder">Where the type comes in the game's own order of types.</param>
/// <param name="Rarity">1 common (white), 2 green, 3 blue, 4 relic (purple), 7 aetherial (pink).</param>
public sealed record ItemInfo(
    string Name, uint Icon, uint ItemLevel, bool CanDesynth, bool CanReduce, bool Indisposable,
    bool Untradable, bool Unique, bool Collectable, uint CategoryId, string Category, int CategoryOrder,
    byte Rarity);

/// <summary>An item in your bags or armoury chest, as the list shows it.</summary>
public sealed record BagItem(ItemKey Key, int Quantity, ushort Spiritbond, ItemInfo Info, bool InGearSet)
{
    public InventoryType Container => Key.Container;
    public int Slot => Key.Slot;
}

/// <summary>Reading your bags and armoury chest (framework thread only).</summary>
public static unsafe class Bags
{
    public static readonly InventoryType[] BagPages =
    {
        InventoryType.Inventory1, InventoryType.Inventory2, InventoryType.Inventory3, InventoryType.Inventory4,
    };

    /// <summary>The armoury chest's pages (soul crystals left out).</summary>
    public static readonly InventoryType[] ArmouryPages =
    {
        InventoryType.ArmoryMainHand, InventoryType.ArmoryOffHand, InventoryType.ArmoryHead, InventoryType.ArmoryBody,
        InventoryType.ArmoryHands, InventoryType.ArmoryLegs, InventoryType.ArmoryFeets, InventoryType.ArmoryEar,
        InventoryType.ArmoryNeck, InventoryType.ArmoryWrist, InventoryType.ArmoryRings,
    };

    public static bool IsBag(InventoryType t) => Array.IndexOf(BagPages, t) >= 0;
    public static bool IsArmoury(InventoryType t) => Array.IndexOf(ArmouryPages, t) >= 0;
    public static bool IsListed(InventoryType t) => IsBag(t) || IsArmoury(t);

    /// <summary>Where the item is, in short ("Bag 2 · 14", "Armoury · Head").</summary>
    public static string Where(InventoryType t, int slot)
    {
        var page = Array.IndexOf(BagPages, t);
        if (page >= 0) return $"Bag {page + 1} · {slot + 1}";
        return "Armoury · " + t switch
        {
            InventoryType.ArmoryMainHand => "Main hand",
            InventoryType.ArmoryOffHand => "Off hand",
            InventoryType.ArmoryHead => "Head",
            InventoryType.ArmoryBody => "Body",
            InventoryType.ArmoryHands => "Hands",
            InventoryType.ArmoryLegs => "Legs",
            InventoryType.ArmoryFeets => "Feet",
            InventoryType.ArmoryEar => "Earrings",
            InventoryType.ArmoryNeck => "Necklace",
            InventoryType.ArmoryWrist => "Bracelets",
            InventoryType.ArmoryRings => "Rings",
            _ => t.ToString(),
        };
    }

    /// <summary>The group for items with no item type.</summary>
    public const string OtherCategory = "Other";

    private static readonly Dictionary<uint, ItemInfo> infos = [];

    /// <summary>The item sheet's facts about an item (cached).</summary>
    public static ItemInfo Info(uint itemId)
    {
        if (infos.TryGetValue(itemId, out var info)) return info;
        if (Services.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var row))
        {
            var type = row.ItemUICategory.ValueNullable;
            var category = type?.Name.ExtractText() ?? string.Empty;
            info = new ItemInfo(
                row.Name.ExtractText(), row.Icon, row.LevelItem.RowId, row.Desynth > 0, row.AetherialReduce > 0,
                row.IsIndisposable, row.IsUntradable, row.IsUnique, row.IsCollectable,
                category.Length > 0 ? row.ItemUICategory.RowId : 0,
                category.Length > 0 ? category : OtherCategory,
                category.Length > 0 && type is { } t ? (t.OrderMajor << 8) | t.OrderMinor : int.MaxValue,
                row.Rarity);
        }
        else
        {
            info = new ItemInfo($"Item #{itemId}", 0, 0, false, false, false, false, false, false, 0, OtherCategory, int.MaxValue, 1);
        }
        infos[itemId] = info;
        return info;
    }

    /// <summary>An item's name for messages, with "(HQ)" for high quality.</summary>
    public static string Name(ItemKey k) => Info(k.ItemId).Name + (k.Hq ? " (HQ)" : "");

    /// <summary>A container the game has loaded, or null.</summary>
    private static InventoryContainer* Container(InventoryType t)
    {
        var mgr = InventoryManager.Instance();
        if (mgr == null) return null;
        var c = mgr->GetInventoryContainer(t);
        return c != null && c->IsLoaded ? c : null;
    }

    /// <summary>The item in a slot, or null when the slot is empty or doesn't exist.</summary>
    public static InventoryItem* Slot(InventoryType t, int slot)
    {
        var c = Container(t);
        if (c == null || slot < 0 || slot >= c->Size) return null;
        var item = c->GetInventorySlot(slot);
        return item == null || item->IsEmpty() ? null : item;
    }

    /// <summary>The items in your bags and armoury chest, in the game's order.</summary>
    public static List<BagItem> Scan()
    {
        var list = new List<BagItem>();
        var gearSets = GearSetItems();
        foreach (var t in BagPages.Concat(ArmouryPages))
        {
            var c = Container(t);
            if (c == null) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var item = c->GetInventorySlot(i);
                if (item == null || item->IsEmpty()) continue;
                var id = item->GetBaseItemId();
                if (id == 0) continue;
                list.Add(new BagItem(
                    new ItemKey(t, i, id, item->IsHighQuality()), (int)item->GetQuantity(),
                    item->GetSpiritbondOrCollectability(), Info(id), gearSets.Contains(id)));
            }
        }
        return list;
    }

    /// <summary>What a slot holds now, or null when it's empty.</summary>
    public static (uint ItemId, bool Hq, int Quantity, ushort Spiritbond)? Peek(InventoryType t, int slot)
    {
        var item = Slot(t, slot);
        if (item == null) return null;
        return (item->GetBaseItemId(), item->IsHighQuality(), (int)item->GetQuantity(), item->GetSpiritbondOrCollectability());
    }

    /// <summary>
    /// The slot holding the selected item now: its own slot if the item's still there, else (unless
    /// <paramref name="exactOnly"/>) another slot of the same bags (or the same armoury page) holding the
    /// same item, not already taken; or null.
    /// </summary>
    public static ItemKey? Resolve(ItemKey key, ICollection<ItemKey> taken, bool exactOnly = false)
    {
        if (Peek(key.Container, key.Slot) is { } now && now.ItemId == key.ItemId && now.Hq == key.Hq) return key;
        if (exactOnly) return null;
        var pages = IsBag(key.Container) ? BagPages : new[] { key.Container };
        foreach (var t in pages)
        {
            var c = Container(t);
            if (c == null) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var item = c->GetInventorySlot(i);
                if (item == null || item->IsEmpty() || item->GetBaseItemId() != key.ItemId || item->IsHighQuality() != key.Hq) continue;
                var found = key with { Container = t, Slot = i };
                if (!taken.Contains(found)) return found;
            }
        }
        return null;
    }

    /// <summary>The items saved in any of your gear sets (base item ids).</summary>
    public static HashSet<uint> GearSetItems()
    {
        var ids = new HashSet<uint>();
        var m = RaptureGearsetModule.Instance();
        if (m == null) return ids;
        for (var i = 0; i < 100; i++)
        {
            if (!m->IsValidGearset(i)) continue;
            var set = m->GetGearset(i);
            if (set == null) continue;
            foreach (ref var item in set->Items)
                if (item.ItemId != 0) ids.Add(item.ItemId % 500_000); // HQ ids are +1,000,000, collectables +500,000
        }
        return ids;
    }
}
