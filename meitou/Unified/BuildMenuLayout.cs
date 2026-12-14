using System.Collections;
using System.Globalization;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.Host;
using Meitou.Game.Host.Input;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;
using Nue.SearchCompare;

namespace Nue.Unified;

internal static class BuildMenuLayout
{
    private const string Prefix = "nue-build:";
    private const string ButtonSkin = "Kenshi_Button1Skin";
    private const string PanelSkin = "Kenshi_FloatingPanelSkin";
    private const string Font = "Kenshi_StandardFont_Medium";
    private const int BuildingNameScope = 2;
    private const float PlacementButtonSize = 44;
    private static readonly Vector4 SelectedForeground = new(48 / 255f, 40 / 255f, 36 / 255f, 1);
    private static readonly Vector4 Gold = new(.91f, .74f, .45f, 1);
    private static readonly Dictionary<string, string> Plain = [];
    private static readonly Dictionary<string, string> Left = new() { ["FontName"] = Font, ["TextAlign"] = "Left VCenter" };
    private static readonly Dictionary<string, string> Center = new() { ["FontName"] = Font, ["TextAlign"] = "Center" };
    private static readonly ConditionalWeakTable<object, MenuState> Menus = new();
    private static readonly HashSet<string> MainHud = new(StringComparer.Ordinal)
    {
        "InformationPanel", "ExtendingPanel", "NamePanel", "BountyPanel", "StatusPanel", "ExtendedStatsPanel",
        "StatsPanel", "MedicalPanel", "MedicalPanel_Back", "MedicalPanel_Front", "MedicalPanelDragAndMove",
        "SquadPanel", "SquadPanelDragAndMove", "TimeMoneyPanel", "TimeMoneyPanelDragAndMove",
        "OrdersPanel", "OrdersPanelDragAndMove", "FloorPanel", "FloorPanelDragAndMove",
        "NUE_TravelSpeedPanel", "ShortcutsPanel", "ShortcutsPanelHideEdge", "SpeedButtonsPanel", "BuildPanel"
    };
    private static FieldInfo owner = null!, services = null!, member = null!, painter = null!, mouse = null!,
        screenWidth = null!, screenHeight = null!, cacheKey = null!, active = null!, discarded = null!, ghost = null!;
    private static FieldInfo? search;
    private static FieldInfo? buildQueue;
    private static PropertyInfo? queuedBuilding;
    private static MethodInfo playerBuild = null!, uiScale = null!, categories = null!, currentCategory = null!,
        shownCategory = null!, currentBuilding = null!, unlocked = null!,
        buildingImage = null!, nativeAction = null!, setBuildMode = null!;
    private static MethodInfo? shownGroups, shownGroup, shownMember, searchFilter, searchQuery, searchScope,
        categoryHit, memberHits, matches, clearSearch, searchFocused;
    private static PropertyInfo buildSession = null!;
    private static FieldInfo ghostYaw = null!, ghostLift = null!, ghostTilt = null!, ghostMargins = null!;
    private static MethodInfo containsUi = null!, liftUp = null!, liftDown = null!;
    private static string commandTexture = "";

    private sealed class MenuState
    {
        public bool Open, ShowCommands, Expanded;
        public int CategoryPage, BuildingPage, CategoryPages, BuildingPages;
        public UiRect CategoriesBounds, BuildingsBounds;
        public string? RevealCategory;
        public long RevealStarted;
        public int FirstVisibleBuilding, VisibleBuildings;
        public string? Category;
        public object? Filter;
        public string[] Tabs = [];
        public Row[] Rows = [];
        public TooltipText? Tooltip;
    }

    private readonly record struct Row(int Group, BuildingBuildData Building);
    private sealed record TooltipText(BuildingBuildData Building, float Scale, float Width,
        IReadOnlyList<string> Description, IReadOnlyList<(string Text, bool Header)> Materials);

