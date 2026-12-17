# NUE UI improvements

Core unique features:
1. [x] Add a search bar to crafting stations.
2. [x] Add a search bar to research stations.
3. [x] Compare an inventory item with the gear currently equipped in its slot.
   - [x] Make it so the text is green if the gear in inventory has better stat, and red if worse.
5. [x] Add a search bar to inventory and trade windows.
6. [x] Switch between health and stats with vertical HUD tabs in MeitouClient.
7. [x] Rework the equipment slots in the inventory to move away from the rigid grid.
8. [ ] ~~Add equipment slots for eyes, hands, and neck~~. (Scrap for now. Need to test with other mods).
9. [x] Show racial XP multipliers. Reference the Racial XP Multipliers - RaceMetrics mod.
10. [x] Update the stats panels when hovering over a character.
11. [x] Add an on/off toggle in the mod options for each improvement.
12. [ ] Add customizable inventory sorting with **Sort By Type**, **Sort By Item**, and **Sort All** modes.
13. [x] Add an **Examine** option to the NPC right-click menu that opens the NPC’s full skill details.
14. [x] Add a Skyrim-inspired HUD compass bar that shows cardinal directions and nearby points of interest.
15. [x] Rework the building stats panel into one compact panel anchored to the bottom left.
    - [x] Size each section to its visible rows. Group the building name, owner, type, and town at the top. Keep warnings, access controls, and condition meters visible when applicable.
    - [x] Show the expander only when there are extended stats. Allow room for construction materials, crops, wind and power, or ammo when the selected building supplies those rows.
    - [x] Preserve the anchor MeitouClient uses to place storage windows.
16. [x] Restore the separate inventory avatar preview with compact equipment, personal storage below the slots, and details above the backpack. Preserve the gameplay camera.
    - Trade-window design is deferred.
17. [ ] Add a bestiary panel that shows complete stats and skills for NPCs and beasts.
18. [x] Rework the trade/barter panel window with vendors.
19. [x] Rework the trade/barter panel window with squad members and....
    - [x] ....**ANIMALS** (their biggiest backpack, the garru backpack is 20x200 (400 grid), see if we can implement a scroll bar.
20. [x] Show two 2×4 arm and two 2×5 leg slots beside the vanilla 8×10 personal inventory.
21. [x] Resize the avatar viewport to 80% to make room for planned armor coverage stats.
22. [x] Comment the lines of code of not yet implemented neck, eye, and hand socket.
23. [ ] Make the mod options more varied. Each element must be toggleable. Add a descriptive notes each one. Tell only once all changes requires restart.
24. [ ] Add an "INSPECT" item in right click menu to show item stats in a pop-up window.
25. [ ] Add a button in build menu that shows the OG building list. Add mouse wheel control to scroll build categories and submenus. Also expand the building submenus to show more items.
26. [ ] Tooltips a little annoying. Add button to hide tooltips in main HUD, and hold alt to do item compare.

Features from other mods to implement:
1. [ ] Add small, configurable status markers to squad portraits so critical downed and injury states are visible at a glance. Reference the Vital Read mod.
2. [ ] Add custom map markers.
3. [ ] Improve the map widget with a 3D height map. Reference the TimeLight mod in the MeitouClient Discord.
4. [ ] Show a local map when zoomed in far enough. Reference the Quest Log and Town Map mod in the MeitouClient Discord.
5. [ ] Add a consolidated armor information view. Reference the Character Inspector mod.
6. [x] Add a patch for item markers. Or make our own.
7. [x] Open hover tooltips beside the cursor and follow it as it moves.


Check how overview and trade screen method to show full screen. It seems they are different cause there are some gaps on the corners of overview screens