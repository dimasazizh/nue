using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Characters;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Modding;
using Meitou.Simulation;

namespace Nue.Unified;

internal sealed partial class NativeInventory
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
    private static readonly MethodInfo Meter = AccessTools.Method(Renderer.PropertyType, "Rect");
    private static readonly MethodInfo Texture = AccessTools.Method(Renderer.PropertyType, "Texture");
    private static readonly MethodInfo Text = AccessTools.Method(NativeHud.Ui("Kit.KitCanvas"), "DrawCenteredText");
    private static readonly PropertyInfo Input = AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"), "Input");
    private static readonly MethodInfo Edit = AccessTools.Method(NativeHud.Ui("Kit.KitCanvas"), "EditableLabel");
    private static readonly MethodInfo Fit = AccessTools.Method(Renderer.PropertyType, "FitText");
    private static readonly MethodInfo ItemName = AccessTools.Method(Game("PlayerInterface"), "ShownItemName");
    private static readonly PropertyInfo Editing = AccessTools.Property(Input.PropertyType, "EditingId");
    private static readonly PropertyInfo Buffer = AccessTools.Property(Input.PropertyType, "EditBuffer");
    private static readonly NativeInventory primary = new(), partner = new();
    internal static readonly Dictionary<string,UiRect> AnimalAreas = [];
    private static readonly Dictionary<string,UiRect> windows = [];
    private readonly PreviewPose poseState = new();
    private bool swamp, stats;
    private int page;
    private string query = "";
    private ulong Id => ReferenceEquals(this,primary) ? 0x4e554550UL : 0x4e555550UL;
    private CharacterId? lastOwner;
    private CharacterSnapshot? subject;
    private object? renderer;
    private EditorStageRequest? request;
    private SampledTexture? image;
    private float yaw = .12f, zoom = 1;
    private int pixelWidth, pixelHeight;

    internal static void Install(ModContext context)
    {
        data=context.Data;
        EquipmentLayout.Install(context);
        var windows = NativeHud.Ui("Hud.MeitouInventoryWindows");
        HarmonyMethod Patch(string name) => new(typeof(NativeInventory), name);
        context.Harmony.Patch(AccessTools.Method(windows, "Draw"), prefix: Patch(nameof(Begin)), postfix: Patch(nameof(Panel)));
        context.Harmony.Patch(AccessTools.Method(windows, "DrawScreen"), prefix: Patch(nameof(ObserveBounds)));
        context.Harmony.Patch(AccessTools.Method(Feed, "FillDrawList"), postfix: Patch(nameof(Prepare)));
        context.Harmony.Patch(AccessTools.Method(Render, "StageCamera"), postfix: Patch(nameof(FrameAvatar)));
        context.Harmony.Patch(AccessTools.Method(Render, "DrawPortraits"), postfix: Patch(nameof(Paint)));
        context.Harmony.Patch(AccessTools.Method(Render,"GatherPortraitKeys"),postfix: Patch(nameof(IncludePartnerPose)));
        context.Harmony.Patch(AccessTools.Method(Render,"Dispose"),prefix: Patch(nameof(ReleasePartnerTargets)));
    }

    private static readonly MethodInfo RegisterOverlay = AccessTools.Method(Input.PropertyType, "RegisterOverlayHitArea");

    // DrawScreen gives the underlying inventory window pointer ownership. Claim only
    // interactive additions, leaving native slots, title dragging and close controls alone.
    private static bool InventoryButton(object canvas, ulong id, UiRect rect, string label, bool selected)
    {
        RegisterOverlay.Invoke(Input.GetValue(canvas), [rect]);
        return NativeHud.Tab(canvas,id,rect,label,selected);
    }

    private static void Begin() => windows.Clear();

    private static void ObserveBounds(string screenId, IReadOnlyList<UiControl> controls)
    {
        if (controls.FirstOrDefault(c=>c.Type=="Window") is {} root)
            windows[screenId]=root.Bounds;
    }

    private static void Panel(object canvas, object player)
    {
        primary.Show(canvas,player,"inventory");
        partner.Show(canvas,player,"loot");
    }

    private void Show(object canvas, object player, string screen)
    {
        subject = null;
        if (!windows.TryGetValue(screen,out var inventory) || inventory.Width<=0 ||
            Owner.Invoke(Inventory.GetValue(player),[screen]) is not CharacterSnapshot owner)
        {
            query = "";
            page = 0;
            image = null;
            return;
        }
        if (lastOwner != owner.Id)
        {
            image = null;
            lastOwner = owner.Id;
            selectedPart=null;
            query="";
            page=0;
            poseRig = null;
            framePoints = null;
            poseState.Reset();
            yaw = .12f;
            zoom = 1;
        }
        bool right = screen=="loot";
        if (owner.Animal)
        {
            if (AnimalAreas.TryGetValue(screen,out var area))
            {
                float a=area.Height/EquipmentLayout.WindowHeight;
                var search=new UiRect(area.X,area.Y,area.Width*.62f,38*a);
                var results=new UiRect(area.X+area.Width*.67f,area.Y+area.Height*.51f,area.Width*.33f,area.Height*.48f);
                Equipment(canvas,player,owner,results,search,a,false);
            }
            return;
        }
        float s=inventory.Width/EquipmentLayout.WindowWidth;
        float x=inventory.X+(right ? EquipmentLayout.WindowWidth-380 : 12)*s, y=inventory.Y, w=368*s;
        var box=new UiRect(x,y+44*s,w,inventory.Height-55*s);
        var field=new UiRect(inventory.X+(right ? 360 : 395)*s,y+47*s,(EquipmentLayout.InfoX-415)*s,30*s);
        var info=new UiRect(inventory.X+(right ? 14 : EquipmentLayout.InfoX)*s,y+208*s,340*s,EquipmentLayout.InfoHeight*s);
        bool bag=windows.ContainsKey(right ? "loot-bag" : "bag");
        if (owner.ItemGrid is {BagWidth:>0,BagHeight:>0} &&
            InventoryButton(canvas,Id+15,info with {Y=y+(EquipmentLayout.WindowHeight-41)*s,Height=29*s},bag?"Character inspector":"Open bag",false))
            EquipmentLayout.ToggleBag.Invoke(Inventory.GetValue(player),[owner]);
        bool searching=Equipment(canvas,player,owner,info,field,s,bag);
        Vitals(canvas,player,owner,box,s);
        if (searching) return;
        subject = owner;
        var mode=new UiRect(x,y+77*s,w/3-2*s,27*s);
        if (InventoryButton(canvas,Id+10,mode,"Idle",!poseState.Guard)) poseState.Guard=false;
        if (InventoryButton(canvas,Id+11,mode with {X=x+w/3},"Stance",poseState.Guard)) poseState.Guard=true;
        if (InventoryButton(canvas,Id+12,mode with {X=x+2*w/3},swamp?"Swamp":"Desert",false)) swamp=!swamp;
        var view=new UiRect(x,y+110*s,w,EquipmentLayout.PreviewHeight*s);
        Orbit(canvas,view);
        NativeArtwork.Landscape(canvas,player,view,swamp);
        pixelWidth = Math.Clamp((int)view.Width,64,768);
        pixelHeight = Math.Clamp((int)view.Height,128,1536);
        if (image is {} sampled)
            Texture.Invoke(Renderer.GetValue(canvas), [sampled, view, new Vector4(0,0,1,1), Vector4.One, 0f, true, null, 0f, 0f, 0f, 0f]);
        float step = (w-10*s)/4;
        bool Button(int i,string label) => InventoryButton(canvas,Id+(ulong)i,
            new(box.X+5*s+step*i,y+(114+EquipmentLayout.PreviewHeight)*s,step-2*s,29*s),label,false);
        if (Button(0,"<")) yaw -= MathF.PI/8;
        if (Button(1,"-")) zoom = Math.Min(1.4f,zoom+.1f);
        if (Button(2,"+")) zoom = Math.Max(.55f,zoom-.1f);
        if (Button(3,">")) yaw += MathF.PI/8;
    }

    private static readonly MethodInfo Interact=AccessTools.Method(Input.PropertyType,"Interact"),
        ConsumeWheel=AccessTools.Method(Input.PropertyType,"ConsumeWheel");
    private static readonly PropertyInfo Pointer=AccessTools.Property(Input.PropertyType,"Pointer"),
        DragOrigin=AccessTools.Property(Input.PropertyType,"DragOrigin"),
        ActiveId=AccessTools.Property(Input.PropertyType,"ActiveId"),
        JustPressed=AccessTools.Property(Input.PropertyType,"LeftJustPressed");
    private float dragYaw;

    private void Orbit(object canvas,UiRect view)
    {
        var input=Input.GetValue(canvas);
        RegisterOverlay.Invoke(input,[view]);
        float steps=(float)ConsumeWheel.Invoke(input,[view])!;
        zoom=Math.Clamp(zoom-.1f*steps,.55f,1.4f);
        ulong handle=Id+16;
        bool captured=ActiveId.GetValue(input) is ulong previous && previous==handle;
        Interact.Invoke(input,[handle,view,"Drag to rotate, scroll to zoom",false,true]);
        if (!captured && (ActiveId.GetValue(input) is not ulong active || active!=handle)) return;
        if (JustPressed.GetValue(input) is true) dragYaw=yaw;
        var start=(Vector2)DragOrigin.GetValue(input)!;
        var now=(Vector2)Pointer.GetValue(input)!;
        yaw=dragYaw+(now.X-start.X)*MathF.Tau/view.Width;
    }

    private bool Equipment(object canvas, object player, CharacterSnapshot owner, UiRect box, UiRect field, float s, bool bag)
    {
        ulong search = Id+6;
        var input = Input.GetValue(canvas);
        NativeHud.Panel(canvas,field);
        var ink = new Vector4(.94f,.84f,.66f,1);
        void Label(string value, UiRect r, float size)
        {
            string fit = (string)Fit.Invoke(Renderer.GetValue(canvas),[value,r.Width,size*s,0f,false])!;
            Text.Invoke(canvas,[fit,r,size*s,ink,0f,false]);
        }
        field=field with {Width=field.Width-30*s};
        RegisterOverlay.Invoke(input,[field]);
        if (Edit.Invoke(canvas,[search,field,query,true,12f,null]) is string committed) query = committed.Trim();
        bool editing = Editing.GetValue(input) is ulong id && id == search;
        string match = editing ? (string)Buffer.GetValue(input)! : query;
        if (!editing && query.Length == 0) Label("Search items",field,11);
        if (InventoryButton(canvas,Id+7,new(field.X+field.Width,field.Y,28*s,field.Height),"X",false))
        {
            AccessTools.Method(Input.PropertyType,"CancelEdit").Invoke(input,null);
            query = match = "";
        }
        if (editing) page = 0;
        if (match.Length==0)
        {
            if (!bag && !owner.Animal) Inspector(canvas,owner,box,s,Label);
            return false;
        }
        var rows = new List<(string Name,string Slot)>();
        if (owner.ItemGrid is {} grid)
        {
            foreach (var item in grid.Items)
            {
                string name = (string?)ItemName.Invoke(player,[item.Record,item.Name,item.ModTag]) ?? item.Name;
                string slot = item.Section.Replace('_',' ');
                if (name.Contains(match,StringComparison.OrdinalIgnoreCase) || slot.Contains(match,StringComparison.OrdinalIgnoreCase))
                    rows.Add((name,slot + (item.Quantity > 1 ? $" x{item.Quantity}" : "")));
            }
        }
        if (bag) box=new UiRect(field.X+(this==primary ? -383 : EquipmentLayout.WindowWidth-740)*s,field.Y+63*s,368*s,EquipmentLayout.PreviewHeight*s);
        NativeHud.Panel(canvas,box);
        Label("Search results",box with {Height=42*s},14);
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
        if (InventoryButton(canvas,Id+8,prev,"<",false)) page = (page+pages-1)%pages;
        if (InventoryButton(canvas,Id+9,prev with { X = box.X+box.Width-33*s },">",false)) page = (page+1)%pages;
        Label($"{page+1}/{pages}",prev with { X = box.X+34*s, Width = box.Width-68*s },11);
        return bag;
    }

    private static void Prepare(object __instance, CharacterDrawList list)
    {
        primary.Queue(__instance,list);
        partner.Queue(__instance,list);
    }

    private void Queue(object __instance, CharacterDrawList list)
    {
        var host = Host.GetValue(__instance)!;
        var next = Active.GetValue(host);
        if (!ReferenceEquals(renderer,next)) image = null;
        renderer = next;
        if (renderer == null) return;
        if (request != null && Equals(Stage.GetValue(renderer),request)) Stage.SetValue(renderer,null);
        request = null;
        if (subject is not { Appearance: {} look } c || (Stage.GetValue(renderer) is {} active && !Equals(active,primary.request)))
        {
            image = null;
            return;
        }
        long key = long.MinValue + ((long)(uint)c.Id.Slot << 32) + (uint)c.Id.Generation;
        var pose = poseState.Sample(host, c, out bool drawn, out bool back);
        list.Items.Add(new CharacterInstance(key,look,c.Position,0,pose)
            { Hidden = true, FullRateAnimation = true, Scale = c.Scale, Build = c.Build,
              WeaponDrawn = drawn, BackDrawn = back });
        if (pixelWidth <= 0 || pixelHeight <= 0) return;
        request = new EditorStageRequest(key,pixelWidth,pixelHeight,yaw,.09f,54*Math.Max(1,c.Scale)*zoom,false,.66f,0);
        if (this==primary || primary.request==null) Stage.SetValue(renderer,request);
    }

    private static void Paint(object __instance)
    {
        primary.RenderImage(__instance);
        if (partner.request is not {} other || partner.renderer!=__instance) return;
        if (Stage.GetValue(__instance) is {} current && !Equals(current,other)) return;
        SwapTargets(__instance);
        try
        {
            Stage.SetValue(__instance,other);
            partner.RenderImage(__instance);
        }
        finally { SwapTargets(__instance); }
    }

    private void RenderImage(object __instance)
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
    private static readonly System.Reflection.FieldInfo[] TargetFields =
        new[]{"_stageColour","_stageDepth","_stageSampled"}.Select(n => HarmonyLib.AccessTools.Field(Render,n)).ToArray();
    private static readonly object?[] PartnerTargets = new object?[3];
    private static object? targetOwner;

    private static void SwapTargets(object renderer)
    {
        targetOwner = renderer;
        for (int i=0; i<TargetFields.Length;i++)
        {
            var original = TargetFields[i].GetValue(renderer);
            TargetFields[i].SetValue(renderer,PartnerTargets[i]);
            PartnerTargets[i] = original;
        }
    }

    private static void ReleasePartnerTargets(object __instance)
    {
        if (!ReferenceEquals(targetOwner,__instance)) return;
        for (int i=0;i<2;i++) (PartnerTargets[i] as IDisposable)?.Dispose();
        Array.Clear(PartnerTargets);
        targetOwner = null;
    }

    private static void IncludePartnerPose(HashSet<long> ____portraitKeys)
    {
        if (partner.request is {} stage) ____portraitKeys.Add(stage.Key);
    }
}
