# Bulk Item Actions

A Dalamud plugin for Final Fantasy XIV. You select many items in your bags and armoury chest, then run one item-menu action on all of them, one item at a time.

- **Actions:** Desynthesize, Discard, Extract Materia, Aetherial Reduction, or any entry of the item menu by its name.
- **Selecting:** tick items in the plugin's list, which is grouped by item type and has a search box, an All / Bags / Armoury switch, an item level range and an "only what the action works on" filter. Or right-click an item in the game and choose **Add to Bulk Selection**.
- **Sorting:** sort your bags or armoury chest by item type, item level and more, with the game's own `/itemsort`.
- **Safety:** gear-set items are skipped by default, and Discard asks once more before it starts. A run stops if you enter combat, change zones or log out, or if three items in a row fail.

Open it with `/bulkitems`. Stop a run with `/bulkitems stop` or with the Stop button.

How it works: for each item, the plugin opens the item menu from your bag or armoury window, picks the entry and answers the dialog that follows (Discard skips the menu and asks the game's own "Discard?" box directly). The windows and their click values are listed in `BulkItemActions/GameUi.cs` (`Windows`).

License: AGPL-3.0.
