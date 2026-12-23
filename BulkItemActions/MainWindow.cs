using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game;
using Dalamud.Interface;
using Dalamud.Interface.Components;
using Dalamud.Interface.Textures;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Interface.Windowing;

namespace BulkItemActions;

/// <summary>
/// The window's colours (dark): a dark grey card, near-white text, muted grey for what's secondary,
/// outline buttons, tinted pills for what needs your attention, and a lighter card for the item card.
/// </summary>
internal static class Palette
{
    public static readonly Vector4 Card = Rgb(0x1b, 0x1c, 0x20);
    public static readonly Vector4 TitleBar = Rgb(0x26, 0x28, 0x2f);
    /// <summary>The border of the window and its popups.</summary>
    public static readonly Vector4 CardBorder = Rgb(0x3a, 0x3c, 0x44);
    /// <summary>A card that floats over the window (the item card).</summary>
    public static readonly Vector4 Raised = Rgb(0x2e, 0x30, 0x38);
    public static readonly Vector4 Text = Rgb(0xe6, 0xe6, 0xe6);
    public static readonly Vector4 Muted = Rgb(0xa3, 0xa6, 0xaf);
    /// <summary>The line between the list's rows.</summary>
    public static readonly Vector4 RowLine = Rgb(0x2c, 0x2e, 0x36);
    /// <summary>Buttons, fields and boxes, and their border.</summary>
    public static readonly Vector4 Control = Rgb(0x2b, 0x2d, 0x35);
    public static readonly Vector4 ControlHover = Rgb(0x36, 0x39, 0x43);
    public static readonly Vector4 ControlPressed = Rgb(0x3f, 0x43, 0x4f);
    public static readonly Vector4 ControlBorder = Rgb(0x41, 0x44, 0x4e);
    public static readonly Vector4 BoxBorder = Rgb(0x5a, 0x5e, 0x6a);
    /// <summary>Something switched on or chosen: a place, the current action.</summary>
    public static readonly Vector4 On = Rgb(0x34, 0x50, 0x6e);
    public static readonly Vector4 OnHover = Rgb(0x3f, 0x5f, 0x82);
    /// <summary>A row under the mouse.</summary>
    public static readonly Vector4 Hover = new(1, 1, 1, 0.06f);
    public static readonly Vector4 Pressed = new(1, 1, 1, 0.12f);
    /// <summary>The main button (Run).</summary>
    public static readonly Vector4 Main = Rgb(0x22, 0x3a, 0x52);
    public static readonly Vector4 MainHover = Rgb(0x2a, 0x48, 0x66);
    public static readonly Vector4 MainBorder = Rgb(0x3f, 0x6f, 0x9c);
    public static readonly Vector4 Accent = Rgb(0x7d, 0xb7, 0xf0);
    public static readonly Vector4 Success = Rgb(0x97, 0xc4, 0x59);
    public static readonly Vector4 Warning = Rgb(0xef, 0x9f, 0x27);
    public static readonly Vector4 Danger = Rgb(0xf0, 0x95, 0x95);
    public static readonly Vector4 Working = Rgb(0x85, 0xb7, 0xeb);

    /// <summary>
    /// An item name's colour for its rarity, close to the game's tooltip colours; null for common items
    /// (they keep the normal text colour).
    /// </summary>
    public static Vector4? Rarity(byte rarity) => rarity switch
    {
        2 => Rgb(0xc0, 0xff, 0xc0), // green
        3 => Rgb(0x59, 0x90, 0xff), // blue
        4 => Rgb(0xb3, 0x8c, 0xff), // relic (purple)
        7 => Rgb(0xfa, 0x89, 0xb6), // aetherial (pink)
        _ => null,
    };

    /// <summary>A colour as a pale fill behind text of the same colour (pills, the Run button).</summary>
    public static Vector4 Tint(Vector4 c, float alpha = 0.16f) => c with { W = alpha };

    private static Vector4 Rgb(int r, int g, int b) => new(r / 255f, g / 255f, b / 255f, 1);
}

/// <summary>
/// The window: the action (with Sort and Options on the right); the search row (search, the places,
/// Categories and Filters); your items, grouped by item type unless that's off, with a card on hover;
/// for the Trade action, the open trade's five slots; and a footer with the selection count and the Run button.
/// </summary>
public sealed class MainWindow : Window
{
    private const string DiscardPopup = "Discard these items?##bulkDiscard";
    private const string TradePopup = "Confirm trade##bulkTrade";
    private const string OptionsPopup = "##bulkOptions";
    private const string SortPopup = "##bulkSort";
    private const string FiltersPopup = "##bulkFilters";
    private const string CategoriesPopup = "##bulkCategories";
    private const string LastRunPopup = "##bulkLastRun";
    private static readonly TimeSpan ScanEvery = TimeSpan.FromMilliseconds(500);

    private readonly Runner runner;
    private readonly Selection selection;
    private readonly TradeWatch trade;
    private readonly Configuration config;

    private List<BagItem> items = [];
    /// <summary>The retainer you're talking to, and whether your saddlebag is open (as of the last scan).</summary>
    private (ulong Id, string Name)? retainer;
    private bool saddlebagOpen;
    private DateTime lastScan;
    private string search = string.Empty;
    /// <summary>The Categories popup's search, and whether the popup has just been opened (to reset and focus it).</summary>
    private string categorySearch = string.Empty;
    private bool categoriesOpened;
    /// <summary>The item types the list is narrowed to from Categories (empty: every type). Not saved.</summary>
    private readonly HashSet<uint> shownTypes = [];
    /// <summary>The trade box's gil field, as typed.</summary>
    private string gilText = "0";
    private bool editingGil;
    private string? startError;
    private bool openDiscardPopup;
    /// <summary>The trade the Trade popup is about to ask about (until it opens), and the one it's asking about.</summary>
    private OpenTrade? askTradeWith;
    private OpenTrade tradeAsked;
    /// <summary>The selection's size when the error was shown: picking items clears an old error.</summary>
    private int errorSelectionCount;
    private int pushedColors;
    private int pushedVars;

    public MainWindow(Runner runner, Selection selection, TradeWatch trade, Configuration config)
        : base("Bulk Item Actions##BulkItemActions")
    {
        this.runner = runner;
        this.selection = selection;
        this.trade = trade;
        this.config = config;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(660, 400), MaximumSize = new Vector2(2000, 2000) };
        Size = new Vector2(760, 660);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    public override void OnOpen() => lastScan = DateTime.MinValue;

    /// <summary>The plugin's look (see <see cref="Palette"/>), for this window and its popups only.</summary>
    public override void PreDraw()
    {
        Color(ImGuiCol.WindowBg, Palette.Card);
        Color(ImGuiCol.PopupBg, Palette.Card);
        Color(ImGuiCol.TitleBg, Palette.TitleBar);
        Color(ImGuiCol.TitleBgActive, Palette.TitleBar);
        Color(ImGuiCol.TitleBgCollapsed, Palette.TitleBar);
        Color(ImGuiCol.Border, Palette.CardBorder);
        Color(ImGuiCol.Separator, Palette.CardBorder);
        Color(ImGuiCol.Text, Palette.Text);
        Color(ImGuiCol.TextDisabled, Palette.Muted);
        Color(ImGuiCol.Button, Palette.Control);
        Color(ImGuiCol.ButtonHovered, Palette.ControlHover);
        Color(ImGuiCol.ButtonActive, Palette.ControlPressed);
        Color(ImGuiCol.Header, Palette.On);
        Color(ImGuiCol.HeaderHovered, Palette.Hover);
        Color(ImGuiCol.HeaderActive, Palette.Pressed);
        Color(ImGuiCol.FrameBg, Palette.Control);
        Color(ImGuiCol.FrameBgHovered, Palette.ControlHover);
        Color(ImGuiCol.FrameBgActive, Palette.ControlPressed);
        Color(ImGuiCol.PlotHistogram, Palette.MainBorder);
        Color(ImGuiCol.TableHeaderBg, Vector4.Zero);
        Color(ImGuiCol.TableBorderLight, Palette.RowLine);
        Color(ImGuiCol.TableBorderStrong, Palette.RowLine);
        Color(ImGuiCol.TableRowBg, Vector4.Zero);
        Color(ImGuiCol.TableRowBgAlt, Vector4.Zero);
        Color(ImGuiCol.ScrollbarBg, Vector4.Zero);

        Var(ImGuiStyleVar.WindowRounding, 8f);
        Var(ImGuiStyleVar.PopupRounding, 6f);
        Var(ImGuiStyleVar.ChildRounding, 4f);
        Var(ImGuiStyleVar.FrameRounding, 4f);
        Var(ImGuiStyleVar.WindowPadding, new Vector2(10, 10));
        // Button padding and spacing are set in Draw, for the contents only: set here, they'd reach the
        // title bar too and push the close button onto Dalamud's window menu button.
        Var(ImGuiStyleVar.WindowBorderSize, 1f);
    }

    public override void PostDraw()
    {
        ImGui.PopStyleVar(pushedVars);
        ImGui.PopStyleColor(pushedColors);
        pushedVars = 0;
        pushedColors = 0;
    }

    private void Color(ImGuiCol col, Vector4 value)
    {
        ImGui.PushStyleColor(col, value);
        pushedColors++;
    }

    private void Var(ImGuiStyleVar v, float value)
    {
        ImGui.PushStyleVar(v, value);
        pushedVars++;
    }

    private void Var(ImGuiStyleVar v, Vector2 value)
    {
        ImGui.PushStyleVar(v, value);
        pushedVars++;
    }

