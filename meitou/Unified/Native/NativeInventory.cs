using System.Numerics;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Meitou.Data.Characters;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Modding;
using Meitou.Simulation;

namespace Nue.Unified;

// The equipment and grid stay in their native window, with a separate preview
// attached to whichever side has room. No replacement inventory layouts.
internal static partial class NativeInventory
{
    private static Type Game(string name) => typeof(IMod).Assembly.GetType("Meitou.Game." + name, true)!;
    private static readonly Type Feed = Game("Host.WorldSync.CharacterFeed");
    private static readonly Type Render = Game("Rendering.Characters.CharacterRenderer");
    private static readonly FieldInfo Host = AccessTools.Field(Feed, "<host>P");
    private static readonly PropertyInfo Active = AccessTools.Property(Game("GameHost"), "ActiveCharacters");
    private static readonly PropertyInfo Stage = AccessTools.Property(Render, "StageRequest");
    private static readonly PropertyInfo StageView = AccessTools.Property(Render, "StageView");
    private static readonly PropertyInfo Picture = AccessTools.Property(Render, "StageTexture");
    private static readonly MethodInfo Draw = AccessTools.Method(Render, "DrawStage");
    private static readonly MethodInfo Resolve = AccessTools.Method(Render, "ResolveStage");
    private static readonly PropertyInfo Inventory = AccessTools.Property(Game("PlayerInterface"), "InventoryWindows");
    private static readonly MethodInfo Owner = AccessTools.Method(Inventory.PropertyType, "WindowCharacter");
    private static readonly PropertyInfo Renderer = AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"), "Renderer");
    private static readonly MethodInfo Texture = AccessTools.Method(Renderer.PropertyType, "Texture");
    private static readonly MethodInfo Text = AccessTools.Method(NativeHud.Ui("Kit.KitCanvas"), "DrawCenteredText");
    private static readonly PropertyInfo Input = AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"), "Input");
    private static readonly MethodInfo Hit = AccessTools.Method(Input.PropertyType, "RegisterHitArea");
    private static readonly FieldInfo Width = AccessTools.Field(Game("PlayerInterface"), "Width");
    private static readonly FieldInfo Height = AccessTools.Field(Game("PlayerInterface"), "Height");
    private static readonly MethodInfo Edit = AccessTools.Method(NativeHud.Ui("Kit.KitCanvas"), "EditableLabel");
    private static readonly MethodInfo Fit = AccessTools.Method(Renderer.PropertyType, "FitText");
    private static readonly MethodInfo ItemName = AccessTools.Method(Game("PlayerInterface"), "ShownItemName");
    private static readonly PropertyInfo Editing = AccessTools.Property(Input.PropertyType, "EditingId");
    private static readonly PropertyInfo Buffer = AccessTools.Property(Input.PropertyType, "EditBuffer");
    private static bool gear;
    private static int page;
    private static string query = "";
    private static readonly List<UiRect> Windows = [];
    private static UiRect inventory;
    private static CharacterId? lastOwner;
    private static CharacterSnapshot? subject;
    private static object? renderer;
    private static EditorStageRequest? request;
    private static SampledTexture? image;
    private static float yaw = .12f, zoom = 1;
    private static int pixelWidth, pixelHeight;

    internal static void Install(ModContext context)
    {
        EquipmentLayout.Install(context);
        var windows = NativeHud.Ui("Hud.MeitouInventoryWindows");
        HarmonyMethod Patch(string name) => new(typeof(NativeInventory), name);
        context.Harmony.Patch(AccessTools.Method(windows, "Draw"), prefix: Patch(nameof(Begin)), postfix: Patch(nameof(Panel)));
        context.Harmony.Patch(AccessTools.Method(windows, "DrawScreen"), transpiler: Patch(nameof(ObserveBounds)));
        context.Harmony.Patch(AccessTools.Method(Feed, "FillDrawList"), postfix: Patch(nameof(Prepare)));
        context.Harmony.Patch(AccessTools.Method(Render, "StageCamera"), postfix: Patch(nameof(FrameAvatar)));
        context.Harmony.Patch(AccessTools.Method(Render, "DrawPortraits"), postfix: Patch(nameof(Paint)));
    }

    private static bool limbsVisible;
    private static void Begin()
    {
        limbsVisible = false;
        Windows.Clear();
        inventory = default;
    }

    private static IEnumerable<CodeInstruction> ObserveBounds(IEnumerable<CodeInstruction> instructions)
    {
        bool captured = false;
        foreach (var op in instructions)
        {
            yield return op;
            if (captured || op.operand is not MethodInfo { Name: "get_Bounds" } getter || getter.ReturnType != typeof(UiRect)) continue;
            captured = true;
            yield return new(OpCodes.Dup);
            yield return new(OpCodes.Ldarg_2);
            yield return new(OpCodes.Call, AccessTools.Method(typeof(NativeInventory), nameof(Remember)));
        }
    }

