using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Ui;
using Meitou.Game.Rendering.Characters;
using Meitou.Game.Rendering.Frame;
using Meitou.Game.Rendering.Gpu;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Production;

namespace Nue.Unified;

internal sealed partial class NativeInventory
{
    private static readonly NativeInventory craftPanel=new();
    private static readonly PropertyInfo Cells=AccessTools.Property(Game("PlayerInterface"),"ItemCells");
    private static readonly FieldInfo Icons=AccessTools.Field(Cells.PropertyType,"ItemIcons");
    private static readonly MethodInfo IconPath=AccessTools.Method(Game("Rendering.Ui.UiPainter"),"IconTexture");
    private static readonly MethodInfo RenderPath=AccessTools.Method(Game("Rendering.Ui.UiPainter"),"RenderedIconTexture");
    private static readonly MethodInfo SampleIcon=AccessTools.Method(Game("Rendering.Ui.UiTextureStore"),"TryGetTextureSampled");
    private static readonly MethodInfo FileReady=AccessTools.Method(Game("Rendering.Ui.UiTextureStore"),"IconReady");
    private static readonly MethodInfo ModelReady=AccessTools.Method(Game("Rendering.Ui.UiTextureStore"),"RenderedIconReady");
    private static readonly System.Diagnostics.Stopwatch turnClock=new();
    private static string? rotatingRecipe;
    private static float Turn=>360f*(float)(turnClock.Elapsed.TotalSeconds%20/20);
    private static LiveIconRequest? weapon;
    private static class Live
    {
        internal static readonly PropertyInfo Request=AccessTools.Property(Render,"LiveIcon"),
            Texture=AccessTools.Property(Render,"LiveIconTexture");
        internal static readonly FieldInfo Entry=AccessTools.Field(Render,"_liveIcon"),
            Style=AccessTools.Field(Entry.FieldType,"Style"),
            Key=AccessTools.Field(Entry.FieldType,"Key"),
            Settled=AccessTools.Field(Entry.FieldType,"Settled");
    }
    private static readonly FieldInfo InstallField=AccessTools.Field(Game("GameHost"),"Install");
    private static readonly PropertyInfo Production=AccessTools.Property(Game("PlayerInterface"),"Production");
    private static readonly PropertyInfo Focus=AccessTools.Property(Production.PropertyType,"CraftFocus");
    private static float stationWidth;
    private static FieldInfo? craftQueue, legacyQueueIndex;
    private static PropertyInfo? queueHover;
    private static CharacterAppearance? mannequin,sourceLook;
    private static string? wornRecord;
    private static AttachSlot wornSlot;
    private static bool craftPending,buildAttempted;

    private static void InstallCraftPreview(ModContext context)
    {
        var tab=NativeHud.Ui("Hud.OverviewCraftTab");
        // 0.53 moved queue hover state off the tab. Harmony resolves injected
        // fields during startup, even when crafting previews are disabled.
        const BindingFlags instance=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
        craftQueue=tab.GetField("_queue",instance);
        queueHover=craftQueue?.FieldType.GetProperty("HoveredIndex",instance);
        legacyQueueIndex=tab.GetField("_hoveredQueueIndex",instance);
        context.Harmony.Patch(AccessTools.Method(typeof(ItemIconStyle),"Matrices"),
            postfix:new HarmonyMethod(typeof(NativeInventory),nameof(TurnWeapon)));
        context.Harmony.Patch(AccessTools.Method(Render,"GatherLiveIcon"),
            prefix:new HarmonyMethod(typeof(NativeInventory),nameof(StartWeapon)),
            postfix:new HarmonyMethod(typeof(NativeInventory),nameof(PoseWeapon)));
        context.Harmony.Patch(AccessTools.Method(tab,"DrawStationsColumn"),
            prefix:new HarmonyMethod(typeof(NativeInventory),nameof(MeasureStations)));
        context.Harmony.Patch(AccessTools.Method(tab,"DrawDescriptionCard"),
            prefix:new HarmonyMethod(typeof(NativeInventory),nameof(PreviewRecipe)));
    }

    private static void MeasureStations(UiRect r)=>stationWidth=r.Width;

