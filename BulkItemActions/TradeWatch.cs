using System;
using System.Collections.Generic;
using System.Linq;

namespace BulkItemActions;

/// <summary>
/// Follows a trade with another player: what's on your side of it, and, once it closes, whether the items
/// went. Traded items are deselected; if the trade was canceled they stay selected.
/// </summary>
public sealed class TradeWatch(Selection selection)
{
    /// <summary>How long after a trade closes to look at what went (the game may update your bags a moment later).</summary>
    private static readonly TimeSpan FirstLook = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan LastLook = TimeSpan.FromSeconds(5);

    /// <summary>The items a run put in the trade, and how many each slot held then.</summary>
    private readonly Dictionary<ItemKey, int> offered = [];
    private DateTime? closedAt;
    private uint partnerId;

    /// <summary>The open trade, or null.</summary>
    public OpenTrade? Open { get; private set; }

    /// <summary>What's on your side of the open trade now (gil left out).</summary>
    public List<TradeItem> Items { get; private set; } = [];

    /// <summary>How many selected items went to this player so far.</summary>
    public int Traded { get; private set; }

    /// <summary>How many of a run's items went in the last trade that closed.</summary>
    public int LastWent { get; private set; }

    /// <summary>A trade just closed and it isn't known yet whether its items went.</summary>
    public bool Settling => Open == null && offered.Count > 0;

    public void Offered(ItemKey key, int quantity) => offered[key] = quantity;

    /// <summary>Is this item in the open trade?</summary>
    public bool Contains(ItemKey key) => Items.Any(i => i.Key == key);

    /// <summary>Called every frame, before the run's own step.</summary>
    public void Update()
    {
        if (!Services.ClientState.IsLoggedIn)
        {
            Open = null;
            Items = [];
            offered.Clear();
            closedAt = null;
            Traded = 0;
            return;
        }

        Open = Bags.ActiveTrade();
        if (Open is { } trade)
        {
            // Another trade opened before the last one was looked at: settle that one first.
            if (closedAt != null) Settle();
            if (trade.PartnerId != partnerId)
            {
                partnerId = trade.PartnerId;
                Traded = 0;
            }
            Items = Bags.TradeItems();
            return;
        }

        if (Items.Count > 0) Items = [];
        if (offered.Count == 0) return;
        closedAt ??= DateTime.Now;
        var since = DateTime.Now - closedAt.Value;
        if (since < FirstLook || (since < LastLook && !offered.All(Went))) return;
        Settle();
    }

    private void Settle()
    {
        var went = offered.Where(Went).Select(o => o.Key).ToList();
        foreach (var key in went) selection.Remove(key);
        LastWent = went.Count;
        Traded += went.Count;
        offered.Clear();
        closedAt = null;
    }

    /// <summary>Has the slot lost the item, or some of its stack, since it was put in the trade?</summary>
    private static bool Went(KeyValuePair<ItemKey, int> item) =>
        Bags.Peek(item.Key.Container, item.Key.Slot) is not { } now
        || now.ItemId != item.Key.ItemId || now.Hq != item.Key.Hq || now.Quantity < item.Value;
}
