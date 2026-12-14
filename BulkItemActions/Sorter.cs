using System;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace BulkItemActions;

/// <summary>Where a sort applies: your bags, or the whole armoury chest.</summary>
public enum SortTarget
{
    Bags,
    Armoury,
}

/// <summary>
/// Sorts your bags or armoury chest with the game's own /itemsort command (clear, condition, execute).
/// It only sets /itemsort's conditions, not the inventory window's own Sort settings.
/// Syntax: Lodestone's text command page for /itemsort (patch 7.58).
/// </summary>
public static class Sorter
{
    /// <summary>The /itemsort conditions offered, with their names in the window (the game has more).</summary>
    public static readonly (string Condition, string Title)[] Conditions =
    {
        ("category", "Item type"),
        ("ilv", "Item level"),
        ("lv", "Level to equip"),
        ("stack", "Stack size"),
        ("hq", "HQ first"),
        ("spiritbond", "Spiritbond"),
        ("id", "Item ID"),
    };

    public static string Title(string condition)
    {
        foreach (var (c, t) in Conditions)
            if (c == condition) return t;
        return condition;
    }

    /// <summary>/itemsort's name for the target.</summary>
    private static string Category(SortTarget target) => target == SortTarget.Bags ? "inventory" : "armoury";

    /// <summary>Sorts the target by one condition (sent on the framework thread).</summary>
    public static void Sort(SortTarget target, string condition, bool descending)
    {
        if (Array.FindIndex(Conditions, c => c.Condition == condition) < 0) condition = "category";
        var category = Category(target);
        Services.Framework.RunOnFrameworkThread(() =>
        {
            Send($"/itemsort clear {category}");
            Send($"/itemsort condition {category} {condition} {(descending ? "des" : "asc")}");
            Send($"/itemsort execute {category}");
        });
        Services.Log.Information($"Sorted {category} by {condition} {(descending ? "des" : "asc")}");
    }

    /// <summary>Sends a text command as if typed in chat. Only the fixed /itemsort commands above are ever sent.</summary>
    private static unsafe void Send(string command)
    {
        var ui = UIModule.Instance();
        if (ui == null) return;
        var str = Utf8String.FromString(command);
        try
        {
            ui->ProcessChatBoxEntry(str);
        }
        finally
        {
            str->Dtor(true);
        }
    }
}
