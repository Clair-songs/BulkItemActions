using System;
using System.Collections.Generic;
using Dalamud.Configuration;
using Newtonsoft.Json;

namespace BulkItemActions;

/// <summary>The places the list shows items from, each switched on or off by itself.</summary>
[Flags]
public enum Places
{
    None = 0,
    Bags = 1,
    Armoury = 2,
    Retainer = 4,
    Saddlebag = 8,
    All = Bags | Armoury | Retainer | Saddlebag,
}

/// <summary>Version 2's single choice of what the list showed; read once by Migrate, then no longer saved.</summary>
public enum ListScope
{
    All,
    Bags,
    Armoury,
    Retainer,
    Saddlebag,
}

/// <summary>The plugin's settings, kept by Dalamud with the plugin's config.</summary>
[Serializable]
public sealed class Configuration : IPluginConfiguration
{
    public int Version { get; set; } = 3;

    /// <summary>The action picked in the window.</summary>
    public BulkActionKind Action { get; set; } = BulkActionKind.Desynthesize;

    /// <summary>For "Menu entry by name": the entry's text, as the item menu shows it.</summary>
    public string CustomEntry { get; set; } = string.Empty;

    /// <summary>For "Menu entry by name": press Yes on a yes/no box that follows.</summary>
    public bool CustomPressesYes { get; set; }

    /// <summary>
    /// The menu entry's text for a built-in action, when the client isn't in English (empty or missing:
    /// the English text).
    /// </summary>
    public Dictionary<BulkActionKind, string> MenuLabels { get; set; } = [];

    /// <summary>Desynthesis and reduction carry on through the whole stack, not just one item of it.</summary>
    public bool WholeStacks { get; set; } = true;

    /// <summary>Skip items saved in a gear set (for the actions in <see cref="BulkActions.KeepsGearSets"/>).</summary>
    public bool ProtectGearSets { get; set; } = true;

    /// <summary>The pause after each item, in seconds, for an action with no pause of its own.</summary>
    public float DelaySeconds { get; set; } = 0.5f;

    /// <summary>Each action's own pause after each item, in seconds (set from the window).</summary>
    public Dictionary<BulkActionKind, float> Pauses { get; set; } = [];

    /// <summary>
    /// The pause after each item for an action: its own if set; else 0 for Discard (no animation to wait
    /// out), and <see cref="DelaySeconds"/> for the rest.
    /// </summary>
    public float PauseFor(BulkActionKind kind) =>
        Math.Clamp(Pauses.TryGetValue(kind, out var p) ? p : kind == BulkActionKind.Discard ? 0f : DelaySeconds, 0f, 10f);

    // The list's filters.
    /// <summary>The places the list shows (a retainer's and the saddlebag's only while their windows are open).</summary>
    public Places ShownPlaces { get; set; } = Places.All;
    public bool OnlyApplicable { get; set; } = true;
    public int MinItemLevel { get; set; }
    public int MaxItemLevel { get; set; }

    /// <summary>Group the list by item type (the game's own types: Head, Lumber, Ingredient...).</summary>
    public bool GroupByType { get; set; } = true;

    /// <summary>The item types folded shut in the list (<see cref="ItemInfo.CategoryId"/>; 0 is "Other").</summary>
    public HashSet<uint> ClosedCategories { get; set; } = [];

    /// <summary>How the Sort buttons sort your bags and armoury chest (an /itemsort condition).</summary>
    public string BagSortBy { get; set; } = "category";
    public bool BagSortDescending { get; set; }
    public string ArmourySortBy { get; set; } = "ilv";
    public bool ArmourySortDescending { get; set; } = true;

    /// <summary>Colour item names by rarity in the list (green, blue, purple, pink), as the game does.</summary>
    public bool ColorByRarity { get; set; } = true;

    /// <summary>Open the window when you add an item from its menu.</summary>
    public bool OpenOnAdd { get; set; } = true;

    // Older versions' settings, read once by Migrate and no longer saved: version 1's two checkboxes,
    // version 2's single choice.
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public bool? ShowBags { get; set; }
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public bool? ShowArmoury { get; set; }
    [JsonProperty(NullValueHandling = NullValueHandling.Ignore)] public ListScope? Scope { get; set; }

    /// <summary>
    /// Brings older settings up to date: version 1's Bags and Armoury boxes, then version 2's single
    /// choice, become <see cref="ShownPlaces"/>.
    /// </summary>
    public void Migrate()
    {
        if (Version >= 3) return;
        if (Version < 2)
        {
            Scope = (ShowBags ?? true, ShowArmoury ?? true) switch
            {
                (true, false) => ListScope.Bags,
                (false, true) => ListScope.Armoury,
                _ => ListScope.All,
            };
        }
        ShownPlaces = Scope switch
        {
            ListScope.Bags => Places.Bags,
            ListScope.Armoury => Places.Armoury,
            ListScope.Retainer => Places.Retainer,
            ListScope.Saddlebag => Places.Saddlebag,
            _ => Places.All,
        };
        ShowBags = null;
        ShowArmoury = null;
        Scope = null;
        Version = 3;
        Save();
    }

    public void Save() => Services.PluginInterface.SavePluginConfig(this);
}
