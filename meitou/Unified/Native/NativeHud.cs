using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Ui.Hud;
using Meitou.Modding;
using Meitou.Simulation;

namespace Nue.Unified;

internal static class NativeHud
{
    internal static Type Ui(string name) => typeof(IMod).Assembly.GetType("Meitou.Game.Ui." + name, true)!;
    private static readonly MethodInfo Button = AccessTools.Method(Ui("Kit.KitCanvas"), "ForgedButton");
    // Meitou 0.39.1 appended the optional silent argument.
    private static readonly bool ButtonHasSilent = Button.GetParameters().Length == 10;
    private static readonly MethodInfo Plate = AccessTools.Method(Ui("Kit.KitCanvas"), "Plate");
    private static readonly PropertyInfo Layout = AccessTools.Property(Ui("Hud.HudComposer"), "Layout");
    private static Preferences Settings => Preferences.Current;
    private static Preferences? snapshot;
    private static HudLayoutConfig layout = null!;
    private static float width, height, scale;
    private static bool hover, compass;
    private static readonly PropertyInfo Input = AccessTools.Property(Ui("Kit.KitCanvas"), "Input");
    private static readonly PropertyInfo Pointer = AccessTools.Property(Input.PropertyType, "Pointer");
    private static bool stats, jobs, tabs, integrated;
    private static UiRect inspector, command, squad;
    private static float commandScale;
    private static readonly Dictionary<string, (UiRect Bounds, HudDockPlacement Placement)> editableDocks = new();
    internal static bool ShowingStats => !tabs || Settings.Inspector != "Tabbed" || stats;

