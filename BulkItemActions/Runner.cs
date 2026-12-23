using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;

namespace BulkItemActions;

/// <summary>One line of a run's log: what happened to an item.</summary>
public readonly record struct RunNote(string Item, string Text, bool Ok);

/// <summary>
/// Runs an action on the selected items, one at a time, from the framework update: opens the item's
/// menu from the window it's in (bags, armoury chest, retainer or saddlebag), picks the entry, answers
/// the dialog that follows, and waits for the item to change (gone, moved, one fewer, or spiritbond
/// reset) and the character to be free again. A trade takes five items at a time: the run fills the open
/// trade, completes it, and asks the same player for another until everything is traded. It stops, and
/// asks no more, as soon as a trade is canceled or isn't accepted.
/// </summary>
public sealed class Runner
{
    private enum Step
    {
        Next,
        OpenWindow,
        WaitFree,
        WaitMenu,
        FollowUp,

        // Trades only, once the items of this trade are in it.
        /// <summary>Put this trade's share of the gil in it, if there's any.</summary>
        PutGil,
        /// <summary>Lock in your side.</summary>
        LockIn,
        /// <summary>Wait for the other player to lock in, then answer "Complete trade?".</summary>
        Confirm,
        /// <summary>The trade closed: see whether the items went.</summary>
        Settle,
        /// <summary>Ask the same player for another trade, for the items left.</summary>
        Request,
    }

    /// <summary>How long one item may take, from picking the entry to being done.</summary>
    private static readonly TimeSpan ItemTimeout = TimeSpan.FromSeconds(20);
    /// <summary>The least time between two clicks of ours (each window is also checked ready first).</summary>
    private static readonly TimeSpan ClickGap = TimeSpan.FromMilliseconds(100);
    /// <summary>How long a direct discard may take to ask its yes/no before we fall back to the menu.</summary>
    private static readonly TimeSpan DirectDiscardWait = TimeSpan.FromSeconds(3);
    /// <summary>How long an item may take to show up in a trade.</summary>
    private static readonly TimeSpan TradeTimeout = TimeSpan.FromSeconds(5);
    private const int MaxFailuresInARow = 3;

    private static readonly ConditionFlag[] BusyFlags =
    {
        ConditionFlag.Occupied, ConditionFlag.Occupied30, ConditionFlag.Occupied33, ConditionFlag.Occupied38,
        ConditionFlag.Occupied39, ConditionFlag.OccupiedInEvent, ConditionFlag.OccupiedInQuestEvent,
        ConditionFlag.OccupiedInCutSceneEvent, ConditionFlag.OccupiedSummoningBell, ConditionFlag.Casting,
        ConditionFlag.Casting87, ConditionFlag.Crafting, ConditionFlag.ExecutingCraftingAction,
        ConditionFlag.Gathering, ConditionFlag.ExecutingGatheringAction, ConditionFlag.BetweenAreas,
        ConditionFlag.BetweenAreas51, ConditionFlag.WatchingCutscene, ConditionFlag.WatchingCutscene78,
        ConditionFlag.Unconscious, ConditionFlag.LoggingOut,
    };

    /// <summary>The busy flags a window you keep open (a retainer's, a trade) can hold on the whole time.</summary>
    private static readonly ConditionFlag[] WindowFlags =
    {
        ConditionFlag.Occupied, ConditionFlag.Occupied30, ConditionFlag.Occupied33, ConditionFlag.Occupied38,
        ConditionFlag.Occupied39, ConditionFlag.OccupiedInEvent, ConditionFlag.OccupiedInQuestEvent,
        ConditionFlag.OccupiedSummoningBell,
    };

    private readonly Configuration config;
    private readonly Selection selection;
    private readonly TradeWatch trade;
    private readonly LinkedList<(ItemKey Picked, ItemKey Now)> queue = new();
    private readonly List<RunNote> notes = [];

    private Step step;
    private DateTime stepStart;
    private DateTime waitUntil;
    private DateTime lastClick;
    /// <summary>For the current item: we've asked the game to open its window, and then sent the command that opens it.</summary>
    private bool shownWindow;
    private bool sentCommand;
    /// <summary>
    /// Discard goes straight to the game's discard (its "Discard?" box) without the item menu. Turned off
    /// for the rest of the session if that ever fails to ask, and the menu is used instead.
    /// </summary>
    private bool directDiscard = true;
    /// <summary>The current item was sent to the direct discard (not through its menu).</summary>
    private bool viaDirect;
    /// <summary>We've answered the current item's dialog (Yes, Desynthesize, Extract).</summary>
    private bool answered;
    private uint territory;
    /// <summary>For a retainer move: the retainer it started with (a run stops if you switch).</summary>
    private ulong retainerId;
    private int failuresInARow;
    /// <summary>
    /// For a move or a trade: the busy flags that were already on when it started. Talking to a retainer
    /// keeps some on the whole time, so they don't mean the character is in the middle of something.
    /// </summary>
    private HashSet<ConditionFlag> expected = [];
    /// <summary>For a trade: who it's with.</summary>
    private string partner = string.Empty;
    private uint partnerId;
    /// <summary>What this run has put (or found) in the open trade, and how many of each: only exactly this is ever confirmed.</summary>
    private readonly Dictionary<ItemKey, int> batch = [];
    /// <summary>The gil this run still has to give, what it has given, and what it put in the open trade.</summary>
    private long gilLeft;
    private long gilGiven;
    private int batchGil;
    /// <summary>For the next trade's request: how often it was sent, when, and when it was last seen waiting for an answer.</summary>
    private int requests;
    private DateTime requestedAt;
    private DateTime? pendingAt;
    /// <summary>We've filled in the "how many?" box for the current item.</summary>
    private bool quantitySent;