    // Borrow the live mesh only when the native preview is idle. Never rotate
    // cached inventory textures or add an icon cache entry per angle.
    private static void StartWeapon(object __instance,out LiveIconRequest? __state)
    {
        __state=null;
        if(__instance==primary.renderer) rotatingStyle=null;
        if(__instance!=primary.renderer || weapon is not {} next) return;
        weapon=null;
        if(Live.Request.GetValue(__instance)!=null) return;
        __state=next;
        Live.Request.SetValue(__instance,next);
        if(Live.Entry.GetValue(__instance) is {} entry) Live.Settled.SetValue(entry,false);
    }

    private static void PoseWeapon(object __instance,LiveIconRequest? __state)
    {
        if(__state is not {} next) return;
        Live.Request.SetValue(__instance,null);
        if(Live.Entry.GetValue(__instance) is not {} entry ||
           Live.Key.GetValue(entry) is not IconKey key || key.Record!=next.Record ||
           Live.Style.GetValue(entry) is not ItemIconStyle style) return;
        rotatingStyle=style;
        weaponRotation=Matrix4x4.CreateRotationY(-Turn*MathF.PI/180);
    }

    private static ItemIconStyle? rotatingStyle;
    private static Matrix4x4 weaponRotation;

    private static void TurnWeapon(ItemIconStyle __instance,
        ref (Matrix4x4 Model,Matrix4x4 View,Matrix4x4 Projection) __result)
    {
        // Apply yaw after native alignment so the pivot stays at the preview centre.
        if(!ReferenceEquals(__instance,rotatingStyle)) return;
        __result.Model*=weaponRotation;

        // Keep the original framing at the pivot, with clearance for the tip.
        // Orthographic projection prevents the approaching end from magnifying.
        float distance=MathF.Abs(__result.View.M43);
        float width=2.24f*distance/__result.Projection.M11;
        float height=2.24f*distance/__result.Projection.M22;
        float clearance=MathF.Max(width,height)+1f;
        __result.View=Matrix4x4.CreateTranslation(0,0,-clearance);
        __result.Projection=Matrix4x4.CreateOrthographic(width,height,.1f,2*clearance);
    }