    internal static void Install(ModContext context, UnifiedMod.Options options)
    {
        Preferences.Log = message => context.Log(message);
        Preferences.Load();
        if (Settings.Command == "Detached" || Settings.Inspector == "Detached" ||
            Settings.Orders is not ("Native" or "Grid" or "Short"))
        {
            if (Settings.Orders is not ("Native" or "Grid" or "Short")) Settings.Orders = "Grid";
            if (Settings.Command == "Detached") Settings.Command = "Native";
            if (Settings.Inspector == "Detached") Settings.Inspector = "Native";
            Preferences.Save();
        }
        tabs = options.Tabs;
        stats = Settings.LastStats;
        hover = options.Hover;
        compass = options.Compass;
        NativeArtwork.Install(context);
        var api = context.MeitouUi;
        if (tabs)
        {
            api.AddHudDockOption("left-inspector", MeitouDockOption.Cycle("nue-inspector", "Inspector layout",
                () => Settings.Inspector, () => Settings.Inspector = Next(Settings.Inspector, "Native", "Tabbed")));
            api.AddHudDockOption("left-inspector", MeitouDockOption.Toggle("nue-hover-tabs", "Hover tabs", "Switch tabs by hovering",
                () => Settings.HoverTabs, value => Settings.HoverTabs = value, isVisible: () => Settings.Inspector == "Tabbed"));
            api.AddHudDockOption("left-inspector", MeitouDockOption.Toggle("nue-injury", "Damage alert", "Temporarily show health after damage",
                () => Settings.InjuryHealth, value => Settings.InjuryHealth = value, isVisible: () => Settings.Inspector == "Tabbed"));
            api.AddHudDockOption("left-inspector", MeitouDockOption.Toggle("nue-bottom", "Tabs below", "Move tabs below the inspector",
                () => Settings.BottomTabs, value => Settings.BottomTabs = value, isVisible: () => Settings.Inspector == "Tabbed"));
        }
        api.AddHudDockOption("right-command", MeitouDockOption.Cycle("nue-command", "Command layout",
            () => "Layout: " + Settings.Command, CycleLayout));
        api.AddHudDockOption("right-command", MeitouDockOption.Cycle("nue-orders", "Order buttons",
            () => "Orders: " + OrderMode, CycleOrders));
        api.AddHudDockOption("right-command", MeitouDockOption.Toggle("nue-icons", "NUE icons",
            "Use the original NUE command icons", () => Settings.Icons, value => Settings.Icons = value));
        api.AddHudDockOption("squad", MeitouDockOption.Toggle("nue-status", "Portrait status", "Animate combat and health alerts and show sleep and death indicators",
            () => Settings.ShowStatus, value => Settings.ShowStatus = value));
        api.AddPortraitOverlay((_, member, canvas, rect) =>
            NativeArtwork.HudPortrait(canvas,member,rect));

        void Hook(string type, string method, string? before = null, string? after = null, string? rewrite = null)
        {
            HarmonyMethod? Patch(string? name) => name == null ? null : new HarmonyMethod(typeof(NativeHud), name);
            context.Harmony.Patch(AccessTools.Method(Ui(type), method), Patch(before), Patch(after), Patch(rewrite));
        }
        // 0.41 moved the dock calls out of DrawHudLayer. Frame still needs the
        // outer layer's viewport and must run even when the docks are hidden.
        Hook("Hud.HudComposer", "DrawHudLayer", nameof(Frame));
        var composer = Ui("Hud.HudComposer");
        var docks = composer.GetMethod("DrawRegularDocks", AccessTools.all)
            ?? AccessTools.Method(composer, "DrawHudLayer");
        context.Harmony.Patch(docks, transpiler: new HarmonyMethod(typeof(NativeHud), nameof(CommandFirst)));
        Hook("Hud.HudEditOverlay", "Open", nameof(BeginEdit));
        Hook("Hud.HudEditOverlay", "Cancel", nameof(CancelEdit));
        Hook("Hud.HudEditOverlay", "Save", after: nameof(SaveEdit));
        Hook("Hud.HudEditOverlay", "Draw", nameof(EditDocks));
        Hook("Hud.InspectorDock", "Draw", nameof(InspectorCache), rewrite: nameof(InspectorSize));
        NativeInventory.InstallHealthArrows(context);
        if (tabs)
        {
            Hook("Hud.InspectorDock", "DrawCharacterInspector", nameof(Inspector), rewrite: nameof(Divider));
            Hook("Hud.InspectorDock", "DrawCharacterLeftColumn", nameof(Stats));
            Hook("Hud.InspectorDock", "DrawCharacterMedicalColumn", nameof(Health));
        }
        Hook("Hud.CommandDock", "Draw", nameof(CommandCache), rewrite: nameof(CommandSize));
        Hook("Hud.CommandDock", "DrawCommandBody", nameof(Command), rewrite: nameof(CommandDividers));
        Hook("Hud.CommandDock", "DrawJobsAndActionsColumn", nameof(Jobs), rewrite: nameof(JobList));
        Hook("Hud.CommandDock", "DrawRunSpeedControl", nameof(Run));
        Hook("Hud.SquadDock", "Draw", nameof(Squad));
        string stance = Ui("Kit.KitCanvas").GetMethod("DrawStanceToggle", AccessTools.all) != null
            ? "DrawStanceToggle" : "StanceToggle";
        Hook("Kit.KitCanvas", stance, nameof(Stance), nameof(OrderArt));
        Hook("Kit.KitCanvas", "ForgedButton", nameof(ActionButton), nameof(OrderArt));
        NativeColour.Install(context);
    }

    private static string Next(string value, params string[] choices) =>
        choices[(Array.IndexOf(choices, value) + 1) % choices.Length];

    private static string OrderMode => Settings.Command == "Compact" && Settings.Orders == "Native"
        ? "Grid" : Settings.Orders;

    private static void CycleOrders()
    {
        Settings.Orders = Next(OrderMode, "Native", "Grid", "Short");
        if (snapshot == null) Preferences.Save();
    }

    private static void CycleLayout()
    {
        Settings.Command = Next(Settings.Command, "Native", "Integrated", "Horizontal", "Compact");
        if (snapshot == null) Preferences.Save();
    }

    private static void BeginEdit() => snapshot = Settings with { };
    private static void CancelEdit()
    {
        if (snapshot != null) Preferences.Current = snapshot;
        snapshot = null;
    }
    private static void SaveEdit() { snapshot = null; Preferences.Save(); }