    internal static void Install(ModContext context)
    {
        BuildMenuIcons.Load(context.Folder);
        const string atlas = "nue_build_commands.png";
        commandTexture = UiPainter.IconTexture(UiThemes.Asset(atlas,
            Path.Combine(context.Folder, "gui", "gfx", "Skimsands", atlas)));
        var game = typeof(IMod).Assembly;
        var build = game.GetType("Meitou.Game.Building.BuildMode", true)!;
        owner = AccessTools.Field(build, "<player>P");
        var player = owner.FieldType;
        services = AccessTools.Field(build, "Services");
        member = AccessTools.Field(build, "BuildMember");
        search = AccessTools.Field(build, "Search");
        active = AccessTools.Field(build, "Active");
        discarded = AccessTools.Field(build, "BuildDiscarded");
        ghost = AccessTools.Field(build, "Ghost");
        buildQueue = AccessTools.Field(build, "BuildQueue");
        if (buildQueue?.FieldType.GetGenericArguments() is [var entry])
            queuedBuilding = AccessTools.Property(entry, "Building");
        if (search is not null)
        {
            clearSearch = AccessTools.Method(search.FieldType, "Clear");
            searchFocused = AccessTools.PropertyGetter(search.FieldType, "Focused");
            searchFilter = AccessTools.PropertyGetter(search.FieldType, "Filter");
            if (searchFilter is not null)
            {
                var filter = searchFilter.ReturnType;
                searchQuery = AccessTools.PropertyGetter(filter, "Query");
                searchScope = AccessTools.PropertyGetter(filter, "Scope");
                categoryHit = AccessTools.Method(filter, "CategoryHit");
                memberHits = AccessTools.Method(filter, "MemberHits");
                matches = AccessTools.Method(filter, "Matches");
            }
        }
        painter = AccessTools.Field(player, "UiPainter");
        mouse = AccessTools.Field(player, "Mouse");
        screenWidth = AccessTools.Field(player, "Width");
        screenHeight = AccessTools.Field(player, "Height");
        cacheKey = AccessTools.Field(player, "_uiBaseKey");
        uiScale = AccessTools.PropertyGetter(player, "UiScale");
        playerBuild = AccessTools.PropertyGetter(player, "Build");
        categories = AccessTools.Method(build, "BuildCategories");
        currentCategory = AccessTools.Method(build, "CurrentCategory");
        shownGroups = AccessTools.Method(build, "ShownGroups");
        unlocked = AccessTools.Method(build, "Unlocked");
        shownCategory = AccessTools.Method(build, "ShownCategory");
        shownGroup = AccessTools.Method(build, "ShownGroup");
        shownMember = AccessTools.Method(build, "ShownMember");
        currentBuilding = AccessTools.Method(build, "CurrentBuilding");
        buildingImage = AccessTools.Method(build, "BuildingImage");
        nativeAction = AccessTools.Method(build, "BuildAction", [typeof(MyGuiEvent)]);
        var prefix = typeof(BuildMenuLayout);
        context.Harmony.Patch(AccessTools.Method(build, "AddBuildContent"),
            postfix: new HarmonyMethod(prefix, nameof(Arrange)));
        context.Harmony.Patch(nativeAction, prefix: new HarmonyMethod(prefix, nameof(HandleAction)),
            postfix: new HarmonyMethod(prefix, nameof(AnimateBuildFloor)));
        if (AccessTools.Method(build, "SearchAction") is {} editSearch)
            context.Harmony.Patch(editSearch, postfix: new HarmonyMethod(prefix, nameof(RefreshSearch)));
        setBuildMode = AccessTools.Method(build, "SetBuildMode");
        context.Harmony.Patch(setBuildMode,
            prefix: new HarmonyMethod(prefix, nameof(ReadBuildMode)),
            postfix: new HarmonyMethod(prefix, nameof(OnBuildModeChanged)));
        context.Harmony.Patch(AccessTools.Method(player, "UiKey"),
            prefix: new HarmonyMethod(prefix, nameof(HandleEscape)));
        context.Harmony.Patch(AccessTools.Method(player, "UiScroll"),
            prefix: new HarmonyMethod(prefix, nameof(ScrollMenus)),
            postfix: new HarmonyMethod(prefix, nameof(ScrollPlacement)));
        buildSession = AccessTools.Property(player, "Session");
        containsUi = AccessTools.Method(player, "ContainsUi", [typeof(Vector2)]);
        ghostYaw = AccessTools.Field(build, "_ghostYaw");
        ghostLift = AccessTools.Field(build, "_ghostLift");
        ghostTilt = AccessTools.Field(build, "_ghostTilt");
        ghostMargins = AccessTools.Field(build, "_ghostMargins");
        liftUp = AccessTools.PropertyGetter(ghostMargins.FieldType, "Up");
        liftDown = AccessTools.PropertyGetter(ghostMargins.FieldType, "Down");
        context.Harmony.Patch(AccessTools.Method(build, "BuildCommandsText"),
            postfix: new HarmonyMethod(prefix, nameof(ShowPlacementShortcuts)));
        context.Harmony.Patch(AccessTools.Method(player, "ArrangeHud"),
            postfix: new HarmonyMethod(prefix, nameof(MoveMainHud)));
        context.Harmony.Patch(AccessTools.Method(player, "AddFrameControls"),
            postfix: new HarmonyMethod(prefix, nameof(DrawFrame)));
    }

    private static void ScrollPlacement(object __instance, Vector2 p, float steps, ref bool __result)
    {
        if (__result || steps == 0 || !float.IsFinite(steps) ||
            playerBuild.Invoke(__instance, null) is not {} build || active.GetValue(build) is not true ||
            ghost.GetValue(build) is null || buildSession.GetValue(__instance) is not WorldSession session) return;

        var input = session.Input;
        bool Held(Key left, Key right) => input.IsHeld(Binding.Of(left)) || input.IsHeld(Binding.Of(right));
        bool shift = Held(Key.LeftShift, Key.RightShift);
        bool alt = Held(Key.LeftAlt, Key.RightAlt);
        bool ctrl = Held(Key.LeftControl, Key.RightControl);
        if ((shift ? 1 : 0) + (alt ? 1 : 0) + (ctrl ? 1 : 0) != 1 ||
            containsUi.Invoke(__instance, [p]) is true) return;

        if (shift)
            ghostYaw.SetValue(build, (float)ghostYaw.GetValue(build)! + steps * (5 * MathF.PI / 180));
        else if (alt)
        {
            var margins = ghostMargins.GetValue(build);
            float limit = (float)(steps > 0 ? liftUp : liftDown).Invoke(margins, null)!;
            float delta = MathF.CopySign(Math.Min(Math.Abs(steps) * 6, Math.Max(0, limit)), steps);
            ghostLift.SetValue(build, Math.Clamp((float)ghostLift.GetValue(build)! + delta, -1000, 1000));
        }
        else
            ghostTilt.SetValue(build, Math.Clamp((float)ghostTilt.GetValue(build)! + steps * .1f, 0, 1));
        __result = true;
    }

    private static void ShowPlacementShortcuts(ref string __result)
    {
        const string valueColour = "#afa68b ";
        var rows = __result.Split('\n');
        if (rows.Length < 5) return;

        ReplaceShortcut(2, "Shift + Mouse Wheel");
        ReplaceShortcut(3, "Alt + Mouse Wheel");
        ReplaceShortcut(4, "Ctrl + Mouse Wheel");
        __result = string.Join('\n', rows);

        void ReplaceShortcut(int index, string shortcut)
        {
            int value = rows[index].IndexOf(valueColour, StringComparison.Ordinal);
            if (value >= 0) rows[index] = rows[index][..(value + valueColour.Length)] + NueText.Get(shortcut);
        }
    }

    private static bool ScrollMenus(object __instance, Vector2 p, float steps, ref bool __result)
    {
        if (steps == 0 || playerBuild.Invoke(__instance, null) is not {} build ||
            active.GetValue(build) is not true || !Menus.TryGetValue(build, out var state)) return true;
        int step = steps > 0 ? -1 : 1;
        if (state.BuildingPages > 0 && state.BuildingsBounds.Contains(p.X, p.Y))
            state.BuildingPage = Math.Clamp(state.BuildingPage + step, 0, state.BuildingPages - 1);
        else if (state.CategoryPages > 0 && state.CategoriesBounds.Contains(p.X, p.Y))
            state.CategoryPage = Math.Clamp(state.CategoryPage + step, 0, state.CategoryPages - 1);
        else return true;
        RefreshLayout(build);
        __result = true;
        return false;
    }

