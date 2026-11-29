using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Gameplay.Construction;
using Meitou.Data.Ui;
using Meitou.Game.Building;
using Meitou.Game.Rendering.Ui;
using Meitou.Game.Ui;
using Meitou.Modding;

namespace Nue.Unified;

internal static class BuildMenuLayout
{
    private const string Prefix = "nue-build:";
    private const string ButtonSkin = "Kenshi_Button1Skin";
    private const string PanelSkin = "Kenshi_FloatingPanelSkin";
    private const string Font = "Kenshi_StandardFont_Medium";
    private static readonly Vector4 Gold = new(.91f, .74f, .45f, 1);
    private static readonly Dictionary<string, string> Plain = [];
    private static readonly Dictionary<string, string> Left = new() { ["FontName"] = Font, ["TextAlign"] = "Left VCenter" };
    private static readonly Dictionary<string, string> Center = new() { ["FontName"] = Font, ["TextAlign"] = "Center" };
    private static readonly ConditionalWeakTable<object, MenuState> Menus = new();
    private static FieldInfo owner = null!, services = null!, member = null!, painter = null!, mouse = null!,
        screenWidth = null!, screenHeight = null!, cacheKey = null!, active = null!;
    private static FieldInfo? search;
    private static MethodInfo playerBuild = null!, uiScale = null!, categories = null!, currentCategory = null!,
        shownCategory = null!, currentBuilding = null!, unlocked = null!,
        buildingImage = null!, nativeAction = null!;
    private static MethodInfo? shownGroups, shownMember, searchFilter, searchQuery;

    private sealed class MenuState
    {
        public bool Open;
        public int CategoryPage, BuildingPage;
        public string? Category, Query;
        public string[] Tabs = [];
        public Row[] Rows = [];
        public TooltipText? Tooltip;
    }

    private readonly record struct Row(int Group, BuildingBuildData Building);
    private sealed record TooltipText(BuildingBuildData Building, float Scale, float Width,
        IReadOnlyList<string> Description, IReadOnlyList<(string Text, bool Header)> Materials);

