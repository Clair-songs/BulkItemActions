namespace BulkItemActions;

/// <summary>
/// What a run does to each selected item. The settings store it as a number, so new actions go at the
/// end (the order in the window is <see cref="BulkActions.Groups"/>).
/// </summary>
public enum BulkActionKind
{
    Desynthesize,
    Discard,
    ExtractMateria,
    AetherialReduction,

    /// <summary>Retired in 0.1.49 (any entry of the item menu, by name). Kept because saved settings may still hold it.</summary>
    MenuEntry,

    // Moves, while the retainer's or saddlebag's window is open.
    EntrustToRetainer,
    RetrieveFromRetainer,
    PlaceInSaddlebag,
    RemoveFromSaddlebag,

    /// <summary>Gives items to the player you have a trade open with, five per trade, completing each trade.</summary>
    Trade,

    /// <summary>Moves gear from your bags to the armoury chest.</summary>
    PlaceInArmoury,

    /// <summary>Moves items to your bags from the armoury chest, the open retainer or your saddlebag.</summary>
    ReturnToBags,
}

/// <summary>The actions' names, menu texts, and which items each one works on.</summary>
public static class BulkActions
{
    /// <summary>Every action, in the order and under the headings the action menu shows them.</summary>
    public static readonly (string Heading, BulkActionKind[] Kinds)[] Groups =
    [
        ("Use up", [BulkActionKind.Desynthesize, BulkActionKind.AetherialReduction, BulkActionKind.Discard]),
        ("Move",
        [
            BulkActionKind.PlaceInArmoury, BulkActionKind.ReturnToBags,
            BulkActionKind.PlaceInSaddlebag, BulkActionKind.RemoveFromSaddlebag,
            BulkActionKind.EntrustToRetainer, BulkActionKind.RetrieveFromRetainer,
        ]),
        ("Other", [BulkActionKind.ExtractMateria, BulkActionKind.Trade]),
    ];

    /// <summary>The action's name in the window (the English menu entry's text, for the built-in ones).</summary>
    public static string Title(BulkActionKind kind) => EnglishLabel(kind);

    /// <summary>The action's name in English: its entry in the English client's item menu.</summary>
    public static string EnglishLabel(BulkActionKind kind) => kind switch
    {
        BulkActionKind.Desynthesize => "Desynthesize",
        BulkActionKind.Discard => "Discard",
        BulkActionKind.ExtractMateria => "Extract Materia",
        BulkActionKind.AetherialReduction => "Aetherial Reduction",
        BulkActionKind.EntrustToRetainer => "Entrust to Retainer",
        BulkActionKind.RetrieveFromRetainer => "Retrieve from Retainer",
        BulkActionKind.PlaceInSaddlebag => "Add to Saddlebag",
        BulkActionKind.RemoveFromSaddlebag => "Remove from Saddlebag",
        BulkActionKind.Trade => "Trade",
        BulkActionKind.PlaceInArmoury => "Place in Armoury Chest",
        BulkActionKind.ReturnToBags => "Return to Inventory",
        _ => string.Empty,
    };

    /// <summary>The menu entry a run looks for: your own text if you set one, else the English one.</summary>
    private static string Label(Configuration config, BulkActionKind kind) =>
        config.MenuLabels.TryGetValue(kind, out var own) && !string.IsNullOrWhiteSpace(own) ? own.Trim() : EnglishLabel(kind);

    /// <summary>
    /// The action whose menu entry to pick for an item in this container. Return to Inventory is the
    /// armoury chest's entry; a retainer's and the saddlebag's items have their own for the same move.
    /// </summary>
    public static BulkActionKind EntryFor(BulkActionKind kind, FFXIVClientStructs.FFXIV.Client.Game.InventoryType container) =>
        kind != BulkActionKind.ReturnToBags ? kind
        : Bags.IsRetainer(container) ? BulkActionKind.RetrieveFromRetainer
        : Bags.IsSaddlebag(container) ? BulkActionKind.RemoveFromSaddlebag
        : kind;