    private BulkActionKind action;
    /// <summary>Whether a move's run needs the retainer's or saddlebag's window (it goes there, or takes items from there).</summary>
    private bool usesRetainer;
    private bool usesSaddlebag;
    private bool pressYes;
    private (ItemKey Picked, ItemKey Now) current;
    private (uint ItemId, bool Hq, int Quantity, ushort Spiritbond) before;

    public Runner(Configuration config, Selection selection, TradeWatch trade)
    {
        this.config = config;
        this.selection = selection;
        this.trade = trade;
    }

    public bool Running { get; private set; }
    public int Total { get; private set; }
    public int Done { get; private set; }
    public int Skipped { get; private set; }
    public string Status { get; private set; } = string.Empty;
    public IReadOnlyList<RunNote> Notes => notes;
    /// <summary>The item being worked on (so the list can mark it), or null.</summary>
    public ItemKey? Working => Running && step is Step.OpenWindow or Step.WaitFree or Step.WaitMenu or Step.FollowUp ? current.Now : null;

    /// <summary>
    /// Why a run of the action on the selection can't start, or null when it can. A move is checked in
    /// full first (its windows open, every item where it's taken from, no unique item already where it
    /// goes, and a free slot there for every item), so it's never stopped halfway for want of room.
    /// </summary>
    public string? CannotStart(BulkActionKind kind)
    {
        if (Running) return "A run is already in progress.";
        if (!Services.ClientState.IsLoggedIn) return "Log in first.";
        var picks = selection.Ordered();
        if (picks.Count == 0 && !(kind == BulkActionKind.Trade && selection.Gil > 0)) return "Select some items first.";
        if (kind != BulkActionKind.Trade && TradeOpen) return "Finish or cancel your trade first.";
        if (kind == BulkActionKind.Trade && TradeProblem(picks) is { } problem) return problem;

        var from = BulkActions.From(kind);
        if (BulkActions.IsMove(kind))
        {
            if (Uses(kind, Storage.Retainer, picks) && Bags.ActiveRetainer() == null)
                return "Open a retainer first (talk to one at a summoning bell).";
            if (Uses(kind, Storage.Saddlebag, picks) && !Bags.SaddlebagOpen)
                return "Open your saddlebag first.";
        }

        var elsewhere = picks.Count(k => !Bags.In(from, k.Container));
        if (elsewhere > 0 && from == Storage.Stored)
            return $"{elsewhere} of the selected items {(elsewhere == 1 ? "is" : "are")} already in your bags. Deselect {(elsewhere == 1 ? "it" : "them")} first.";
        if (elsewhere > 0)
        {
            var place = from switch
            {
                Storage.Retainer => "with the retainer",
                Storage.Saddlebag => "in your saddlebag",
                Storage.Bags => "in your bags",
                Storage.Armoury => "in your armoury chest",
                _ => "in your bags or armoury chest",
            };
            return $"{elsewhere} of the selected items {(elsewhere == 1 ? "isn't" : "aren't")} {place}, and " +
                   $"{BulkActions.Title(kind)} only takes items from there. Deselect {(elsewhere == 1 ? "it" : "them")} first.";
        }
        // Gear-set items the run will skip need no room.
        var kept = config.ProtectGearSets && BulkActions.KeepsGearSets(kind) ? Bags.GearSetItems() : [];
        return kind == BulkActionKind.PlaceInArmoury ? ArmouryProblem(picks)
            : BulkActions.IsMove(kind) ? RoomProblem(kind, kept.Count == 0 ? picks : picks.Where(k => !Bags.InGearSet(k, kept)).ToList())
            : null;
    }

    /// <summary>Does a move go to that storage, or take any of these items from it?</summary>
    private static bool Uses(BulkActionKind kind, Storage storage, List<ItemKey> picks) =>
        BulkActions.From(kind) == storage || BulkActions.To(kind) == storage || picks.Any(k => Bags.In(storage, k.Container));

    /// <summary>For a trade: none open, your side locked in, something that can't be traded, or something in it that isn't selected.</summary>
    private string? TradeProblem(List<ItemKey> picks)
    {
        if (trade.Settling) return "Checking what was traded.";
        if (trade.Open is not { } open) return "Open a trade with a player first.";
        if (open.Locked) return "You've locked in this trade. Finish or cancel it in the game.";
        var untradable = picks.Count(k => !Bags.CanTrade(k));
        if (untradable > 0)
            return $"{untradable} of the selected items can't be traded. Deselect {(untradable == 1 ? "it" : "them")} first.";
        if (trade.Items.Any(i => !selection.Contains(i.Key)))
            return "Something you haven't ticked is in the trade. Tick it or take it out first.";
        if (selection.Gil > Bags.Gil()) return $"You only have {Amount(Bags.Gil())}.";
        return open.Gil > selection.Gil ? "There's more gil in the trade than you entered. Enter the full amount here, or take the extra out." : null;
    }