    private static bool HandleEscape(object __instance, Key key, ref bool __result)
    {
        if (key != Key.Escape || playerBuild.Invoke(__instance, null) is not {} build ||
            active.GetValue(build) is not true) return true;

        var state = Menus.GetOrCreateValue(build);
        var bar = search?.GetValue(build);
        var filter = SearchFilter(build);
        bool searching = bar is not null && (searchFocused?.Invoke(bar, null) is true ||
            filter is not null && searchQuery?.Invoke(filter, null) is string query && query.Length > 0);
        if (state.Open || searching)
        {
            if (searching) clearSearch?.Invoke(bar, null);
            state.Filter = SearchFilter(build);
            state.Open = false;
            state.RevealCategory = null;
            state.Expanded = false;
            state.BuildingPage = 0;
            ClearSelection(build);
        }
        else if (currentBuilding.Invoke(build, null) is not null) ClearSelection(build);
        else setBuildMode.Invoke(build, [false]);

        RefreshLayout(build);
        __result = true;
        return false;
    }

    private static void MoveMainHud(object __instance, List<UiControl> __result)
    {
        if (playerBuild.Invoke(__instance, null) is not {} build || active.GetValue(build) is not true) return;
        float width = (int)screenWidth.GetValue(__instance)!;
        float height = (int)screenHeight.GetValue(__instance)!;
        for (int i = 0; i < __result.Count; i++)
        {
            var control = __result[i];
            var bounds = control.Bounds;
            bool corner = bounds.Y >= height * .64f &&
                (bounds.X + bounds.Width <= width * .26f || bounds.X >= width * .74f);
            if (!corner && !MainHud.Contains(control.Name)) continue;
            var offscreen = new UiRect(bounds.X, height + bounds.Y, bounds.Width, bounds.Height);
            __result[i] = control with { Bounds = offscreen, Clip = offscreen, Pickable = false };
        }
    }

    private static void ReadBuildMode(object __instance, out bool __state) =>
        __state = active.GetValue(__instance) is true;

    private static void OnBuildModeChanged(object __instance, bool __state)
    {
        if (active.GetValue(__instance) is false) Menus.Remove(__instance);
        else if (!__state) ClearSelection(__instance);
        if (__state != (active.GetValue(__instance) is true)) RefreshLayout(__instance);
    }

    private static void ClearSelection(object build)
    {
        // CurrentGroup treats the native discarded flag as having no active placement.
        discarded.SetValue(build, true);
        member.SetValue(build, null);
        ghost.SetValue(build, null);
    }

    private static bool HandleAction(object __instance, MyGuiEvent e, out int? __state)
    {
        __state = (e.Widget is "FloorArrowUp" or "FloorArrowDown") && owner.GetValue(__instance) is {} player
            ? FloorControl.ReadFloor(player) : null;
        if (!e.Action.StartsWith(Prefix, StringComparison.Ordinal)) return true;
        if (!Menus.TryGetValue(__instance, out var state)) return false;
        string action = e.Action[Prefix.Length..];
        if (action == "categories-prev") state.CategoryPage--;
        else if (action == "categories-next") state.CategoryPage++;
        else if (action == "buildings-prev") state.BuildingPage--;
        else if (action == "buildings-next") state.BuildingPage++;
        else if (action == "expand")
        {
            state.Expanded = !state.Expanded;
            state.Open = true;
            state.BuildingPage = 0;
            if (state.Category is null && state.Tabs.FirstOrDefault() is {} firstCategory)
                nativeAction.Invoke(__instance, [e with { Widget = "CategoriesList", Action = "select", Text = firstCategory }]);
        }
        else if (action == "commands") state.ShowCommands = !state.ShowCommands;
        else if (TryIndex(action, "category:", state.Tabs.Length, out int categoryIndex))
        {
            string selected = state.Tabs[categoryIndex];
            state.Open = state.Expanded || !state.Open || state.Category != selected;
            if (state.Category != selected)
            {
                state.Category = selected;
                state.BuildingPage = 0;
                nativeAction.Invoke(__instance, [e with { Widget = "CategoriesList", Action = "select", Text = selected }]);
            }
            if (state.Open) ClearSelection(__instance);
        }
        else if (TryIndex(action, "building:", state.Rows.Length, out int rowIndex))
        {
            var row = state.Rows[rowIndex];
            nativeAction.Invoke(__instance, [e with { Widget = "BuildingsList", Action = "select", Value = row.Group }]);
            member.SetValue(__instance, row.Building);
            state.Open = false;
        }
        if (!state.Open) state.RevealCategory = null;
        RefreshLayout(__instance);
        return false;
    }

    private static void AnimateBuildFloor(object __instance, MyGuiEvent e, int? __state)
    {
        if (__state is not null && owner.GetValue(__instance) is {} player)
            FloorControl.Animate(player, e.Widget == "FloorArrowUp" ? 1 : -1, __state);
    }

    private static object? SearchFilter(object build) =>
        search?.GetValue(build) is {} bar ? searchFilter?.Invoke(bar, null) : null;

    private static void RefreshSearch(object __instance)
    {
        if (Menus.TryGetValue(__instance, out var state) && !Equals(state.Filter, SearchFilter(__instance)))
            ClearSelection(__instance);
        RefreshLayout(__instance);
    }

    private static void RefreshLayout(object __instance) => cacheKey.SetValue(owner.GetValue(__instance), null);

    private static bool TryIndex(string key, string prefix, int count, out int index)
    {
        index = -1;
        return key.StartsWith(prefix, StringComparison.Ordinal) &&
            int.TryParse(key.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out index) &&
            (uint)index < (uint)count;
    }