    private static void Frame(object __instance, int __2, int __3)
    {
        layout = (HudLayoutConfig)Layout.GetValue(__instance)!;
        width = __2;
        height = __3;
        editableDocks.Clear();
        integrated = false;
        command = default;
    }

    // Draw the command plate before the portrait tiles so it cannot cover them.
    private static IEnumerable<CodeInstruction> CommandFirst(IEnumerable<CodeInstruction> instructions)
    {
        var code = instructions.ToList();
        int Call(string type) => code.FindIndex(i => i.Calls(AccessTools.Method(Ui("Hud." + type), "Draw")));
        int end = Call("CommandDock"), mid = Call("SquadDock");
        if (mid < 0 || end <= mid) return code;
        int start = code.FindLastIndex(mid, i => i.LoadsField(AccessTools.Field(Ui("Hud.HudComposer"), "_squad"))) - 1;
        if (start < 0 || code[start].opcode != OpCodes.Ldarg_0 ||
            code[mid + 1].opcode != OpCodes.Ldarg_0)
            return code;
        var block = code.GetRange(mid + 1, end - mid);
        code.RemoveRange(mid + 1, end - mid);
        code.InsertRange(start, block);
        return code;
    }

    private static IEnumerable<CodeInstruction> CommandSize(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var op in instructions)
        {
            yield return op;
            if (op.opcode == OpCodes.Ldc_R4 && op.operand is 248f or 204f)
            {
                yield return new(OpCodes.Call, AccessTools.Method(typeof(NativeHud), nameof(WithNavigationRow)));
            }
            if (op.opcode == OpCodes.Ldc_R4 && op.operand is 498f)
                yield return new(OpCodes.Call, AccessTools.Method(typeof(NativeHud), nameof(CommandWidth)));
        }
    }

    private static bool Horizontal => Settings.Command is "Horizontal" or "Compact";
    private static float WithNavigationRow(float height) => height + (Horizontal ? 30 : 0);
    private static float CommandWidth(float original) => Settings.Command == "Compact" ? 432 : original;

    private static IEnumerable<CodeInstruction> InspectorSize(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var op in instructions)
        {
            yield return op;
            if (op.operand is MethodInfo { Name: "Lead" })
                yield return new(OpCodes.Call, AccessTools.Method(typeof(NativeHud), nameof(Preview)));
            if (op.opcode == OpCodes.Ldc_R4 && op.operand is 428f)
                yield return new(OpCodes.Call, AccessTools.Method(typeof(NativeHud), nameof(InspectorWidth)));
        }
    }

    private static CharacterSnapshot? preview;
    private static bool character;
    private static CharacterSnapshot? Preview(CharacterSnapshot? lead)
    {
        character = (preview ?? lead) != null;
        return preview ?? lead;
    }

    private static float InspectorWidth(float original) => tabs && Settings.Inspector != "Native" && character ? 236 : original;
    private static void InspectorCache(object canvas, object player, float baseScale, ref bool cacheAllowed, ref bool cleanBars)
    {
        if (NativeArtwork.Fallout) cleanBars=true;
        scale = baseScale;
        if (compass)
        {
            var dock = layout.GetOrCreate("nue-Compass", new HudDockPlacement { Anchor = HudAnchor.TopCenter, OffsetY = 6 });
            var rect = dock.ResolveRect(width, height, 490, 36, scale);
            editableDocks["Compass"] = (rect, dock);
            if (dock.Visible)
            {
                if (NativeArtwork.Skin(canvas,true) is {} skin) skin.CompassCase(rect,scale*dock.Scale);
                else Panel(canvas, rect);
                NativeArtwork.Compass(player, canvas, rect, scale*dock.Scale);
            }
        }
        character = false;
        preview = hover && !OverviewInventory.CoversHud && !OverviewInventory.OpenOverview(player) ? NativeSubject.Hover(player) : null;
        cacheAllowed = false; // Health arrows continue pulsing between simulation ticks.
    }

    internal static bool Tab(object canvas, ulong id, UiRect rect, string label, bool selected) =>
        Button.Invoke(canvas, ButtonHasSilent
            ? [id, rect, label, selected, false, false, 11f, true, null, false]
            : [id, rect, label, selected, false, false, 11f, true, null]) is true;

    internal static void Panel(object canvas, UiRect r) =>
        Plate.Invoke(canvas, [r, -1f, default(System.Numerics.Vector2), null, true]);

    private static IEnumerable<CodeInstruction> Divider(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var op in instructions)
        {
            yield return op;
            if (op.opcode == OpCodes.Ldc_R4 && op.operand is 192f)
                yield return new(OpCodes.Call, AccessTools.Method(typeof(NativeHud), nameof(ColumnWidth)));
        }
    }

    private static float ColumnWidth(float width) => Settings.Inspector == "Native" ? width : 236;

    private static CharacterId? observed;
    private static float lastHealth;
    private static long alertUntil;
    private static void Inspector(object canvas, CharacterSnapshot lead, ref UiRect bodyR, float s)
    {
        inspector = bodyR;
        if (Settings.Inspector != "Tabbed") return;
        float h = 25 * s;
        var tab = new UiRect(bodyR.X, Settings.BottomTabs ? bodyR.Y + bodyR.Height - h : bodyR.Y, bodyR.Width / 2, h);
        if (Settings.InjuryHealth && preview == null)
        {
            float health = lead.HealthParts.Sum(p => p.Flesh - p.Stun);
            if (observed != lead.Id) alertUntil = 0;
            else if (health < lastHealth - .1f) alertUntil = Environment.TickCount64 + 5000;
            observed = lead.Id;
            lastHealth = health;
        }
        stats = Settings.LastStats && (!Settings.InjuryHealth || preview != null || Environment.TickCount64 >= alertUntil);
        var right = tab with { X = tab.X + tab.Width };
        var pointer = (Vector2)Pointer.GetValue(Input.GetValue(canvas))!;
        bool leftTab = Tab(canvas, 0x4e554501, tab, "Health", !stats);
        bool rightTab = Tab(canvas, 0x4e554502, right, "Stats", stats);
        if (Settings.HoverTabs && snapshot == null && !OverviewInventory.CoversHud)
        {
            leftTab |= tab.Contains(pointer.X, pointer.Y);
            rightTab |= right.Contains(pointer.X, pointer.Y);
        }
        if (leftTab || rightTab)
        {
            alertUntil = 0;
            stats = rightTab;
            if (stats != Settings.LastStats)
            {
                Settings.LastStats = stats;
                if (snapshot == null) Preferences.Save();
            }
        }
        bodyR = bodyR with { Y = bodyR.Y + (Settings.BottomTabs ? 0 : h), Height = bodyR.Height - h };
        inspector = bodyR;
    }

    private static bool Stats(object canvas, ref UiRect r, ref float s)
    {
        if (Settings.Inspector != "Tabbed") return true;
        r = inspector;
        return stats;
    }

    private static bool Health(ref UiRect r)
    {
        if (Settings.Inspector == "Native") return true;
        r = inspector;
        return !ShowingStats;
    }


    private static void CommandCache(float baseScale, ref bool cacheAllowed)
    {
        scale = baseScale;
        cacheAllowed = false;
    }

    private static void Command(object canvas, object player, ref UiRect r, float s)
    {
        NativeArtwork.SetPlayer(player);
        float offset = WithNavigationRow(0)*s;
        r = r with { Y = r.Y + offset, Height = r.Height - offset };
        command = r;
        commandScale = s;
        integrated = Settings.Command == "Integrated" || Horizontal;
    }

    private static IEnumerable<CodeInstruction> CommandDividers(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var op in instructions)
        {
            yield return op;
            if (op.operand is MethodInfo {Name:"get_PlateRim"} or FieldInfo {Name:"PlateRim"})
                yield return new(OpCodes.Call,AccessTools.Method(typeof(NativeHud),nameof(CommandRim)));
        }
    }

    private static Vector4 CommandRim(Vector4 color) => NativeArtwork.Fallout || Settings.Command=="Compact" ? Vector4.Zero : color;

    private static bool Jobs(object canvas, ref UiRect r, ref float s)
    {
        if (Horizontal) r = r with { X = r.X - 58*s, Width = r.Width + 58*s };

        if (!integrated) return true;
        float h = 26 * s;
        var tab = new UiRect(r.X + 8*s, r.Y + 3*s, r.Width/2 - 9*s, h - 3*s);
        if (Tab(canvas, 0x4e554503, tab, "Squad", !jobs)) jobs = false;
        if (Tab(canvas, 0x4e554504, tab with { X = r.X + r.Width/2 }, "Jobs", jobs)) jobs = true;
        r = r with { Y = r.Y + h, Height = r.Height - h };
        if (jobs) return true;
        squad = new(r.X + 6*s, r.Y + 2*s, r.Width - 12*s, r.Height - (Grid ? 4 : 43)*s);
        return true;
    }

    private static bool ShowSquad() => integrated && !jobs;

    // Skip only the scrollable job list. Keep the native field actions and their input handlers.
    private static IEnumerable<CodeInstruction> JobList(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        // Route at the call site so JIT inlining of ForgedButton cannot leave
        // the field actions in their original row. Older clients omit silent.
        for (int i=code.Count-1;i>=0;i--)
        {
            if (!code[i].Calls(Button)) continue;
            code[i].opcode=OpCodes.Call;
            code[i].operand=AccessTools.Method(typeof(NativeHud),nameof(FieldButton));
            if (!ButtonHasSilent) code.Insert(i,new CodeInstruction(OpCodes.Ldc_I4_0));
        }
        // Both Selected() and Lead() converge at the character store. Branch
        // immediately afterwards, before the job count is left on the stack
        // across Scroll(). The field actions still need the stored character.
        int lead = code.FindIndex(op => op.operand is MethodInfo { Name: "Lead" });
        int start = lead + 2;
        int bar = code.FindIndex(op => op.operand is MethodInfo { Name: "Scrollbar" });
        if (lead < 0 || bar <= start || bar+1 >= code.Count || !code[start-1].IsStloc() ||
            !code[start].IsLdloc() || !Equals(code[start-1].operand, code[start].operand) ||
            code[bar].operand is not MethodInfo scrollbar || scrollbar.ReturnType != typeof(void)) return code;
        var end = generator.DefineLabel();
        code[bar+1].labels.Add(end);
        code.InsertRange(start, new CodeInstruction[] {
            new(OpCodes.Call, AccessTools.Method(typeof(NativeHud), nameof(ShowSquad))),
            new(OpCodes.Brtrue, end)
        });
        return code;
    }

    private static void Squad(object __instance, object player, ref HudDockPlacement placement, ref bool cacheAllowed,
        ref bool solidDock, ref string tabMode)
    {
        NativeArtwork.SetPlayer(player);
        if (!integrated) return;
        cacheAllowed = false;
        solidDock = false;
        tabMode = "bottom";
        // Leave room for a second squad tab even for one large portrait.
        float ratio = Settings.Command == "Compact" ? .64f : .75f;
        float unit = commandScale * ratio;
        placement = new HudDockPlacement
        {
            Anchor = HudAnchor.TopLeft, Visible = !jobs, Scale = unit / scale,
            OffsetX = squad.X / scale, OffsetY = squad.Y / scale,
            Width = squad.Width / unit, Height = squad.Height / unit
        };
        if (jobs) AccessTools.Property(__instance.GetType(), "LastBounds").SetValue(__instance, default(UiRect));
    }

    private static bool Grid => OrderMode == "Grid";
    private static readonly string[] Short = ["BLK","HLD","PSV","JOB","RNG","TNT","SNK","RSC","MED","PRP"];
    private static readonly MethodInfo KitId = AccessTools.Method(Ui("Kit.KitMotion"), "Id",
        [typeof(uint), typeof(int), typeof(int)]);
    private static ulong Id(uint scope, int index) => (ulong)KitId.Invoke(null, [scope, index, 0])!;
    private static readonly Dictionary<ulong,int> NavIds = Enumerable.Range(0,6).ToDictionary(i => Id(816,i));
    private static readonly Dictionary<ulong,int> OrderIds = Enumerable.Range(0,10)
        .ToDictionary(i => i < 7 ? Id(832,i) : Id(928,i-7));

    private static bool Stance(ulong id, ref UiRect r, ref string label) => Arrange(id, ref r, ref label);
    private static readonly MethodInfo Toggle=AccessTools.Method(Ui("Kit.KitCanvas"),"StanceToggle");
    private static bool FieldButton(object canvas,ulong id,UiRect r,string label,bool selected,
        bool danger,bool disabled,float fontSize,bool uppercase,string? tooltip,bool silent)
    {
        if (Grid && OrderIds.TryGetValue(id,out int index) && index>=7)
            return Toggle.Invoke(canvas,[id,r,label,selected,disabled,tooltip]) is true;
        return Button.Invoke(canvas,ButtonHasSilent
            ? [id,r,label,selected,danger,disabled,fontSize,uppercase,tooltip,silent]
            : [id,r,label,selected,danger,disabled,fontSize,uppercase,tooltip]) is true;
    }

    private static bool ActionButton(ulong id, ref UiRect r, ref string label)
    {
        if (Horizontal && command.Width > 0 && NavIds.TryGetValue(id, out int nav))
        {
            float w = command.Width/6;
            r = new(command.X + nav*w, command.Y - 30*commandScale, w - 2*commandScale, 26*commandScale);
            return true;
        }
        if (!OrderIds.TryGetValue(id, out int index) || index < 7) return true;
        return Arrange(id, ref r, ref label);
    }

    private static bool Arrange(ulong id, ref UiRect r, ref string label)
    {
        if (command.Width <= 0 || !OrderIds.TryGetValue(id, out int i)) return true;
        if (Settings.Icons && NativeArtwork.HasIcon(i)) label = "";
        else if (OrderMode is "Grid" or "Short") label = Short[i];
        float s = commandScale;
        float x = command.X + (Horizontal ? 0 : 58*s);
        float y = command.Y;
        if (Grid)
            r = new(x + (4 + i%2*55)*s, y + (6 + i/2*32)*s, 53*s, 29*s);
        else if (Horizontal && i < 7)
            r = new(x + 8*s, y + (8 + i*23)*s, 100*s, 20*s);
        return true;
    }

    private static void OrderArt(object __instance, ulong id, UiRect r, bool __3, bool __runOriginal)
    {
        if (!__runOriginal || command.Width <= 0 || !OrderIds.TryGetValue(id, out int i)) return;
        var pointer = (Vector2)Pointer.GetValue(Input.GetValue(__instance))!;
        NativeArtwork.Order(__instance, i, r, __3, r.Contains(pointer.X, pointer.Y));
    }

    private static bool Run(object canvas, ref UiRect runR, ref float s)
    {
        if (Horizontal) runR = runR with { X = runR.X - 58*s };
        return true;
    }
    private static readonly Type Editable = AccessTools.Inner(Ui("Hud.HudEditOverlay"), "EditableDock");
    private static readonly PropertyInfo DockId = AccessTools.Property(Editable, "Id");
    private static readonly ConstructorInfo? DockConstructor = Editable.GetConstructors().FirstOrDefault(c =>
    {
        var p = c.GetParameters();
        return p.Length >= 4 && p[0].ParameterType == typeof(string) && p[1].ParameterType == typeof(string)
            && p[2].ParameterType == typeof(UiRect) && p[3].ParameterType == typeof(HudDockPlacement)
            && p.Skip(4).All(arg => arg.HasDefaultValue);
    });
    private static readonly object?[] DockDefaults = DockConstructor?.GetParameters().Skip(4)
        .Select(arg => arg.DefaultValue).ToArray() ?? [];
    private static void EditDocks(object docks)
    {
        if (docks is not IList list || list.IsReadOnly || list.IsFixedSize) return;
        bool normal = false;
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var id = (string?)DockId.GetValue(list[i]);
            if (id == "right-command") normal = true;
            if (integrated && id == "squad") list.RemoveAt(i);
        }
        if (!normal || DockConstructor == null) return;
        foreach (var (name, dock) in editableDocks)
            list.Add(DockConstructor.Invoke(["nue-" + name, name, dock.Bounds, dock.Placement, .. DockDefaults]));
    }
}
