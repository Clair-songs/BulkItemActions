# Bulk Item Actions

A Dalamud plugin for Final Fantasy XIV. You select many items in your bags and armoury chest (or an open retainer or saddlebag), then run one item-menu action on all of them, one item at a time.

> **Testing release.** Bulk Item Actions is new and hasn't been tried much in game yet. Start with a few items at a time, and keep anything you care about out of a Discard run. Use it at your own risk.

## Install

1. In the game, open `/xlsettings` → **Experimental**.
2. Under **Custom Plugin Repositories**, paste this address, press **+**, then **Save and Close**:

   `https://raw.githubusercontent.com/Clair-songs/BulkItemActions/main/pluginmaster.json`

3. Open `/xlplugins`, search for **Bulk Item Actions** and press **Install**. Updates arrive there too.

## What it does

- **Actions:** Desynthesize, Discard, Extract Materia, Aetherial Reduction, or any entry of the item menu by its name.
- **Moves:** Entrust to Retainer and Retrieve from Retainer while you're talking to a retainer; Add to Saddlebag and Remove from Saddlebag while your saddlebag is open. A move only starts if it can finish: every item has to be in the right place, a unique item can't go where there's already one, and there must be a free slot for each item.
- **Trade:** open a trade with a player, then put your ticked items in it, five at a time (the most a trade holds). You check the trade and confirm it yourself in the game: the plugin never confirms a trade, sends a trade request or adds gil. Traded items leave your selection, and if the trade is canceled they stay ticked.
- **Selecting:** tick items in the plugin's list (click anywhere on an item's row), which is grouped by item type and has a search box, a **Categories** list to show only the item types you tick, an item level range and an "only what the action works on" filter. Or right-click an item in the game and choose **Add to Bulk Selection**.
- **Item card:** hover an item's icon or name to see its type and item level, the level and jobs to wear it, its stats, melded materia, description, what you can do with it, where it is and its vendor price.
- **Places:** Bags, Armoury, and an open retainer or saddlebag each switch on and off separately. Ctrl+click one to show only that place, or Shift+click Bags, Armoury or Saddlebag to open or close that game window.
- **Sorting:** sort your bags or armoury chest by item type, item level and more, with the game's own `/itemsort`.
- **Safety:** gear-set items are skipped by default, and Discard asks once more before it starts. A run stops if you enter combat, change zones or log out, if three items in a row fail, or, for a move, if the retainer or saddlebag window closes. Every other action stops if a trade opens, so it can't answer the trade's questions for you.

Open it with `/bulkitems`. Stop a run with `/bulkitems stop` or with the Stop button.

How it works: for each item, the plugin opens the item menu from the window it's in (bags, armoury chest, retainer or saddlebag), picks the entry and answers the dialog that follows (Discard skips the menu and asks the game's own "Discard?" box directly, and Trade offers the item the way a right-click does while the trade window is open). The windows and their click values are listed in `BulkItemActions/GameUi.cs` (`Windows`).

License: AGPL-3.0.
