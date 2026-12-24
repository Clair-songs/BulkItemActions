using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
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
/// <param name="CategoryId">
/// The type it's listed under: its item type (an ItemUICategory row: Head, Lumber, Ingredient...), 0 if none;
/// weapons and tools go under <see cref="Bags.MainHand"/> or <see cref="Bags.OffHand"/> instead.
/// </param>
/// <param name="CategoryOrder">Where the type comes in the game's own order of types.</param>
/// <param name="Rarity">1 common (white), 2 green, 3 blue, 4 relic (purple), 7 aetherial (pink).</param>
/// <param name="Type">Its own item type's name ("Dark Knight's Arm" for a weapon listed under Main hand).</param>
/// <param name="TypeOrder">Where that type comes in the game's order (keeps each job's weapons together).</param>
/// <param name="WeaponJobs">For a weapon or tool: the short names of the jobs that use it (none otherwise).</param>
/// <param name="ArmouryPage">For gear: the armoury chest page it goes to (null for what doesn't go there, and for soul crystals, which aren't listed).</param>
public sealed record ItemInfo(
    string Name, uint Icon, uint ItemLevel, bool CanDesynth, bool CanReduce, bool Indisposable,
    bool Untradable, bool Unique, bool Collectable, uint CategoryId, string Category, int CategoryOrder,
    byte Rarity, string Type, int TypeOrder, string[] WeaponJobs, InventoryType? ArmouryPage);

/// <summary>An item on your side of a trade: the slot it's in (it stays there until the trade is done), and how many are offered.</summary>
public readonly record struct TradeItem(ItemKey Key, int Quantity);

/// <summary>
/// The trade open with another player: who with, whether you've locked in your side, whether the game is
/// still sending a change, and the gil on your side.
/// </summary>
public readonly record struct OpenTrade(string Partner, uint PartnerId, bool Locked, bool Syncing, int Gil);

/// <summary>A materia melded into an item: its row in the Materia sheet and its grade (0 = I).</summary>
public readonly record struct Melded(ushort Id, byte Grade);

/// <summary>More of the item sheet's facts, for an item's hover card (read only when it's shown).</summary>
public sealed record ItemDetails(string Description, byte EquipLevel, string Jobs, uint SellPrice, bool OnMarket, byte MateriaSlots);

/// <summary>Where items are kept: on you (your bags and armoury chest, or just one of them), with the open retainer, or in your saddlebag.</summary>
public enum Storage
{
    Carried,
    Bags,
    Armoury,
    Retainer,
    Saddlebag,
    /// <summary>Anywhere but your bags: the armoury chest, the open retainer or your saddlebag.</summary>
    Stored,
}

/// <summary>An item in your bags, armoury chest, or an open retainer or saddlebag, as the list shows it.</summary>
public sealed record BagItem(ItemKey Key, int Quantity, ushort Spiritbond, ItemInfo Info, bool InGearSet, Melded[] Materia, bool Tradable)
{
    public InventoryType Container => Key.Container;
    public int Slot => Key.Slot;
}