    /// <summary>"2,500,000 gil".</summary>
    public static string Amount(long gil) => FormattableString.Invariant($"{gil:N0} gil");

    /// <summary>"7 items and 2,500,000 gil" (a part that's nothing is left out).</summary>
    public static string ItemsAndGil(int items, long gil)
    {
        var count = $"{items} item{(items == 1 ? "" : "s")}";
        return gil <= 0 ? count : items == 0 ? Amount(gil) : $"{count} and {Amount(gil)}";
    }

    /// <summary>For a move into the armoury chest: something that doesn't go there, or too few free slots on a page (each kind of gear has its own).</summary>
    private static string? ArmouryProblem(List<ItemKey> picks)
    {
        var not = picks.Count(k => Bags.Info(k.ItemId).ArmouryPage == null);
        if (not > 0)
            return $"{not} of the selected items can't go in the armoury chest. Deselect {(not == 1 ? "it" : "them")} first.";
        foreach (var page in picks.GroupBy(k => Bags.Info(k.ItemId).ArmouryPage!.Value))
        {
            var free = Bags.FreeSlots(page.Key);
            var count = page.Count();
            if (count <= free) continue;
            var need = count == 1 ? "1 item needs 1 free slot" : $"{count} items need {count} free slots";
            return $"Not enough room: {need} in the {Bags.PageName(page.Key)} section of your armoury chest, and it has {free}. " +
                   $"Deselect {count - free} or make room first.";
        }
        return null;
    }

    /// <summary>For a move: a unique item that's already where it would go, or too few free slots there.</summary>
    private static string? RoomProblem(BulkActionKind kind, List<ItemKey> picks)
    {
        var to = BulkActions.To(kind);
        var retainer = Bags.ActiveRetainer()?.Name ?? "the retainer";
        // Who has the items there, as the middle of a sentence ("Mira has", "your saddlebag has", "you have").
        var (holder, has) = to switch
        {
            Storage.Retainer => (retainer, "has"),
            Storage.Saddlebag => ("your saddlebag", "has"),
            _ => ("you", "have"),
        };
        foreach (var k in picks)
        {
            // From the armoury chest to your bags, it's already on you.
            if (!Bags.Info(k.ItemId).Unique || (to == Storage.Bags && Bags.IsArmoury(k.Container))) continue;
            if (Bags.Holds(to, k.ItemId))
                return $"{Bags.Name(k)} is unique, and {holder} already {has} one. Deselect it first.";
            // One with the retainer and one in your saddlebag: only one of them can come to you.
            if (picks.Count(p => p.ItemId == k.ItemId) > 1)
                return $"{Bags.Name(k)} is unique, and you've selected more than one. Deselect all but one first.";
        }
        // One free slot per item: the game may add a stack to one it already has there, but a run can't
        // be sure of it beforehand, so it counts on none.
        var free = Bags.FreeSlots(to);
        if (picks.Count <= free) return null;
        var where = to is Storage.Carried or Storage.Bags ? "your bags have" : $"{holder} {has}";
        var need = picks.Count == 1 ? "1 item needs 1 free slot" : $"{picks.Count} items need {picks.Count} free slots";
        return $"Not enough room: {need}, and {where} {free}. Deselect {picks.Count - free} or make room first.";
    }

    /// <summary>Starts a run of the action on every selected item. Returns why it can't, or null.</summary>
    public string? Start(BulkActionKind kind)
    {
        if (CannotStart(kind) is { } why) return why;
        var picks = selection.Ordered();

        action = kind;
        usesRetainer = BulkActions.IsMove(kind) && Uses(kind, Storage.Retainer, picks);
        usesSaddlebag = BulkActions.IsMove(kind) && Uses(kind, Storage.Saddlebag, picks);
        pressYes = BulkActions.PressesYes(kind);
        queue.Clear();
        notes.Clear();
        batch.Clear();
        if (kind == BulkActionKind.Trade) trade.Forget();
        foreach (var k in picks)
        {
            // Already in the trade, put there by hand: it goes with this trade as it is.
            if (kind == BulkActionKind.Trade && trade.Items.FirstOrDefault(i => i.Key == k) is { Quantity: > 0 } there)
            {
                batch[k] = there.Quantity;
                trade.Offered(k, Bags.Peek(k.Container, k.Slot)!.Value.Quantity);
            }
            else queue.AddLast((k, k));
        }
        gilLeft = kind == BulkActionKind.Trade ? selection.Gil : 0;
        gilGiven = 0;
        batchGil = 0;
        Total = picks.Count;
        Done = 0;
        Skipped = 0;
        failuresInARow = 0;
        territory = Services.ClientState.TerritoryType;
        retainerId = Bags.ActiveRetainer()?.Id ?? 0;
        partner = trade.Open?.Partner ?? string.Empty;
        partnerId = trade.Open?.PartnerId ?? 0;
        expected = BulkActions.IsMove(kind) || kind == BulkActionKind.Trade
            ? WindowFlags.Where(f => Services.Condition[f]).ToHashSet()
            : [];
        Running = true;
        Go(Step.Next);
        Status = $"Starting {BulkActions.Title(kind)} on {ItemsAndGil(Total, gilLeft)}.";
        Services.Log.Information($"Bulk run: {BulkActions.Title(kind)} on {Total} item(s)");
        return null;
    }