    private static void Arrange(object __instance, List<UiControl> controls)
    {
        if (controls.Find(c => c.Name == "MainPanel") is not {} original ||
            categories.Invoke(__instance, null) is not IReadOnlyList<string> tabs ||
            owner.GetValue(__instance) is not {} player)
            return;

        var state = Menus.GetOrCreateValue(__instance);
        var filter = SearchFilter(__instance);
        string query = filter is null ? "" : searchQuery?.Invoke(filter, null) as string ?? "";
        bool filterChanged = !Equals(state.Filter, filter);
        if (filterChanged)
        {
            state.Filter = filter;
            state.BuildingPage = 0;
            if (!string.IsNullOrWhiteSpace(query)) state.Open = true;
        }
        state.Tabs = tabs.ToArray();
        string? active = currentCategory.Invoke(__instance, null) as string;
        if (state.Category != active)
        {
            state.Category = active;
            state.BuildingPage = 0;
        }

        var panel = original.Bounds;
        float scale = Scale(player);
        float pad = 5 * scale;
        float viewportWidth = (int)screenWidth.GetValue(player)!;
        float bottom = (int)screenHeight.GetValue(player)! - pad;
        var searchControls = controls.Where(c => c.Name.StartsWith("build-search-", StringComparison.Ordinal)).ToArray();
        var searchPanel = searchControls.FirstOrDefault(c => c.Name == "build-search-panel");
        float searchHeight = searchPanel?.Bounds.Height ?? 0;
        float searchLane = searchHeight > 0 ? searchHeight + pad : 0;

        controls.RemoveAll(c => c.Name.StartsWith("build-search-", StringComparison.Ordinal) || Inside(c.Bounds, panel));
        bool hasPlacement = controls.Exists(c => c.Name == "ButtonPanel");
        float tabHeight = hasPlacement ? Math.Max(42 * scale, PlacementHeight(scale, pad) - searchLane) : 58 * scale;
        float rightEdge = viewportWidth - pad;
        float menuRight = hasPlacement ? rightEdge - 4 * PlacementButtonSize * scale - 6 * pad : rightEdge;
        float floorWidth = controls.Exists(c => c.Skin == "Kenshi_FloorPanelSkin") ? 48 * scale : 0;
        float fullWidth = Math.Min(panel.Width, menuRight - pad);
        float browserWidth = fullWidth - floorWidth;
        if (browserWidth <= 0) return;
        float categoryX = Math.Clamp((viewportWidth - fullWidth) / 2, pad, Math.Max(pad, menuRight - fullWidth));
        float browserX = categoryX + floorWidth;
        var strip = new UiRect(browserX, bottom - tabHeight - searchLane,
            browserWidth, tabHeight);
        ArrangePlacement(controls, viewportWidth, bottom, scale, state, categoryX + fullWidth + pad);
        var categoryPanel = new UiRect(categoryX, strip.Y, fullWidth, bottom - strip.Y);
        Panel(controls, "categories", categoryPanel, skin: "NUE_BuildCategoryBackdrop");
        if (floorWidth > 0)
            MoveFloor(controls, new(categoryPanel.X + pad, categoryPanel.Y + pad, floorWidth - 2 * pad,
                bottom - categoryPanel.Y - 2 * pad));
        if (searchPanel is not null)
        {
            var source = searchPanel.Bounds;
            var target = new UiRect(browserX, bottom - searchHeight, browserWidth, searchHeight);
            var movedSearch = searchControls.Select(control => Move(control, source, target))
                .Select(control => control.Name switch
                {
                    "build-search-panel" => control with { Skin = "" },
                    "build-search-frame" => control with { Skin = "Kenshi_GenericTextBoxBorderlessSkin" },
                    _ => control
                }).ToArray();
            var frame = movedSearch.FirstOrDefault(c => c.Name == "build-search-frame");
            var clear = movedSearch.FirstOrDefault(c => c.Name == "build-search-clear");
            if (frame is not null && clear is not null)
            {
                var bounds = frame.Bounds with { Width = clear.Bounds.X + clear.Bounds.Width - frame.Bounds.X };
                var clip = bounds.Intersect(target);
                var button = SearchMod.FitSearchClear(clear, bounds, clip);
                var text = SearchMod.SearchTextBounds(bounds, button);
                foreach (var control in movedSearch)
                    controls.Add(control.Name switch
                    {
                        "build-search-frame" => frame with { Bounds = bounds, Clip = clip },
                        "build-search-clear" => button,
                        "build-search-box" or "build-search-hint" => control with
                            { Bounds = control.Bounds.Intersect(text), Clip = text.Intersect(clip) },
                        _ => control
                    });
            }
            else controls.AddRange(movedSearch);
        }
        int tabCapacity = Math.Max(1, (int)((strip.Width - 2 * pad) / (95 * scale)));
        bool paged = tabs.Count > tabCapacity;
        float arrow = paged ? 26 * scale : 0;
        if (paged) tabCapacity = Math.Max(1, (int)((strip.Width - 2 * (pad + arrow)) / (95 * scale)));
        int tabPages = Pages(tabs.Count, tabCapacity);
        state.CategoriesBounds = strip;
        state.CategoryPages = tabPages;
        state.CategoryPage = Math.Clamp(state.CategoryPage, 0, tabPages - 1);
        int selectedIndex = Array.IndexOf(state.Tabs, active);
        if (filterChanged && state.Open && !string.IsNullOrWhiteSpace(query) && selectedIndex >= 0 &&
            (selectedIndex < state.CategoryPage * tabCapacity || selectedIndex >= (state.CategoryPage + 1) * tabCapacity))
            state.CategoryPage = selectedIndex / tabCapacity;
        int start = state.CategoryPage * tabCapacity;
        int count = Math.Min(tabCapacity, tabs.Count - start);
        float tabWidth = (strip.Width - 2 * (pad + arrow)) / Math.Max(1, count);
        UiRect? selectedTab = null;
        for (int i = 0; i < count; i++)
        {
            int index = start + i;
            string category = tabs[index];
            var bounds = new UiRect(strip.X + pad + arrow + i * tabWidth, strip.Y + pad,
                tabWidth - pad, strip.Height - 2 * pad);
            bool selected = state.Open && category == active;
            if (selected) selectedTab = bounds;
            Button(controls, "category:" + index, bounds, "", selected);
            Image(controls, "tab-icon:" + index,
                new(bounds.X + (bounds.Width - 28 * scale) / 2, bounds.Y + scale, 28 * scale, 28 * scale),
                BuildMenuIcons.Properties(category, selected: selected));
            Text(controls, "tab-text:" + index, new(bounds.X + 2 * scale, bounds.Y + 29 * scale,
                bounds.Width - 4 * scale, bounds.Height - 29 * scale),
                (shownCategory.Invoke(__instance, [category]) as string ?? category).ToUpper(CultureInfo.CurrentCulture),
                Center, selected ? SelectedForeground : null);
        }
        if (paged)
        {
            Button(controls, "categories-prev", new(strip.X + pad, strip.Y + pad, arrow - pad, strip.Height - 2 * pad),
                "‹", enabled: state.CategoryPage > 0);
            Button(controls, "categories-next", new(strip.X + strip.Width - arrow, strip.Y + pad,
                arrow - pad, strip.Height - 2 * pad), "›", enabled: state.CategoryPage + 1 < tabPages);
        }

        state.Rows = [];
        state.BuildingPages = 0;
        if (!state.Open) state.RevealCategory = null;
        if (state.Open && active is not null)
        {
            var groups = Groups(__instance, active);
            state.Rows = groups.SelectMany((group, index) =>
                SearchMembers(__instance, group, active, filter, query).Select(building => new Row(index, building))).ToArray();
            float rowHeight = 34 * scale;
            float widthLimit = viewportWidth - 2 * pad;
            float tooltipSpace = Math.Min(245 * scale, strip.Y * .35f);
            float heightLimit = strip.Y - tooltipSpace - 2 * pad;
            if (heightLimit < rowHeight + 2 * pad) return;
            const int regularColumns = 2;
            float footerHeight = 25 * scale;
            int rowCapacity = Math.Clamp((int)((Math.Min(bottom * .45f, heightLimit) - 2 * pad - footerHeight) / rowHeight), 1, 8);
            int columnLimit = state.Expanded
                ? Math.Max(regularColumns, (int)(widthLimit / (320 * scale)))
                : regularColumns;
            if (state.Rows.Length > rowCapacity * columnLimit)
            {
                int rowsWithFooter = (int)((heightLimit - 2 * pad - footerHeight) / rowHeight);
                if (rowsWithFooter < 1) return;
                rowCapacity = Math.Min(rowCapacity, rowsWithFooter);
            }
            int pageSize = rowCapacity * columnLimit;
            int pages = Pages(state.Rows.Length, pageSize);
            state.BuildingPage = Math.Clamp(state.BuildingPage, 0, pages - 1);
            int first = state.BuildingPage * pageSize;
            int visible = Math.Min(pageSize, state.Rows.Length - first);
            int columns = Pages(visible, rowCapacity);
            float listWidth = Math.Min(widthLimit, 410 * scale * columns);
            float listHeight = Math.Clamp(visible, 1, rowCapacity) * rowHeight + 2 * pad + (pages > 1 ? footerHeight : 0);
            float center = selectedTab is {} anchor ? anchor.X + anchor.Width / 2 : viewportWidth / 2;
            float listX = Math.Clamp(center - listWidth / 2, pad, viewportWidth - pad - listWidth);
            var list = new UiRect(listX, strip.Y - pad - listHeight, listWidth, listHeight);
            state.BuildingsBounds = list;
            state.BuildingPages = pages;
            state.FirstVisibleBuilding = first;
            state.VisibleBuildings = visible;
            if (state.RevealCategory != active)
            {
                state.RevealCategory = active;
                state.RevealStarted = Stopwatch.GetTimestamp();
            }
            Panel(controls, "buildings", list);
            float columnWidth = (list.Width - pad * (columns + 1)) / columns;
            var current = currentBuilding.Invoke(__instance, null) as BuildingBuildData;
            for (int i = 0; i < visible; i++)
            {
                int rowIndex = first + i;
                var building = state.Rows[rowIndex].Building;
                var bounds = new UiRect(list.X + pad + (i / rowCapacity) * (columnWidth + pad),
                    list.Y + pad + (i % rowCapacity) * rowHeight, columnWidth, rowHeight - scale);
                bool selected = current?.Id == building.Id;
                Button(controls, "building:" + rowIndex, bounds, "", selected);
                Image(controls, "row-icon:" + rowIndex,
                    new(bounds.X + pad, bounds.Y + scale, bounds.Height - 2 * scale, bounds.Height - 2 * scale),
                    BuildMenuIcons.Properties(active, building.Name, selected));
                Text(controls, "row-text:" + rowIndex, new(bounds.X + rowHeight + pad, bounds.Y,
                    Math.Max(1, bounds.Width - rowHeight - 2 * pad), bounds.Height), Name(building), Left, selected ? SelectedForeground : null);
            }
            if (visible == 0)
                Text(controls, "empty", new(list.X + pad, list.Y + pad, list.Width - 2 * pad, rowHeight),
                    NueText.Get("No matching buildings"), Center);
            if (pages > 1)
            {
                float y = list.Y + list.Height - pad - 22 * scale;
                float arrowWidth = 24 * scale;
                Button(controls, "buildings-prev", new(list.X + pad, y, arrowWidth, 22 * scale),
                    "‹", enabled: state.BuildingPage > 0);
                Button(controls, "buildings-next", new(list.X + list.Width - pad - arrowWidth, y, arrowWidth, 22 * scale),
                    "›", enabled: state.BuildingPage + 1 < pages);
                Text(controls, "page", new(list.X + pad + arrowWidth, y, list.Width - 2 * (pad + arrowWidth), 22 * scale),
                    $"{state.BuildingPage + 1} / {pages}", Center);
            }
        }

    }

