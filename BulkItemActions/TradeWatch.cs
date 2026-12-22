using System;
using System.Collections.Generic;
using System.Linq;

namespace BulkItemActions;

/// <summary>
/// Follows a trade with another player: which of the selected items were put in it, and, once it closes,
/// whether they went. Traded items are deselected; if the trade was canceled they stay selected for the
/// next one. It only looks: you confirm (or cancel) every trade yourself in the game.
/// </summary>
public sealed class TradeWatch(Selection selection)
{
    /// <summary>How long after a trade closes to look at what went (the game may update your bags a moment later).</summary>
    private static readonly TimeSpan FirstLook = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan LastLook = TimeSpan.FromSeconds(3);

    /// <summary>The items put in the trade, and how many each slot held then.</summary>
    private readonly Dictionary<ItemKey, int> offered = [];
    private DateTime? closedAt;
    private string partner = string.Empty;

    /// <summary>The open trade, or null.</summary>
    public (string Partner, bool Locked)? Open { get; private set; }

    /// <summary>What's on your side of the open trade now (gil left out).</summary>
    public List<TradeItem> Items { get; private set; } = [];

    /// <summary>How many selected items went to this player so far.</summary>
    public int Traded { get; private set; }

    /// <summary>A trade just closed and it isn't known yet whether its items went.</summary>
    public bool Settling => Open == null && offered.Count > 0;

    public void Offered(ItemKey key, int quantity) => offered[key] = quantity;

    /// <summary>Is this item in the open trade? (Not if you took it out again by hand.)</summary>
    public bool Contains(ItemKey key) =>
        Open != null && offered.ContainsKey(key) && Items.Any(i => i.ItemId == key.ItemId && i.Hq == key.Hq);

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
            if (trade.Partner != partner)
            {
                partner = trade.Partner;
                Traded = 0;
            }
            Items = Bags.TradeItems();
            return;
        }

        if (Items.Count > 0) Items = [];
        if (offered.Count == 0) return;
        closedAt ??= DateTime.Now;
        var since = DateTime.Now - closedAt.Value;
        if (since < FirstLook || (since < LastLook && !offered.Any(Went))) return;
        Settle();
    }

    private void Settle()
    {
        foreach (var item in offered.Where(Went))
        {
            Traded++;
            selection.Remove(item.Key);
        }
        offered.Clear();
        closedAt = null;
    }

    /// <summary>Has the slot lost the item, or some of its stack, since it was put in the trade?</summary>
    private static bool Went(KeyValuePair<ItemKey, int> item) =>
        Bags.Peek(item.Key.Container, item.Key.Slot) is not { } now
        || now.ItemId != item.Key.ItemId || now.Hq != item.Key.Hq || now.Quantity < item.Value;
}