    public void Stop(string why = "Stopped.")
    {
        if (!Running) return;
        Running = false;
        // Leave nothing of ours half-open: the item menu we opened is closed; a yes/no box is left for you.
        if (step is Step.WaitMenu && GameUi.IsOpen(Windows.ContextMenu)) Windows.MenuCancel();
        Status = $"{why} {Summary()}";
        Services.Log.Information($"Bulk run ended: {Status}");
        Services.Chat.Print($"[Bulk Item Actions] {Status}");
    }

    /// <summary>
    /// "3 done, 1 skipped, 2 not reached." The item being worked on when a run stops counts as not reached
    /// (it's still selected), and so do items in a trade that didn't go through.
    /// </summary>
    private string Summary()
    {
        var notReached = Total - Done - Skipped;
        return $"{Done} done" + (Skipped > 0 ? $", {Skipped} skipped" : "") + (notReached > 0 ? $", {notReached} not reached" : "")
            + (gilGiven + gilLeft > 0 ? FormattableString.Invariant($"; {gilGiven:N0} of {gilGiven + gilLeft:N0} gil traded") : "") + ".";
    }

    private void Go(Step next)
    {
        step = next;
        stepStart = DateTime.Now;
        stepSerial++;
    }

    private TimeSpan InStep => DateTime.Now - stepStart;

    private bool Busy() => BusyFlags.Any(f => Services.Condition[f] && !expected.Contains(f));

    private static bool AnyDialogOpen() => Windows.Dialogs.Any(GameUi.IsOpen);

    private void Note(ItemKey k, string text, bool ok)
    {
        notes.Add(new RunNote(Bags.Name(k), text, ok));
        if (notes.Count > 200) notes.RemoveAt(0);
        if (!ok) Services.Log.Warning($"Bulk run: {Bags.Name(k)}: {text}");
    }

    /// <summary>The most steps run in one frame (so an item done is followed by the next at once).</summary>
    private const int StepsPerFrame = 6;

    /// <summary>Counts every change of step, so a frame can tell whether a step moved on.</summary>
    private int stepSerial;

    /// <summary>
    /// Called every frame. Runs steps for as long as they move straight on (finished item → next item →
    /// send its discard) instead of one step per frame; stops at the first step that has to wait.
    /// </summary>
    public void Tick()
    {
        for (var i = 0; i < StepsPerFrame && Running; i++)
        {
            var serial = stepSerial;
            RunStep();
            if (stepSerial == serial) break;
        }
    }

