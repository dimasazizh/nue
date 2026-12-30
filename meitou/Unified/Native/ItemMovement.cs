using System.Collections;
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Nue.Unified;

internal static partial class OverviewInventory
{
    internal static IEnumerable<(string Id,IReadOnlyList<UiControl> Cells)> ItemFrames(object player)
    {
        foreach(var frame in (IEnumerable)LastFrame.GetValue(Screens.GetValue(player))!)
        {
            if (FrameId.GetValue(frame) is not string id || Controls.GetValue(frame) is not IReadOnlyList<UiControl> cells) continue;
            if (id is "inventory" or "bag" or "limbs" || IsTradeSlot(id) || IsTradeBag(id) ||
                InventoryPage.Barter && id is "loot" or "loot-bag" or "trader" or "bench" or "storage" or "building")
                yield return (id,cells);
        }
    }
}

internal sealed partial class NativeInventory
{
    private static readonly FieldInfo ItemTips=AccessTools.Field(Comparison.Runtime,"ItemTips");
    private static readonly PropertyInfo Material=AccessTools.Property(Comparison.Tip,"Material"),
        Quality=AccessTools.Property(Comparison.Tip,"Quality");
    private static readonly MethodInfo PushAlpha=AccessTools.Method(Game("Rendering.Ui.MeitouUiRenderer"),"PushOpacity"),
        PopAlpha=AccessTools.Method(Game("Rendering.Ui.MeitouUiRenderer"),"PopOpacity"),
        PushShift=AccessTools.Method(Game("Rendering.Ui.MeitouUiRenderer"),"PushOffset"),
        PopShift=AccessTools.Method(Game("Rendering.Ui.MeitouUiRenderer"),"PopOffset");