    private static void PreviewRecipe(object canvas,object player,CraftView? craft,
        IReadOnlyList<CraftOptionView> options,ref UiRect r,float s,object __instance)
    {
        if(inspectorSettings?.CraftPreview!=true || stationWidth<=0 || r.Width<=stationWidth+10*s) return;
        var view=new UiRect(r.X,r.Y+22*s,stationWidth,r.Height-22*s);
        if(view.Height<32*s) return;
        float shift=stationWidth+10*s;
        r=r with {X=r.X+shift,Width=r.Width-shift};
        Meter.Invoke(Renderer.GetValue(canvas),[view,new Vector4(.04f,.032f,.025f,.78f),4*s,null,1f,0f]);
        var prod=Production.GetValue(player);
        int hovered=craftQueue?.GetValue(__instance) is {} queue
            ? (queueHover?.GetValue(queue) as int? ?? -1)
            : (legacyQueueIndex?.GetValue(__instance) as int? ?? -1);
        string? key=craft!=null && (uint)hovered<(uint)craft.Queue.Count
            ? craft.Queue[hovered].Key
            : Focus.GetValue(prod) as string;
        if(key!=rotatingRecipe)
        {
            rotatingRecipe=key;
            turnClock.Restart();
        }
        if(key==null) return;
        var product=options.FirstOrDefault(o=>o.Key==key)?.Product;
        var record=data?.Find(product?.Record ?? key);
        if(record==null) return;
        if(record.Type==FcsRecordType.Armour && primary.renderer!=null && OverviewInventory.Lead(player) is {Animal:false,Appearance:{} look} member)
        {
            if(sourceLook!=look || wornRecord!=record.StringId || craftPanel.renderer!=primary.renderer)
            {
                sourceLook=look;
                wornRecord=record.StringId;
                wornSlot=(AttachSlot)record.GetInt("slot",(int)AttachSlot.Body);
                craftPanel.framePoints=null;
                mannequin=null;
                buildAttempted=false;
                craftPanel.image=null;
            }
            craftPanel.subject=member;
            craftPanel.pixelWidth=(int)view.Width;
            craftPanel.pixelHeight=(int)view.Height;
            craftPending=true;
            if(craftPanel.image!=null) craftPanel.PaintAvatar(canvas,view);
            if(!buildAttempted || mannequin!=null) return;
        }
        string material=product?.Material ?? "";
        if(record.Type is FcsRecordType.Weapon or FcsRecordType.Crossbow && primary.renderer is {} renderer)
        {
            var style=ItemIconStyle.Of(record);
            weapon=new LiveIconRequest(record.StringId,material,0xffffff,0xffffff);
            if(Live.Request.GetValue(renderer)==null && Live.Entry.GetValue(renderer) is {} entry &&
               Live.Key.GetValue(entry) is IconKey current && current.Record==record.StringId &&
               current.Material==material && Live.Texture.GetValue(renderer) is ValueTuple<GpuTexture,SampledTexture> pair &&
               !pair.Item1.IsDisposed)
            {
                Show(pair.Item2,style.Width,style.Height,true);
                return;
            }
        }
        if(Icons.GetValue(Cells.GetValue(player)) is not ItemIcons icons ||
           LimbInput.Textures.GetValue(player) is not {} store) return;
        var choice=icons.Choose(record.StringId,material,"");
        bool rendered=choice.Source==ItemIconSource.Render;
        string? path=rendered ? RenderPath.Invoke(null,[record.StringId,material,choice.Colour]) as string :
            choice.File is {} file && FileReady.Invoke(store,[file]) is true ? IconPath.Invoke(null,[file]) as string : null;
        if(path==null || rendered && ModelReady.Invoke(store,[path]) is not true) return;
        if(SampleIcon.Invoke(store,[path]) is ValueTuple<SampledTexture,int,int> icon)
            Show(icon.Item1,icon.Item2,icon.Item3,rendered);

        void Show(SampledTexture image,int width,int height,bool flip)
        {
            if(width<=0 || height<=0) return;
            float scale=.9f*Math.Min(view.Width/width,view.Height/height);
            float w=width*scale,h=height*scale;
            var dest=new UiRect(view.X+(view.Width-w)/2,view.Y+(view.Height-h)/2,w,h);
            Texture.Invoke(Renderer.GetValue(canvas),[image,dest,new Vector4(0,0,1,1),
                Vector4.One,0f,flip,null,0f,0f,0f,0f]);
        }
    }

    private static void QueueCraft(object feed,CharacterDrawList list)
    {
        var panel=craftPanel;
        panel.request=null;
        if(!craftPending || primary.renderer==null || Stage.GetValue(primary.renderer)!=null)
        {
            panel.subject=null;
            panel.image=null;
            sourceLook=mannequin=null;
            wornRecord=null;
            craftPending=false;
            return;
        }
        craftPending=false;
        if(panel.subject is not {} c || sourceLook==null || wornRecord==null) return;
        var host=Host.GetValue(feed)!;
        panel.renderer=primary.renderer;
        if(!buildAttempted)
        {
            buildAttempted=true;
            try
            {
                if(InstallField.GetValue(host) is not Meitou.Content.GameInstall install) return;
                mannequin=CharacterAppearance.Build(data!,install.Root,sourceLook.Race.StringId,
                    new CharacterOptions { Loadout=sourceLook.Loadout,Female=sourceLook.Female,
                        Naked=true,Equip=[wornRecord] });
            }
            catch(Exception ex) when(ex is not OutOfMemoryException)
            {
                // A missing modded body or race must not interrupt world rendering.
                System.Diagnostics.Trace.TraceWarning($"NUE crafting preview {wornRecord}: {ex.Message}");
            }
        }
        if(mannequin==null) return;
        const long key=long.MinValue+711;
        var pose=panel.poseState.Sample(host,c,out _,out _);
        list.Items.Add(new CharacterInstance(key,mannequin,c.Position,0,pose)
            {Hidden=true,FullRateAnimation=true,Scale=c.Scale,Build=c.Build});
        // Start at the character's front right and pass through straight ahead first.
        float wornYaw=(Turn-45f)*MathF.PI/180;
        panel.request=new EditorStageRequest(key,panel.pixelWidth,panel.pixelHeight,wornYaw,.09f,
            54*Math.Max(1,c.Scale),false,.66f,0);
        Stage.SetValue(panel.renderer,panel.request);
    }
}