    public override void Draw()
    {
        if (DateTime.Now - lastScan > ScanEvery)
        {
            lastScan = DateTime.Now;
            items = Services.ClientState.IsLoggedIn ? Bags.Scan() : [];
            retainer = Bags.ActiveRetainer();
            saddlebagOpen = Bags.SaddlebagOpen;
            // Not during a trade: what's in it is let go only once it's known to have gone.
            if (!runner.Running && trade.Open == null && !trade.Settling) selection.Prune(items);
        }
        if (startError != null && selection.Count != errorSelectionCount) startError = null;

        using var style = ImRaii.PushStyle(ImGuiStyleVar.FramePadding, new Vector2(9, 4))
            .Push(ImGuiStyleVar.ItemSpacing, new Vector2(6, 8))
            .Push(ImGuiStyleVar.CellPadding, new Vector2(6, 3));
        // What the list could show (after the places, search and filters): the Categories popup offers its
        // types. The list shows only the types chosen there, if any.
        var beforeTypes = Services.ClientState.IsLoggedIn ? Shown().ToList() : [];
        // A chosen type you no longer have any item of (all used up, or its retainer closed) is let go:
        // the popup couldn't list it to untick, and the button would count it.
        if (shownTypes.Count > 0 && items.Count > 0) shownTypes.RemoveWhere(t => items.All(i => i.Info.CategoryId != t));
        var shown = shownTypes.Count == 0 ? beforeTypes : beforeTypes.Where(i => shownTypes.Contains(i.Info.CategoryId)).ToList();
        using (Outlined())
        {
            DrawToolbar();
            DrawSearchRow(beforeTypes);
        }
        // The list fills the window down to the footer.
        var footerHeight = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y * 2;
        var trading = config.Action == BulkActionKind.Trade;
        DrawList(shown, footerHeight + (trading ? TradeBoxHeight + ImGui.GetStyle().ItemSpacing.Y : 0));
        if (trading) DrawTradeBox();
        using (Outlined())
        {
            DrawFooter();
            DrawDiscardPopup();
            DrawTradePopup();
        }
    }

    /// <summary>Outline buttons and fields.</summary>
    private static IDisposable Outlined() =>
        new DisposableGroup(ImRaii.PushStyle(ImGuiStyleVar.FrameBorderSize, 1f), ImRaii.PushColor(ImGuiCol.Border, Palette.ControlBorder));

    /// <summary>The look of a button that starts something: blue, or red for Discard.</summary>
    private static IDisposable MainButton(bool danger) => danger
        ? ImRaii.PushColor(ImGuiCol.Button, Palette.Tint(Palette.Danger))
            .Push(ImGuiCol.ButtonHovered, Palette.Tint(Palette.Danger, 0.26f))
            .Push(ImGuiCol.ButtonActive, Palette.Tint(Palette.Danger, 0.34f))
            .Push(ImGuiCol.Text, Palette.Danger)
            .Push(ImGuiCol.Border, Palette.Tint(Palette.Danger, 0.5f))
        : ImRaii.PushColor(ImGuiCol.Button, Palette.Main)
            .Push(ImGuiCol.ButtonHovered, Palette.MainHover)
            .Push(ImGuiCol.ButtonActive, Palette.On)
            .Push(ImGuiCol.Text, Palette.Accent)
            .Push(ImGuiCol.Border, Palette.MainBorder);

    /// <summary>The look of a button that's switched on (nothing when it's off).</summary>
    private static IDisposable Lit(bool on) =>
        ImRaii.PushColor(ImGuiCol.Button, Palette.On, on).Push(ImGuiCol.ButtonHovered, Palette.OnHover, on);

    /// <summary>One entry of a drop-down; the chosen one is blue, and stays blue under the mouse.</summary>
    private static bool Choice(string label, bool chosen)
    {
        using var hover = ImRaii.PushColor(ImGuiCol.HeaderHovered, Palette.OnHover, chosen);
        return ImGui.Selectable(label, chosen);
    }

    /// <summary>
    /// A small checkbox with its label (none after "##"): ImGui's own is as tall as a button. As tall as
    /// one to click, though, so text beside it lines up. Returns whether it was clicked.
    /// </summary>
    private static bool Check(string label, ref bool on, bool mixed = false)
    {
        var text = label.Split("##")[0];
        var height = ImGui.GetFrameHeight();
        var side = MathF.Round(ImGui.GetTextLineHeight() * 0.9f);
        var gap = ImGui.GetStyle().ItemInnerSpacing.X + 2;
        // With no label, the box sits in the middle of a square, which is easier to hit.
        var width = text.Length == 0 ? height : side + gap + ImGui.CalcTextSize(text).X;
        var pos = ImGui.GetCursorScreenPos();
        ImGui.AlignTextToFramePadding(); // so what follows on the line sits level with the box
        var clicked = ImGui.InvisibleButton(label, new Vector2(width, height));
        if (clicked) on = !on;

        var draw = ImGui.GetWindowDrawList();
        var min = new Vector2(MathF.Round(text.Length == 0 ? pos.X + (width - side) / 2 : pos.X), MathF.Round(pos.Y + (height - side) / 2));
        var max = min + new Vector2(side);
        var hovered = ImGui.IsItemHovered();
        draw.AddRectFilled(min, max, ImGui.GetColorU32(hovered ? Palette.ControlHover : Palette.Control), 3f);
        draw.AddRect(min, max, ImGui.GetColorU32(hovered ? Palette.Accent : Palette.BoxBorder), 3f);
        var mark = ImGui.GetColorU32(Palette.Accent);
        var thick = MathF.Max(1.5f, side / 8);
        if (mixed)
        {
            draw.AddLine(min + new Vector2(side * 0.25f, side * 0.5f), min + new Vector2(side * 0.75f, side * 0.5f), mark, thick);
        }
        else if (on)
        {
            var corner = min + new Vector2(side * 0.43f, side * 0.72f);
            draw.AddLine(min + new Vector2(side * 0.22f, side * 0.52f), corner, mark, thick);
            draw.AddLine(corner, min + new Vector2(side * 0.78f, side * 0.28f), mark, thick);
        }
        if (text.Length > 0)
            draw.AddText(new Vector2(min.X + side + gap, pos.Y + ImGui.GetStyle().FramePadding.Y), ImGui.GetColorU32(ImGuiCol.Text), text);
        return clicked;
    }

    private sealed class DisposableGroup(params IDisposable[] parts) : IDisposable
    {
        public void Dispose()
        {
            for (var i = parts.Length - 1; i >= 0; i--) parts[i].Dispose();
        }
    }

    // ---------------------------------------------------------------------------------------------
    // The toolbar: the action on the left; Sort and Options as icons on the right.