    private void RunStep()
    {
        if (!Running) return;
        if (!Services.ClientState.IsLoggedIn)
        {
            Stop("You logged out.");
            return;
        }
        if (Services.ClientState.TerritoryType != territory)
        {
            Stop("You changed zones.");
            return;
        }
        if (Services.Condition[ConditionFlag.InCombat])
        {
            Stop("You're in combat.");
            return;
        }
        if ((MoveWindowGone() ?? TradeGone()) is { } gone)
        {
            Stop(gone);
            return;
        }
        if (DateTime.Now < waitUntil) return;

        switch (step)
        {
            case Step.Next:
                NextItem();
                break;

            case Step.OpenWindow:
            {
                if (OwnerWindow() != 0)
                {
                    Go(Step.WaitFree);
                    break;
                }
                // A retainer's or the saddlebag's window can't be opened from here (MoveWindowGone stops the
                // run when one closes); the bags and armoury chest can.
                if (!Bags.In(Storage.Carried, current.Now.Container))
                {
                    Stop(Bags.IsRetainer(current.Now.Container) ? "The retainer's window closed." : "Your saddlebag closed.");
                    break;
                }
                var bags = Bags.IsBag(current.Now.Container);
                if (!shownWindow)
                {
                    shownWindow = true;
                    if (bags) GameUi.OpenBags();
                    else GameUi.OpenArmoury();
                }
                // Still shut after 2 seconds: the game's own command, once.
                else if (!sentCommand && InStep > TimeSpan.FromSeconds(2))
                {
                    sentCommand = true;
                    GameUi.SendCommand(bags ? "/inventory" : "/armourychest");
                }
                if (InStep > TimeSpan.FromSeconds(5))
                    Stop(bags ? "Couldn't open your bags: open them and start again." : "Couldn't open the armoury chest: open it and start again.");
                break;
            }

            case Step.WaitFree:
            {
                // The game's own bulk window, left open and idle after it finished: close it.
                CloseIdleAutoWindow();
                // An item menu still open after a second here opened late, after its item was given up on
                // ("its menu didn't open"): close it rather than wait on it.
                if (InStep > TimeSpan.FromSeconds(1) && GameUi.IsOpen(Windows.ContextMenu))
                {
                    Windows.MenuCancel();
                    break;
                }
                if (Busy() || AnyDialogOpen() || (action == BulkActionKind.Trade && !GameUi.IsOpen(Windows.Trade)))
                {
                    if (InStep > TimeSpan.FromSeconds(20)) Stop("The game stayed busy for 20 seconds (a window or an action was in the way).");
                    break;
                }
                // The item may have moved while we waited.
                if (Bags.Resolve(current.Picked, Taken(), ExactSlotOnly) is not { } now)
                {
                    Skip(Gone);
                    break;
                }
                current.Now = now;
                answered = false;
                quantitySent = false;
                before = Bags.Peek(now.Container, now.Slot)!.Value;
                var owner = OwnerWindow();
                if (owner == 0 && NeedsWindow)
                {
                    shownWindow = false;
                    sentCommand = false;
                    Go(Step.OpenWindow);
                    break;
                }
                Status = $"{BulkActions.Title(action)}: {Bags.Name(now)} ({Done + Skipped + 1} of {Total})";
                viaDirect = action == BulkActionKind.Discard && directDiscard && GameUi.DiscardItem(now.Container, now.Slot, owner);
                if (viaDirect)
                {
                    // Nothing else was open when we sent it, so the yes/no that comes is the discard's:
                    // press Yes as soon as it's ready (the gap only spaces out our own clicks).
                    lastClick = DateTime.MinValue;
                    Go(Step.FollowUp);
                    break;
                }
                lastClick = DateTime.Now;
                if (action == BulkActionKind.Trade)
                {
                    if (GameUi.OfferInTrade(now.Container, now.Slot)) Go(Step.FollowUp);
                    else Stop("Couldn't put the item into the trade.");
                    break;
                }
                GameUi.OpenItemMenu(now.Container, now.Slot, owner);
                Go(Step.WaitMenu);
                break;
            }

            case Step.WaitMenu:
            {
                var entries = GameUi.MenuEntries();
                if (entries == null)
                {
                    if (InStep > TimeSpan.FromSeconds(3)) Fail("its menu didn't open.");
                    break;
                }
                if (DateTime.Now - lastClick < ClickGap) break;
                var labels = BulkActions.Labels(config, BulkActions.EntryFor(action, current.Now.Container));
                var index = labels.Select(l => entries.FindIndex(e => string.Equals(e, l, StringComparison.OrdinalIgnoreCase)))
                    .FirstOrDefault(n => n >= 0, -1);
                if (index < 0)
                {
                    Windows.MenuCancel();
                    Services.Log.Debug($"Bulk run: menu of {Bags.Name(current.Now)}: {string.Join(" | ", entries)}");
                    Skip($"its menu has no “{string.Join("” or “", labels)}” entry (it has: {string.Join(", ", entries.Where(e => e.Length > 0))}).");
                    break;
                }
                Windows.MenuChoose(index);
                lastClick = DateTime.Now;
                Go(Step.FollowUp);
                break;
            }

            case Step.FollowUp:
                FollowUp();
                break;

            case Step.PutGil:
                PutGil();
                break;

            case Step.LockIn:
                LockIn();
                break;

            case Step.Confirm:
                Confirm();
                break;

            case Step.Settle:
                SettleTrade();
                break;

            case Step.Request:
                RequestNext();
                break;
        }
    }

    /// <summary>Puts as much of the gil that's left as one trade holds in it, and waits until the trade shows it.</summary>
    private void PutGil()
    {
        if (gilLeft == 0)
        {
            Go(Step.LockIn);
            return;
        }
        // TradeGone stops the run if the trade closes in this step.
        if (trade.Open is not { } open) return;
        if (InStep > TradeTimeout)
        {
            Stop("Couldn't put the gil into the trade.");
            return;
        }
        if (open.Syncing || !GameUi.IsOpen(Windows.Trade) || AnyDialogOpen()) return;
        if (batchGil == 0)
        {
            var amount = (int)Math.Min(gilLeft, Bags.TradeGilLimit);
            if (Bags.Gil() < amount)
            {
                Stop("You don't have enough gil left.");
                return;
            }
            batchGil = amount;
            Status = $"Putting {Amount(amount)} into the trade.";
            trade.OfferedGil(amount);
            Bags.SetTradeGil(amount);
        }
        else if (open.Gil == batchGil) Go(Step.LockIn);
    }

    /// <summary>Locks in your side of the trade, once it holds exactly what the run put there.</summary>
    private void LockIn()
    {
        if (trade.Open is not { } open)
        {
            Go(Step.Settle);
            return;
        }
        if (open.Locked)
        {
            Go(Step.Confirm);
            return;
        }
        Status = $"Locking in the trade with {partner}.";
        if (DateTime.Now - lastClick >= ClickGap && GameUi.AnswerYes(TradeQuestions))
        {
            Clicked();
            return;
        }
        if (GameUi.IsOpen(Windows.YesNo))
        {
            Status = "Answer the game's yes/no box.";
            stepStart = DateTime.Now;
            return;
        }
        if (InStep > ItemTimeout)
        {
            Stop("Couldn't lock in the trade. Finish or cancel this one yourself.");
            return;
        }
        // A moment for the last item to settle, and between two presses.
        if (open.Syncing || InStep < TimeSpan.FromMilliseconds(500) || DateTime.Now - lastClick < TimeSpan.FromSeconds(2)) return;
        if (TradeIsOurs(open) && GameUi.PressTrade()) Clicked();
    }