    private static IEnumerable<BuildingBuildData> SearchMembers(object build, BuildGroup group, string category, object? filter, string query)
    {
        if (filter is null || string.IsNullOrWhiteSpace(query) ||
            categoryHit?.Invoke(filter, [shownCategory.Invoke(build, [category])]) is true)
            return group.Members;
        if ((Convert.ToInt32(searchScope?.Invoke(filter, null), CultureInfo.InvariantCulture) & BuildingNameScope) != 0 &&
            matches?.Invoke(filter, [shownGroup?.Invoke(null, [group]) as string ?? group.Name]) is true)
            return group.Members;
        return memberHits?.Invoke(filter, [group, (Func<BuildingBuildData, string>)Name]) as IEnumerable<BuildingBuildData>
            ?? group.Members;
    }

    private static void ArrangePlacement(List<UiControl> controls, float width, float bottom, float scale,
        MenuState state, float groupX)
    {
        if (controls.Find(c => c.Name == "ButtonPanel") is not {} buttons) return;
        var confirm = controls.Find(c => c.Name == "ConfirmButton");
        var undo = controls.Find(c => c.Name == "UndoButton");
        var exit = controls.FindLast(c => c.Name == "BuildButton" && Inside(c.Bounds, buttons.Bounds));
        var exitIcon = controls.Find(c => c.Name == "NUE_BuildExitIcon");
        var command = controls.Find(c => c.Name == "CommandsPanel");
        var queue = controls.Find(c => c.Name == "QueueText");
        float pad = 5 * scale, side = PlacementButtonSize * scale;
        float groupWidth = 3 * side + 4 * pad;
        var exitBounds = new UiRect(width - pad - side, bottom - side, side, side);
        float groupHeight = PlacementHeight(scale, pad);
        var group = new UiRect(groupX, bottom - groupHeight, groupWidth, groupHeight);
        float commandWidth = Math.Min(width - pad - group.X, Math.Max(command?.Bounds.Width ?? 0, groupWidth));
        var commandsTarget = command is null ? default :
            new UiRect(group.X,
                group.Y - command.Bounds.Height - (queue is null ? pad : 25 * scale),
                commandWidth, command.Bounds.Height);

        for (int i = controls.Count - 1; i >= 0; i--)
        {
            var control = controls[i];
            if (ReferenceEquals(control, queue))
            {
                var bounds = new UiRect(group.X, group.Y - pad - control.Bounds.Height,
                    group.Width, control.Bounds.Height);
                controls[i] = control with { Bounds = bounds, Clip = bounds };
            }
            else if (command is not null && Inside(control.Bounds, command.Bounds))
            {
                if (!state.ShowCommands) controls.RemoveAt(i);
                else
                {
                    var moved = Move(control, command.Bounds, commandsTarget);
                    controls[i] = control.Name == "CommandsTextBox" || control.Name.StartsWith("CommandsTextBox.", StringComparison.Ordinal)
                        ? moved with { Caption = moved.Caption.Replace("#140806", "#E7DCC9", StringComparison.OrdinalIgnoreCase),
                            TextColour = new(.906f, .863f, .788f, 1) }
                        : control.Name == "lbCommands" ? moved with { Caption = NueText.Get("HELP") } : moved;
                }
            }
            else if (Inside(control.Bounds, buttons.Bounds))
                controls.RemoveAt(i);
        }

        Panel(controls, "placement", group);
        var pinBounds = new UiRect(group.X + pad, group.Y + pad, side, side);
        var helpBounds = pinBounds with { X = pinBounds.X + side + pad };
        var undoBounds = helpBounds with { X = helpBounds.X + side + pad };
        var confirmBounds = new UiRect(pinBounds.X, pinBounds.Y + side + pad, group.Width - 2 * pad, side);
        Button(controls, "expand", pinBounds, "", state.Expanded);
        controls[^1] = PlaceButton(controls[^1], pinBounds, "", NueText.Get("Expand the building submenu"));
        CommandImage(controls, "pin-icon", IconBounds(pinBounds), state.Expanded ? "134 2 64 64" : "2 2 64 64");
        Button(controls, "commands", helpBounds, "?", state.ShowCommands);
        controls[^1] = PlaceButton(controls[^1], helpBounds, "?", NueText.Get("HELP"), 24 * scale);
        if (undo is not null)
        {
            controls.Add(PlaceButton(undo, undoBounds, "", NueText.Get("UNDO")));
            CommandImage(controls, "undo-icon", IconBounds(undoBounds), "68 2 64 64", undo.Enabled == true ? 1 : .48f);
        }
        if (confirm is not null)
            controls.Add(PlaceButton(confirm, confirmBounds, confirm.Caption, NueText.Get("CONFIRM")));
        if (exit is not null)
            controls.Add(PlaceButton(exit, exitBounds, "", NueText.Get("Exit build mode")));
        if (exitIcon is not null)
        {
            var bounds = IconBounds(exitBounds);
            controls.Add(exitIcon with { Bounds = bounds, Clip = bounds, Pickable = false });
        }
        static UiRect IconBounds(UiRect button)
        {
            float inset = button.Width * .23f;
            return new(button.X + inset, button.Y + inset, button.Width - 2 * inset, button.Height - 2 * inset);
        }
    }