    private void DrawToolbar()
    {
        using var disabled = ImRaii.Disabled(runner.Running);
        ImGui.SetNextItemWidth(200);
        using (var combo = ImRaii.Combo("##action", BulkActions.Title(config.Action), ImGuiComboFlags.HeightLargest))
        {
            if (combo)
            {
                foreach (var (heading, kinds) in BulkActions.Groups)
                {
                    if (heading != BulkActions.Groups[0].Heading) ImGui.Spacing();
                    ImGui.TextColored(Palette.Muted, heading);
                    using var indent = ImRaii.PushIndent(8f);
                    foreach (var kind in kinds)
                    {
                        if (!Choice(BulkActions.Title(kind), config.Action == kind)) continue;
                        config.Action = kind;
                        // A move takes items only from certain places: show them, or the list would be empty.
                        config.ShownPlaces |= SourcePlace(kind);
                        config.Save();
                    }
                }
            }
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("What to do with the selected items.");

        // Only for the actions it changes.
        if (BulkActions.OneAtATime(config.Action))
        {
            ImGui.SameLine();
            var whole = config.WholeStacks;
            if (Check("Whole stacks", ref whole))
            {
                config.WholeStacks = whole;
                config.Save();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Desynthesis and reduction use one item at a time. When on, the run repeats until the whole stack is gone.");
        }

        if (config.Action == BulkActionKind.Trade)
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(trade.Open != null ? Palette.Success : Palette.Muted,
                trade.Open is { } t ? $"Trading with {t.Partner}" : "No trade open");
        }

        // What's open for moves: the retainer you're talking to, your saddlebag (or, for a move that needs one, neither).
        var open = retainer is { } r ? $"Retainer open: {r.Name}" : saddlebagOpen ? "Saddlebag open" : null;
        if (config.Action != BulkActionKind.Trade && (open != null || BulkActions.IsStorageMove(config.Action)))
        {
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextColored(open != null ? Palette.Success : Palette.Muted, open ?? "No retainer or saddlebag open");
        }

        RightAlign(IconButtonWidth(FontAwesomeIcon.SortAmountDown) + IconButtonWidth(FontAwesomeIcon.Cog) + ImGui.GetStyle().ItemSpacing.X);
        if (ImGuiComponents.IconButton(FontAwesomeIcon.SortAmountDown)) ImGui.OpenPopup(SortPopup);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Sort your bags or armoury chest");
        ImGui.SameLine();
        if (ImGuiComponents.IconButton(FontAwesomeIcon.Cog)) ImGui.OpenPopup(OptionsPopup);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Options");
        DrawSortPopup();
        DrawOptionsPopup();
    }

    /// <summary>Continues the line so that something this wide ends at the window's right edge.</summary>
    private static void RightAlign(float width)
    {
        var x = ImGui.GetWindowContentRegionMax().X - width;
        ImGui.SameLine();
        if (x > ImGui.GetCursorPosX()) ImGui.SetCursorPosX(x);
    }

    private static float IconButtonWidth(FontAwesomeIcon icon)
    {
        float width;
        using (Services.PluginInterface.UiBuilder.IconFontHandle.Push())
            width = ImGui.CalcTextSize(icon.ToIconString()).X;
        return width + ImGui.GetStyle().FramePadding.X * 2;
    }

    private static float ButtonWidth(string label) =>
        ImGui.CalcTextSize(label.Split("###")[0]).X + ImGui.GetStyle().FramePadding.X * 2;

    // ---------------------------------------------------------------------------------------------
    // The search row: search, the places (All, Bags, Armoury, retainer, Saddlebag), Categories, and the filters.

    private void DrawSearchRow(List<BagItem> beforeTypes)
    {
        var spacing = ImGui.GetStyle().ItemSpacing.X;
        // The retainer (by name) and the saddlebag can be switched only while their windows are open.
        var places = new[]
        {
            (Places.All, "All", true), (Places.Bags, "Bags", true), (Places.Armoury, "Armoury", true),
            (Places.Retainer, retainer?.Name ?? "Retainer", retainer != null), (Places.Saddlebag, "Saddlebag", saddlebagOpen),
        };
        var scopeWidth = places.Sum(p => ButtonWidth(p.Item2));
        var categoriesLabel = shownTypes.Count == 0 ? "Categories###categories" : $"Categories ({shownTypes.Count})###categories";
        var categoriesWidth = ButtonWidth(categoriesLabel);
        var filterWidth = IconButtonWidth(FontAwesomeIcon.Filter);

        ImGui.SetNextItemWidth(Math.Max(120, ImGui.GetContentRegionAvail().X - scopeWidth - categoriesWidth - filterWidth - spacing * 3));
        ImGui.InputTextWithHint("##search", "Name or job", ref search, 64);
        if (ImGui.IsItemHovered() && !ImGui.IsItemActive())
            ImGui.SetTooltip("Search by name, or type a job's short name (DRK, WHM, CRP) to show only its weapons and tools.");

        // The places, side by side: each one switches on and off by itself (lit: shown). All switches every
        // place on, and is lit when every place that's open is.
        ImGui.SameLine();
        var open = AvailablePlaces;
        using (ImRaii.PushStyle(ImGuiStyleVar.ItemSpacing, new Vector2(0, 0)))
        {
            for (var n = 0; n < places.Length; n++)
            {
                var (place, label, available) = places[n];
                if (n > 0) ImGui.SameLine();
                var on = place == Places.All ? (config.ShownPlaces & open) == open : (config.ShownPlaces & place) != 0;
                // A shut saddlebag is drawn dimmed but still takes Shift+click (which opens it); a shut
                // retainer can't be opened from here, so its button is disabled.
                bool clicked;
                using (ImRaii.Disabled(!available && place == Places.Retainer))
                using (ImRaii.PushStyle(ImGuiStyleVar.Alpha, ImGui.GetStyle().Alpha * 0.5f, !available && place != Places.Retainer))
                using (Lit(on))
                using (ImRaii.PushColor(ImGuiCol.Text, Palette.Muted, !on))
                    clicked = ImGui.Button($"{label}##place");
                if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(PlaceTooltip(place, available));
                if (!clicked) continue;
                if (ImGui.GetIO().KeyShift) OpenPlaceWindow(place);
                else if (available) ClickPlace(place);
            }
        }

        ImGui.SameLine();
        bool openCategories;
        using (Lit(shownTypes.Count > 0))
            openCategories = ImGui.Button(categoriesLabel);
        if (openCategories)
        {
            ImGui.OpenPopup(CategoriesPopup);
            categoriesOpened = true;
        }
        if (ImGui.IsItemHovered())
        {
            ImGui.SetTooltip(shownTypes.Count == 0
                ? "Show only some item types."
                : $"Showing {shownTypes.Count} item type{(shownTypes.Count == 1 ? "" : "s")}. Tick All in here to show every type again.");
        }
        DrawCategoriesPopup(beforeTypes);

        ImGui.SameLine();
        // Lit only when a filter isn't at its default ("only what the action works on" is on by default).
        var filtersChanged = !config.OnlyApplicable || config.MinItemLevel > 0 || config.MaxItemLevel > 0;
        using (ImRaii.PushColor(ImGuiCol.Text, Palette.Accent, filtersChanged))
        {
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Filter)) ImGui.OpenPopup(FiltersPopup);
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(filtersChanged ? "Filters (changed)" : "Filters");
        DrawFiltersPopup();
    }

    /// <summary>The places that can show items now: bags and armoury chest, and a retainer or saddlebag if open.</summary>
    private Places AvailablePlaces =>
        Places.Bags | Places.Armoury | (retainer != null ? Places.Retainer : 0) | (saddlebagOpen ? Places.Saddlebag : 0);

    /// <summary>
    /// A click on a place: All switches every place on; Ctrl+click shows only that place; a plain click
    /// switches it on or off, but never the last one on (the list would be empty).
    /// </summary>
    private void ClickPlace(Places place)
    {
        var next = place == Places.All ? Places.All
            : ImGui.GetIO().KeyCtrl ? place
            : config.ShownPlaces ^ place;
        if (next == Places.None || next == config.ShownPlaces) return;
        config.ShownPlaces = next;
        config.Save();
    }

    /// <summary>The game window a place's Shift+click opens, its name, and the command that toggles it (none: a retainer's).</summary>
    private static (string Name, string Command, string[] Windows)? PlaceWindow(Places place) => place switch
    {
        Places.Bags => ("the inventory window", "/inventory", Windows.BagWindows),
        Places.Armoury => ("the armoury chest", "/armourychest", Windows.ArmouryWindows),
        Places.Saddlebag => ("your saddlebag", "/saddlebag", Windows.SaddlebagWindows),
        _ => null,
    };

    /// <summary>
    /// Shift+click on a place: opens or closes its game window with the game's own command (as your
    /// keybind would). Opening it also switches the place on in the list, so its items show at once.
    /// Not during a run: closing a window it works from would break it.
    /// </summary>
    private void OpenPlaceWindow(Places place)
    {
        if (runner.Running || PlaceWindow(place) is not { } window) return;
        var opening = GameUi.WindowId(window.Windows) == 0;
        Services.Framework.RunOnFrameworkThread(() => GameUi.SendCommand(window.Command));
        if (opening && (config.ShownPlaces & place) == 0)
        {
            config.ShownPlaces |= place;
            config.Save();
        }
    }

    /// <summary>
    /// A place button's tooltip: what a click, Ctrl+click and Shift+click do. While Ctrl or Shift is held,
    /// that one is said first ("Ctrl+click: show only your bags").
    /// </summary>
    private string PlaceTooltip(Places place, bool available)
    {
        if (place == Places.All) return "Show every place.";
        if (place == Places.Retainer && !available)
            return "Talk to a retainer at a summoning bell to show its items.\nShift+click can't open a retainer.";

        var io = ImGui.GetIO();
        var shiftLine = PlaceWindow(place) is not { } window
            ? "Shift+click can't open a retainer: talk to one at a summoning bell."
            : runner.Running
                ? $"Shift+click opens or closes {window.Name}, but not during a run."
                : $"Shift+click to {(GameUi.WindowId(window.Windows) != 0 ? "close" : "open")} {window.Name}.";
        if (!available)
            return io.KeyShift && !runner.Running ? "Shift+click: open your saddlebag" : $"Open your saddlebag to show its items.\n{shiftLine}";

        var what = place switch
        {
            Places.Bags => "your bags",
            Places.Armoury => "the armoury chest",
            Places.Retainer => $"{retainer?.Name ?? "the retainer"}'s items",
            _ => "your saddlebag",
        };
        var click = $"Click to show or hide {what}.";
        var ctrl = $"Ctrl+click to show only {what}.";
        if (io.KeyCtrl) return $"Ctrl+click: show only {what}\n{click}\n{shiftLine}";
        if (io.KeyShift && PlaceWindow(place) != null && !runner.Running)
            return $"{shiftLine.Replace("Shift+click to ", "Shift+click: ").TrimEnd('.')}\n{click}\n{ctrl}";
        return $"{click}\n{ctrl}\n{shiftLine}";
    }

    /// <summary>
    /// The Categories popup: a search field, then "All", then each item type that matches the search.
    /// Ticking a type (its box or name) shows it in the list, and more than one can be on; ticking All
    /// shows every type again. Opens with the search empty and the cursor in it.
    /// </summary>
    private void DrawCategoriesPopup(List<BagItem> shown)
    {
        using var popup = ImRaii.Popup(CategoriesPopup);
        if (!popup) return;
        const float width = 300;

        if (categoriesOpened)
        {
            categoriesOpened = false;
            categorySearch = string.Empty;
            ImGui.SetKeyboardFocusHere();
        }
        var clearWidth = IconButtonWidth(FontAwesomeIcon.Times);
        ImGui.SetNextItemWidth(categorySearch.Length > 0 ? width - clearWidth - ImGui.GetStyle().ItemSpacing.X : width);
        ImGui.InputTextWithHint("##categorySearch", "Search item types", ref categorySearch, 64);
        if (categorySearch.Length > 0)
        {
            ImGui.SameLine();
            if (ImGuiComponents.IconButton(FontAwesomeIcon.Times)) categorySearch = string.Empty;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("Clear the search");
        }

        var words = categorySearch.Trim();
        var groups = Groups(shown).Where(g => words.Length == 0 || g.Name.Contains(words, StringComparison.OrdinalIgnoreCase)).ToList();
        if (groups.Count == 0)
        {
            ImGui.TextColored(Palette.Muted, shown.Count == 0 ? "Nothing to show." : "No item type matches.");
            return;
        }
        var rowHeight = ImGui.GetFrameHeightWithSpacing();
        using var list = ImRaii.Child("##categoryList", new Vector2(width, Math.Min(360, (groups.Count + 1) * rowHeight + 4)));
        // "All": every type that matches the search, as one; its name shows every type again.
        CategoryRow(null, "All", groups.Sum(g => g.Items.Count));
        foreach (var (id, name, set) in groups) CategoryRow(id, name, set.Count);
    }