    /// <summary>Waits for the other player, then answers "Complete trade?" (that box only).</summary>
    private void Confirm()
    {
        if (trade.Open is not { } open)
        {
            Go(Step.Settle);
            return;
        }
        if (!open.Locked)
        {
            // Something changed in the trade, which unlocks both sides.
            Go(Step.LockIn);
            return;
        }
        Status = $"Waiting for {partner} to accept the trade.";
        if (DateTime.Now - lastClick < TimeSpan.FromMilliseconds(500) || !GameUi.IsAsking(Windows.AsksToComplete)) return;
        if (TradeIsOurs(open) && GameUi.AnswerYes(Windows.AsksToComplete)) Clicked();
    }

    /// <summary>Is the trade with the right player, holding exactly what the run put in it? Stops the run if not.</summary>
    private bool TradeIsOurs(OpenTrade open)
    {
        if (open.PartnerId != partnerId)
        {
            Stop("You're trading with another player now.");
            return false;
        }
        var same = open.Gil == batchGil && trade.Items.Count == batch.Count
            && trade.Items.All(i => batch.TryGetValue(i.Key, out var quantity) && quantity == i.Quantity);
        if (!same) Stop("Your side of the trade was changed. Finish or cancel this trade yourself.");
        return same;
    }

    /// <summary>After a trade closed: counts what went, and goes on to the next trade, or ends the run.</summary>
    private void SettleTrade()
    {
        Status = "Checking what was traded.";
        if (trade.Settling) return;
        Done += trade.LastWent;
        var all = trade.LastWent >= batch.Count && trade.LastGil == batchGil;
        gilLeft -= trade.LastGil;
        gilGiven += trade.LastGil;
        batch.Clear();
        batchGil = 0;
        if (!all) Stop("The trade was canceled or didn't go through.");
        else Go(queue.Count > 0 || gilLeft > 0 ? Step.Request : Step.Next);
    }

    /// <summary>
    /// Asks the same player for another trade and waits for them to accept. The request is sent again only if
    /// it never went out; once they've turned it down, or a minute passes, the run stops.
    /// </summary>
    private void RequestNext()
    {
        if (trade.Open is { } open)
        {
            if (open.PartnerId != partnerId) Stop("You're trading with another player now.");
            else Go(Step.Next);
            return;
        }
        Status = $"Waiting for {partner} to accept the next trade ({ItemsAndGil(queue.Count, gilLeft)} left).";
        // A pause after the last trade; also resets the request's state for this trade.
        if (InStep < TimeSpan.FromSeconds(1))
        {
            requests = 0;
            pendingAt = null;
            return;
        }
        if (InStep > TimeSpan.FromSeconds(60))
        {
            Stop($"{partner} didn't accept the next trade.");
            return;
        }
        if (Bags.TradeRequestPending())
        {
            pendingAt = DateTime.Now;
            return;
        }
        if (pendingAt is { } seen)
        {
            // Answered: an accepted trade opens within a moment.
            if (DateTime.Now - seen > TimeSpan.FromSeconds(3)) Stop($"{partner} didn't accept the next trade.");
            return;
        }
        if (requests >= 3 || (requests > 0 && DateTime.Now - requestedAt < TimeSpan.FromSeconds(4)) || Busy()) return;
        if (Services.Objects.SearchByEntityId(partnerId) == null)
        {
            Stop($"{partner} isn't nearby anymore.");
            return;
        }
        requests++;
        requestedAt = DateTime.Now;
        Bags.RequestTrade(partnerId);
    }

    /// <summary>What the game asks about an item in a trade; you agreed to both when you started the run.</summary>
    private static readonly uint[] TradeQuestions = [Windows.AsksAboutMateria, Windows.AsksAboutHq];

    private void NextItem()
    {
        // This trade is full, or holds the last items (or only gil is left to give): complete it.
        if ((batch.Count > 0 || gilLeft > 0) && (queue.Count == 0 || trade.Items.Count >= Bags.TradeSlots))
        {
            Go(Step.PutGil);
            return;
        }
        if (queue.Count == 0)
        {
            Running = false;
            Status = action == BulkActionKind.Trade && Done + gilGiven > 0
                ? $"Traded {ItemsAndGil(Done, gilGiven)} with {partner}{(Skipped > 0 ? $" ({Skipped} skipped)" : "")}."
                : $"Finished. {Summary()}";
            Services.Chat.Print($"[Bulk Item Actions] {BulkActions.Title(action)}: {Status}");
            return;
        }
        current = queue.First!.Value;
        queue.RemoveFirst();

        if (Bags.Resolve(current.Picked, Taken(), ExactSlotOnly) is not { } now)
        {
            Skip(Gone);
            return;
        }
        current.Now = now;
        var info = Bags.Info(now.ItemId);
        if (config.ProtectGearSets && BulkActions.KeepsGearSets(action) && Bags.InGearSet(now, Bags.GearSetItems()))
        {
            Skip("it's saved in a gear set (turn off “Skip gear-set items” to include it).");
            return;
        }
        if (action == BulkActionKind.Discard && info.Indisposable)
        {
            Skip("the game won't let it be discarded.");
            return;
        }
        shownWindow = false;
        sentCommand = false;
        Go(!NeedsWindow || OwnerWindow() != 0 ? Step.WaitFree : Step.OpenWindow);
    }

