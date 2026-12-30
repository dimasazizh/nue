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
    private static readonly TextureDraw Texture = new(Renderer.PropertyType, "Texture");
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
    private bool stats;
    private bool inspecting,limbMode;
    private (float Yaw,float Zoom,bool Guard) savedPose;
    internal static bool Inspecting(bool right,CharacterId id)
    {
        var panel=right ? partner : primary;
        return panel.lastOwner==id && panel.inspecting;
    }

    private void SetLimbs(bool active)
    {
        if (active==limbMode) return;
        limbMode=active;
        poseState.Fitting=active;
        Array.Clear(anchors);
        if (active)
        {
            savedPose=(yaw,zoom,poseState.Guard);
            yaw=0;
            zoom=1;
            poseState.Guard=false;
        }
        else (yaw,zoom,poseState.Guard)=savedPose;
        framePoints=null;
    }
    private string query = "";
    private ulong Id => ReferenceEquals(this,primary) ? 0x4e554550UL : this==partner?0x4e555550UL:this==extraViews[0]?0x4e565550UL:0x4e575550UL;
    private CharacterId? lastOwner;
    private CharacterSnapshot? subject;
    private object? renderer;
    private EditorStageRequest? request;
    private SampledTexture? image;
    private float yaw = .12f, zoom = 1;
    private int pixelWidth, pixelHeight;

    internal static void Install(ModContext context,UnifiedMod.Options options)
    {
        inspectorSettings=options;
        data=context.Data;
        InstallComparison(context);
        InstallCraftPreview(context);
        HarmonyMethod Patch(string name) => new(typeof(NativeInventory), name);
        // Skills uses the stage even when inventory replacement is disabled.
        if (options.Inventory)
        {
            EquipmentLayout.Install(context,options.ExtraSlots);
            InstallItemMotion(context);
            var windows = NativeHud.Ui("Hud.MeitouInventoryWindows");
            context.Harmony.Patch(AccessTools.Method(windows, "Draw"), prefix: Patch(nameof(Begin)), postfix: Patch(nameof(Panel)));
            context.Harmony.Patch(AccessTools.Method(windows, "DrawScreen"), prefix: Patch(nameof(ObserveBounds)));
        }
        context.Harmony.Patch(AccessTools.Method(Feed, "FillDrawList"), postfix: Patch(nameof(Prepare)));
        context.Harmony.Patch(AccessTools.Method(Render, "StageCamera"), postfix: Patch(nameof(FrameAvatar)));
        context.Harmony.Patch(AccessTools.Method(Render, "DrawPortraits"), postfix: Patch(nameof(Paint)));
        context.Harmony.Patch(AccessTools.Method(Render,"GatherPortraitKeys"),postfix: Patch(nameof(IncludePartnerPose)));
        context.Harmony.Patch(AccessTools.Method(Render,"Dispose"),prefix: Patch(nameof(ReleasePartnerTargets)));
    }

    private static readonly MethodInfo RegisterOverlay = AccessTools.Method(Input.PropertyType, "RegisterOverlayHitArea");

    // DrawScreen gives the underlying inventory window pointer ownership. Claim only
    // interactive additions, leaving native slots, title dragging and close controls alone.
    internal static void IconHint(object canvas,UiRect box,string hint)
    {
        var input=Input.GetValue(canvas);
        var p=(Vector2)Pointer.GetValue(input)!;
        if (box.Contains(p.X,p.Y)) SelectorHint.Invoke(input,[box,hint]);
    }

    private static bool BareClick(object canvas,ulong id,UiRect box,out bool hovered)
    {
        var input=Input.GetValue(canvas);
        RegisterOverlay.Invoke(input,[box]);
        var hit=((bool,bool,bool,bool,bool))Interact.Invoke(input,[id,box,null,true,false])!;
        hovered=hit.Item1;
        return hit.Item3;
    }

    private static readonly PropertyInfo TabMotion=AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"),"Motion");
    private static readonly MethodInfo FadeTab=AccessTools.Method(TabMotion.PropertyType,"Approach",
        [typeof(ulong),typeof(float),typeof(float)]);
    private static readonly PropertyInfo TabTokens=AccessTools.Property(NativeHud.Ui("Kit.KitCanvas"),"Tokens"),
        ActiveTabInk=AccessTools.Property(TabTokens.PropertyType,"PaperLight"),
        InactiveTabInk=AccessTools.Property(TabTokens.PropertyType,"Main");

    internal static bool OverviewTab(object canvas,ulong id,UiRect box,string title,bool active,float scale)
    {
        bool clicked=BareClick(canvas,id,box,out bool hovered);
        float duration=OverviewInventory.AnimationDuration;
        float fade=hovered?1:0;
        if (duration>0) fade=(float)FadeTab.Invoke(TabMotion.GetValue(canvas),[id,fade,.055f*duration])!;
        if (NativeArtwork.Skin(canvas) is {} skin)
            TabTitle(canvas,skin.Tab(box,active,scale),title,scale,active,fade,active?1f:.88f,true);
        else TabTitle(canvas,box,title,scale,active,fade,active?1.3f:1f);
        return clicked;
    }

    private static void TabTitle(object canvas,UiRect box,string title,float scale,bool active=true,float fade=0,float fontScale=1f,bool plated=false)
    {
        var renderer=Renderer.GetValue(canvas);
        float size=22*scale*fontScale;
        float width=(float)PaintMethods.Measure.Invoke(renderer,[title,size,0f,true])!;
        if (width>box.Width-4*scale) size*=(box.Width-4*scale)/width;
        // Account for both bold strokes so their combined opacity fades from 50% to 100%.
        var ink=(Vector4)(active?ActiveTabInk:InactiveTabInk).GetValue(TabTokens.GetValue(canvas))!;
        ink.W=active?1f:1f-MathF.Sqrt(.5f*(1f-fade));
        if (plated)
            ink=active ? new Vector4(.22f,.13f,.035f,1)
                : Vector4.Lerp(new Vector4(.88f,.76f,.55f,1),Vector4.One,fade);
        float offset=.5f*scale;
        Text.Invoke(canvas,[title,box with {X=box.X-offset},size,ink,0f,true]);
        Text.Invoke(canvas,[title,box with {X=box.X+offset},size,ink,0f,true]);
    }

    internal static bool WindowIcon(object canvas,object player,UiRect box,bool enabled)
    {
        NativeArtwork.Icon(canvas,player,box,"window.png",1f);
        if (!enabled) return false;
        IconHint(canvas,box,"Open native inventory");
        return BareClick(canvas,0x4e55b602UL,box,out _);
    }

    internal static void BackgroundIcon(object canvas,object player,UiRect box,bool enabled)
    {
        float height=box.Width/2;
        box=box with {Y=box.Y+(box.Height-height)/2,Height=height};
        var prefs=Preferences.Current;
        if (enabled && BareClick(canvas,0x4e55b601UL,box,out _))
        {
            prefs.Background=!prefs.Background;
            Preferences.Save();
        }
        // Compensate for the cropped transparent margins without shrinking the hit area.
        NativeArtwork.Icon(canvas,player,Grow(box,1472f/2816f),prefs.Background?"nue_bg_on.png":"nue_bg_off.png",1f);
        if (enabled) IconHint(canvas,box,prefs.Background?"Hide Overview and trade background":"Show Overview and trade background");
    }

    private static bool InventoryButton(object canvas, ulong id, UiRect rect, string label, bool selected)
    {
        RegisterOverlay.Invoke(Input.GetValue(canvas), [rect]);
        return NativeHud.Tab(canvas,id,rect,label,selected);
    }

    private static readonly Dictionary<string,IReadOnlyList<UiControl>> frames=[];
    private static bool Begin(object player,bool darkSlots,bool qualityBorders)
    {
        BeginItemFrame(player);
        NativeArtwork.SetPlayer(player);
        InventoryPage.Active=false;
        if (InventoryPage.Barter && NativeSubject.Session(player)?.CurrentSnapshot.Trade==null && !OverviewInventory.LootOpen(player) && EquipmentLayout.ContainerScreen(player)==null)
            ResetShop();
        InventoryPage.Barter=false;
        frames.Clear();
        windows.Clear();
        pageDark=darkSlots;
        pageQuality=qualityBorders;
        return OverviewInventory.Begin(player);
    }

    private static bool ObserveBounds(string screenId,IReadOnlyList<UiControl> controls)
    {
        if (OverviewInventory.NativeWindows && !OverviewInventory.FadingInventory) return true;
        if (controls.FirstOrDefault(c=>c.Type=="Window") is not {} root) return true;
        frames[screenId]=controls;
        windows[screenId]=root.Bounds;
        return screenId!="limbs" && OverviewInventory.ExtraIndex(screenId)<0 && !root.Properties.ContainsKey("NueBarter");
    }

    private static void Panel(object canvas, object player, bool __runOriginal)
    {
        if (!__runOriginal) return;
        if (OverviewInventory.ShowingSkills(player)) return;
        ClearSkillsPreview();
        if (OverviewInventory.NativeWindows)
        {
            primary.subject=partner.subject=null;
            return;
        }
        if (DrawBarter(canvas,player))
        {
            OverviewInventory.Motion.EndForeground();
            NativeArtwork.OverviewDrawing=false;
            return;
        }
        foreach (var id in new[]{"bag","loot-bag"})
            if (windows.TryGetValue(id,out var bag)) HorizontalScroll(canvas,id,bag.Width/384);
        if (!OverviewInventory.PendingFade(player)) primary.Show(canvas,player,"inventory");
        partner.Show(canvas,player,"loot");
    }

    private void SelectAvatar(CharacterSnapshot owner)
    {
        int page=OverviewInventory.AvatarPage;
        if (avatarPage!=page) CancelAvatarFade();
        if (lastOwner != owner.Id)
        {
            if (avatarPage==page && page!=-1 && owner.Appearance!=null)
                SwitchAvatar(owner.Id);
            image = null;
            lastOwner = owner.Id;
            selectedPart=null;
            query="";
            inspecting=false;
            SetLimbs(false);
            poseRig = null;
            framePoints = null;
            poseState.Reset();
            yaw = owner.Animal ? .85f : .12f;
            zoom = 1;
        }
        avatarPage=page;
    }

    private void Show(object canvas, object player, string screen)
    {
        subject = null;
        if (!windows.TryGetValue(screen,out var inventory) || inventory.Width<=0 ||
            Owner.Invoke(Inventory.GetValue(player),[screen]) is not CharacterSnapshot owner)
        {
            query = "";
            inspecting=false;
            SetLimbs(false);
            if (avatarPage==-1 || avatarPage!=OverviewInventory.AvatarPage)
            {
                image = null;
                CancelAvatarFade();
            }
            return;
        }
        SelectAvatar(owner);
        bool right = screen=="loot";
        if (owner.Animal)
        {
            if (!right && (OverviewInventory.Embedded(player) || OverviewInventory.FadingInventory))
            {
                var pageLayout=InventoryPage.Current;
                var animal=AnimalLayout.Inventory(pageLayout,owner);
                AnimalLabels(canvas,animal,owner);
                InteractiveAvatar(canvas,owner,animal.View);
                Search(canvas,player,owner,pageLayout.Search,pageLayout.Scale,false);
                OverviewChart(canvas,owner:owner,player:player,box:pageLayout.Chart,s:pageLayout.Scale);
                OverviewInventory.DrawTrash(canvas,player,animal.Trash);
                return;
            }
            if (AnimalAreas.TryGetValue(screen,out var area))
            {
                float a=area.Height/EquipmentLayout.WindowHeight;
                var search=new UiRect(area.X,area.Y,area.Width*.62f,38*a);
                Search(canvas,player,owner,search,a,right);
            }
            return;
        }
        bool page=!right && (OverviewInventory.Embedded(player) || OverviewInventory.FadingInventory);
        var layout=InventoryPage.Current;
        float s=page ? layout.Scale : inventory.Width/EquipmentLayout.WindowWidth;
        float x=page ? layout.Body : inventory.X+EquipmentLayout.BodyX(right)*s;
        float y=page ? layout.Top : inventory.Y;
        float storage=page ? layout.Storage.X : inventory.X+EquipmentLayout.StorageX(right)*s;
        bool overlay=frames.ContainsKey("limbs") &&
            Owner.Invoke(Inventory.GetValue(player),["limbs"]) is CharacterSnapshot current && current.Id==owner.Id;
        SetLimbs(overlay);
        if (overlay || page) inspecting=false;
        if (page) OverviewChart(canvas,player,owner,layout.Chart,s);
        Search(canvas,player,owner,page ? layout.Search : new(storage+12*s,y+48*s,384*s,30*s),s,right);
        bool bag=windows.ContainsKey(right ? "loot-bag" : "bag");
        if (!bag && owner.ItemGrid is {BagWidth:>0,BagHeight:>0} &&
            InventoryButton(canvas,Id+15,page ? layout.BagTitle : new(storage+12*s,y+389*s,384*s,30*s),"Open backpack",false))
            EquipmentLayout.ToggleBag.Invoke(Inventory.GetValue(player),[owner]);

        if (!page && !overlay && InventoryButton(canvas,Id+17,new(inventory.X+796*s,y+736*s,112*s,36*s),
                inspecting?"Equipment":"Inspector",inspecting)) inspecting=!inspecting;
        if (inspecting)
        {
            Inspector(canvas,owner,new(x+13*s,y+55*s,374*s,590*s),1.1f*s,
                (title,rect,size)=>Caption(canvas,title,rect,size*s));
            return;
        }
        subject=owner;
        var view=page ? layout.View : EquipmentLayout.Preview(x,y,s);
        DrawAvatar(canvas,player,owner,view,s,page,overlay);
        if (page) OverviewInventory.DrawTrash(canvas,player);
    }

    private bool skillsPreview;
    internal static void ClearSkillsPreview()
    {
        if (!primary.skillsPreview) return;
        primary.skillsPreview=false;
        primary.subject=null;
    }

    internal static void SkillsAvatar(object canvas,object player,CharacterSnapshot lead,UiRect view,float scale)
    {
        primary.SelectAvatar(lead);
        primary.SetLimbs(false);
        primary.skillsPreview=true;
        primary.subject=lead;
        partner.subject=null;
        primary.DrawAvatar(canvas,player,lead,view,scale,true,false);
    }

    private void DrawAvatar(object canvas,object player,CharacterSnapshot owner,UiRect view,float s,bool page,bool overlay)
    {
        float barY=view.Y+view.Height-36*s;
        if (!overlay)
        {
            var body=view with {Y=view.Y+40*s,Height=view.Height-80*s};
            if (page && !skillsPreview) RegisterAvatar(owner,body);
            Orbit(canvas,body);
        }
        if (page)
        {
            var renderer=Renderer.GetValue(canvas);
            PaintMethods.Clip.Invoke(renderer,[view]);
            try { NativeArtwork.Sands(canvas,player,OverviewInventory.Viewport,1f); }
            finally { PaintMethods.Pop.Invoke(renderer,null); }
        }
        else NativeArtwork.Sands(canvas,player,view,1f);
        pixelWidth=Math.Clamp((int)view.Width,64,768);
        pixelHeight=Math.Clamp((int)view.Height,128,1536);
        PaintAvatar(canvas,view);
        if (overlay)
        {
            Caption(canvas,"Drop a prosthetic onto a compatible limb",new(view.X,view.Y+6*s,view.Width,28*s),13*s);
            DrawLimbs(canvas,player,owner,frames["limbs"],s);
            return;
        }
        float modeWidth=view.Width-16*s;
        if (!owner.Animal && InventoryButton(canvas,Id+10,new(view.X+8*s,view.Y+6*s,modeWidth,28*s),poseState.Guard?"Stance":"Idle",false))
            poseState.Guard=!poseState.Guard;
        if (InventoryButton(canvas,Id,new(view.X+8*s,barY,32*s,28*s),"<",false)) yaw-=MathF.PI/8;
        if (InventoryButton(canvas,Id+3,new(view.X+view.Width-40*s,barY,32*s,28*s),">",false)) yaw+=MathF.PI/8;
        var sliderHit=new UiRect(view.X+48*s,barY,view.Width-96*s,28*s);
        var track=new UiRect(sliderHit.X,barY+10*s,sliderHit.Width,8*s);
        NativeHud.Panel(canvas,track);
        var input=Input.GetValue(canvas);
        RegisterOverlay.Invoke(input,[sliderHit]);
        Interact.Invoke(input,[Id+1,sliderHit,"Zoom",false,true]);
        if (ActiveId.GetValue(input) is ulong active && active==Id+1)
        {
            var now=(Vector2)Pointer.GetValue(input)!;
            float t=Math.Clamp((now.X-track.X)/track.Width,0f,1f);
            zoom=1.4f-t*(1.4f-.55f);
        }
        float norm=Math.Clamp((1.4f-zoom)/(1.4f-.55f),0f,1f);
        NativeHud.Panel(canvas,new(track.X+norm*(track.Width-14*s),barY+4*s,14*s,20*s));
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

    // Keep Kit's caret, text selection and keyboard handling inside a flat dark field.
    private static string? SearchField(object canvas,ulong id,UiRect field,string query,float s)
    {
        var renderer=Renderer.GetValue(canvas);
        RegisterOverlay.Invoke(Input.GetValue(canvas),[field]);
        Meter.Invoke(renderer,[field,new Vector4(.045f,.04f,.035f,.96f),0f,null,1f,0f]);
        float inset=Math.Max(2,3*s);
        PaintMethods.Clip.Invoke(renderer,[new UiRect(field.X+inset,field.Y+inset,
            field.Width-2*inset,field.Height-2*inset)]);
        try
        {
            var editRect=Editing.GetValue(Input.GetValue(canvas)) is ulong active && active==id
                ? field : field with {X=field.X+2*inset,Width=field.Width-4*inset};
            return Edit.Invoke(canvas,[id,editRect,query,true,12f,null]) as string;
        }
        finally { PaintMethods.Pop.Invoke(renderer,null); }
    }

    private void Search(object canvas, object player, CharacterSnapshot owner, UiRect field, float s, bool right)
    {
        ulong search = Id+6;
        var input = Input.GetValue(canvas);
        var ink = new Vector4(.94f,.84f,.66f,1);
        void Label(string value, UiRect r, float size)
        {
            string fit = (string)Fit.Invoke(Renderer.GetValue(canvas),[value,r.Width,size*s,0f,false])!;
            Text.Invoke(canvas,[fit,r,size*s,ink,0f,false]);
        }
        field=field with {Width=field.Width-30*s};
        if (SearchField(canvas,search,field,query,s) is string committed) query = committed.Trim();
        bool editing = Editing.GetValue(input) is ulong id && id == search;
        string match = editing ? (string)Buffer.GetValue(input)! : query;
        if (!editing && query.Length == 0) Label("Search items",field,11);
        if (InventoryButton(canvas,Id+7,new(field.X+field.Width,field.Y,28*s,field.Height),"X",false))
        {
            AccessTools.Method(Input.PropertyType,"CancelEdit").Invoke(input,null);
            query = match = "";
        }
        if (owner.ItemGrid is not {} grid) return;
        var names=string.IsNullOrWhiteSpace(match)?null:new HashSet<string>();
        if (names!=null) foreach (var item in grid.Items)
        {
            string name=(string?)ItemName.Invoke(player,[item.Record,item.Name,item.ModTag]) ?? item.Name;
            if (name.Contains(match,StringComparison.OrdinalIgnoreCase) ||
                item.Section.Replace('_',' ').Contains(match,StringComparison.OrdinalIgnoreCase))
                names.Add($"inventory-item-{owner.Id}-{item.Index}");
        }
        foreach(var frame in frames)
        {
            if (frame.Key!=(right?"loot":"inventory") && frame.Key!=(right?"loot-bag":"bag")) continue;
            IlluminateMatches(canvas,frame.Value,names,s);
        }
    }

    private static void Prepare(object __instance, CharacterDrawList list)
    {
        primary.Queue(__instance,list);
        partner.Queue(__instance,list);
        foreach(var panel in extraViews) panel.Queue(__instance,list);
        QueueCraft(__instance,list);
    }

    private void Queue(object __instance, CharacterDrawList list)
    {
        var host = Host.GetValue(__instance)!;
        var next = Active.GetValue(host);
        if (!ReferenceEquals(renderer,next))
        {
            image=null;
            CancelAvatarFade();
        }
        renderer = next;
        if (renderer == null) return;
        if (request != null && Equals(Stage.GetValue(renderer),request)) Stage.SetValue(renderer,null);
        request = null;
        // An expanded roster or a pending inventory can hide the preview for
        // several frames. Keep its last texture until the new member arrives.
        if (subject==null && avatarPage!=-1 && OverviewInventory.AvatarPage==avatarPage &&
            (Stage.GetValue(renderer) is not {} stage || Equals(stage,primary.request))) return;
        if (subject is not { Appearance: {} look } c || (Stage.GetValue(renderer) is {} active && !Equals(active,primary.request)))
        {
            image = null;
            CancelAvatarFade();
            return;
        }
        long key = long.MinValue + ((long)(uint)c.Id.Slot << 32) + (uint)c.Id.Generation;
        var pose = poseState.Sample(host, c, out bool drawn, out bool back);
        list.Items.Add(new CharacterInstance(key,look,c.Position,0,pose)
            { Hidden = true, FullRateAnimation = true, Scale = c.Scale, Build = c.Build,
              WeaponDrawn = drawn, BackDrawn = back });
        if (pixelWidth <= 0 || pixelHeight <= 0) return;
        request = new EditorStageRequest(key,pixelWidth,pixelHeight,yaw,.09f,54*Math.Max(1,c.Scale)*zoom,false,.66f,0);
        if (this==primary || this==partner && primary.request==null) Stage.SetValue(renderer,request);
    }

    private static void Paint(object __instance)
    {
        primary.RenderImage(__instance);
        partner.RenderSecondary(__instance,PartnerTargets);
        foreach(var panel in extraViews) panel.RenderSecondary(__instance,panel.extraTargets);
        craftPanel.RenderImage(__instance);
    }

    private void RenderSecondary(object __instance,object?[] targets)
    {
        if (request is not {} other || renderer!=__instance) return;
        if (Stage.GetValue(__instance) is {} current && !Equals(current,other)) return;
        SwapTargets(__instance,targets);
        try
        {
            Stage.SetValue(__instance,other);
            RenderImage(__instance);
        }
        finally { SwapTargets(__instance,targets); }
    }

    private void RenderImage(object __instance)
    {
        if (request == null || renderer != __instance || !Equals(Stage.GetValue(renderer),request)) return;
        float previous = PreviewStudio.Background;
        try
        {
            PreviewStudio.Background = -1;
            if (freezeStage)
            {
                SwapTargets(__instance,frozenTargets);
                freezeStage=false;
            }
            Draw.Invoke(renderer,null);
            Resolve.Invoke(renderer,null);
            if (StageView.GetValue(renderer) != null && Picture.GetValue(renderer) is ValueTuple<GpuTexture,SampledTexture> pair)
            {
                image = pair.Item2;
                if (this==primary || this==partner) OverviewInventory.Motion.UpdateStage(this==partner,pair.Item2,
                    frozenTargets[2] is SampledTexture held ? held : default);
            }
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

    private static void SwapTargets(object renderer,object?[]? targets=null)
    {
        targetOwner = renderer;
        targets??=PartnerTargets;
        for (int i=0; i<TargetFields.Length;i++)
        {
            var original = TargetFields[i].GetValue(renderer);
            TargetFields[i].SetValue(renderer,targets[i]);
            targets[i] = original;
        }
    }

    private static void ReleasePartnerTargets(object __instance)
    {
        if (!ReferenceEquals(targetOwner,__instance)) return;
        foreach(var targets in new[]{PartnerTargets,primary.frozenTargets,partner.frozenTargets,extraViews[0].extraTargets,extraViews[1].extraTargets,extraViews[0].frozenTargets,extraViews[1].frozenTargets})
        {
            for (int i=0;i<2;i++) (targets[i] as IDisposable)?.Dispose();
            Array.Clear(targets);
        }
        primary.CancelAvatarFade();
        partner.CancelAvatarFade();
        foreach(var panel in extraViews) panel.CancelAvatarFade();
        targetOwner = null;
    }

    private static void IncludePartnerPose(HashSet<long> ____portraitKeys)
    {
        foreach(var panel in extraViews)
            if(panel.request is {} r) ____portraitKeys.Add(r.Key);
        if (partner.request is {} stage) ____portraitKeys.Add(stage.Key);
    }
}