    /// <summary>
    /// One line of the Categories popup: a box and a name, which both show or hide the type in the list
    /// (ticked: shown; All: every type, ticked while no type is chosen), and how many items it has.
    /// </summary>
    private void CategoryRow(uint? type, string name, int count)
    {
        var id = type?.ToString() ?? "all";
        var on = type is { } t ? shownTypes.Contains(t) : shownTypes.Count == 0;
        var tooltip = type == null ? "Show every item type."
            : on ? $"Stop showing {name} in the list." : $"Show {name} in the list. Tick more types to show them too.";
        var box = on;
        var clicked = Check($"##popCat{id}", ref box);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tooltip);
        ImGui.SameLine();
        clicked |= ImGui.Selectable($"{name}##popName{id}", false, ImGuiSelectableFlags.DontClosePopups);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(tooltip);
        if (clicked)
        {
            if (type is not { } chosen) shownTypes.Clear();
            else if (!shownTypes.Add(chosen)) shownTypes.Remove(chosen);
        }
        var text = $"{count}";
        ImGui.SameLine(ImGui.GetContentRegionMax().X - ImGui.CalcTextSize(text).X);
        ImGui.TextColored(Palette.Muted, text);
    }

    // ---------------------------------------------------------------------------------------------
    // The footer: the count and Clear (or the run's progress), and the Run button on the right.

    private void DrawFooter()
    {
        if (runner.Running)
        {
            var done = runner.Done + runner.Skipped;
            var room = ImGui.GetContentRegionAvail().X - 140 - ButtonWidth("Stop") - ImGui.GetStyle().ItemSpacing.X * 2;
            // A trade of gil alone has no items to count.
            ImGui.ProgressBar(runner.Total == 0 ? 0 : (float)done / runner.Total, new Vector2(140, 0), runner.Total == 0 ? "" : $"{done} / {runner.Total}");
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ClippedText(runner.Status, Palette.Working, room);
            RightAlign(ButtonWidth("Stop"));
            if (ImGui.Button("Stop")) runner.Stop();
            return;
        }

        // The Run button: the action and the count, tinted red for Discard.
        var kind = config.Action;
        var count = selection.Count;
        // A verb for each action, so the button reads as a sentence ("Extract materia from 3 items").
        var what = kind switch
        {
            BulkActionKind.ExtractMateria => "Extract materia from",
            BulkActionKind.AetherialReduction => "Reduce",
            BulkActionKind.EntrustToRetainer => "Entrust",
            BulkActionKind.RetrieveFromRetainer => "Retrieve",
            BulkActionKind.PlaceInSaddlebag => "Add",
            BulkActionKind.RemoveFromSaddlebag => "Remove",
            BulkActionKind.PlaceInArmoury => "Place",
            BulkActionKind.ReturnToBags => "Return",
            _ => BulkActions.Title(kind),
        };
        var retainerName = retainer?.Name ?? "the retainer";
        var where = kind switch
        {
            BulkActionKind.EntrustToRetainer => $" to {retainerName}",
            BulkActionKind.RetrieveFromRetainer => $" from {retainerName}",
            BulkActionKind.PlaceInSaddlebag => " to the saddlebag",
            BulkActionKind.RemoveFromSaddlebag => " from the saddlebag",
            BulkActionKind.PlaceInArmoury => " in the armoury chest",
            BulkActionKind.ReturnToBags => " to your bags",
            _ => "",
        };
        var gil = kind == BulkActionKind.Trade ? selection.Gil : 0;
        var label = $"{what} {Runner.ItemsAndGil(count, gil)}{where}###run";
        var runWidth = ButtonWidth(label);
        // Checked before the run, every frame: a move that can't finish (no room, a window shut, an item in
        // the wrong place) can't be started at all.
        var blocked = count > 0 || gil > 0 ? runner.CannotStart(kind) : null;

        ImGui.AlignTextToFramePadding();
        if (startError != null)
        {
            ClippedText(startError, Palette.Danger, ImGui.GetContentRegionAvail().X - runWidth - ImGui.GetStyle().ItemSpacing.X);
        }
        else
        {
            ImGui.TextColored(Palette.Muted, $"{selection.Count} selected");
            if (selection.Count > 0)
            {
                ImGui.SameLine();
                if (Link("Clear")) selection.ClearWhere(k => !trade.Contains(k)); // what's in a trade stays ticked
            }
            // For a trade, the box above says what's in the way.
            if (blocked != null && kind != BulkActionKind.Trade)
            {
                ImGui.SameLine();
                ImGui.TextColored(Palette.Muted, "·");
                ImGui.SameLine();
                ClippedText(blocked, Palette.Warning, ImGui.GetContentRegionAvail().X - runWidth - ImGui.GetStyle().ItemSpacing.X);
            }
            else if (runner.Notes.Count > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(Palette.Muted, "·");
                ImGui.SameLine();
                if (Link("Last run")) ImGui.OpenPopup(LastRunPopup);
                if (ImGui.IsItemHovered() && runner.Status.Length > 0) ImGui.SetTooltip(runner.Status);
            }
            if (kind == BulkActionKind.Trade && TradeCounts() is { Length: > 0 } counts)
            {
                ImGui.SameLine();
                ClippedText($"· {counts}", Palette.Muted, ImGui.GetContentRegionAvail().X - runWidth - ImGui.GetStyle().ItemSpacing.X);
            }
        }
        DrawLastRunPopup();

        RightAlign(runWidth);
        using (ImRaii.Disabled(blocked != null))
        using (MainButton(kind == BulkActionKind.Discard))
        {
            if (ImGui.Button(label))
            {
                if (count == 0 && gil == 0) ShowError(kind == BulkActionKind.Trade
                    ? "Tick some items or enter an amount of gil first."
                    : "Select some items first: tick them in the list, or right-click an item and choose “Add to Bulk Selection”.");
                else if (kind == BulkActionKind.Discard) openDiscardPopup = true;
                else if (kind == BulkActionKind.Trade) askTradeWith = trade.Open;
                else ShowError(runner.Start(kind));
            }
        }
        if (blocked != null && ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(blocked);
    }

    /// <summary>How many trades the selected items and the gil take: each trade holds five items and 1,000,000 gil.</summary>
    private int TradesNeeded() => (int)Math.Max(
        (selection.Count + Bags.TradeSlots - 1) / Bags.TradeSlots,
        (selection.Gil + Bags.TradeGilLimit - 1) / Bags.TradeGilLimit);

    /// <summary>"5 traded · 2 trades needed" (either part left out when it's nothing).</summary>
    private string TradeCounts()
    {
        var trades = TradesNeeded();
        var parts = new List<string>();
        if (trade.Traded > 0) parts.Add($"{trade.Traded} traded");
        if (trades > 0) parts.Add($"{trades} trade{(trades == 1 ? "" : "s")} needed");
        return string.Join(" · ", parts);
    }

    /// <summary>The trade box's height: a line of text, the gil field and the row of slots, inside the window's padding.</summary>
    private static float TradeBoxHeight =>
        ImGui.GetTextLineHeight() * 2 + ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.Y * 2 + ImGui.GetStyle().CellPadding.Y * 2 + ImGui.GetStyle().WindowPadding.Y * 2 + 2;

    /// <summary>For the Trade action, above the footer: what to do next, the gil to give, and the five slots of your side of the trade.</summary>
    private void DrawTradeBox()
    {
        using var box = ImRaii.Child("##trade", new Vector2(-1, TradeBoxHeight), true, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        if (!box) return;

        var any = selection.Count > 0 || selection.Gil > 0;
        var blocked = any && !runner.Running ? runner.CannotStart(BulkActionKind.Trade) : null;
        var text = runner.Running ? runner.Status
            : blocked ?? (trade.Open is not { } open ? "Open a trade with a player first."
                : any ? $"Ready to trade with {open.Partner}."
                : "Tick the items to trade, or enter an amount of gil.");
        ClippedText(text, runner.Running ? Palette.Working : Palette.Muted, ImGui.GetContentRegionAvail().X);

        DrawGilField();

        using var table = ImRaii.Table("##tradeSlots", Bags.TradeSlots, ImGuiTableFlags.SizingStretchSame | ImGuiTableFlags.BordersInnerV);
        if (!table) return;
        for (var n = 0; n < Bags.TradeSlots; n++)
        {
            ImGui.TableNextColumn();
            var filled = n < trade.Items.Count;
            var name = filled ? Bags.Name(trade.Items[n].Key) + (trade.Items[n].Quantity > 1 ? $" ×{trade.Items[n].Quantity}" : "") : "Empty";
            ClippedText(name, filled ? Palette.Text : Palette.Muted, ImGui.GetContentRegionAvail().X);
        }
    }

    /// <summary>The gil to give: an amount, All and None, and how much you carry. Starts at 0 and isn't saved.</summary>
    private void DrawGilField()
    {
        // While it isn't being typed in, the field shows what's left to give (it goes down as trades go through).
        if (!editingGil) gilText = selection.Gil.ToString("N0", CultureInfo.InvariantCulture);
        var carried = Bags.Gil();
        using (ImRaii.Disabled(runner.Running))
        using (Outlined())
        {
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Gil");
            ImGui.SameLine();
            ImGui.SetNextItemWidth(130);
            if (ImGui.InputText("##gil", ref gilText, 16))
            {
                // Digits only: thousands separators (or anything else typed) are left out.
                selection.Gil = long.TryParse(string.Concat(gilText.Where(char.IsAsciiDigit)), out var typed) ? Math.Min(typed, 999_999_999) : 0; // the most you can carry
                startError = null;
            }
            editingGil = ImGui.IsItemActive();
            ImGui.SameLine();
            if (ImGui.Button("All##gilAll")) selection.Gil = carried;
            ImGui.SameLine();
            if (ImGui.Button("None##gilNone")) selection.Gil = 0;
        }
        ImGui.SameLine();
        ImGui.TextColored(selection.Gil > carried ? Palette.Danger : Palette.Muted,
            FormattableString.Invariant($"of {carried:N0}") + (trade.Open is { Gil: > 0 } open ? $" · {Runner.Amount(open.Gil)} in this trade" : ""));
    }

    /// <summary>
    /// Text cut to fit a width, ending in "…" when it doesn't fit; the whole text shows on hover. Keeps a
    /// long message in the footer from running under the buttons beside it.
    /// </summary>
    private static void ClippedText(string text, Vector4 color, float width)
    {
        var shown = text;
        if (ImGui.CalcTextSize(text).X > width)
        {
            var cut = text.Length;
            while (cut > 0 && ImGui.CalcTextSize(text[..cut] + "…").X > width) cut--;
            shown = text[..cut].TrimEnd() + "…";
        }
        ImGui.TextColored(color, shown);
        if (shown != text && ImGui.IsItemHovered()) ImGui.SetTooltip(text);
    }

    /// <summary>Text that works as a link (accent colour, hand cursor). Returns whether it was clicked.</summary>
    private static bool Link(string text)
    {
        ImGui.TextColored(Palette.Accent, text);
        if (!ImGui.IsItemHovered()) return false;
        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        return ImGui.IsItemClicked();
    }

    private void DrawLastRunPopup()
    {
        using var popup = ImRaii.Popup(LastRunPopup);
        if (!popup) return;
        ImGui.TextUnformatted($"Last run: {runner.Notes.Count(n => n.Ok)} done, {runner.Notes.Count(n => !n.Ok)} skipped");
        if (runner.Status.Length > 0) ImGui.TextColored(Palette.Muted, runner.Status);
        using var child = ImRaii.Child("##notes", new Vector2(460, Math.Min(220, 22 * runner.Notes.Count + 8)), true);
        foreach (var n in runner.Notes)
            ImGui.TextColored(n.Ok ? Palette.Success : Palette.Warning, $"{n.Item}: {n.Text}");
    }

    private void ShowError(string? error)
    {
        startError = error;
        errorSelectionCount = selection.Count;
    }

    /// <summary>Whether the Options popup shows the menu entry names (set as it opens).</summary>
    private bool showMenuNames;

    private void DrawOptionsPopup()
    {
        using var popup = ImRaii.Popup(OptionsPopup);
        if (!popup) return;

        ImGui.TextColored(Palette.Muted, "Runs");
        var protect = config.ProtectGearSets;
        if (Check("Skip gear-set items", ref protect))
        {
            config.ProtectGearSets = protect;
            config.Save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("When on, items saved in one of your gear sets are never desynthesized, discarded, reduced, traded or returned to your bags.");

        ImGui.SetNextItemWidth(ImGui.CalcTextSize("0.0 s").X + ImGui.GetStyle().FramePadding.X * 4);
        var delay = config.PauseFor(config.Action);
        if (ImGui.DragFloat($"Pause after each item ({BulkActions.Title(config.Action)})###pause", ref delay, 0.02f, 0f, 3f, "%.1f s", ImGuiSliderFlags.AlwaysClamp))
        {
            config.Pauses[config.Action] = delay;
            config.Save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Drag left or right to change it, or double-click to type. Each action keeps its own pause. Discard needs none; desynthesis and reduction wait for their animations anyway.");

        ImGui.Spacing();
        ImGui.TextColored(Palette.Muted, "List");
        var group = config.GroupByType;
        if (Check("Group by type", ref group))
        {
            config.GroupByType = group;
            config.Save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Groups the list by the game's item types (Head, Lumber, Ingredient…). Right-click a type to expand or collapse them all.");

        var rarity = config.ColorByRarity;
        if (Check("Color names by rarity", ref rarity))
        {
            config.ColorByRarity = rarity;
            config.Save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Green, blue, purple (relic) and pink (aetherial), as in the game's tooltips. Common items stay white.");

        ImGui.Spacing();
        ImGui.TextColored(Palette.Muted, "Window");
        var openOnAdd = config.OpenOnAdd;
        if (Check("Open when I add an item", ref openOnAdd))
        {
            config.OpenOnAdd = openOnAdd;
            config.Save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Opens this window when you right-click an item in the game and choose “Add to Bulk Selection”.");

        // Only for a client that isn't in English, or to change names set earlier. Decided as the popup
        // opens, so emptying the last name doesn't hide the boxes while you're typing in them.
        if (ImGui.IsWindowAppearing())
            showMenuNames = Services.ClientState.ClientLanguage != ClientLanguage.English
                            || config.MenuLabels.Values.Any(l => !string.IsNullOrWhiteSpace(l));
        if (!showMenuNames) return;
        ImGui.Spacing();
        ImGui.TextColored(Palette.Muted, "Menu entry names (if your game isn't in English)");
        foreach (var kind in BulkActions.Groups.SelectMany(g => g.Kinds).Where(k => k != BulkActionKind.Trade)) // it uses none
        {
            var text = config.MenuLabels.TryGetValue(kind, out var t) ? t : string.Empty;
            ImGui.SetNextItemWidth(160);
            if (ImGui.InputTextWithHint($"{BulkActions.Title(kind)}##label{kind}", BulkActions.EnglishLabel(kind), ref text, 64))
            {
                config.MenuLabels[kind] = text;
                config.Save();
            }
            if (ImGui.IsItemHovered()) ImGui.SetTooltip("The entry's text as your game's item menu shows it. Leave empty for the English name.");
        }
    }

    /// <summary>The Sort popup: your bags and armoury chest, each by its own condition and order.</summary>
    private void DrawSortPopup()
    {
        using var popup = ImRaii.Popup(SortPopup);
        if (!popup) return;
        ImGui.TextColored(Palette.Muted, "Uses the game's /itemsort (your inventory window's own Sort settings stay as they are).");
        ImGui.TextColored(Palette.Muted, "Sorting moves items, so it clears anything you'd selected there.");

        SortLine(SortTarget.Bags);
        SortLine(SortTarget.Armoury);
    }

    /// <summary>One target's line: its condition, its order (both saved), and its Sort button.</summary>
    private void SortLine(SortTarget target)
    {
        var bags = target == SortTarget.Bags;
        var what = bags ? "Bags" : "Armoury chest";
        var by = bags ? config.BagSortBy : config.ArmourySortBy;
        var descending = bags ? config.BagSortDescending : config.ArmourySortDescending;

        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted($"{what} by");
        ImGui.SameLine(120);
        ImGui.SetNextItemWidth(140);
        using (var combo = ImRaii.Combo($"##sortBy{what}", Sorter.Title(by)))
        {
            if (combo)
                foreach (var (condition, title) in Sorter.Conditions)
                    if (Choice(title, by == condition)) by = condition;
        }
        ImGui.SameLine();
        Check($"High to low##sortDesc{what}", ref descending);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("When off, sorts low to high (A to Z, lowest first).");
        ImGui.SameLine();
        var pressed = ImGui.Button($"Sort {what.ToLowerInvariant()}##sortGo{what}");

        if (by != (bags ? config.BagSortBy : config.ArmourySortBy) || descending != (bags ? config.BagSortDescending : config.ArmourySortDescending))
        {
            if (bags)
            {
                config.BagSortBy = by;
                config.BagSortDescending = descending;
            }
            else
            {
                config.ArmourySortBy = by;
                config.ArmourySortDescending = descending;
            }
            config.Save();
        }
        if (pressed)
        {
            Sorter.Sort(target, by, descending);
            selection.ClearWhere(k => bags ? Bags.IsBag(k.Container) : Bags.IsArmoury(k.Container));
        }
    }

    private void DrawDiscardPopup()
    {
        if (openDiscardPopup)
        {
            ImGui.OpenPopup(DiscardPopup);
            openDiscardPopup = false;
        }
        using var popup = ImRaii.PopupModal(DiscardPopup, ImGuiWindowFlags.AlwaysAutoResize);
        if (!popup) return;

        var picked = selection.Ordered();
        var quantities = items.ToDictionary(i => i.Key, i => i.Quantity);
        ImGui.TextUnformatted($"Discard {picked.Count} item{(picked.Count == 1 ? "" : "s")} (whole stacks)? This can't be undone.");
        using (ImRaii.Child("##discardList", new Vector2(420, Math.Min(220, 22 * picked.Count + 8)), true))
        {
            foreach (var k in picked)
                ImGui.TextUnformatted(Bags.Name(k) + (quantities.TryGetValue(k, out var q) && q > 1 ? $" ×{q}" : ""));
        }
        using (MainButton(true))
        {
            if (ImGui.Button("Discard them", new Vector2(140, 0)))
            {
                ShowError(runner.Start(BulkActionKind.Discard));
                ImGui.CloseCurrentPopup();
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(100, 0))) ImGui.CloseCurrentPopup();
    }

    /// <summary>Asks once before a trade run: it completes every trade by itself, and none can be taken back.</summary>
    private void DrawTradePopup()
    {
        if (askTradeWith is { } asked)
        {
            tradeAsked = asked;
            askTradeWith = null;
            ImGui.OpenPopup(TradePopup);
        }
        using var popup = ImRaii.PopupModal(TradePopup, ImGuiWindowFlags.AlwaysAutoResize);
        if (!popup) return;

        var picked = selection.Ordered();
        var held = items.ToDictionary(i => i.Key);
        var trades = TradesNeeded();
        ImGui.TextUnformatted($"Give {Runner.ItemsAndGil(picked.Count, selection.Gil)} to {tradeAsked.Partner}" +
                              (trades > 1 ? $", in {trades} trades?" : "?"));
        if (picked.Count > 0) ImGui.TextColored(Palette.Muted, "Stacks are given whole.");
        if (selection.Gil > 0 && trades > 1)
        {
            // What goes in each trade (a long list scrolls).
            using var plan = ImRaii.Child("##tradePlan", new Vector2(420, Math.Min(110, 22 * trades + 8)), true);
            for (var n = 0; n < trades; n++)
            {
                var share = Math.Clamp(selection.Gil - (long)n * Bags.TradeGilLimit, 0, Bags.TradeGilLimit);
                ImGui.TextUnformatted($"Trade {n + 1}: {Runner.ItemsAndGil(Math.Clamp(picked.Count - n * Bags.TradeSlots, 0, Bags.TradeSlots), share)}");
            }
        }
        if (picked.Count > 0)
        {
            using var list = ImRaii.Child("##tradeList", new Vector2(420, Math.Min(220, 22 * picked.Count + 8)), true);
            foreach (var k in picked)
            {
                held.TryGetValue(k, out var i);
                ImGui.TextUnformatted(Bags.Name(k) + (i is { Quantity: > 1 } ? $" ×{i.Quantity}" : ""));
                if (i is not { Materia.Length: > 0 }) continue;
                ImGui.SameLine();
                ImGui.TextColored(Palette.Warning, "its materia will be lost");
            }
        }
        ImGui.TextColored(Palette.Warning, "Each trade is completed for you, whatever the other player offers, even nothing.");
        ImGui.TextColored(Palette.Muted, "This can't be undone. The run stops if a trade is canceled or a request isn't accepted.");
        using (MainButton(false))
        {
            if (ImGui.Button("Trade", new Vector2(140, 0)))
            {
                ShowError(trade.Open?.PartnerId == tradeAsked.PartnerId
                    ? runner.Start(BulkActionKind.Trade)
                    : $"The trade with {tradeAsked.Partner} closed.");
                ImGui.CloseCurrentPopup();
            }
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel", new Vector2(100, 0))) ImGui.CloseCurrentPopup();
    }

    private void DrawFiltersPopup()
    {
        using var popup = ImRaii.Popup(FiltersPopup);
        if (!popup) return;
        var applicable = config.OnlyApplicable;
        if (Check("Only what the action works on", ref applicable))
        {
            config.OnlyApplicable = applicable;
            config.Save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("For Desynthesize: only items that can be desynthesized, and so on.");

        // Each box holds a 4-digit number plus its - and + buttons, at any font size.
        var style = ImGui.GetStyle();
        var levelWidth = ImGui.CalcTextSize("9999").X + style.FramePadding.X * 2
                         + (ImGui.GetFrameHeight() + style.ItemInnerSpacing.X) * 2;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Item level");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(levelWidth);
        var min = config.MinItemLevel;
        if (ImGui.InputInt("##minIlvl", ref min, 10))
        {
            config.MinItemLevel = Math.Max(0, min);
            config.Save();
        }
        ImGui.SameLine();
        ImGui.TextUnformatted("to");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(levelWidth);
        var max = config.MaxItemLevel;
        if (ImGui.InputInt("##maxIlvl", ref max, 10))
        {
            config.MaxItemLevel = Math.Max(0, max);
            config.Save();
        }
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("0 means no limit.");
    }

    // ---------------------------------------------------------------------------------------------
    // The list.

    /// <summary>Are gear-set items kept back for the current action?</summary>
    private bool Protect => config.ProtectGearSets && BulkActions.KeepsGearSets(config.Action);

    private IEnumerable<BagItem> Shown()
    {
        var words = search.Trim();
        // A job's short name shows that job's weapons, and nothing else ("WAR" isn't also "Warden's ...").
        var job = Bags.IsJob(words);
        var shownPlaces = config.ShownPlaces;
        foreach (var i in items)
        {
            if ((shownPlaces & PlaceOf(i.Container)) == 0) continue;
            if (config.OnlyApplicable && !BulkActions.AppliesTo(config.Action, i)) continue;
            if (config.MinItemLevel > 0 && i.Info.ItemLevel < config.MinItemLevel) continue;
            if (config.MaxItemLevel > 0 && i.Info.ItemLevel > config.MaxItemLevel) continue;
            if (job && !i.Info.WeaponJobs.Contains(words, StringComparer.OrdinalIgnoreCase)) continue;
            if (!job && words.Length > 0 && !i.Info.Name.Contains(words, StringComparison.OrdinalIgnoreCase)) continue;
            yield return i;
        }
    }

    private void DrawList(List<BagItem> shown, float footerHeight)
    {
        if (!Services.ClientState.IsLoggedIn)
        {
            using var empty = ImRaii.Child("##loggedOut", new Vector2(-1, -footerHeight));
            ImGui.TextColored(Palette.Muted, "Log in to see your items.");
            return;
        }
        var protect = Protect;

        const ImGuiTableFlags flags = ImGuiTableFlags.ScrollY | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.SizingFixedFit;
        using var table = ImRaii.Table("##items", 5, flags, new Vector2(-1, -footerHeight));
        if (!table) return;
        ImGui.TableSetupScrollFreeze(0, 1);
        ImGui.TableSetupColumn("##pick", ImGuiTableColumnFlags.WidthFixed, 24);
        ImGui.TableSetupColumn("Item", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Qty", ImGuiTableColumnFlags.WidthFixed, 36);
        ImGui.TableSetupColumn("iLvl", ImGuiTableColumnFlags.WidthFixed, 36);
        ImGui.TableSetupColumn("Where", ImGuiTableColumnFlags.WidthFixed, 140);
        DrawHeaderRow(shown, protect);

        if (shown.Count == 0)
        {
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(1);
            ImGui.TextColored(Palette.Muted, EmptyListText());
            return;
        }

        var working = runner.Working;
        var iconSize = new Vector2(ImGui.GetTextLineHeight() + 2);
        if (!config.GroupByType)
        {
            foreach (var i in shown) DrawItemRow(i, protect, working, iconSize, 0);
            return;
        }
        foreach (var (id, name, groupItems) in Groups(shown))
        {
            if (!DrawGroupRow(id, name, groupItems, protect)) continue;
            foreach (var i in groupItems) DrawItemRow(i, protect, working, iconSize, 18);
        }
    }

    /// <summary>Items by item type, the types in the game's order ("Other", for items with none, last).</summary>
    private static List<(uint Id, string Name, List<BagItem> Items)> Groups(List<BagItem> shown) =>
        shown.GroupBy(i => i.Info.CategoryId)
            .OrderBy(g => g.First().Info.CategoryOrder).ThenBy(g => g.First().Info.Category)
            .Select(g => (g.Key, g.First().Info.Category, g.OrderBy(i => i.Info.TypeOrder).ToList()))
            .ToList();

    /// <summary>The place a container belongs to.</summary>
    private static Places PlaceOf(FFXIVClientStructs.FFXIV.Client.Game.InventoryType t) =>
        Bags.IsBag(t) ? Places.Bags : Bags.IsArmoury(t) ? Places.Armoury : Bags.IsRetainer(t) ? Places.Retainer : Places.Saddlebag;

    /// <summary>The place or places a move takes items from (none for the other actions, nor for a move from anywhere on you).</summary>
    private static Places SourcePlace(BulkActionKind kind) => BulkActions.From(kind) switch
    {
        Storage.Bags => Places.Bags,
        Storage.Armoury => Places.Armoury,
        Storage.Retainer => Places.Retainer,
        Storage.Saddlebag => Places.Saddlebag,
        Storage.Stored => Places.Armoury | Places.Retainer | Places.Saddlebag,
        _ => 0,
    };

    /// <summary>
    /// Why the list is empty: a move's retainer or saddlebag isn't open, every place switched on is shut,
    /// or nothing matches.
    /// </summary>
    private string EmptyListText()
    {
        var from = BulkActions.From(config.Action);
        if (from == Storage.Retainer && retainer == null)
            return "Talk to a retainer at a summoning bell to see its items here.";
        if (from == Storage.Saddlebag && !saddlebagOpen)
            return "Open your saddlebag to see its items here.";
        var source = SourcePlace(config.Action);
        if (source != 0 && (config.ShownPlaces & source) == 0)
        {
            var place = source switch
            {
                Places.Bags => "Bags",
                Places.Armoury => "Armoury",
                Places.Retainer => retainer?.Name ?? "Retainer",
                Places.Saddlebag => "Saddlebag",
                _ => "Armoury, Retainer or Saddlebag",
            };
            return $"{BulkActions.Title(config.Action)} takes items from a place that's switched off. Switch on {place} above.";
        }
        if ((config.ShownPlaces & AvailablePlaces) == 0)
            return "The places switched on aren't open. Switch on Bags or Armoury above.";
        if (items.Count == 0) return "Your bags and armoury chest are empty.";
        if (config.Action == BulkActionKind.PlaceInArmoury && !items.Any(i => BulkActions.AppliesTo(config.Action, i)))
            return "There's no gear in your bags to place in the armoury chest.";
        if (config.Action == BulkActionKind.ReturnToBags && !items.Any(i => BulkActions.AppliesTo(config.Action, i)))
            return retainer != null || saddlebagOpen
                ? "There's nothing here to return to your bags."
                : "Nothing to return yet. Open your saddlebag or talk to a retainer to return items from there.";
        return shownTypes.Count > 0
            ? "No items of the types ticked in Categories match the search and filters. Tick All in there to show every type."
            : "Nothing matches the search and filters.";
    }

    /// <summary>The list's header: a box that selects (or clears) everything shown, then the column names.</summary>
    private void DrawHeaderRow(List<BagItem> shown, bool protect)
    {
        ImGui.TableNextRow(ImGuiTableRowFlags.Headers);
        ImGui.TableSetColumnIndex(0);
        SelectAllBox("##all", shown, protect);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip("Select everything in the list, folded types included");
        using var muted = ImRaii.PushColor(ImGuiCol.Text, Palette.Muted);
        string[] names = ["Item", "Qty", "iLvl", "Where"];
        for (var c = 0; c < names.Length; c++)
        {
            ImGui.TableSetColumnIndex(c + 1);
            ImGui.TableHeader(names[c]);
        }
    }

    /// <summary>
    /// A box that ticks every pickable item of a set, or clears them all; half-ticked when only some are.
    /// Returns whether it was clicked.
    /// </summary>
    private bool SelectAllBox(string id, List<BagItem> set, bool protect)
    {
        var pickable = set.Where(i => Pickable(i, protect)).ToList();
        var picked = pickable.Count(i => selection.Contains(i.Key));
        var all = picked > 0 && picked == pickable.Count;
        using var disabled = ImRaii.Disabled(runner.Running || pickable.Count == 0);
        if (!Check(id, ref all, mixed: picked > 0 && !all)) return false;
        // Ticking adds every pickable item; clearing removes the whole set.
        if (all) foreach (var i in pickable) selection.Add(i.Key);
        else foreach (var i in set.Where(i => !trade.Contains(i.Key))) selection.Remove(i.Key);
        return true;
    }

    /// <summary>Can the item be ticked (not kept back as a gear-set item, nor, for a trade, one that can't be traded)?</summary>
    private bool Pickable(BagItem i, bool protect) =>
        !(protect && i.InGearSet) && !(config.Action == BulkActionKind.Trade && !i.Tradable);

    /// <summary>
    /// An item type's header row: a box that ticks (or clears) every item of the type,
    /// shown half-ticked when only some are; the arrow and name, which fold it; and its counts. The whole
    /// row folds it too. Returns whether it's open.
    /// </summary>
    private bool DrawGroupRow(uint id, string name, List<BagItem> groupItems, bool protect)
    {
        var open = !config.ClosedCategories.Contains(id);
        ImGui.TableNextRow(ImGuiTableRowFlags.None, ImGui.GetFrameHeight() + 4);

        // The whole row folds the type; the box drawn after it takes its own clicks.
        ImGui.TableSetColumnIndex(1);
        var arrow = open ? FontAwesomeIcon.ChevronDown : FontAwesomeIcon.ChevronRight;
        var start = ImGui.GetCursorPos();
        var toggle = ImGui.Selectable($"###catRow{id}", false,
            ImGuiSelectableFlags.SpanAllColumns | ImGuiSelectableFlags.AllowItemOverlap, new Vector2(0, ImGui.GetFrameHeight()));
        DrawGroupMenu(id);
        // Back to the row's start (the selectable fills it) to draw the arrow, name and counts over it.
        ImGui.SetCursorPos(new Vector2(start.X, start.Y + ImGui.GetStyle().FramePadding.Y));
        using (Services.PluginInterface.UiBuilder.IconFontFixedWidthHandle.Push())
            ImGui.TextColored(Palette.Muted, arrow.ToIconString());
        ImGui.SameLine();
        ImGui.TextUnformatted(name);
        ImGui.SameLine();
        var selectedHere = groupItems.Count(i => selection.Contains(i.Key));
        ImGui.TextColored(Palette.Muted, $"{groupItems.Count}" + (selectedHere > 0 ? $" · {selectedHere} selected" : ""));

        ImGui.TableSetColumnIndex(0);
        // A click on the box isn't also a click on the row.
        if (SelectAllBox($"##cat{id}", groupItems, protect)) toggle = false;

        if (toggle)
        {
            if (open) config.ClosedCategories.Add(id);
            else config.ClosedCategories.Remove(id);
            config.Save();
            open = !open;
        }
        return open;
    }

    /// <summary>A type header's right-click menu: open or close every type.</summary>
    private void DrawGroupMenu(uint id)
    {
        using var menu = ImRaii.ContextPopupItem($"##catMenu{id}");
        if (!menu) return;
        if (ImGui.Selectable("Expand all"))
        {
            config.ClosedCategories.Clear();
            config.Save();
        }
        if (ImGui.Selectable("Collapse all"))
        {
            foreach (var i in items) config.ClosedCategories.Add(i.Info.CategoryId);
            config.Save();
        }
    }

    private void DrawItemRow(BagItem i, bool protect, ItemKey? working, Vector2 iconSize, float indent)
    {
        ImGui.TableNextRow();
        ImGui.TableNextColumn();
        var picked = selection.Contains(i.Key);
        var inTrade = trade.Contains(i.Key);
        // A click anywhere on the row ticks it too. The box comes first, so a click on it is the box's alone.
        using (ImRaii.Disabled(runner.Running || (inTrade && picked) || (!Pickable(i, protect) && !picked)))
        {
            if (Check($"##pick{(int)i.Container}_{i.Slot}", ref picked)) selection.Toggle(i.Key);

            ImGui.TableNextColumn();
            // The row's text starts a frame's padding down (level with the box); the clickable area starts
            // at the row's top, and the contents are drawn over it.
            var start = ImGui.GetCursorPos();
            var padding = ImGui.GetStyle().FramePadding.Y;
            ImGui.SetCursorPos(start with { Y = start.Y - padding });
            if (ImGui.Selectable($"##row{(int)i.Container}_{i.Slot}", false, ImGuiSelectableFlags.SpanAllColumns, new Vector2(0, ImGui.GetFrameHeight())))
                selection.Toggle(i.Key);
            ImGui.SetCursorPos(start with { Y = start.Y + padding });
        }
        if (indent > 0) ImGui.SetCursorPosX(ImGui.GetCursorPosX() + indent);
        // The icon and name are one group, so hovering either shows the item's card.
        using (ImRaii.Group())
        {
            if (i.Info.Icon != 0)
            {
                var tex = Services.Textures.GetFromGameIcon(new GameIconLookup(i.Info.Icon, i.Key.Hq)).GetWrapOrEmpty();
                ImGui.Image(tex.Handle, iconSize);
                ImGui.SameLine();
            }
            var name = i.Info.Name + (i.Key.Hq ? " " : "");
            // The item being worked on is marked in the run's colour; otherwise its rarity colour, if any.
            var color = working == i.Key ? Palette.Working : config.ColorByRarity ? Palette.Rarity(i.Info.Rarity) : null;
            if (color is { } c) ImGui.TextColored(c, name);
            else ImGui.TextUnformatted(name);
        }
        if (!runner.Running && ImGui.IsItemHovered() && HoveredLongEnough(i.Key)) ItemCard(i);
        if (inTrade)
        {
            ImGui.SameLine();
            Pill("in trade", Palette.Working);
        }
        if (config.Action == BulkActionKind.Trade && !i.Tradable)
        {
            ImGui.SameLine();
            Pill("can't be traded", Palette.Warning);
        }
        if (i.InGearSet)
        {
            ImGui.SameLine();
            Pill("gear set", Palette.Warning);
        }
        if (i.Spiritbond >= 10000 && !i.Info.Collectable)
        {
            ImGui.SameLine();
            Pill("spiritbond 100%", Palette.Success);
        }

        ImGui.TableNextColumn();
        ImGui.TextUnformatted(i.Quantity.ToString());
        ImGui.TableNextColumn();
        ImGui.TextUnformatted(i.Info.ItemLevel > 1 ? i.Info.ItemLevel.ToString() : "");
        ImGui.TableNextColumn();
        ImGui.TextColored(Palette.Muted, Bags.Where(i.Container, i.Slot, retainer?.Name));
    }

    /// <summary>The item whose icon or name is hovered, since when, and the last frame it was (for the card's delay).</summary>
    private ItemKey? hoverKey;
    private long hoverSince;
    private int hoverFrame;

    /// <summary>
    /// Has the mouse rested on this item's icon or name for a moment (0.3 s)? So the card doesn't flicker
    /// past while you move or scroll over the list. Leaving them, even for a frame, starts the wait again.
    /// </summary>
    private bool HoveredLongEnough(ItemKey key)
    {
        var frame = ImGui.GetFrameCount();
        if (hoverKey != key || hoverFrame < frame - 1)
        {
            hoverKey = key;
            hoverSince = Environment.TickCount64;
        }
        hoverFrame = frame;
        return Environment.TickCount64 - hoverSince >= 300;
    }

    /// <summary>
    /// The card shown while you hover an item's icon or name: its icon, name and type, the level and jobs
    /// to wear it, its stats, its melded materia, its description, tags for what you can do with it (green), what to watch (amber) and whether
    /// the chosen action works on it (red if not), then where it is, how many and its vendor price.
    /// </summary>
    private void ItemCard(BagItem i)
    {
        // Set apart from the window behind it: a lighter card, a border in the item's rarity colour (grey
        // for common items, or with rarity colours off) and a soft shadow underneath.
        var rarity = config.ColorByRarity ? Palette.Rarity(i.Info.Rarity) : null;
        Vector2 pos, size;
        bool appearing;
        using (ImRaii.PushColor(ImGuiCol.PopupBg, Palette.Raised)
                   .Push(ImGuiCol.Border, rarity is { } r ? r with { W = 0.55f } : Palette.ControlBorder))
        using (ImRaii.PushStyle(ImGuiStyleVar.PopupBorderSize, 1f).Push(ImGuiStyleVar.WindowPadding, new Vector2(12, 10)))
        using (ImRaii.Tooltip())
        {
            ItemCardContents(i);
            appearing = ImGui.IsWindowAppearing();
            pos = ImGui.GetWindowPos();
            size = ImGui.GetWindowSize();
        }
        // The shadow goes on this window's drawing, which the game draws before the card on top of it. Not
        // on the card's first frame: ImGui keeps a new tooltip hidden while it measures it.
        if (appearing) return;
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRectFullScreen();
        var shade = ImGui.GetColorU32(new Vector4(0, 0, 0, 0.07f));
        for (var k = 7; k >= 1; k--)
            draw.AddRectFilled(pos + new Vector2(-k, 5 - k), pos + size + new Vector2(k, 5 + k), shade, 8 + k);
        draw.PopClipRect();
    }

    /// <summary>What the item card holds (see <see cref="ItemCard"/>).</summary>
    private void ItemCardContents(BagItem i)
    {
        const float width = 300;
        var d = Bags.Details(i.Key.ItemId);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
        try
        {
            if (i.Info.Icon != 0)
            {
                var tex = Services.Textures.GetFromGameIcon(new GameIconLookup(i.Info.Icon, i.Key.Hq)).GetWrapOrEmpty();
                ImGui.Image(tex.Handle, new Vector2(ImGui.GetTextLineHeight() * 2 + ImGui.GetStyle().ItemSpacing.Y));
                ImGui.SameLine();
            }
            using (ImRaii.Group())
            {
                var name = i.Info.Name + (i.Key.Hq ? " " : "");
                ImGui.TextColored((config.ColorByRarity ? Palette.Rarity(i.Info.Rarity) : null) ?? Palette.Text, name);
                ImGui.TextColored(Palette.Muted, i.Info.ItemLevel > 1 ? $"{i.Info.Type} · Item level {i.Info.ItemLevel}" : i.Info.Type);
            }
            if (d.EquipLevel > 0)
                ImGui.TextColored(Palette.Muted, d.Jobs.Length > 0 ? $"Lv. {d.EquipLevel} · {d.Jobs}" : $"Lv. {d.EquipLevel}");

            // Stats, then melded materia, in tables. The card's wrap edge is measured from its left side, so
            // in a table's right-hand columns it would break every number into single characters: no
            // wrapping in these two.
            ImGui.PushTextWrapPos(-1);

            // Stats, two to a line: name (muted) and value.
            var stats = Bags.Stats(i.Key.ItemId, i.Key.Hq);
            if (stats.Count > 0)
            {
                ImGui.Separator();
                using (var table = ImRaii.Table("##stats", 4, ImGuiTableFlags.SizingFixedFit, new Vector2(width, 0)))
                {
                    if (table)
                    {
                        ImGui.TableSetupColumn("##n1", ImGuiTableColumnFlags.WidthStretch);
                        ImGui.TableSetupColumn("##v1", ImGuiTableColumnFlags.WidthFixed);
                        ImGui.TableSetupColumn("##n2", ImGuiTableColumnFlags.WidthStretch);
                        ImGui.TableSetupColumn("##v2", ImGuiTableColumnFlags.WidthFixed);
                        foreach (var (statName, value) in stats)
                        {
                            ImGui.TableNextColumn();
                            ImGui.TextColored(Palette.Muted, statName);
                            ImGui.TableNextColumn();
                            ImGui.TextUnformatted(value);
                        }
                    }
                }
            }

            // Melded materia, one per line with what it adds, then any empty slots.
            if (i.Materia.Length > 0 || d.MateriaSlots > 0)
            {
                ImGui.Separator();
                ImGui.TextColored(Palette.Muted, i.Materia.Length > d.MateriaSlots
                    ? $"Materia · {i.Materia.Length} melded, {i.Materia.Length - d.MateriaSlots} by advanced melding"
                    : $"Materia · {i.Materia.Length} of {d.MateriaSlots} slot{(d.MateriaSlots == 1 ? "" : "s")} filled");
                using (var table = ImRaii.Table("##materia", 2, ImGuiTableFlags.SizingFixedFit, new Vector2(width, 0)))
                {
                    if (table)
                    {
                        ImGui.TableSetupColumn("##name", ImGuiTableColumnFlags.WidthStretch);
                        ImGui.TableSetupColumn("##bonus", ImGuiTableColumnFlags.WidthFixed);
                        var small = new Vector2(ImGui.GetTextLineHeight());
                        foreach (var m in i.Materia)
                        {
                            var (materiaName, icon, bonus) = Bags.MateriaInfo(m);
                            ImGui.TableNextColumn();
                            if (icon != 0)
                            {
                                ImGui.Image(Services.Textures.GetFromGameIcon(new GameIconLookup(icon)).GetWrapOrEmpty().Handle, small);
                                ImGui.SameLine();
                            }
                            ImGui.TextUnformatted(materiaName);
                            ImGui.TableNextColumn();
                            ImGui.TextColored(Palette.Success, bonus);
                        }
                        for (var n = i.Materia.Length; n < d.MateriaSlots; n++)
                        {
                            ImGui.TableNextColumn();
                            ImGui.TextColored(Palette.Muted, "Empty slot");
                            ImGui.TableNextColumn();
                        }
                    }
                }
            }

            ImGui.PopTextWrapPos();

            if (d.Description.Length > 0)
            {
                ImGui.Separator();
                ImGui.TextUnformatted(d.Description);
            }

            var tags = Tags(i, d);
            if (tags.Count > 0)
            {
                ImGui.Separator();
                var right = ImGui.GetCursorPosX() + width;
                for (var n = 0; n < tags.Count; n++)
                {
                    if (n > 0)
                    {
                        ImGui.SameLine(0, 4);
                        var size = ImGui.CalcTextSize(tags[n].Text).X + 12;
                        if (ImGui.GetCursorPosX() + size > right) ImGui.NewLine();
                    }
                    Pill(tags[n].Text, tags[n].Color);
                }
            }

            ImGui.Separator();
            var valueX = ImGui.GetCursorPosX() + ImGui.CalcTextSize("Vendor price (NQ)").X + 12;
            void Line(string label, string value)
            {
                ImGui.TextColored(Palette.Muted, label);
                ImGui.SameLine(valueX);
                ImGui.TextUnformatted(value);
            }
            Line("Where", Bags.Where(i.Container, i.Slot, retainer?.Name));
            Line("Quantity", i.Quantity.ToString("N0", CultureInfo.InvariantCulture));
            Line(i.Key.Hq ? "Vendor price (NQ)" : "Vendor price",
                d.SellPrice == 0 ? "Can't be sold to a vendor"
                : i.Quantity > 1 ? FormattableString.Invariant($"{d.SellPrice:N0} gil each ({d.SellPrice * (ulong)i.Quantity:N0} gil in all)")
                : FormattableString.Invariant($"{d.SellPrice:N0} gil"));
        }
        finally
        {
            ImGui.PopTextWrapPos();
        }
    }

    /// <summary>The hover card's tags: green for what you can do with the item, amber for what to watch, red if the chosen action won't work on it.</summary>
    private List<(string Text, Vector4 Color)> Tags(BagItem i, ItemDetails d)
    {
        var tags = new List<(string, Vector4)>();
        var kind = config.Action;
        if (!BulkActions.AppliesTo(kind, i))
            tags.Add(($"{BulkActions.Title(kind)} won't work on it", Palette.Danger));
        if (i.Info.CanDesynth) tags.Add(("Can be desynthesized", Palette.Success));
        if (i.Info.CanReduce) tags.Add(("Can be reduced", Palette.Success));
        if (!i.Info.Collectable && i.Spiritbond >= 10000) tags.Add(("Spiritbond 100%", Palette.Success));
        if (d.OnMarket && i.Tradable) tags.Add(("Can be sold on the market board", Palette.Success));
        if (i.InGearSet) tags.Add(("In a gear set", Palette.Warning));
        if (!i.Info.Collectable && i.Spiritbond is > 0 and < 10000) tags.Add(($"Spiritbond {i.Spiritbond / 100}%", Palette.Muted));
        if (i.Info.Collectable) tags.Add((i.Spiritbond > 0 ? $"Collectable · collectability {i.Spiritbond}" : "Collectable", Palette.Warning));
        if (i.Info.Unique) tags.Add(("Unique", Palette.Warning));
        if (i.Info.Untradable) tags.Add(("Untradable", Palette.Warning));
        if (i.Info.Indisposable) tags.Add(("Can't be discarded", Palette.Warning));
        return tags;
    }

    /// <summary>A small rounded tag in a colour (its text in the colour, on a pale fill of it).</summary>
    private static void Pill(string text, Vector4 color)
    {
        var pad = new Vector2(6, 1);
        var size = ImGui.CalcTextSize(text) + pad * 2;
        var pos = ImGui.GetCursorScreenPos();
        var draw = ImGui.GetWindowDrawList();
        draw.AddRectFilled(pos, pos + size, ImGui.GetColorU32(Palette.Tint(color)), 6f);
        draw.AddText(pos + pad, ImGui.GetColorU32(color), text);
        ImGui.Dummy(size);
    }
}