    private static UiControl PlaceButton(UiControl button, UiRect bounds, string caption, string tooltip, float fontPixels = 0)
    {
        var properties = new Dictionary<string, string>(button.Properties)
        {
            ["tooltip_type"] = "0",
            ["tooltip_text"] = tooltip,
            ["TextAlign"] = "Center VCenter"
        };
        if (fontPixels > 0)
            properties["FontPixels"] = MathF.Round(fontPixels).ToString(CultureInfo.InvariantCulture);
        return button with { Bounds = bounds, Clip = bounds, Caption = caption, Properties = properties };
    }

    private static void MoveFloor(List<UiControl> controls, UiRect target)
    {
        if (controls.Find(c => c.Skin == "Kenshi_FloorPanelSkin") is not {} floor) return;
        controls.RemoveAll(c => ReferenceEquals(c, floor) || c.Name is "FloorArrowUp" or "FloorArrowDown" or "FloorText");
        controls.Add(floor with { Bounds = target, Clip = target, Name = "FloorArrowUp", Type = "Button",
            Action = "FloorArrowUp", Pickable = true });
    }

    private static void DrawFrame(object __instance, List<UiControl> controls)
    {
        if (!controls.Exists(c => c.Name == Prefix + "categories")) return;
        controls.RemoveAll(c => c.Skin is "NUE_HudReadoutWindow" or "NUE_RightHudDragWindow" ||
            MainHud.Contains(c.Name) && c.Skin != "Kenshi_FloorPanelSkin");
        AnimateSubmenu(__instance, controls);
        if (mouse.GetValue(__instance) is Vector2 pointer &&
            MyGuiPresentation.HitTest(controls, pointer.X, pointer.Y) is { Name: "ConfirmButton" } confirm)
            CommandImage(controls, "confirm-hover", confirm.Bounds, "202 4 4 4", .32f);
        DrawResources(__instance, controls);
        DrawTooltip(__instance, controls);
    }