    private static void Remember(UiRect bounds, string screen)
    {
        Windows.Add(bounds);
        if (screen == "inventory") inventory = bounds;
        if (screen == "limbs") limbsVisible = true;
    }

    private static void Panel(object canvas, object player, float baseScale)
    {
        if (inventory.Width <= 0 || Owner.Invoke(Inventory.GetValue(player), ["inventory"]) is not
            CharacterSnapshot { Animal: false, Appearance: not null } owner)
        {
            subject = null;
            query = "";
            page = 0;
            image = null;
            return;
        }
        EquipmentLayout.OpenLimbs(Inventory.GetValue(player)!, owner, limbsVisible);
        if (lastOwner != owner.Id)
        {
            image = null;
            lastOwner = owner.Id;
            poseRig = null;
            framePoints = null;
            PreviewPose.Reset();
            yaw = .12f;
            zoom = 1;
        }
        subject = null;
        float s = baseScale;
        float width = Convert.ToSingle(Width.GetValue(player)), height = Convert.ToSingle(Height.GetValue(player));
        float gap = 5*s;
        float h = MathF.Min(inventory.Height, height - gap*2);
        float y = Math.Clamp(inventory.Y, 0, Math.Max(0,height-h));
        float left = inventory.X, right = inventory.X + inventory.Width;
        float leftLimit = 0, rightLimit = width;
        foreach (var win in Windows)
        {
            if (win.Y >= y+h || win.Y+win.Height <= y) continue;
            if (win.X + win.Width <= left) leftLimit = Math.Max(leftLimit, win.X+win.Width);
            if (win.X >= right) rightLimit = Math.Min(rightLimit, win.X);
        }
        bool onLeft = left-leftLimit >= Math.Min(230*s, rightLimit-right);
        float w = Math.Min(230*s, (onLeft ? left-leftLimit : rightLimit-right) - 2*gap);
        float x = onLeft ? left-w-gap : right+gap;
        if (w < 110*s)
        {
            // Adjacent trade/bag windows can occupy both edges. Look beyond them.
            left = Windows.Min(win => win.X);
            right = Windows.Max(win => win.X + win.Width);
            w = Math.Min(230*s, Math.Max(left, width-right)-2*gap);
            x = left > width-right ? left-w-gap : right+gap;
        }
        if (w < 110*s || h < 180*s) return;
        var box = new UiRect(x, y, w, h);
        Hit.Invoke(Input.GetValue(canvas), [box]);
        NativeHud.Panel(canvas, box);
        var tab = new UiRect(box.X+4*s, y+4*s, w/2-5*s, 25*s);
        if (NativeHud.Tab(canvas,0x4e554554,tab,"3D",!gear)) gear = false;
        if (NativeHud.Tab(canvas,0x4e554555,tab with { X = tab.X+w/2 },"Gear",gear)) gear = true;
        if (gear)
        {
            Equipment(canvas, player, owner, box, s);
            return;
        }
        subject = owner;
        var mode = new UiRect(box.X+5*s, y+h-68*s, w/2-6*s, 27*s);
        if (NativeHud.Tab(canvas,0x4e55455a,mode,"Idle",!PreviewPose.Guard)) PreviewPose.Guard = false;
        if (NativeHud.Tab(canvas,0x4e55455b,mode with { X = mode.X+w/2 },"Stance",PreviewPose.Guard)) PreviewPose.Guard = true;
        float viewH = Math.Min(h-105*s, (w-12*s)*2.2f);
        var view = new UiRect(box.X+6*s, y+31*s+(h-105*s-viewH)/2, w-12*s, viewH);
        pixelWidth = Math.Clamp((int)view.Width,64,768);
        pixelHeight = Math.Clamp((int)view.Height,128,1536);
        if (image is {} sampled)
            Texture.Invoke(Renderer.GetValue(canvas), [sampled, view, new Vector4(0,0,1,1), Vector4.One, 0f, true, null, 0f, 0f, 0f, 0f]);
        float step = (w-10*s)/4;
        bool Button(int i,string label) => NativeHud.Tab(canvas,0x4e554550UL+(ulong)i,
            new(box.X+5*s+step*i,y+h-36*s,step-2*s,29*s),label,false);
        if (Button(0,"<")) yaw -= MathF.PI/8;
        if (Button(1,"-")) zoom = Math.Min(1.4f,zoom+.1f);
        if (Button(2,"+")) zoom = Math.Max(.55f,zoom-.1f);
        if (Button(3,">")) yaw += MathF.PI/8;
    }