    /// <summary>
    /// The menu entries a run accepts, best first. The saddlebag has one for the whole stack ("Add All to
    /// Saddlebag") and one that asks how many; the first is used wherever the menu has it.
    /// </summary>
    public static string[] Labels(Configuration config, BulkActionKind kind)
    {
        var label = Label(config, kind);
        if (label != EnglishLabel(kind)) return [label];
        return kind switch
        {
            BulkActionKind.PlaceInSaddlebag => ["Add All to Saddlebag", label],
            BulkActionKind.RemoveFromSaddlebag => ["Remove All from Saddlebag", label],
            _ => [label],
        };
    }

    /// <summary>Does the action use the item up or give it away?</summary>
    public static bool UsesItemUp(BulkActionKind kind) =>
        kind is BulkActionKind.Desynthesize or BulkActionKind.Discard or BulkActionKind.AetherialReduction
            or BulkActionKind.Trade;

    /// <summary>Are gear-set items kept back? (Also for taking gear out of the armoury chest, where gear sets keep it.)</summary>
    public static bool KeepsGearSets(BulkActionKind kind) => UsesItemUp(kind) || kind == BulkActionKind.ReturnToBags;

    /// <summary>Does the run press Yes on a yes/no box that follows? (Not in a trade: there, only its own known
    /// questions are answered. Nor for a move, which asks nothing: a box that opens during one is something else, like an invite.)</summary>
    public static bool PressesYes(BulkActionKind kind) => kind != BulkActionKind.Trade && !IsMove(kind);

    /// <summary>Does the action take one of a stack at a time (so "whole stacks" goes round again)?</summary>
    public static bool OneAtATime(BulkActionKind kind) =>
        kind is BulkActionKind.Desynthesize or BulkActionKind.AetherialReduction;

    /// <summary>Does the action move items: between you and a retainer or your saddlebag, or between your bags and the other places?</summary>
    public static bool IsMove(BulkActionKind kind) => IsStorageMove(kind) || kind is BulkActionKind.PlaceInArmoury or BulkActionKind.ReturnToBags;

    /// <summary>Is it a move to or from a retainer or your saddlebag (whose window has to be open)?</summary>
    public static bool IsStorageMove(BulkActionKind kind) =>
        kind is BulkActionKind.EntrustToRetainer or BulkActionKind.RetrieveFromRetainer
            or BulkActionKind.PlaceInSaddlebag or BulkActionKind.RemoveFromSaddlebag;

    /// <summary>Where the action's items must be: where a move takes them from, else anywhere on you.</summary>
    public static Storage From(BulkActionKind kind) => kind switch
    {
        BulkActionKind.RetrieveFromRetainer => Storage.Retainer,
        BulkActionKind.RemoveFromSaddlebag => Storage.Saddlebag,
        BulkActionKind.PlaceInArmoury => Storage.Bags,
        BulkActionKind.ReturnToBags => Storage.Stored,
        _ => Storage.Carried,
    };

    /// <summary>Where a move puts the items.</summary>
    public static Storage To(BulkActionKind kind) => kind switch
    {
        BulkActionKind.EntrustToRetainer => Storage.Retainer,
        BulkActionKind.PlaceInSaddlebag => Storage.Saddlebag,
        BulkActionKind.PlaceInArmoury => Storage.Armoury,
        BulkActionKind.ReturnToBags => Storage.Bags,
        _ => Storage.Carried,
    };

    /// <summary>
    /// Can the action be done to this item? It has to be where the action takes items from; then
    /// each action's own rule.
    /// </summary>
    public static bool AppliesTo(BulkActionKind kind, BagItem item) =>
        Bags.In(From(kind), item.Container) && kind switch
    {
        BulkActionKind.Desynthesize => item.Info.CanDesynth,
        BulkActionKind.Discard => !item.Info.Indisposable,
        BulkActionKind.ExtractMateria => item.Spiritbond >= 10000,
        BulkActionKind.AetherialReduction => item.Info.CanReduce,
        BulkActionKind.Trade => item.Tradable,
        BulkActionKind.PlaceInArmoury => item.Info.ArmouryPage != null,
        _ => true,
    };
}