    private void FollowUp()
    {
        var clickReady = DateTime.Now - lastClick >= ClickGap;

        // Answer what the entry opened.
        if (clickReady)
        {
            if (action == BulkActionKind.Desynthesize && GameUi.IsOpen(Windows.SalvageDialog))
            {
                Windows.Desynthesize();
                Answered();
                return;
            }
            if (action == BulkActionKind.ExtractMateria && GameUi.IsOpen(Windows.MaterializeDialog))
            {
                Windows.Extract();
                Answered();
                return;
            }
            if (pressYes && GameUi.IsOpen(Windows.YesNo))
            {
                Windows.Yes();
                Answered();
                return;
            }
            if (action == BulkActionKind.Trade && GameUi.AnswerYes(TradeQuestions))
            {
                Clicked();
                return;
            }
            // "How many?" for a stack: all of it. Only a box that goes up to exactly this stack's size, so
            // never the one for gil.
            if (AsksQuantity && !quantitySent && GameUi.AsksUpTo(before.Quantity))
            {
                Windows.EnterQuantity(before.Quantity);
                quantitySent = true;
                Clicked();
                return;
            }
            if (GameUi.IsOpen(Windows.SalvageResult))
            {
                GameUi.Close(Windows.SalvageResult);
                Clicked();
                return;
            }
            if (GameUi.IsOpen(Windows.PurifyResult))
            {
                GameUi.Close(Windows.PurifyResult);
                Clicked();
                return;
            }
            // The game's own bulk desynthesis/reduction window (its checkbox was on): it works through
            // the stack itself; once it's idle and the item changed, close it and carry on.
            if (Changed() && CloseIdleAutoWindow())
            {
                Clicked();
                return;
            }
        }

        // The direct discard never asked: use the item menu from now on, and try this item again that way.
        // (Not once we've pressed Yes: then the server is just slow, and the item will go.)
        if (viaDirect && !answered && InStep > DirectDiscardWait && !GameUi.IsOpen(Windows.YesNo) && !Changed())
        {
            directDiscard = false;
            viaDirect = false;
            Services.Log.Warning("Bulk run: the direct discard didn't ask its yes/no; using the item menu instead from now on.");
            Go(Step.WaitFree);
            return;
        }

        var settled = !Busy() && !AnyDialogOpen();
        if (settled && Changed())
        {
            Succeed();
            return;
        }
        // A yes/no that's yours to answer (one a move didn't cause, like an invite): wait for you, however long.
        if (!pressYes && GameUi.IsOpen(Windows.YesNo))
        {
            Status = $"{BulkActions.Title(action)}: {Bags.Name(current.Now)}: answer the game's yes/no box.";
            stepStart = DateTime.Now; // the time you take isn't counted against the item
            return;
        }
        // A "how many?" box we didn't fill in, or that stayed open: yours to answer.
        if (AsksQuantity && GameUi.IsOpen(Windows.Quantity) && InStep > TimeSpan.FromSeconds(1))
        {
            Status = $"{BulkActions.Title(action)}: {Bags.Name(current.Now)}: enter how many in the game's box.";
            stepStart = DateTime.Now - TimeSpan.FromSeconds(1);
            return;
        }
        if (action == BulkActionKind.Trade && InStep > TradeTimeout)
        {
            Fail("it didn't go into the trade (the game may not allow it).");
            return;
        }
        if (InStep > ItemTimeout)
        {
            var open = string.Join(", ", Windows.Dialogs.Where(GameUi.IsOpen));
            if (GameUi.IsOpen(Windows.ContextMenu)) Windows.MenuCancel();
            if (pressYes && GameUi.IsOpen(Windows.YesNo)) Windows.No();
            Fail(open.Length > 0 ? $"nothing happened in {ItemTimeout.TotalSeconds:0} seconds (still open: {open})." : $"nothing happened in {ItemTimeout.TotalSeconds:0} seconds.");
        }
    }

    private void Clicked() => lastClick = DateTime.Now;

    /// <summary>
    /// Closes the game's own bulk desynthesis or reduction window once it has sat idle in this step for 2
    /// seconds (it finished, or it's waiting on its End button). Returns whether one was closed.
    /// </summary>
    private bool CloseIdleAutoWindow()
    {
        if (Busy() || InStep <= TimeSpan.FromSeconds(2)) return false;
        foreach (var auto in new[] { Windows.SalvageAuto, Windows.PurifyAuto })
        {
            if (!GameUi.IsOpen(auto)) continue;
            GameUi.Close(auto);
            return true;
        }
        return false;
    }

    private void Answered()
    {
        lastClick = DateTime.Now;
        answered = true;
    }