    private static void DrawResources(object player, List<UiControl> controls)
    {
        if (playerBuild.Invoke(player, null) is not {} build ||
            !Menus.TryGetValue(build, out var state) ||
            services.GetValue(build) is not BuildServices data ||
            queuedBuilding is null || buildQueue?.GetValue(build) is not IEnumerable queued)
            return;

        var totals = new Dictionary<string, float>(StringComparer.Ordinal);
        foreach (object placement in queued)
        {
            if (queuedBuilding.GetValue(placement) is not BuildingBuildData building) continue;
            foreach (var material in building.Materials)
                totals[material.Item] = totals.GetValueOrDefault(material.Item) + material.Required;
        }

        if (totals.Count == 0) return;
        var categories = controls.Find(c => c.Name == Prefix + "categories")!.Bounds;
        float scale = Scale(player);
        float pad = 5 * scale, row = 25 * scale;
        float width = Math.Min(250 * scale, categories.X - 2 * pad);
        float bottom = (int)screenHeight.GetValue(player)! - pad;
        float height = totals.Count * row + 2 * pad;
        if (width < 145 * scale)
        {
            width = Math.Min(250 * scale, (int)screenWidth.GetValue(player)! - 2 * pad);
            bottom = categories.Y - pad;
        }
        if (state.Open && state.VisibleBuildings > 0 && state.BuildingsBounds.X < width + 2 * pad &&
            bottom - height < state.BuildingsBounds.Y + state.BuildingsBounds.Height)
            bottom = Math.Min(bottom, state.BuildingsBounds.Y - pad);
        var panel = new UiRect(pad, Math.Max(pad, bottom - height), width, height);
        Panel(controls, "resources", panel, pickable: false);
        float y = panel.Y + pad;
        int rowIndex = 0;
        foreach (var (item, required) in totals)
        {
            var icon = new UiRect(panel.X + pad, y + 2 * scale, row - 4 * scale, row - 4 * scale);
            var properties = data.IconFile(item) is { Length: > 0 } file
                ? new Dictionary<string, string> { ["ImageTexture"] = UiPainter.IconTexture(file) }
                : BuildMenuIcons.Properties("storage");
            Image(controls, "resource-icon:" + rowIndex, icon, properties);
            string quantity = required.ToString("0.##", CultureInfo.CurrentCulture);
            float textX = icon.X + icon.Width + pad;
            float quantityWidth = 52 * scale;
            Text(controls, "resource-name:" + rowIndex, new(textX, y, panel.X + width - pad - quantityWidth - textX, row),
                data.ShownName(item), Left, textScale: scale);
            Text(controls, "resource-count:" + rowIndex, new(panel.X + width - pad - quantityWidth, y, quantityWidth, row),
                "x " + quantity, Center, Gold, textScale: scale);
            y += row;
            rowIndex++;
        }
    }

    private static void AnimateSubmenu(object player, List<UiControl> controls)
    {
        if (playerBuild.Invoke(player, null) is not {} build ||
            !Menus.TryGetValue(build, out var state) || !state.Open || state.RevealCategory is null) return;

        const float panelDuration = .24f, rowDuration = .18f, rowLead = .05f;
        float stagger = Math.Min(.052f, .34f / Math.Max(1, state.VisibleBuildings - 1));
        float lastRow = rowLead + Math.Max(0, state.VisibleBuildings - 1) * stagger;
        float elapsed = (float)Stopwatch.GetElapsedTime(state.RevealStarted).TotalSeconds;
        if (elapsed >= Math.Max(panelDuration, lastRow + rowDuration)) return;

        float panelTime = Math.Clamp(elapsed / panelDuration, 0, 1);
        float panelFade = panelTime * panelTime * (3 - 2 * panelTime);
        for (int i = 0; i < controls.Count; i++)
        {
            var control = controls[i];
            string name = control.Name;
            if (name == Prefix + "buildings")
            {
                float lift = Math.Min(18 * Scale(player), control.Bounds.Height * .40f);
                var bounds = control.Bounds with { Y = control.Bounds.Y + lift * (1 - panelFade) };
                controls[i] = Fade(control with { Bounds = bounds, Clip = control.Clip ?? control.Bounds }, panelFade);
            }
            else if (TryIndex(name, Prefix + "building:", state.Rows.Length, out int row) ||
                     TryIndex(name, Prefix + "row-icon:", state.Rows.Length, out row) ||
                     TryIndex(name, Prefix + "row-text:", state.Rows.Length, out row))
            {
                float start = rowLead + (row - state.FirstVisibleBuilding) * stagger;
                controls[i] = Fade(control, Math.Clamp((elapsed - start) / rowDuration, 0, 1));
            }
            else if (name is Prefix + "buildings-prev" or Prefix + "buildings-next" or Prefix + "page" or Prefix + "empty")
                controls[i] = Fade(control, panelFade);
        }
    }

