using System.Collections.Generic;
using System.Linq;

namespace BulkItemActions;

/// <summary>The items picked for the next run (kept while the game runs, not saved: slots change).</summary>
public sealed class Selection
{
    private readonly HashSet<ItemKey> keys = [];
    private ulong retainerId;

    public int Count => keys.Count;

    /// <summary>The gil still to give in trades (typed in the trade box; goes down as trades go through).</summary>
    public long Gil { get; set; }

    public bool Contains(ItemKey key) => keys.Contains(key);
    public void Add(ItemKey key) => keys.Add(key);
    public void Remove(ItemKey key) => keys.Remove(key);
    public void Clear() => keys.Clear();

    /// <summary>Drops the picks that match (after a sort, which moves items to other slots).</summary>
    public void ClearWhere(System.Func<ItemKey, bool> which) => keys.RemoveWhere(k => which(k));

    public void Toggle(ItemKey key)
    {
        if (!keys.Remove(key)) keys.Add(key);
    }

    /// <summary>The selected items in the game's order (bags first, then the armoury chest).</summary>
    public List<ItemKey> Ordered() => keys.OrderBy(k => (int)k.Container).ThenBy(k => k.Slot).ToList();

    /// <summary>
    /// Drops retainer picks once you leave that retainer (another's slots hold other things), and
    /// saddlebag picks once its window closes. Called every frame, except during a run.
    /// </summary>
    public void DropStale()
    {
        var retainer = Bags.ActiveRetainer()?.Id ?? 0;
        if (retainer != retainerId)
        {
            keys.RemoveWhere(k => Bags.IsRetainer(k.Container));
            retainerId = retainer;
        }
        if (keys.Any(k => Bags.IsSaddlebag(k.Container)) && !Bags.SaddlebagOpen)
            keys.RemoveWhere(k => Bags.IsSaddlebag(k.Container));
    }

    /// <summary>Drops picks whose slot no longer holds that item (it was used, moved or sorted).</summary>
    public void Prune(IEnumerable<BagItem> present)
    {
        if (keys.Count == 0) return;
        var now = present.Select(i => i.Key).ToHashSet();
        keys.RemoveWhere(k => !now.Contains(k));
    }
}