    private static void Equipment(object canvas, object player, CharacterSnapshot owner, UiRect box, float s)
    {
        const ulong search = 0x4e554556;
        var input = Input.GetValue(canvas);
        var field = new UiRect(box.X+8*s,box.Y+34*s,box.Width-44*s,26*s);
        var ink = new Vector4(.94f,.84f,.66f,1);
        void Label(string value, UiRect r, float size)
        {
            string fit = (string)Fit.Invoke(Renderer.GetValue(canvas),[value,r.Width,size*s,0f,false])!;
            Text.Invoke(canvas,[fit,r,size*s,ink,0f,false]);
        }
        if (Edit.Invoke(canvas,[search,field,query,true,12f,null]) is string committed) query = committed.Trim();
        bool editing = Editing.GetValue(input) is ulong id && id == search;
        string match = editing ? (string)Buffer.GetValue(input)! : query;
        if (!editing && query.Length == 0) Label("Search items",field,11);
        if (NativeHud.Tab(canvas,0x4e554557,new(field.X+field.Width,field.Y,28*s,field.Height),"X",false))
        {
            AccessTools.Method(Input.PropertyType,"CancelEdit").Invoke(input,null);
            query = match = "";
        }
        if (editing) page = 0;
        var rows = new List<(string Name,string Slot)>();
        if (owner.ItemGrid is {} grid)
        {
            foreach (var item in grid.Items)
            {
                bool stored = item.Section is "main" or "backpack_content";
                if (stored && match.Length == 0) continue;
                string name = (string?)ItemName.Invoke(player,[item.Record,item.Name,item.ModTag]) ?? item.Name;
                string slot = item.Section.Replace('_',' ');
                if (name.Contains(match,StringComparison.OrdinalIgnoreCase) || slot.Contains(match,StringComparison.OrdinalIgnoreCase))
                    rows.Add((name,slot + (item.Quantity > 1 ? $" x{item.Quantity}" : "")));
            }
        }
        int count = Math.Max(1,(int)((box.Height/s-107)/40));
        int pages = Math.Max(1,(rows.Count+count-1)/count);
        page = Math.Clamp(page,0,pages-1);
        var row = new UiRect(box.X+5*s,box.Y+65*s,box.Width-10*s,19*s);
        if (rows.Count == 0) Label(match.Length == 0 ? "No equipment" : "No matches",row,11);
        foreach (var item in rows.Skip(page*count).Take(count))
        {
            Label(item.Name,row,12);
            Label(item.Slot,row with { Y = row.Y+18*s },10);
            row = row with { Y = row.Y+40*s };
        }
        var prev = new UiRect(box.X+5*s,box.Y+box.Height-35*s,28*s,28*s);
        if (NativeHud.Tab(canvas,0x4e554558,prev,"<",false)) page = (page+pages-1)%pages;
        if (NativeHud.Tab(canvas,0x4e554559,prev with { X = box.X+box.Width-33*s },">",false)) page = (page+1)%pages;
        Label($"{page+1}/{pages}",prev with { X = box.X+34*s, Width = box.Width-68*s },11);
    }

    private static void Prepare(object __instance, CharacterDrawList list)
    {
        var host = Host.GetValue(__instance)!;
        var next = Active.GetValue(host);
        if (!ReferenceEquals(renderer,next)) image = null;
        renderer = next;
        if (renderer == null) return;
        if (request != null && Equals(Stage.GetValue(renderer),request)) Stage.SetValue(renderer,null);
        request = null;
        if (subject is not { Appearance: {} look } c || Stage.GetValue(renderer) != null)
        {
            image = null;
            return;
        }
        long key = long.MinValue + ((long)(uint)c.Id.Slot << 32) + (uint)c.Id.Generation;
        var pose = PreviewPose.Sample(host, c, out bool drawn, out bool back);
        list.Items.Add(new CharacterInstance(key,look,c.Position,0,pose)
            { Hidden = true, FullRateAnimation = true, Scale = c.Scale, Build = c.Build,
              WeaponDrawn = drawn, BackDrawn = back });
        if (pixelWidth <= 0 || pixelHeight <= 0) return;
        request = new EditorStageRequest(key,pixelWidth,pixelHeight,yaw,.09f,54*Math.Max(1,c.Scale)*zoom,false,.66f,0);
        Stage.SetValue(renderer,request);
    }

    private static void Paint(object __instance)
    {
        if (request == null || renderer != __instance || !Equals(Stage.GetValue(renderer),request)) return;
        float previous = PreviewStudio.Background;
        try
        {
            PreviewStudio.Background = -1;
            Draw.Invoke(renderer,null);
            Resolve.Invoke(renderer,null);
            if (StageView.GetValue(renderer) != null && Picture.GetValue(renderer) is ValueTuple<GpuTexture,SampledTexture> pair) image = pair.Item2;
        }
        finally
        {
            PreviewStudio.Background = previous;
            Stage.SetValue(renderer,null);
            request = null;
        }
    }
}
