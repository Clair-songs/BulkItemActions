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
    /// <summary>The gil a run put in the trade, and what you carried before it did.</summary>
    private int offeredGil;
    private long gilBefore;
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

    /// <summary>How much of a run's gil went in the last trade that closed.</summary>
    public int LastGil { get; private set; }

    /// <summary>A trade just closed and it isn't known yet whether its items and gil went.</summary>
    public bool Settling => Open == null && (offered.Count > 0 || offeredGil > 0);

    /// <summary>For the start of a run: forgets what an earlier run put in this trade (you may have taken it out since).</summary>
    public void Forget()
    {
        offered.Clear();
        offeredGil = 0;
    }

    public void Offered(ItemKey key, int quantity) => offered[key] = quantity;

    /// <summary>To be called before the gil is put in the trade.</summary>
    public void OfferedGil(int amount)
    {
        offeredGil = amount;
        gilBefore = Bags.Gil();
    }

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
            offeredGil = 0;
            selection.Gil = 0;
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
        if (!Settling) return;
        closedAt ??= DateTime.Now;
        var since = DateTime.Now - closedAt.Value;
        if (since < FirstLook || (since < LastLook && !AllWent())) return;
        Settle();
    }

    private void Settle()
    {
        var went = offered.Where(Went).Select(o => o.Key).ToList();
        foreach (var key in went) selection.Remove(key);
        LastWent = went.Count;
        Traded += went.Count;
        // A trade goes through whole or not at all, so the gil went if the items did. Only without items does
        // your gil tell (it changes by what you gave and what you got, but other things change it too).
        LastGil = (offered.Count > 0 ? went.Count > 0 : Bags.Gil() != gilBefore) ? offeredGil : 0;
        selection.Gil = Math.Max(0, selection.Gil - LastGil);
        offeredGil = 0;
        offered.Clear();
        closedAt = null;
    }

    private bool AllWent() => offered.Count > 0 ? offered.All(Went) : Bags.Gil() != gilBefore;

    /// <summary>Has the slot lost the item, or some of its stack, since it was put in the trade?</summary>
    private static bool Went(KeyValuePair<ItemKey, int> item) =>
        Bags.Peek(item.Key.Container, item.Key.Slot) is not { } now
        || now.ItemId != item.Key.ItemId || now.Hq != item.Key.Hq || now.Quantity < item.Value;
}
