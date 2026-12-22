using System;
using Dalamud.Game.Command;
using Dalamud.Interface.Windowing;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;

namespace BulkItemActions;

/// <summary>
/// Bulk Item Actions: select many items in your bags and armoury chest, then run one item-menu action on
/// all of them. /bulkitems opens the window; /bulkitems stop stops a run.
/// </summary>
public sealed class Plugin : IDalamudPlugin
{
    private const string Command = "/bulkitems";

    private readonly WindowSystem windows = new("BulkItemActions");
    private readonly Selection selection = new();
    private readonly TradeWatch trade;
    private readonly Runner runner;
    private readonly MainWindow main;
    private readonly ContextMenuHook menuHook;

    public Plugin(IDalamudPluginInterface pluginInterface)
    {
        pluginInterface.Create<Services>();
        var config = Services.PluginInterface.GetPluginConfig() as Configuration ?? new Configuration();
        config.Migrate();
        trade = new TradeWatch(selection);
        runner = new Runner(config, selection, trade);
        main = new MainWindow(runner, selection, trade, config);
        windows.AddWindow(main);
        menuHook = new ContextMenuHook(selection, runner, config, OpenWindow);

        Services.Commands.AddHandler(Command, new CommandInfo(OnCommand)
        {
            HelpMessage = "Opens Bulk Item Actions. Use /bulkitems stop to stop a run.",
        });
        Services.PluginInterface.UiBuilder.Draw += windows.Draw;
        // The plugin installer's Open and Settings buttons open the window (never close it).
        Services.PluginInterface.UiBuilder.OpenMainUi += OpenWindow;
        Services.PluginInterface.UiBuilder.OpenConfigUi += OpenWindow;
        Services.Framework.Update += OnUpdate;
    }

    private void OpenWindow() => main.IsOpen = true;

    private void OnCommand(string command, string args)
    {
        if (args.Trim().Equals("stop", StringComparison.OrdinalIgnoreCase)) runner.Stop();
        else main.Toggle();
    }

    private void OnUpdate(IFramework framework)
    {
        try
        {
            if (!runner.Running) selection.DropStale();
            trade.Update();
            runner.Tick();
        }
        catch (Exception ex)
        {
            Services.Log.Error(ex, "Bulk Item Actions' update failed");
            runner.Stop("Something went wrong (see /xllog).");
        }
    }

    public void Dispose()
    {
        runner.Stop("The plugin was unloaded.");
        Services.Framework.Update -= OnUpdate;
        menuHook.Dispose();
        Services.PluginInterface.UiBuilder.Draw -= windows.Draw;
        Services.PluginInterface.UiBuilder.OpenMainUi -= OpenWindow;
        Services.PluginInterface.UiBuilder.OpenConfigUi -= OpenWindow;
        Services.Commands.RemoveHandler(Command);
        windows.RemoveAllWindows();
    }
}