    internal static void Install(ModContext context)
    {
        var game = typeof(IMod).Assembly;
        var build = game.GetType("Meitou.Game.Building.BuildMode", true)!;
        owner = AccessTools.Field(build, "<player>P");
        var player = owner.FieldType;
        services = AccessTools.Field(build, "Services");
        member = AccessTools.Field(build, "BuildMember");
        search = AccessTools.Field(build, "Search");
        active = AccessTools.Field(build, "Active");
        if (search is not null)
        {
            searchFilter = AccessTools.PropertyGetter(search.FieldType, "Filter");
            if (searchFilter is not null)
                searchQuery = AccessTools.PropertyGetter(searchFilter.ReturnType, "Query");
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
        shownMember = AccessTools.Method(build, "ShownMember");
        currentBuilding = AccessTools.Method(build, "CurrentBuilding");
        buildingImage = AccessTools.Method(build, "BuildingImage");
        nativeAction = AccessTools.Method(build, "BuildAction", [typeof(MyGuiEvent)]);
        var prefix = typeof(BuildMenuLayout);
        context.Harmony.Patch(AccessTools.Method(build, "AddBuildContent"),
            postfix: new HarmonyMethod(prefix, nameof(Arrange)));
        context.Harmony.Patch(nativeAction, prefix: new HarmonyMethod(prefix, nameof(HandleAction)));
        context.Harmony.Patch(AccessTools.Method(build, "SetBuildMode"),
            postfix: new HarmonyMethod(prefix, nameof(ResetOnClose)));
        context.Harmony.Patch(AccessTools.Method(player, "AddFrameControls"),
            postfix: new HarmonyMethod(prefix, nameof(DrawTooltip)));
    }

    private static void ResetOnClose(object __instance)
    {
        if (active.GetValue(__instance) is false) Menus.Remove(__instance);
    }

    private static bool HandleAction(object __instance, MyGuiEvent e)
    {
        if (!e.Action.StartsWith(Prefix, StringComparison.Ordinal)) return true;
        if (!Menus.TryGetValue(__instance, out var state)) return false;
        string action = e.Action[Prefix.Length..];
        if (action == "categories-prev") state.CategoryPage--;
        else if (action == "categories-next") state.CategoryPage++;
        else if (action == "buildings-prev") state.BuildingPage--;
        else if (action == "buildings-next") state.BuildingPage++;
        else if (TryIndex(action, "category:", state.Tabs.Length, out int categoryIndex))
        {
            string selected = state.Tabs[categoryIndex];
            state.Open = !state.Open || state.Category != selected;
            if (state.Category != selected)
            {
                state.Category = selected;
                state.BuildingPage = 0;
                nativeAction.Invoke(__instance, [e with { Widget = "CategoriesList", Action = "select", Text = selected }]);
            }
        }
        else if (TryIndex(action, "building:", state.Rows.Length, out int rowIndex))
        {
            var row = state.Rows[rowIndex];
            nativeAction.Invoke(__instance, [e with { Widget = "BuildingsList", Action = "select", Value = row.Group }]);
            member.SetValue(__instance, row.Building);
        }
        cacheKey.SetValue(owner.GetValue(__instance), null);
        return false;
    }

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
        var filter = search?.GetValue(__instance) is {} bar ? searchFilter?.Invoke(bar, null) : null;
        string query = filter is null ? "" : searchQuery?.Invoke(filter, null) as string ?? "";
        if (state.Query != query)
        {
            state.Query = query;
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
        float tabHeight = 58 * scale;
        float bottom = Math.Min(panel.Y + panel.Height, (int)screenHeight.GetValue(player)!);
        var strip = new UiRect(panel.X, bottom - tabHeight, panel.Width, tabHeight);
        var searchControls = controls.Where(c => c.Name.StartsWith("build-search-", StringComparison.Ordinal)).ToArray();
        float searchBottom = searchControls.Length == 0 ? panel.Y :
            searchControls.Max(c => c.Bounds.Y + c.Bounds.Height);

        // Native search and the separate placement, floor and command panels keep their own actions.
        controls.RemoveAll(c => c.Name.StartsWith("build-search-", StringComparison.Ordinal) ||
            Inside(c.Bounds, panel));
        Panel(controls, "categories", strip);
        int tabCapacity = Math.Max(1, (int)((strip.Width - 2 * pad) / (95 * scale)));
        bool paged = tabs.Count > tabCapacity;
        float arrow = paged ? 26 * scale : 0;
        if (paged) tabCapacity = Math.Max(1, (int)((strip.Width - 2 * (pad + arrow)) / (95 * scale)));
        int tabPages = Pages(tabs.Count, tabCapacity);
        state.CategoryPage = Math.Clamp(state.CategoryPage, 0, tabPages - 1);
        int start = state.CategoryPage * tabCapacity;
        int count = Math.Min(tabCapacity, tabs.Count - start);
        float tabWidth = (strip.Width - 2 * (pad + arrow)) / Math.Max(1, count);
        for (int i = 0; i < count; i++)
        {
            int index = start + i;
            string category = tabs[index];
            var bounds = new UiRect(strip.X + pad + arrow + i * tabWidth, strip.Y + pad,
                tabWidth - pad, strip.Height - 2 * pad);
            bool selected = state.Open && category == active;
            Button(controls, "category:" + index, bounds, "", selected);
            var group = Groups(__instance, category).FirstOrDefault();
            if (group?.Default is {} representative)
                Icon(controls, __instance, representative, "tab-icon:" + index,
                    new(bounds.X + (bounds.Width - 28 * scale) / 2, bounds.Y + scale, 28 * scale, 28 * scale));
            Text(controls, "tab-text:" + index, new(bounds.X + 2 * scale, bounds.Y + 29 * scale,
                bounds.Width - 4 * scale, bounds.Height - 29 * scale),
                (shownCategory.Invoke(__instance, [category]) as string ?? category).ToUpper(CultureInfo.CurrentCulture),
                Center, selected ? Gold : null);
        }
        if (paged)
        {
            Button(controls, "categories-prev", new(strip.X + pad, strip.Y + pad, arrow - pad, strip.Height - 2 * pad),
                "‹", enabled: state.CategoryPage > 0);
            Button(controls, "categories-next", new(strip.X + strip.Width - arrow, strip.Y + pad,
                arrow - pad, strip.Height - 2 * pad), "›", enabled: state.CategoryPage + 1 < tabPages);
        }

        float top = strip.Y;
        state.Rows = [];
        if (state.Open && active is not null)
        {
            var groups = Groups(__instance, active);
            state.Rows = groups.SelectMany((group, index) =>
                group.Members.Select(building => new Row(index, building))).ToArray();
            float rowHeight = 34 * scale;
            int pageSize = Math.Clamp((int)((bottom * .45f - tabHeight - 32 * scale) / rowHeight), 2, 8);
            int pages = Pages(state.Rows.Length, pageSize);
            state.BuildingPage = Math.Clamp(state.BuildingPage, 0, pages - 1);
            int first = state.BuildingPage * pageSize;
            int visible = Math.Min(pageSize, state.Rows.Length - first);
            float listWidth = Math.Min(panel.Width, 410 * scale);
            float listHeight = (Math.Max(1, visible) * rowHeight) + 2 * pad + (pages > 1 ? 25 * scale : 0);
            var list = new UiRect(strip.X, strip.Y - pad - listHeight, listWidth, listHeight);
            top = list.Y;
            Panel(controls, "buildings", list);
            var current = currentBuilding.Invoke(__instance, null) as BuildingBuildData;
            for (int i = 0; i < visible; i++)
            {
                int rowIndex = first + i;
                var building = state.Rows[rowIndex].Building;
                var bounds = new UiRect(list.X + pad, list.Y + pad + i * rowHeight, list.Width - 2 * pad, rowHeight - scale);
                bool selected = current?.Id == building.Id;
                Button(controls, "building:" + rowIndex, bounds, "", selected);
                Icon(controls, __instance, building, "row-icon:" + rowIndex,
                    new(bounds.X + pad, bounds.Y + scale, bounds.Height - 2 * scale, bounds.Height - 2 * scale));
                Text(controls, "row-text:" + rowIndex, new(bounds.X + rowHeight + pad, bounds.Y,
                    bounds.Width - rowHeight - 2 * pad, bounds.Height), Name(building), Left, selected ? Gold : null);
            }
            if (visible == 0)
                Text(controls, "empty", new(list.X + pad, list.Y + pad, list.Width - 2 * pad, rowHeight),
                    "No matching buildings", Center);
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

        float offset = top - pad - searchBottom;
        foreach (var control in searchControls)
            controls.Add(control with { Bounds = MoveY(control.Bounds, offset), Clip = control.Clip is {} clip ? MoveY(clip, offset) : null });
    }

    private static void DrawTooltip(object __instance, List<UiControl> controls)
    {
        if (mouse.GetValue(__instance) is not Vector2 pointer ||
            painter.GetValue(__instance) is not UiPainter ui ||
            controls.FindLast(c => c.Action.StartsWith(Prefix + "building:", StringComparison.Ordinal) &&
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

        float preview = Math.Min(140 * scale, screenH * .23f);
        float height = 3 * pad + preview + line * (content.Description.Count + content.Materials.Count);
        height = Math.Min(height, screenH - 2 * pad);
        float x = Math.Clamp(hovered.Bounds.X + hovered.Bounds.Width + pad, pad, Math.Max(pad, screenW - width - pad));
        if (x < hovered.Bounds.X + hovered.Bounds.Width && hovered.Bounds.X - pad - width >= pad)
            x = hovered.Bounds.X - pad - width;
        float y = Math.Clamp(hovered.Bounds.Y + hovered.Bounds.Height - height, pad, Math.Max(pad, screenH - height - pad));
        var bounds = new UiRect(x, y, width, height);
        Panel(controls, "tooltip", bounds, pickable: false);
        var imageBox = new UiRect(x + (width - preview) / 2, y + pad, preview, preview);
        string texture = UiPainter.RenderedBuildingIconTexture(building.Id);
        if (ui.RenderedIconReady(texture))
            Image(controls, "preview", imageBox, new Dictionary<string, string>
            {
                ["ImageTexture"] = texture, ["ImageFlipV"] = "true"
            });
        else Icon(controls, build, building, "preview", imageBox);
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
    private static int Pages(int count, int pageSize) => Math.Max(1, (count + pageSize - 1) / pageSize);
    private static UiRect MoveY(UiRect bounds, float dy) => new(bounds.X, bounds.Y + dy, bounds.Width, bounds.Height);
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

    private static void Panel(List<UiControl> controls, string id, UiRect bounds, bool pickable = true) =>
        controls.Add(new(Prefix + id, "Widget", bounds, "", "", PanelSkin, true, Plain, default, Pickable: pickable));

    private static void Button(List<UiControl> controls, string id, UiRect bounds, string caption, bool selected = false, bool enabled = true)
    {
        var properties = selected ? new Dictionary<string, string>(Center) { ["StateSelected"] = "true" } : Center;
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
}