    private static UiControl Fade(UiControl control, float opacity)
    {
        if (opacity >= 1) return control;
        var style = new Dictionary<string, string>(control.Properties);
        if (style.TryGetValue("Alpha", out string? raw) &&
            float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float original))
            opacity *= original;
        style["Alpha"] = opacity.ToString(CultureInfo.InvariantCulture);
        return control with { Properties = style, Pickable = opacity < .15f ? false : control.Pickable };
    }

    private static void DrawTooltip(object __instance, List<UiControl> controls)
    {
        if (mouse.GetValue(__instance) is not Vector2 pointer ||
            painter.GetValue(__instance) is not UiPainter ui ||
            controls.FindLast(c => c.Pickable != false && c.Action.StartsWith(Prefix + "building:", StringComparison.Ordinal) &&
                (c.Clip ?? c.Bounds).Intersect(c.Bounds).Contains(pointer.X, pointer.Y)) is not {} hovered ||
            playerBuild.Invoke(__instance, null) is not {} build ||
            !Menus.TryGetValue(build, out var state) ||
            !TryIndex(hovered.Action, Prefix + "building:", state.Rows.Length, out int index) ||
            services.GetValue(build) is not BuildServices data)
            return;

        var building = state.Rows[index].Building;
        float scale = Scale(__instance);
        float pad = 10 * scale;
        float line = 17 * scale;
        float screenW = (int)screenWidth.GetValue(__instance)!;
        float screenH = (int)screenHeight.GetValue(__instance)!;
        float width = Math.Min(350 * scale, screenW - 2 * pad);
        if (width <= 2 * pad || screenH <= 0) return;
        float textWidth = width - 2 * pad;
        if (state.Tooltip is not {} content || content.Building != building || content.Scale != scale || content.Width != textWidth)
        {
            var (description, _) = ui.WrapCaption(Font, data.Description(building.Id) ?? "", scale, textWidth, 0);
            var materials = new List<(string Text, bool Header)>();
            foreach (var (label, value) in BuildMenu.Stats(building, data.ShownName))
            {
                if (label.StartsWith("Estimated build time", StringComparison.Ordinal)) continue;
                string text = string.IsNullOrWhiteSpace(value) ? label : label.TrimStart() + "  " + value;
                var (lines, _) = ui.WrapCaption(Font, text, scale, textWidth, 0);
                foreach (string part in lines) materials.Add((part, label == "Materials cost:"));
            }
            content = new(building, scale, textWidth, description, materials);
            state.Tooltip = content;
        }

        float bottom = state.BuildingsBounds.Y - pad;
        float available = bottom - pad;
        if (available <= 3 * pad) return;
        float textHeight = line * (content.Description.Count + content.Materials.Count);
        float preview = Math.Min(140 * scale, Math.Max(0, available - 3 * pad - textHeight));
        float height = Math.Min(available, 3 * pad + preview + textHeight);
        float center = hovered.Bounds.X + hovered.Bounds.Width / 2;
        float x = Math.Clamp(center - width / 2, pad, screenW - width - pad);
        float y = bottom - height;
        var bounds = new UiRect(x, y, width, height);
        Panel(controls, "tooltip", bounds, pickable: false);
        var previewBackdrop = new UiRect(x + pad, y + pad, textWidth, preview).Intersect(bounds);
        controls.Add(new(Prefix + "preview-background", "Widget", previewBackdrop, "", "",
            "NUE_BuildPreviewBackground", true, Plain, default, Pickable: false));
        var imageBox = new UiRect(x + (width - preview) / 2, y + pad, preview, preview);
        string texture = UiPainter.RenderedBuildingIconTexture(building.Id);
        if (preview > 0 && ui.RenderedIconReady(texture))
            Image(controls, "preview", imageBox, new Dictionary<string, string>
            {
                ["ImageTexture"] = texture, ["ImageFlipV"] = "true"
            });
        else if (preview > 0) Icon(controls, build, building, "preview", imageBox);
        float textY = y + 2 * pad + preview;
        foreach (string text in content.Description)
        {
            Text(controls, "description:" + textY, new(x + pad, textY, textWidth, line), text, Left, clip: bounds, textScale: scale);
            textY += line;
        }
        textY += pad / 2;
        foreach (var (text, header) in content.Materials)
        {
            Text(controls, "material:" + textY, new(x + pad, textY, textWidth, line),
                text, Left, header ? Gold : null, bounds, scale);
            textY += line;
        }
    }

    private static float Scale(object player) => Math.Clamp(uiScale.Invoke(player, null) is float value ? value : 1, .55f, 2);
    private static float PlacementHeight(float scale, float pad) => 2 * PlacementButtonSize * scale + 3 * pad;
    private static int Pages(int count, int pageSize) => Math.Max(1, (count + pageSize - 1) / pageSize);
    private static UiControl Move(UiControl control, UiRect source, UiRect target)
    {
        float xScale = target.Width / source.Width;
        UiRect Map(UiRect bounds) => new(target.X + (bounds.X - source.X) * xScale,
            target.Y + bounds.Y - source.Y, bounds.Width * xScale, bounds.Height);
        return control with { Bounds = Map(control.Bounds), Clip = control.Clip is {} clip ? Map(clip) : null };
    }
    private static bool Inside(UiRect inner, UiRect outer) => inner.Width > 0 && inner.Height > 0 &&
        inner.X >= outer.X - 1 && inner.Y >= outer.Y - 1 &&
        inner.X + inner.Width <= outer.X + outer.Width + 1 && inner.Y + inner.Height <= outer.Y + outer.Height + 1;
    private static string Name(BuildingBuildData building) => shownMember?.Invoke(null, [building]) as string ?? building.Name;
    private static IReadOnlyList<BuildGroup> Groups(object build, string category)
    {
        if (shownGroups?.Invoke(build, [category]) is IReadOnlyList<BuildGroup> filtered) return filtered;
        if (services.GetValue(build) is BuildServices data && unlocked.Invoke(build, null) is IReadOnlySet<string> available)
            return data.Menu.Groups(category, available);
        return [];
    }

    private static void Panel(List<UiControl> controls, string id, UiRect bounds, bool pickable = true, string skin = PanelSkin) =>
        controls.Add(new(Prefix + id, "Widget", bounds, "", "", skin, true, Plain, default, Pickable: pickable));

    private static void Button(List<UiControl> controls, string id, UiRect bounds, string caption, bool selected = false, bool enabled = true)
    {
        var properties = selected ? new Dictionary<string, string>(Center) { ["Checked"] = "true" } : Center;
        controls.Add(new(Prefix + id, "Button", bounds, caption, Prefix + id, ButtonSkin, enabled, properties, default, Pickable: true));
    }

    private static void Text(List<UiControl> controls, string id, UiRect bounds, string text,
        Dictionary<string, string> properties, Vector4? colour = null, UiRect? clip = null, float textScale = 1) =>
        controls.Add(new(Prefix + id, "TextBox", bounds, text, "", "", true, properties, default,
            colour, Pickable: false, Clip: clip ?? bounds, TextScale: textScale));

    private static void Icon(List<UiControl> controls, object build, BuildingBuildData building, string id, UiRect bounds)
    {
        if (buildingImage.Invoke(build, [building]) is Dictionary<string, string> properties)
            Image(controls, id, bounds, properties);
    }

    private static void Image(List<UiControl> controls, string id, UiRect bounds, Dictionary<string, string> properties) =>
        controls.Add(new(Prefix + id, "ImageBox", bounds, "", "", "", true, properties, default, Pickable: false, Clip: bounds));

    private static void CommandImage(List<UiControl> controls, string id, UiRect bounds, string source, float alpha = 1) =>
        Image(controls, id, bounds, new()
        {
            ["ImageTexture"] = commandTexture,
            ["ImageRect"] = source,
            ["Alpha"] = alpha.ToString(CultureInfo.InvariantCulture)
        });
}