    private static void InstallItemMotion(ModContext context)
    {
        HarmonyMethod Hook(string name)=>new(typeof(NativeInventory),name);
        var type=Inventory.PropertyType;
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("WorldMap"),"InventoryRightClick"),prefix:Hook(nameof(ItemShortcut)));
        context.Harmony.Patch(AccessTools.Method(type,"LiftAt"),prefix:Hook(nameof(AllowPickup)));
        context.Harmony.Patch(AccessTools.Method(type,"Hold"),postfix:Hook(nameof(LiftedItem)));
        context.Harmony.Patch(AccessTools.Method(type,"AddInventoryDrag"),postfix:Hook(nameof(LiftArt)));
        context.Harmony.Patch(AccessTools.Method(type,"ReturnHeldItem"),prefix:Hook(nameof(ReturnArt)));
        context.Harmony.Patch(AccessTools.Method(type,"PlaceHeldAt"),prefix:Hook(nameof(CheckPlacement)));
        context.Harmony.Patch(AccessTools.Method(type,"ValidateInventoryDrag"),postfix:Hook(nameof(FinishAvatarSwap)));
        context.Harmony.Patch(LimbInput.Icon,prefix:Hook(nameof(DrawReturnedIcon)));
    }

    private static long lifted;
    private static Vector2 heldCentre;
    private readonly record struct Drop(string Record,Vector2 Point,long Time,bool Cancel);
    private static Drop? pendingDrop;
    private static bool itemScreen,scanned;
    private static object? itemPlayer;
    private static string? contextKey;
    private static readonly Dictionary<string,long> bags=[];
    private static readonly HashSet<string> visibleBags=[];
    private static void LiftedItem(Vector2 p)
    {
        liftedCell=cells.Values.FirstOrDefault(c=>c.Visible && c.Hit.Bounds.Contains(p.X,p.Y));
        failedReturn=null;
        lifted=NowMs;
        heldCentre=p;
        pendingDrop=null;
    }

    private static void ReturnArt(object __instance)
    {
        if (itemScreen && MoveFx && LimbInput.Held.GetValue(__instance) is HeldItemView h)
            pendingDrop=new(h.Record,heldCentre,NowMs,true);
    }

    // The client owns grab offsets, rotation and click-release. Only its
    // non-pickable held icon gets a short lift and shadow.
    private static void LiftArt(List<UiControl> controls)
    {
        // Meitou sizes held-target from the weapon footprint. NUE clips each
        // weapon slot separately, including the two rows of the primary grid.
        if (itemPlayer!=null && !OverviewInventory.NativeWindows)
        {
            int target=controls.FindLastIndex(c=>c.Name=="held-target");
            if (target>=0 && controls[target].Clip is {} clip)
            {
                foreach (var (_,cells) in OverviewInventory.ItemFrames(itemPlayer))
                {
                    if (!cells.Any(c=>c.Name is ("back" or "back_2" or "hip") && c.Bounds.Equals(clip))) continue;
                    controls[target]=controls[target] with {Bounds=clip};
                    break;
                }
            }
        }
        if (!itemScreen || !MoveFx) return;
        int i=controls.FindLastIndex(c=>c.Name=="held-item-icon");
        if (i<0) return;
        var icon=controls[i];
        var b=icon.Bounds;
        heldCentre=Centre(b);
        float t=Smooth(Phase(lifted,100));
        b=Grow(b,1+.05f*t);
        controls[i]=icon with {Bounds=b};
        var shadow=new Dictionary<string,string>(icon.Properties)
        {
            ["Colour"]="0 0 0 1",
            ["Alpha"]=(.55f*t).ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        controls.Insert(i,icon with {Name="nue-lift-shadow",Properties=shadow,
            Bounds=b with {Y=b.Y+4*t,X=b.X+2*t},Pickable=false});
    }

    private readonly record struct Kind(string Record,string Material,float Quality);
    private readonly record struct Cell(string Panel,Kind Kind,UiControl Hit,UiControl Icon,Vector2 Location,bool Gear)
    {
        internal bool Visible=>Hit.Clip is not {} clip || Hit.Bounds.Intersect(clip) is {Width:>0,Height:>0};
    }
    private sealed record Flight(UiRect Origin,long Start,float TravelMs,bool Settle,bool Bounce=false,bool ClipToGrid=false)
    {
        internal float Lifetime=>TravelMs+(Bounce?220:0);
    }
    // At normal speed a 480-pixel transfer retains the previous 120 ms timing.
    private static Flight Slide(UiRect origin,Cell target,bool clipToGrid=false,bool bounce=false)
    {
        float distance=Vector2.Distance(Centre(origin),Centre(target.Icon.Bounds));
        return new(origin,NowMs,Math.Max(1f,distance/4f),false,bounce,clipToGrid);
    }
    private static readonly List<(UiRect Box,float Scale)> eligibleSlots=[];
    private static Dictionary<string,Cell> before=[],cells=[];
    private static readonly Dictionary<string,Flight> flights=[];
    private static readonly Dictionary<string,long> stackPulse=[];
    private static readonly List<(UiControl Icon,long Start)> ghosts=[];
    private static readonly List<(Cell Target,Flight Travel)> merges=[];
    private static Vector2 Centre(UiRect b)=>new(b.X+b.Width/2,b.Y+b.Height/2);
    private static UiRect At(UiRect box,Vector2 centre)=>box with {X=centre.X-box.Width/2,Y=centre.Y-box.Height/2};

    private static void BeginItemFrame(object player)
    {
        eligibleSlots.Clear();
        avatarTargets.Clear();
        avatarSlots.Clear();
        if (!scanned || !ReferenceEquals(itemPlayer,player))
        {
            shortcutScreen=null;
            shortcutsExpanded=false;
            inventoryScroll=tradeScroll=0;
            fades.Clear();
            contextKey=null;
            pendingDrop=null;
            rejected=rattled=0;
        }
        itemPlayer=player;
        itemScreen=scanned=false;
        if (pendingDrop is {} drop && NowMs-drop.Time>1200) pendingDrop=null;
    }

    internal static void PrepareItems(object player,string context,
        IEnumerable<(string Id,IReadOnlyList<UiControl> Cells)> panels)
    {
        if (scanned) return;
        scanned=itemScreen=true;
        RefreshLocks(player,panels);
        foreach(var (id,controls) in panels)
            if (id is "inventory" or "loot" || OverviewInventory.IsTradeSlot(id))
                avatarSlots[id]=controls;
        if (!GearFx && !MoveFx && !HoverFx)
        {
            contextKey=null;
            flights.Clear();
            cells.Clear();
            return;
        }
        var tips=(IDictionary)ItemTips.GetValue(TradeQuality.Tips.GetValue(player))!;
        (before,cells)=(cells,before);
        cells.Clear();
        visibleBags.Clear();
        foreach(var (id,list) in panels)
        {
            var root=list.FirstOrDefault(c=>c.Type=="Window");
            if (root==null) continue;
            bool bag=id is "bag" or "loot-bag" || OverviewInventory.IsTradeBag(id);
            if (bag) visibleBags.Add(id);
            var grid=list.FirstOrDefault(c=>c.Name is "main" or "backpack_content");
            var gear=list.Where(c=>IsGear(c.Name)).Select(c=>c.Bounds).ToArray();
            var icons=new Dictionary<string,UiControl>();
            foreach(var c in list)
                if (c.Name.EndsWith("-icon",StringComparison.Ordinal)) icons[c.Name[..^5]]=c;
            foreach(var hit in list)
            {
                if (!hit.Properties.ContainsKey("tooltip_item") || !icons.TryGetValue(hit.Name,out var icon) ||
                    tips[hit.Name] is not {} tip) continue;
                var centre=Centre(hit.Bounds);
                int slot=Array.FindIndex(gear,b=>b.Contains(centre.X,centre.Y));
                bool equipped=slot>=0 && (grid==null || hit.Clip!=grid.Clip);
                // Grid-relative coordinates distinguish item changes from scrolling.
                var location=equipped?new Vector2(slot,-1):grid==null?centre:centre-new Vector2(grid.Bounds.X,grid.Bounds.Y);
                location=new Vector2(MathF.Round(location.X),MathF.Round(location.Y));
                var kind=new Kind((string)Comparison.Record.GetValue(tip)!,(string?)Material.GetValue(tip)??"",
                    Convert.ToSingle(Quality.GetValue(tip)));
                cells[hit.Name]=new(id,kind,hit,icon,location,equipped);
            }
        }
        bool sameContext=context==contextKey;
        if (!sameContext)
        {
            before.Clear();
            flights.Clear();
            ghosts.Clear();
            merges.Clear();
            bags.Clear();
            stackPulse.Clear();
            fades.Clear();
            contextKey=context;
            failedReturn=null;
            pendingDrop=null;
        }
        // Native item indices are recycled on pickup, placement and sorting.
        foreach(var (name,old) in before)
        {
            if (cells.TryGetValue(name,out var current) && SamePlace(old,current)) continue;
            fades.Remove("hover/"+name);
            fades.Remove("search/"+name);
            stackPulse.Remove(name);
        }
        foreach(var key in bags.Keys.Where(k=>!visibleBags.Contains(k)).ToArray()) bags.Remove(key);
        foreach(var id in visibleBags)
        {
            if (bags.ContainsKey(id)) continue;
            // A bag panel can arrive a frame late on selection. Only animate
            // opening when the backpack itself came from a visible item or drop.
            string? parent=id switch {"bag"=>"inventory","loot-bag"=>"loot",_=>OverviewInventory.More.FirstOrDefault(p=>p.Bag==id)?.Slot??OverviewInventory.TradeSlot};
            var slot=parent!=null && avatarSlots.TryGetValue(parent,out var controls)
                ? controls.FirstOrDefault(c=>c.Name=="backpack_attach"):null;
            bool equipped=sameContext && slot!=null && cells.Values.Any(c=>
                c.Panel==parent && c.Gear && slot.Bounds.Contains(Centre(c.Hit.Bounds).X,Centre(c.Hit.Bounds).Y) &&
                (pendingDrop?.Record==c.Kind.Record || before.Values.Any(old=>old.Kind==c.Kind && !old.Gear)));
            bags[id]=equipped?NowMs:0;
        }
        // The first snapshot seeds the new roster selection. Native inventory
        // actions can consume the click before Kit exposes it to the painter.
        if (sameContext && (MoveFx || GearFx)) MatchItems();
        else flights.Clear();
        TrackFailedReturn();
    }

    private static bool SamePlace(Cell a,Cell b)=>a.Kind==b.Kind && a.Panel==b.Panel &&
        a.Gear==b.Gear && a.Location==b.Location;

    private static void MatchItems()
    {
        // An index can change when another item is removed. Reserve stationary
        // matches first, then pair remaining instances of the same item type.
        var moved=new List<Cell>();
        var gained=new List<Cell>();
        var reduced=new List<Cell>();
        void StackChange(Cell old,Cell cell)
        {
            if (!MoveFx || old.Hit.Caption==cell.Hit.Caption) return;
            stackPulse[cell.Hit.Name]=NowMs;
            int a=int.TryParse(old.Hit.Caption,out int previous)?previous:1;
            int b=int.TryParse(cell.Hit.Caption,out int current)?current:1;
            if (b>a) gained.Add(cell);
            if (a>b) reduced.Add(old);
        }
        var next=new Dictionary<string,Flight>();
        foreach(var cell in cells.Values)
        {
            if (before.TryGetValue(cell.Hit.Name,out var old) && SamePlace(old,cell))
            {
                before.Remove(cell.Hit.Name);
                StackChange(old,cell);
                if (flights.TryGetValue(cell.Hit.Name,out var flight) && Phase(flight.Start,flight.Lifetime)<1)
                    next[cell.Hit.Name]=flight;
            }
            else moved.Add(cell);
        }
        if (moved.Count==0 && before.Count==0 && gained.Count==0)
        {
            flights.Clear();
            foreach(var pair in next) flights.Add(pair.Key,pair.Value);
            return;
        }
        var remaining=before.Values.ToLookup(c=>c.Kind);
        foreach(var cell in moved.ToArray())
        {
            var same=remaining[cell.Kind].FirstOrDefault(c=>SamePlace(c,cell) && before.ContainsKey(c.Hit.Name));
            if (same.Hit==null) continue;
            before.Remove(same.Hit.Name);
            moved.Remove(cell);
            StackChange(same,cell);
            if (flights.TryGetValue(same.Hit.Name,out var active) && Phase(active.Start,active.Lifetime)<1)
                next[cell.Hit.Name]=active;
        }
        foreach(var cell in moved)
        {
            var name=cell.Hit.Name;
            Cell? old=null;
            float best=float.MaxValue;
            foreach(var option in remaining[cell.Kind])
            {
                if (!before.ContainsKey(option.Hit.Name)) continue;
                float distance=option.Hit.Name==name?-1:Vector2.DistanceSquared(Centre(option.Hit.Bounds),Centre(cell.Hit.Bounds));
                if (distance<best) { best=distance; old=option; }
            }
            if (old is {} source) before.Remove(source.Hit.Name);
            else if (MoveFx && reduced.FindIndex(c=>c.Kind==cell.Kind) is >=0 and var split)
            {
                old=reduced[split];
                reduced.RemoveAt(split);
            }
            if (!cell.Visible) continue;
            bool dropped=pendingDrop is {} d && d.Record==cell.Kind.Record &&
                (d.Cancel || cell.Hit.Bounds.Contains(d.Point.X,d.Point.Y));
            if (old is {Gear:true} equipped && GearFx) ghosts.Add((equipped.Icon,NowMs));
            if (dropped && MoveFx && pendingDrop is {} drop)
            {
                next[name]=drop.Cancel?Slide(At(cell.Icon.Bounds,drop.Point),cell):
                    new(cell.Icon.Bounds,NowMs,GearFx && cell.Gear?220:150,true);
                pendingDrop=null;
            }
            else if (MoveFx && old is {Visible:true} origin)
            {
                var start=flights.TryGetValue(origin.Hit.Name,out var running)?Position(origin,running):origin.Icon.Bounds;
                bool transfer=origin.Panel!=cell.Panel || origin.Gear!=cell.Gear;
                next[name]=Slide(start,cell,!transfer && !cell.Gear,GearFx && cell.Gear);
            }
            if (GearFx && cell.Gear && (old!=null || dropped) && !next.ContainsKey(name))
                next[name]=new(cell.Icon.Bounds,NowMs,220,true);
        }
        // A transfer into an existing stack keeps its original icon in place.
        // Draw only the units in transit, using the destination's artwork.
        foreach(var target in gained)
        {
            if (!target.Visible) continue;
            var source=before.Values.Concat(reduced).FirstOrDefault(c=>c.Kind==target.Kind && c.Visible);
            if (source.Hit==null) continue;
            merges.Add((target,Slide(source.Icon.Bounds,target)));
            before.Remove(source.Hit.Name);
            reduced.Remove(source);
        }
        if (GearFx)
            foreach(var old in before.Values)
                if (old.Gear && old.Visible && old.Panel!="limbs") ghosts.Add((old.Icon,NowMs));
        flights.Clear();
        foreach(var pair in next) flights.Add(pair.Key,pair.Value);
    }

    private static UiRect Position(Cell item,Flight f)
    {
        float t=Phase(f.Start,f.TravelMs);
        var dest=item.Icon.Bounds;
        var a=f.Origin;
        float k=1-(1-t)*(1-t)*(1-t);
        var box=f.Settle?dest:new UiRect(a.X+(dest.X-a.X)*k,a.Y+(dest.Y-a.Y)*k,
            a.Width+(dest.Width-a.Width)*k,a.Height+(dest.Height-a.Height)*k);
        if (item.Gear && GearFx && (f.Settle || f.Bounce))
        {
            if (f.Bounce)
            {
                if (t<1) return box;
                t=Math.Clamp(((NowMs-f.Start)/SpeedFactor-f.TravelMs)/220f,0,1);
            }
            return Grow(dest,1+.13f*MathF.Sin(t*MathF.Tau)*(1-t));
        }
        return f.Settle?Grow(box,1+.08f*(1-k)):box;
    }

    private static void PaintFlights(object canvas,object player,float uiScale)
    {
        if (!scanned) return;
        var renderer=Renderer.GetValue(canvas);
        var textures=LimbInput.Textures.GetValue(player);
        ghosts.RemoveAll(g=>!GearFx || Phase(g.Start,140)>=1);
        foreach(var (icon,start) in ghosts)
        {
            float t=Smooth(Phase(start,140));
            PushAlpha.Invoke(renderer,[1-t]);
            try { LimbInput.DrawIcon(canvas,player,textures,icon with {Bounds=Grow(icon.Bounds,1-.45f*t)},uiScale); }
            finally { PopAlpha.Invoke(renderer,null); }
        }
        foreach(var (key,flight) in flights)
        {
            if (!cells.TryGetValue(key,out var item) || !item.Visible) continue;
            bool clip=flight.ClipToGrid && item.Icon.Clip.HasValue;
            if (clip) PaintMethods.Clip.Invoke(renderer,[item.Icon.Clip]);
            try { LimbInput.DrawIcon(canvas,player,textures,item.Icon with {Bounds=Position(item,flight)},uiScale); }
            finally { if (clip) PaintMethods.Pop.Invoke(renderer,null); }
        }
        merges.RemoveAll(m=>!MoveFx || Phase(m.Travel.Start,m.Travel.Lifetime)>=1 ||
            !cells.TryGetValue(m.Target.Hit.Name,out var cell) || cell.Kind!=m.Target.Kind || !cell.Visible);
        foreach(var (target,flight) in merges)
        {
            var item=cells[target.Hit.Name];
            LimbInput.DrawIcon(canvas,player,textures,item.Icon with {Bounds=Position(item,flight)},uiScale);
        }
        foreach(var (box,scale) in eligibleSlots)
            Glow(canvas,box,Gold,Breathe(),scale,outlineOnly:true);
        DrawLocks(canvas);
        float flash=Phase(rejected,180);
        if (GearFx && flash<1 && rejectedBox.Width>0)
            Glow(canvas,rejectedBox with {X=rejectedBox.X+4*Shake(flash)},new(1,.13f,.06f,1),1-flash,1);
    }
}