/// <summary>Reading your bags and armoury chest, and an open retainer or saddlebag (framework thread only).</summary>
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

    /// <summary>A retainer's pages (the game loads them while you talk to the retainer).</summary>
    public static readonly InventoryType[] RetainerPages =
    {
        InventoryType.RetainerPage1, InventoryType.RetainerPage2, InventoryType.RetainerPage3, InventoryType.RetainerPage4,
        InventoryType.RetainerPage5, InventoryType.RetainerPage6, InventoryType.RetainerPage7,
    };

    /// <summary>The saddlebag's two pages, then the paid (Companion app) saddlebag's two.</summary>
    public static readonly InventoryType[] SaddlebagPages = { InventoryType.SaddleBag1, InventoryType.SaddleBag2 };
    public static readonly InventoryType[] PremiumSaddlebagPages = { InventoryType.PremiumSaddleBag1, InventoryType.PremiumSaddleBag2 };

    public static bool IsBag(InventoryType t) => Array.IndexOf(BagPages, t) >= 0;
    public static bool IsArmoury(InventoryType t) => Array.IndexOf(ArmouryPages, t) >= 0;
    public static bool IsRetainer(InventoryType t) => Array.IndexOf(RetainerPages, t) >= 0;
    public static bool IsSaddlebag(InventoryType t) => Array.IndexOf(SaddlebagPages, t) >= 0 || Array.IndexOf(PremiumSaddlebagPages, t) >= 0;
    public static bool IsListed(InventoryType t) => IsBag(t) || IsArmoury(t) || IsRetainer(t) || IsSaddlebag(t);

    /// <summary>Is the container part of that storage?</summary>
    public static bool In(Storage storage, InventoryType t) => storage switch
    {
        Storage.Retainer => IsRetainer(t),
        Storage.Saddlebag => IsSaddlebag(t),
        Storage.Bags => IsBag(t),
        Storage.Armoury => IsArmoury(t),
        Storage.Stored => IsArmoury(t) || IsRetainer(t) || IsSaddlebag(t),
        _ => IsBag(t) || IsArmoury(t),
    };

    /// <summary>The retainer you're talking to (its window open), or null.</summary>
    public static (ulong Id, string Name)? ActiveRetainer()
    {
        if (GameUi.WindowId(Windows.RetainerWindows) == 0) return null;
        var rm = RetainerManager.Instance();
        if (rm == null || !rm->IsReady) return null;
        var r = rm->GetActiveRetainer();
        return r == null || r->RetainerId == 0 ? null : (r->RetainerId, r->NameString);
    }

    /// <summary>Is your saddlebag's window open?</summary>
    public static bool SaddlebagOpen => GameUi.WindowId(Windows.SaddlebagWindows) != 0;

    /// <summary>
    /// Where the item is, in short ("Bag 2 · 14", "Armoury · Head", "Mira · 32", "Saddlebag · 40").
    /// Retainer and saddlebag slots are counted across their pages, as their windows number them.
    /// </summary>
    public static string Where(InventoryType t, int slot, string? retainerName = null)
    {
        var page = Array.IndexOf(BagPages, t);
        if (page >= 0) return $"Bag {page + 1} · {slot + 1}";
        if (IsRetainer(t)) return $"{retainerName ?? "Retainer"} · {Position(RetainerPages, t, slot)}";
        if (Array.IndexOf(SaddlebagPages, t) >= 0) return $"Saddlebag · {Position(SaddlebagPages, t, slot)}";
        if (Array.IndexOf(PremiumSaddlebagPages, t) >= 0) return $"Saddlebag+ · {Position(PremiumSaddlebagPages, t, slot)}";
        return $"Armoury · {PageName(t)}";
    }

    /// <summary>An armoury chest page's name ("Head").</summary>
    public static string PageName(InventoryType t) => t switch
    {
        InventoryType.ArmoryMainHand => "Main hand",
        InventoryType.ArmoryOffHand => "Off-hand",
        InventoryType.ArmoryHead => "Head",
        InventoryType.ArmoryBody => "Body",
        InventoryType.ArmoryHands => "Hands",
        InventoryType.ArmoryLegs => "Legs",
        InventoryType.ArmoryFeets => "Feet",
        InventoryType.ArmoryEar => "Earrings",
        InventoryType.ArmoryNeck => "Necklaces",
        InventoryType.ArmoryWrist => "Bracelets",
        InventoryType.ArmoryRings => "Rings",
        _ => t.ToString(),
    };

    /// <summary>A slot's number counted across a storage's pages (1 to 175 for a retainer).</summary>
    private static int Position(InventoryType[] pages, InventoryType t, int slot)
    {
        var before = 0;
        foreach (var p in pages)
        {
            if (p == t) break;
            var c = Container(p);
            before += c == null ? 0 : c->Size;
        }
        return before + slot + 1;
    }

    /// <summary>The group for items with no item type.</summary>
    public const string OtherCategory = "Other";

    /// <summary>The types weapons and tools are listed under, by the hand they go in (no item type of the game has these ids).</summary>
    public const uint MainHand = 1_000_001;
    public const uint OffHand = 1_000_002;

    /// <summary>The short names of every class and job, in the game's language ("DRK").</summary>
    private static readonly Lazy<HashSet<string>> jobNames = new(() =>
        Services.Data.GetExcelSheet<ClassJob>().Select(j => j.Abbreviation.ExtractText()).Where(n => n.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase));

    /// <summary>Is this exactly a class or job's short name (upper or lower case)?</summary>
    public static bool IsJob(string text) => jobNames.Value.Contains(text);

    private static readonly Dictionary<uint, ItemInfo> infos = [];

    /// <summary>The item sheet's facts about an item (cached).</summary>
    public static ItemInfo Info(uint itemId)
    {
        if (infos.TryGetValue(itemId, out var info)) return info;
        if (Services.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var row))
        {
            var type = row.ItemUICategory.ValueNullable;
            var typeName = type?.Name.ExtractText() ?? string.Empty;
            if (typeName.Length == 0) typeName = OtherCategory;
            var typeOrder = typeName != OtherCategory && type is { } t ? (t.OrderMajor << 8) | t.OrderMinor : int.MaxValue;
            // Weapons and tools by hand (they come first in the game's order); the rest by item type.
            var slot = row.EquipSlotCategory.ValueNullable;
            var (id, category, order) = slot is { MainHand: > 0 } ? (MainHand, "Main hand", 0)
                : slot is { OffHand: > 0 } ? (OffHand, "Off-hand", 1)
                : (typeOrder == int.MaxValue ? 0 : row.ItemUICategory.RowId, typeName, typeOrder);
            // The jobs' short names, as the item's tooltip lists them ("GLA PLD"); row 1 is "All Classes".
            var jobs = id is MainHand or OffHand && row.ClassJobCategory.RowId > 1
                ? row.ClassJobCategory.ValueNullable?.Name.ExtractText().Split(' ', StringSplitOptions.RemoveEmptyEntries) ?? []
                : [];
            info = new ItemInfo(
                row.Name.ExtractText(), row.Icon, row.LevelItem.RowId, row.Desynth > 0, row.AetherialReduce > 0,
                row.IsIndisposable, row.IsUntradable, row.IsUnique, row.IsCollectable,
                id, category, order, row.Rarity, typeName, typeOrder, jobs, slot is { } s ? ArmouryPage(s) : null);
        }
        else
        {
            info = new ItemInfo($"Item #{itemId}", 0, 0, false, false, false, false, false, false, 0, OtherCategory, int.MaxValue, 1,
                OtherCategory, int.MaxValue, [], null);
        }
        infos[itemId] = info;
        return info;
    }

    /// <summary>The armoury chest page gear goes to, by the slot it's worn in (null if it isn't worn, or is a soul crystal).</summary>
    private static InventoryType? ArmouryPage(EquipSlotCategory s) =>
        s.MainHand > 0 ? InventoryType.ArmoryMainHand
        : s.OffHand > 0 ? InventoryType.ArmoryOffHand
        : s.Head > 0 ? InventoryType.ArmoryHead
        : s.Body > 0 ? InventoryType.ArmoryBody
        : s.Gloves > 0 ? InventoryType.ArmoryHands
        : s.Legs > 0 ? InventoryType.ArmoryLegs
        : s.Feet > 0 ? InventoryType.ArmoryFeets
        : s.Ears > 0 ? InventoryType.ArmoryEar
        : s.Neck > 0 ? InventoryType.ArmoryNeck
        : s.Wrists > 0 ? InventoryType.ArmoryWrist
        : s.FingerL > 0 || s.FingerR > 0 ? InventoryType.ArmoryRings
        : null;

    private static readonly Dictionary<uint, ItemDetails> details = [];

    /// <summary>
    /// An item's description, the level and jobs to wear it (0 and empty for what isn't worn), its vendor
    /// price, whether it's on the market board and its materia slots (cached).
    /// </summary>
    public static ItemDetails Details(uint itemId)
    {
        if (details.TryGetValue(itemId, out var d)) return d;
        d = Services.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var row)
            ? new ItemDetails(
                row.Description.ExtractText().Trim(),
                row.EquipSlotCategory.RowId > 0 ? row.LevelEquip : (byte)0,
                row.EquipSlotCategory.RowId > 0 ? row.ClassJobCategory.ValueNullable?.Name.ExtractText() ?? string.Empty : string.Empty,
                row.PriceLow, row.ItemSearchCategory.RowId > 0, row.MateriaSlotCount)
            : new ItemDetails(string.Empty, 0, string.Empty, 0, false, 0);
        details[itemId] = d;
        return d;
    }

    private static readonly Dictionary<(uint, bool), List<(string Name, string Value)>> stats = [];

    /// <summary>
    /// An item's stats as its tooltip lists them (cached): damage, auto-attack and delay for a weapon;
    /// block strength and rate for a shield; defence and magic defence; then its bonuses ("Strength",
    /// "+281"). High quality adds the item's HQ bonus to each. Materia melded into it isn't counted.
    /// </summary>
    public static List<(string Name, string Value)> Stats(uint itemId, bool hq)
    {
        if (stats.TryGetValue((itemId, hq), out var list)) return list;
        list = [];
        if (Services.Data.GetExcelSheet<Item>().TryGetRow(itemId, out var row))
        {
            // The HQ bonus, by stat (12/13 damage, 17/18 block, 21/24 defence, the rest bonuses).
            var extra = new Dictionary<uint, int>();
            if (hq)
            {
                for (var n = 0; n < row.BaseParamSpecial.Count; n++)
                {
                    var id = row.BaseParamSpecial[n].RowId;
                    if (id > 0) extra[id] = extra.GetValueOrDefault(id) + row.BaseParamValueSpecial[n];
                }
            }
            int With(uint id, int value) => value + extra.GetValueOrDefault(id);

            // Told by the item's bonuses: crafting and gathering tools (Craftsmanship, Control, Gathering or
            // Perception, 70–73) carry damage in the data, but the game doesn't show it for them; caster and
            // healer weapons (Intelligence 4 or Mind 5) list both damages the same but show magic damage.
            var tool = false;
            var magic = row.DamageMag > row.DamagePhys;
            for (var n = 0; n < row.BaseParam.Count; n++)
            {
                var id = row.BaseParam[n].RowId;
                tool |= id is >= 70 and <= 73;
                magic |= id is 4 or 5;
            }

            if (!tool && (row.DamagePhys > 0 || row.DamageMag > 0))
            {
                var damage = magic ? With(13, row.DamageMag) : With(12, row.DamagePhys);
                list.Add((magic ? "Magic Damage" : "Physical Damage", damage.ToString()));
                if (row.Delayms > 0)
                {
                    list.Add(("Auto-attack", (Math.Floor(damage * row.Delayms / 30.0) / 100).ToString("0.00", CultureInfo.InvariantCulture)));
                    list.Add(("Delay", (row.Delayms / 1000.0).ToString("0.00", CultureInfo.InvariantCulture)));
                }
            }
            if (row.Block > 0 || row.BlockRate > 0)
            {
                list.Add(("Block Strength", With(18, row.Block).ToString()));
                list.Add(("Block Rate", With(17, row.BlockRate).ToString()));
            }
            if (row.DefensePhys > 0 || row.DefenseMag > 0)
            {
                list.Add(("Defense", With(21, row.DefensePhys).ToString()));
                list.Add(("Magic Defense", With(24, row.DefenseMag).ToString()));
            }
            for (var n = 0; n < row.BaseParam.Count; n++)
            {
                var id = row.BaseParam[n].RowId;
                if (id == 0 || row.BaseParam[n].ValueNullable is not { } param) continue;
                list.Add((param.Name.ExtractText(), $"+{With(id, row.BaseParamValue[n])}"));
            }
        }
        stats[(itemId, hq)] = list;
        return list;
    }

    /// <summary>The materia melded into an item, in slot order (none for most items).</summary>
    private static Melded[] Materia(InventoryItem* item)
    {
        var count = item->GetMateriaCount();
        if (count == 0) return [];
        var melded = new List<Melded>(count);
        for (byte n = 0; n < 5; n++)
        {
            var id = item->GetMateriaId(n);
            if (id != 0) melded.Add(new Melded(id, item->GetMateriaGrade(n)));
        }
        return melded.ToArray();
    }

    private static readonly Dictionary<Melded, (string Name, uint Icon, string Bonus)> materiaInfo = [];

    /// <summary>A melded materia's name, icon and what it adds ("Control +36") (cached).</summary>
    public static (string Name, uint Icon, string Bonus) MateriaInfo(Melded m)
    {
        if (materiaInfo.TryGetValue(m, out var info)) return info;
        info = ($"Materia #{m.Id}", 0, string.Empty);
        if (Services.Data.GetExcelSheet<Lumina.Excel.Sheets.Materia>().TryGetRow(m.Id, out var row) && m.Grade < row.Item.Count)
        {
            var item = row.Item[m.Grade].ValueNullable;
            var stat = row.BaseParam.ValueNullable?.Name.ExtractText() ?? string.Empty;
            info = (item?.Name.ExtractText() ?? info.Name, item?.Icon ?? 0,
                    stat.Length > 0 && m.Grade < row.Value.Count ? $"{stat} +{row.Value[m.Grade]}" : string.Empty);
        }
        materiaInfo[m] = info;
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

    /// <summary>
    /// The items in your bags and armoury chest, and in the retainer or saddlebag whose window is open, in
    /// the game's order. (A retainer's pages stay loaded after you leave it, so its window decides.)
    /// </summary>
    public static List<BagItem> Scan()
    {
        var list = new List<BagItem>();
        var gearSets = GearSetItems();
        IEnumerable<InventoryType> pages = BagPages.Concat(ArmouryPages);
        if (ActiveRetainer() != null) pages = pages.Concat(RetainerPages);
        if (SaddlebagOpen) pages = pages.Concat(SaddlebagPages).Concat(PremiumSaddlebagPages);
        foreach (var t in pages)
        {
            var c = Container(t);
            if (c == null) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var item = c->GetInventorySlot(i);
                if (item == null || item->IsEmpty()) continue;
                var id = item->GetBaseItemId();
                if (id == 0) continue;
                var key = new ItemKey(t, i, id, item->IsHighQuality());
                list.Add(new BagItem(
                    key, (int)item->GetQuantity(),
                    item->GetSpiritbondOrCollectability(), Info(id), gearSets.Contains(key), Materia(item), CanTrade(item)));
            }
        }
        return list;
    }

    /// <summary>
    /// Can this very item be traded or sold to other players? Not if its kind can't be, nor once it has any
    /// spiritbond (it's been worn; for a collectable, the same field is its collectability) or a glamour.
    /// </summary>
    private static bool CanTrade(InventoryItem* item) =>
        !Info(item->GetBaseItemId()).Untradable && item->GetSpiritbondOrCollectability() == 0 && item->GetGlamourId() == 0;

    /// <summary>Can the item in this slot be traded? (True for an empty slot: a run skips those by itself.)</summary>
    public static bool CanTrade(ItemKey key)
    {
        var item = Slot(key.Container, key.Slot);
        return item == null || CanTrade(item);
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
        var pages = IsBag(key.Container) ? BagPages
            : IsRetainer(key.Container) ? RetainerPages
            : Array.IndexOf(SaddlebagPages, key.Container) >= 0 ? SaddlebagPages
            : Array.IndexOf(PremiumSaddlebagPages, key.Container) >= 0 ? PremiumSaddlebagPages
            : new[] { key.Container };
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

    /// <summary>
    /// The containers a move into that storage can fill: the retainer's pages; the (free) saddlebag's
    /// pages, not the paid one's, until it's known which one "Add to Saddlebag" fills; else your bags. (For
    /// the armoury chest, each item has one page it can go to: see <see cref="ItemInfo.ArmouryPage"/>.)
    /// </summary>
    private static InventoryType[] Destination(Storage to) => to switch
    {
        Storage.Retainer => RetainerPages,
        Storage.Saddlebag => SaddlebagPages,
        _ => BagPages,
    };

    /// <summary>Empty slots a move into that storage can use.</summary>
    public static int FreeSlots(Storage to) => FreeSlots(Destination(to));

    /// <summary>Empty slots in these containers.</summary>
    public static int FreeSlots(params InventoryType[] pages)
    {
        var free = 0;
        foreach (var t in pages)
        {
            var c = Container(t);
            if (c == null) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var item = c->GetInventorySlot(i);
                if (item == null || item->IsEmpty()) free++;
            }
        }
        return free;
    }

    /// <summary>Does that storage already hold the item (any quality)? On you: bags, armoury chest or equipped.</summary>
    public static bool Holds(Storage storage, uint itemId)
    {
        InventoryType[] pages = storage switch
        {
            Storage.Retainer => RetainerPages,
            Storage.Saddlebag => [.. SaddlebagPages, .. PremiumSaddlebagPages],
            _ => [.. BagPages, .. ArmouryPages, InventoryType.EquippedItems],
        };
        foreach (var t in pages)
        {
            var c = Container(t);
            if (c == null) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var item = c->GetInventorySlot(i);
                if (item != null && !item->IsEmpty() && item->GetBaseItemId() == itemId) return true;
            }
        }
        return false;
    }

    /// <summary>The most items one trade holds on each side (gil has a slot of its own).</summary>
    public const int TradeSlots = 5;

    /// <summary>The most gil one trade holds on each side.</summary>
    public const int TradeGilLimit = 1_000_000;

    /// <summary>The gil you carry.</summary>
    public static long Gil()
    {
        var mgr = InventoryManager.Instance();
        return mgr == null ? 0 : mgr->GetGil();
    }

    /// <summary>Sets the gil on your side of the open trade.</summary>
    public static void SetTradeGil(int amount)
    {
        var mgr = InventoryManager.Instance();
        if (mgr != null) mgr->SetTradeGilAmount((uint)amount);
    }

    /// <summary>The trade open with another player, or null.</summary>
    public static OpenTrade? ActiveTrade()
    {
        var mgr = InventoryManager.Instance();
        if (mgr == null || !Services.Condition[ConditionFlag.TradeOpen]) return null;
        var locked = mgr->TradeLocalState is TradeState.LockedIn or TradeState.WaitingForConfirmation or TradeState.Confirmed;
        var side = Container(InventoryType.HandIn);
        var gil = side != null && side->Items != null && side->Size > TradeSlots ? side->Items[TradeSlots].Quantity : 0;
        return new OpenTrade(mgr->TradePartnerNameString, mgr->TradePartnerEntityId, locked, mgr->TradeIsSyncPending, gil);
    }

    /// <summary>
    /// The items on your side of the open trade. Each slot is only a link to the item's own slot plus how many
    /// are offered, so its fields are read directly: the game's own getters follow the link, losing the count.
    /// </summary>
    public static List<TradeItem> TradeItems()
    {
        var list = new List<TradeItem>();
        var side = Container(InventoryType.HandIn);
        if (side == null || side->Items == null) return list;
        for (var i = 0; i < Math.Min(TradeSlots, (int)side->Size); i++)
        {
            var offer = side->Items + i;
            if (!offer->IsSymbolic) continue;
            var type = (InventoryType)offer->LinkedInventoryType;
            int slot = offer->LinkedItemSlot;
            if (Peek(type, slot) is { } held) list.Add(new TradeItem(new ItemKey(type, slot, held.ItemId, held.Hq), offer->Quantity));
        }
        return list;
    }

    /// <summary>Sends a trade request to a player.</summary>
    public static void RequestTrade(uint entityId)
    {
        var mgr = InventoryManager.Instance();
        if (mgr != null) mgr->SendTradeRequest(entityId);
    }

    /// <summary>Is a trade request of yours waiting for the other player's answer?</summary>
    public static bool TradeRequestPending()
    {
        var mgr = InventoryManager.Instance();
        return mgr != null && mgr->TradeLocalState == TradeState.TradeRequestPending;
    }

    /// <summary>A copy of a gear-set item you carry or wear.</summary>
    private readonly record struct Copy(ItemKey Key, Melded[] Materia, uint Glamour, byte Stain0, byte Stain1, ushort Spiritbond);

    /// <summary>
    /// The slots of the items your gear sets use. A gear set doesn't say which copy of an item it means,
    /// only its quality, materia, glamour and dyes, so each of its items is matched to one copy you have:
    /// the same quality and materia, then the closest look, then the one you wear, the one in the armoury
    /// chest, and the most worn-in. If no copy has that materia (it was melded after the set was saved),
    /// any could be the one, so all are kept. Copies with a retainer or in your saddlebag never count.
    /// </summary>
    public static HashSet<ItemKey> GearSetItems()
    {
        var kept = new HashSet<ItemKey>();
        var m = RaptureGearsetModule.Instance();
        if (m == null) return kept;

        var sets = new List<List<(uint Id, bool Hq, Melded[] Materia, uint Glamour, byte Stain0, byte Stain1)>>();
        for (var i = 0; i < 100; i++)
        {
            if (!m->IsValidGearset(i)) continue;
            var set = m->GetGearset(i);
            if (set == null) continue;
            var wanted = new List<(uint, bool, Melded[], uint, byte, byte)>();
            foreach (ref var item in set->Items)
            {
                if (item.ItemId == 0) continue;
                var materia = new List<Melded>();
                for (var n = 0; n < 5; n++)
                    if (item.Materia[n] != 0) materia.Add(new Melded(item.Materia[n], item.MateriaGrades[n]));
                // HQ ids are +1,000,000, collectables +500,000.
                wanted.Add((item.ItemId % 500_000, item.ItemId >= 1_000_000, materia.ToArray(), item.GlamourId, item.Stain0Id, item.Stain1Id));
            }
            sets.Add(wanted);
        }
        if (sets.Count == 0) return kept;

        var copies = Copies(sets.SelectMany(s => s).Select(w => w.Id).ToHashSet());
        var used = new HashSet<ItemKey>();
        foreach (var set in sets)
        {
            // A set with two of the same ring needs two copies.
            used.Clear();
            foreach (var want in set)
            {
                if (!copies.TryGetValue(want.Id, out var all)) continue;
                var quality = all.Where(c => c.Key.Hq == want.Hq).ToList();
                if (quality.Count == 0) quality = all;
                var same = quality.Where(c => c.Key.Hq == want.Hq && !used.Contains(c.Key) && c.Materia.SequenceEqual(want.Materia)).ToList();
                if (same.Count == 0)
                {
                    kept.UnionWith(quality.Select(c => c.Key));
                    continue;
                }
                var best = same
                    .OrderByDescending(c => (c.Glamour == want.Glamour ? 1 : 0) + (c.Stain0 == want.Stain0 ? 1 : 0) + (c.Stain1 == want.Stain1 ? 1 : 0))
                    .ThenByDescending(c => c.Key.Container == InventoryType.EquippedItems ? 2 : IsArmoury(c.Key.Container) ? 1 : 0)
                    .ThenByDescending(c => c.Spiritbond)
                    .First();
                used.Add(best.Key);
                kept.Add(best.Key);
            }
        }
        return kept;
    }

    /// <summary>Every copy of these items that you carry or wear, by item.</summary>
    private static Dictionary<uint, List<Copy>> Copies(HashSet<uint> ids)
    {
        var copies = new Dictionary<uint, List<Copy>>();
        foreach (var t in BagPages.Concat(ArmouryPages).Append(InventoryType.EquippedItems))
        {
            var c = Container(t);
            if (c == null) continue;
            for (var i = 0; i < c->Size; i++)
            {
                var item = c->GetInventorySlot(i);
                if (item == null || item->IsEmpty()) continue;
                var id = item->GetBaseItemId();
                if (!ids.Contains(id)) continue;
                if (!copies.TryGetValue(id, out var list)) copies[id] = list = [];
                list.Add(new Copy(new ItemKey(t, i, id, item->IsHighQuality()), Materia(item), item->GetGlamourId(),
                    item->GetStain(0), item->GetStain(1), item->GetSpiritbondOrCollectability()));
            }
        }
        return copies;
    }
}