    /// <summary>
    /// For actions that use the item up or move it, a picked item that's left its slot is skipped, not
    /// looked for elsewhere: another copy there may be one you didn't pick (a different stack, other materia).
    /// </summary>
    private bool ExactSlotOnly => BulkActions.UsesItemUp(action) || BulkActions.IsMove(action);

    /// <summary>
    /// For a move: why it can't go on (the retainer's or saddlebag's window closed, or you're talking to
    /// another retainer now), or null.
    /// </summary>
    private string? MoveWindowGone()
    {
        if (usesRetainer)
        {
            var retainer = Bags.ActiveRetainer();
            if (retainer == null) return "The retainer's window closed.";
            if (retainer.Value.Id != retainerId) return "You're talking to another retainer now.";
        }
        if (usesSaddlebag && !Bags.SaddlebagOpen) return "Your saddlebag closed.";
        return null;
    }

    private static bool TradeOpen => Services.Condition[ConditionFlag.TradeOpen];

    /// <summary>
    /// For a trade that's being filled: why it can't go on (it closed, it's with someone else now, or you
    /// locked it in), or null. The later steps look at the trade themselves.
    /// Any other run stops when a trade opens: it presses Yes on yes/no boxes, and mustn't accept a trade by doing so.
    /// </summary>
    private string? TradeGone()
    {
        if (action != BulkActionKind.Trade) return TradeOpen ? "A trade opened." : null;
        if (step is Step.LockIn or Step.Confirm or Step.Settle or Step.Request) return null;
        if (trade.Open is not { } open) return "The trade closed.";
        if (open.PartnerId != partnerId) return "You're trading with another player now.";
        return open.Locked ? "You locked in the trade." : null;
    }

    /// <summary>May the current item's action ask how many (a stack that's moved or traded)?</summary>
    private bool AsksQuantity => before.Quantity > 1 && (action == BulkActionKind.Trade || BulkActions.IsMove(action));

    private string Gone => ExactSlotOnly
        ? "it's no longer in the slot you selected it from (it was used, moved or sorted). Select it again."
        : "it's no longer there (it was used, moved or sold).";

    /// <summary>
    /// Has the item changed since the entry was picked (gone, other item, fewer, or spiritbond spent)? In a
    /// trade it stays in its slot until the trade is done, so there: is the whole stack in the trade? (A stack
    /// shows up in it before its "how many?" box is answered.)
    /// </summary>
    private bool Changed()
    {
        if (action == BulkActionKind.Trade) return trade.Items.Any(i => i.Key == current.Now && i.Quantity == before.Quantity);
        var now = Bags.Peek(current.Now.Container, current.Now.Slot);
        if (now is not { } n) return true;
        if (n.ItemId != before.ItemId || n.Hq != before.Hq) return true;
        if (n.Quantity < before.Quantity) return true;
        return action == BulkActionKind.ExtractMateria && n.Spiritbond < before.Spiritbond;
    }

    private void Succeed()
    {
        failuresInARow = 0;
        var left = Bags.Peek(current.Now.Container, current.Now.Slot);
        var sameStill = left is { } l && l.ItemId == before.ItemId && l.Hq == before.Hq;
        // Whole stacks: the same item goes again while some are left.
        if (config.WholeStacks && BulkActions.OneAtATime(action) && sameStill)
        {
            queue.AddFirst((current.Now, current.Now));
            if (current.Picked != current.Now) selection.Remove(current.Picked);
        }
        else if (action == BulkActionKind.Trade)
        {
            // Counted and deselected once the trade goes through.
            batch[current.Now] = before.Quantity;
            Note(current.Now, "put in the trade.", true);
            trade.Offered(current.Now, before.Quantity);
        }
        else
        {
            Done++;
            Note(current.Now, "done.", true);
            selection.Remove(current.Picked);
            selection.Remove(current.Now);
        }
        waitUntil = DateTime.Now + TimeSpan.FromSeconds(config.PauseFor(action));
        Go(Step.Next);
    }

    private void Skip(string why)
    {
        Skipped++;
        Note(current.Picked, why, false);
        selection.Remove(current.Picked);
        Go(Step.Next);
    }

    private void Fail(string why)
    {
        Skipped++;
        Note(current.Now, why, false);
        failuresInARow++;
        // This item is dealt with (skipped) before any stop, so the summary doesn't count it again.
        Go(Step.Next);
        if (failuresInARow >= MaxFailuresInARow)
        {
            Stop($"{MaxFailuresInARow} items in a row failed (the last: {why.TrimEnd('.')}).");
            return;
        }
        waitUntil = DateTime.Now + TimeSpan.FromSeconds(1);
    }

    /// <summary>The slots other queued items point at (so one isn't taken for another when items moved).</summary>
    private HashSet<ItemKey> Taken() => queue.Select(q => q.Now).ToHashSet();

    /// <summary>Does the item's own window have to be open? (Not for a trade, which takes items straight from their slots.)</summary>
    private bool NeedsWindow => action != BulkActionKind.Trade;

    /// <summary>The window the current item's menu opens from (the one showing it), or 0 if it's shut.</summary>
    private uint OwnerWindow() => GameUi.WindowId(Windows.For(current.Now.Container));
}
