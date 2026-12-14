namespace BulkItemActions;

/// <summary>What a run does to each selected item. Stored by name in the settings.</summary>
public enum BulkActionKind
{
    Desynthesize,
    Discard,
    ExtractMateria,
    AetherialReduction,

    /// <summary>Any entry of the item menu, by the text you type.</summary>
    MenuEntry,
}

/// <summary>The actions' names, menu texts, and which items each one works on.</summary>
public static class BulkActions
{
    public static readonly BulkActionKind[] All =
    {
        BulkActionKind.Desynthesize, BulkActionKind.Discard, BulkActionKind.ExtractMateria,
        BulkActionKind.AetherialReduction, BulkActionKind.MenuEntry,
    };

    /// <summary>The action's name in the window (the English menu entry's text, for the built-in ones).</summary>
    public static string Title(BulkActionKind kind) =>
        kind == BulkActionKind.MenuEntry ? "Menu entry by name" : EnglishLabel(kind);

    /// <summary>The entry's text in the English client's item menu.</summary>
    public static string EnglishLabel(BulkActionKind kind) => kind switch
    {
        BulkActionKind.Desynthesize => "Desynthesize",
        BulkActionKind.Discard => "Discard",
        BulkActionKind.ExtractMateria => "Extract Materia",
        BulkActionKind.AetherialReduction => "Aetherial Reduction",
        _ => string.Empty,
    };

    /// <summary>The menu entry a run looks for: your own text if you set one, else the English one.</summary>
    public static string Label(Configuration config, BulkActionKind kind)
    {
        if (kind == BulkActionKind.MenuEntry) return config.CustomEntry.Trim();
        return config.MenuLabels.TryGetValue(kind, out var own) && !string.IsNullOrWhiteSpace(own) ? own.Trim() : EnglishLabel(kind);
    }

    /// <summary>Does the action use the item up (so gear-set items are kept back)?</summary>
    public static bool UsesItemUp(BulkActionKind kind) =>
        kind is BulkActionKind.Desynthesize or BulkActionKind.Discard or BulkActionKind.AetherialReduction;

    /// <summary>Does the run press Yes on a yes/no box that follows the menu entry?</summary>
    public static bool PressesYes(BulkActionKind kind, Configuration config) =>
        kind != BulkActionKind.MenuEntry || config.CustomPressesYes;

    /// <summary>Does the action take one of a stack at a time (so "whole stacks" goes round again)?</summary>
    public static bool OneAtATime(BulkActionKind kind) =>
        kind is BulkActionKind.Desynthesize or BulkActionKind.AetherialReduction;

    /// <summary>Can the action be done to this item? (Menu entries: anything; the menu decides.)</summary>
    public static bool AppliesTo(BulkActionKind kind, BagItem item) => kind switch
    {
        BulkActionKind.Desynthesize => item.Info.CanDesynth,
        BulkActionKind.Discard => !item.Info.Indisposable,
        BulkActionKind.ExtractMateria => item.Spiritbond >= 10000,
        BulkActionKind.AetherialReduction => item.Info.CanReduce,
        _ => true,
    };
}
