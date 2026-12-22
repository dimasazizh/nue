# NUE | 鵺
NUE (Native UI Enhancement) is Kenshi UI modification that seeks to improve quality of life but still maintaining the vanilla UI vibes. Less interface. More Kenshi. Now with localizations! (German, French, Russian, Italian, Portuguese, Spanish, Chinese, Japanese, and Korean)

## NUE 2.0 native development version

Only files under `meitou/Unified/Native` are compiled. The package contains no skin or layout overrides. For a manual upgrade, move the previous NUE folder out of the mods directory before extracting the ZIP. The PowerShell deploy command moves the old GUI folder and inventory layout to `NUE-backups` beside the mods directory.

The fullscreen overview starts with **Inventory**, **Skills**, and **Map**. The stats shortcut opens **Skills** with the selected character's attributes, skills, and training details. Money, hover details and character information occupy the left column. Use the controls inside the preview to change stance and scenery, drag to rotate and scroll to zoom. **Limbs** shows prosthetic drop targets over the avatar. **Inspector** shows armour estimates. Search highlights matching items in storage and on the character. Scroll over the backpack to reach additional rows or drag the lower scrollbar to reach extra columns. The inventory uses the game's cell dimensions.

NUE targets **MeitouClient 0.34.0 and newer**, including 0.35.0. Builds use 0.34.0 as the reference version. Later clients can load the mod as long as their APIs and UI hooks remain compatible. The [latest published package](https://github.com/dimasazizh/nue/releases/latest) may target an earlier client.

Under **Settings → Mods → NUE**, turn on **Use native windows for world trade, barter and looting** to use Meitou's windows when interacting with NPCs, animals and containers. This defaults to off. **I** and the HUD inventory button still open Overview, including its squad Barter tab.

**Extra inventory slots** defaults to on. To disable Extra Hat, Eyes, Neck, Hands and Extra Belt, unequip those items first, change the setting and restart Meitou. The remaining equipment uses five rows on each side of the avatar, with the backpack at the top right.

In the Meitou HUD editor, use **Inspector** to choose Native, Tabbed or Detached. Tabbed starts on Health and remembers your last choice. Optional damage alerts temporarily show Health for five seconds. The **Item colour** button opens Meitou�s picker. Choose Native to clear the override.

In the HUD editor, select **Command** and click **Layout** to cycle through Native, Integrated, Horizontal, Compact and Detached. Integrated, Horizontal and Compact put Squad and Jobs in the same space. Horizontal and Compact move navigation into a row above the orders. Switch to Native or Detached to edit the standalone squad dock. The Orders control changes button arrangements. NUE icons and active, inactive and hover colours are independent options. Use Save to keep changes or Cancel to revert the editor session.

In the world map, toggle Biomes and Political independently. Selecting both shows biome fills with faction borders and joint labels. Ownership is estimated from the most common non-player town faction in each region. Default clears both overlays.

NUE stores `ui.json` and `item-locks.json` in your Windows **Documents\Kenshi\NUE** folder. On first use, NUE copies existing preferences from `%LOCALAPPDATA%\NUE\ui.json` if the new file is absent. Meitou stores dock positions and scales in its HUD layout.

**Ctrl + right-click** toggles a padlock on a squad member's item. Arrange can move locked items in either grid. **Transfer All** skips them. **Shift + Alt + right-click** opens the quantity picker for a stack.

Locks are separate from game saves. Saves sharing a world seed share a lock list, including earlier saves and Save As copies. NUE uses a character's existing lasting ID when available, otherwise their record and name, with the character slot to distinguish duplicates. Identical copies of an item can be ambiguous after rearrangement. Back up the two JSON files when moving to another computer.

![Descriptive alt text](images/c.jpg)
![Descriptive alt text](images/a(5).jpeg)

## Build with PowerShell

Use the .NET 11 SDK. From the repository root, run one of these commands.

```powershell
.\build.ps1                         # Local Release folder
.\build.ps1 -Zip                    # Also create the installable ZIP
.\build.ps1 -Version 2.0.1 -Zip     # Override the package version for this run
.\build.ps1 -Zip -Deploy            # Also update the installed mod
```

The default version comes from `meitou/Unified/meitou.json`. Output goes to `bin/Release/<version>/NUE (Native UI Enhancement)`. Rebuilding replaces that generated folder. ZIPs go to `# beta dlls build/NUE-Unified-<version>.zip`.

PowerShell and GitHub Actions read the target MeitouClient version from `meitou/Unified/client-version.txt`. PowerShell looks under `C:\Portable\MeitouKenshi\versions` and falls back to the newest installed stable version that meets the manifest minimum. Override with `-MeitouDir` or `MEITOU_DIR`. Close the game before using `-Deploy`. It copies the mod into `C:\Portable\Kenshi\mods` or the folder passed to `-ModsDir`, replacing matching files.

Run this from the NUE repository root to bypass the execution policy for this command only.
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Zip -Deploy  
Alternatively, enable scripts for your current PowerShell session:  
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass  
Then run normally:  
.\build.ps1 -Zip -Deploy  


## Build with GitHub Actions

Once the workflow is on the default branch, open **Actions → Build NUE mod → Run workflow**. Select the source branch and optionally enter a mod version, such as `2.0.0`. A blank version uses `meitou/Unified/meitou.json`.

The workflow verifies and builds against the oldest supported MeitouClient version, then creates `# beta dlls build/NUE-Unified-<version>.zip` on the runner. Download the installable ZIP from the run's **Artifacts** section. The build uses the repository's standard GitHub Actions access and requires no additional secrets.

In **Settings → Mods → NUE**, switch individual features on or off, then restart MeitouClient.

## Legacy NUE features (not included in the native version)

In the unified inventory, personal storage uses the vanilla 8×10 grid. Two 2×4 arm slots and two 2×5 leg slots appear beside it. An equipped bag opens by default, with its toggle below the bag. The shared search field above the equipment matches item names and types across equipment, pockets, prosthetics, and the open bag. Use × to clear it. The avatar viewport is 80% of its previous width and height. Equipped weapon icons point up and right. Hover tooltips follow your cursor and have their own mod setting.

Squad trade uses two side-by-side inspection panels for human characters. The companion panel swaps the avatar and bag columns and keeps the equipment and pockets in the usual order. Vendor trade centers both panels together at the same height and sizes the vendor panel's width to its stock grid. The vendor search field sits beside the money display. Animal trade uses the partner panel for the animal inventory and bag.

Item comparison shows the hovered item on the left and the equipped item on the right. Arrows indicate higher and lower values for matching, uncolored numeric stats. Higher values are green and lower values are red. Weight uses green for the lighter item and red for the heavier item.

NUE includes **Item Markers compatibility** under **Settings → Mods → NUE → Mod Compatibility**. With Item Markers enabled, it fits grade frames and badges to NUE's equipment slots. Disable the old standalone compatibility add-on when using a build with the integrated option.

The **Character Inspector** uses the backpack area while the bag is closed. Use **SHOW CHAR INSPECTOR** or **HIDE CHAR INSPECTOR** below that area to switch views. Select a body part on the figure or list to see its protection and covering gear. The estimates below the figure account for overlapping armour layers. **Character inspector** has its own toggle under **Core Features**.

## Themes

In **Settings → Mods → NUE → Appearance**, choose a theme and restart MeitouClient. **Skimsands** supplies the default graphics.

To add a theme, create a folder alongside `Skimsands` directly under `gui/gfx`. The folder name appears in the dropdown after restarting MeitouClient. Put replacement PNGs in that folder using the same filenames, dimensions, and sprite positions as the Skimsands images. Any omitted images use Skimsands.

## Language

Select a language in the Meitou launcher, then relaunch the game. NUE follows the game language and includes translations for Brazilian Portuguese, French, German, Italian, Japanese, Korean, Russian, Simplified Chinese, and Spanish. Other selections use the game's translations where available and English for remaining NUE text.

When upgrading from an older NUE release, replace the entire installed NUE folder or remove `locale/en_US/LC_MESSAGES/main.mo` from it after updating. That old file forces the game to use its English catalog even when the launcher selects another language.

## Character tabs and building information for MeitouClient

With the NUE layout enabled, the lower-left character panel opens on Health. Click the vertical Stats tab to see combat attributes, XP rates, KO point, run speed and hunger rate. The character name, condition and current activity sit immediately above either view.

Selecting a building shows a compact bottom-left panel. It grows with the visible actions and condition meters. Buildings with extended stats have an expand button.

![Descriptive alt text](images/a(1).jpeg)

## Inventory inspection for MeitouClient

Opening a human character’s standalone inventory shows a separately rendered, equipped 3D avatar on the left. The gameplay camera stays in place. Nine equal equipment tiles form a 3×3 block in the middle, above a 10×8 personal inventory in the legacy standalone build. Arrange sits beside the inventory heading. Weight, disguise, and ownership appear above the open backpack in the right column.

Open the badge on Primary or Secondary to access the individual weapons in that section. Equipped weapon thumbnails turn 45° clockwise. Stored items keep their usual footprints. When loading an older save, items that fit keep their positions where possible. If an oversized modded inventory cannot fit safely, it keeps its extra space.

The Eyes, Hands, and Neck sockets are hidden. Their registrations remain available to item mods. Item mods should use FCS slot 4 for eyes, 10 for hands, and 11 for neck.

Drag the preview to rotate it and scroll over it to zoom. Use the pose menu to select idle, attack stance, sitting, or lying. The selector opposite the pose menu switches between Desert, Swamp, and Black. The preview camera frames the posed body from near shoulder height.

## HUD compass for MeitouClient

The top-center compass follows the camera and shows eight directions. Nearby discovered locations and player outposts appear as map icons. When icons overlap, the closest location takes priority.

## Search and gear comparison for MeitouClient

Type in the crafting or research list to filter recipes or topics in the current category. Inventory and trade searches dim items whose names do not match, keeping their grid positions visible. Hover over gear to see its differing shared stats alongside the equipped item's values, with the hovered value first.

![Descriptive alt text](images/a(3).jpeg)
![Descriptive alt text](images/a(7).jpeg)

## Hover Stats for MeitouClient

Point at a character in the world to preview their information in the HUD. Move the pointer away to return to the selected building or the selected or inspected character. In the Skills window, hover a built-in skill or attribute to see its racial XP multiplier beside the description heading.

Hold right-click on an NPC and release over **Inspect** to open their Skills window. Use **Settings → Mods → Show character hover outline** to hide or allow the normal hover outline. Showing it also requires the game’s **Hover outline** setting.

## Search Bars for Research and Item Crafting

Added a search bar for item crafting and research. Item crafting also show icons for hovered items.

![Descriptive alt text](images/b.jpg)

## Build Mode

Adds reworked build mode.

![Descriptive alt text](images/d.jpeg)

## Compatibility
NUE must be put below these in the mod order:
1. [Item Markers](https://steamcommunity.com/sharedfiles/filedetails/?id=3834849740). The equipment icon border will follow modified equipment slot sizes.  
2. [Brutality](https://steamcommunity.com/sharedfiles/filedetails/?id=3838915159). Brutality skill is given unique icon and repositioned better.

## Planned UI improvements

See the [UI improvements checklist](TODO.md) for progress on changes to search, inventory and equipment, squad portraits, maps, and character stats. The checklist also tracks an on/off setting for each improvement.

## Etymology & Philosophy
In Japanese folklore, the Nue is traditionally depicted as a creature with the head of a monkey, the body of a tanuki, the limbs of a tiger, and a snake for a tail. The chimeric nature of the creature is also a fitting metaphor for this GUI mod, as it combines native Kenshi MyGUI and MeitouClient's own GUI codes.

## Contributors
Dimsky - Author, main contributor

With special thanks to:  
Shutori - Character Inspector (https://github.com/shutori/Shutori_Re_Kenshi_Source)  
PZA -  Service Record for Meitou (https://github.com/Meitou-Modding-Ecosystem/PZAMeitouServiceRecord/) for letting me borrow his spider chart code.
