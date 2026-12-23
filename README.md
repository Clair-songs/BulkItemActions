# Bulk Item Actions

A Dalamud plugin for Final Fantasy XIV. You select many items in your bags and armoury chest (or an open retainer or saddlebag), then run one item-menu action on all of them, one item at a time.

> **Testing release.** Bulk Item Actions is new and hasn't been tried much in game yet. Start with a few items at a time, and keep anything you care about out of a Discard or Trade run. Use it at your own risk.

## Install

1. In the game, open `/xlsettings` → **Experimental**.
2. Under **Custom Plugin Repositories**, paste this address, press **+**, then **Save and Close**:

   `https://raw.githubusercontent.com/Clair-songs/BulkItemActions/main/pluginmaster.json`

3. Open `/xlplugins`, search for **Bulk Item Actions** and press **Install**. Updates arrive there too.

## What it does

- **Actions:** Desynthesize, Discard, Extract Materia and Aetherial Reduction.
- **Moves:** Place in Armoury Chest moves gear from your bags to the armoury chest. Return to Inventory moves items to your bags from the armoury chest and, while they're open, from your saddlebag or a retainer. Entrust to Retainer and Retrieve from Retainer work while you're talking to a retainer, and Add to Saddlebag and Remove from Saddlebag while your saddlebag is open. A move only starts if it can finish: every item has to be in the right place, a unique item can't go where there's already one, and there must be a free slot for each item (in the armoury chest, in the section for that kind of gear).
- **Trade:** open a trade with a player, tick your items and press Trade. The plugin asks you once, then puts in up to five items (the most a trade holds), locks in and confirms. You can add gil too, with or without items. A trade holds at most 1,000,000 gil, so larger amounts are split across several trades. If anything is left, the plugin sends the same player a new trade request, until everything is traded. It accepts whatever the other player offers, even nothing. It stops if a trade is canceled, a request isn't accepted, or your side of the trade is changed. Items that weren't traded stay ticked, and any gil that wasn't traded stays in the gil field. Gear with any spiritbond or a glamour can't be traded, so it can't be ticked.
- **Selecting:** tick items in the plugin's list (click anywhere on an item's row), which is grouped by item type (weapons and tools under **Main hand** and **Off-hand**) and has a search box (type a job's short name, like `DRK`, to show only its weapons and tools), a **Categories** list to show only the item types you tick, an item level range and an "only what the action works on" filter. Or right-click an item in the game and choose **Add to Bulk Selection**.
- **Item card:** hover an item's icon or name to see its type and item level, the level and jobs needed to wear it, its stats, melded materia, description, what you can do with it, where it is and its vendor price.
- **Places:** Bags, Armoury, and an open retainer or saddlebag each switch on and off separately. Ctrl+click one to show only that place, or Shift+click Bags, Armoury or Saddlebag to open or close that game window.
- **Sorting:** sort your bags or armoury chest by item type, item level and more, with the game's own `/itemsort`.
- **Safety:** gear-set items are skipped by default when you desynthesize, discard, reduce, trade or return items to your bags, and Discard and Trade ask once more before they start. A run stops if you enter combat, change zones or log out, if three items in a row fail, or if you close the retainer or saddlebag window during a move that uses it. Every action except Trade stops if a trade opens, so it can't accept one by mistake.

Open it with `/bulkitems`. Stop a run with `/bulkitems stop` or with the Stop button.

How it works: for each item, the plugin opens the item menu from the window it's in (bags, armoury chest, retainer or saddlebag), picks the entry and answers the dialog that follows, if there is one (Discard skips the menu and asks the game's own "Discard?" box directly, and Trade puts the item straight into the trade window). The windows and their click values are listed in `BulkItemActions/GameUi.cs` (`Windows`).

License: AGPL-3.0.
