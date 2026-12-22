using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Game.Rendering.Ui;
using Meitou.Data.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace Nue.Unified;

internal readonly record struct InventoryPage(UiRect Area, float Scale, float Body, float Top, UiRect Storage, UiRect Left)
{
    internal static InventoryPage Current { get; private set; }

    internal UiRect View => new UiRect(Body + 99f * Scale, Top + 19f * Scale, 487f * Scale, Left.Height - 61f * Scale);

    internal UiRect Search => Storage with
    {
        Height = 32f * Scale
    };

    internal UiRect Chart => Left with {Y=Top+Left.Height-276*Scale,Height=276*Scale};
    internal static bool Barter;
    internal UiRect Tip => Barter || OverviewInventory.TradingPage ? NativeInventory.TradeTip : Left with {Height=Left.Height-284*Scale};

    internal UiRect Main => Storage with
    {
        Width = Storage.Width - 154 * Scale,
        Y = Top + 82f * Scale,
        Height = MainHeight
    };

    private float MainHeight => Math.Min(250f * CellScale, Storage.Height * 0.39f);
    internal static UiRect TrashTarget { get; private set; }

    internal UiRect BagTitle => Storage with
    {
        Y = Top + 98f * Scale + MainHeight,
        Height = 31f * Scale
    };

    internal UiRect Bag => Storage with
    {
        Y = BagTitle.Y + 39f * Scale,
        Height = Storage.Height - MainHeight - 137f * Scale
    };

    internal UiRect LimbButton => new UiRect(Body + 245.5f * Scale, Top + Left.Height - 32f * Scale, 194f * Scale, 32f * Scale);

    private static float CellScale;

    private static UiRect content;

    private static float baseScale;

    private static readonly Type Player = typeof(IMod).Assembly.GetType("Meitou.Game.PlayerInterface", throwOnError: true)!;

    private static readonly PropertyInfo Bars = AccessTools.Property(Player, "ScrollBars");

    private static readonly FieldInfo Scroll = AccessTools.Field(Bars.PropertyType, "InventoryScroll");

    private static readonly MethodInfo Viewport = AccessTools.Method(Bars.PropertyType, "DatapanelView");

    private static readonly FieldInfo LayoutPlayer = AccessTools.Field(NativeHud.Ui("InventoryLayout"), "<player>P");

    private static readonly FieldInfo TooltipPlayer = AccessTools.Field(NativeHud.Ui("TooltipRuntime"), "<player>P");

    private static readonly FieldInfo Mouse = AccessTools.Field(Player, "Mouse");

    private static readonly PropertyInfo Cell = AccessTools.Property(Player, "InventoryCellHeight");

    private static readonly Dictionary<string, float> horizontal = new Dictionary<string, float>();

    private static readonly Dictionary<string, float> limits = new Dictionary<string, float>();

    private static readonly Dictionary<string, UiRect> views = new Dictionary<string, UiRect>();

    private static readonly Dictionary<string, CharacterId> owners = new Dictionary<string, CharacterId>();

    internal static bool Active;

    private static bool docking;

    internal static float HeaderScale(UiRect area, float scale)
    {
        return Math.Min(scale, Math.Min(area.Width / 1440f, area.Height / 922f));
    }

    internal static void SetContent(UiRect r, float s)
    {
        content = r;
        baseScale = s;
    }

    internal static InventoryPage Resolve(float width, float height, float nativeScale)
    {
        CellScale = nativeScale;
        UiRect area = content;
        if (area.Width <= 0f || Math.Abs(area.Width + 24f * baseScale - width) > 2f || Math.Abs(area.Y + area.Height + 10f * baseScale - height) > 2f)
        {
            area = new UiRect(12f * nativeScale, 104f * nativeScale, width - 24f * nativeScale, height - 114f * nativeScale);
        }
        float s=HeaderScale(area,nativeScale);
        float top=area.Y+102*s, h=area.Height-112*s;
        float leftWidth=(area.Width-725*s)*.43f;
        float body=area.X+leftWidth+18*s;
        float storage=body+703*s;
        return Current=new(area,s,body,top,new(storage,top,area.X+area.Width-storage-4*s,h),new(area.X+4*s,top,leftWidth-4*s,h));
    }

    internal static void Install(ModContext context)
    {
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("InventoryLayout"), "ArrangeContainerGrid"), Hook("SaveScroll"), Hook("RestoreScroll"));
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("TooltipRuntime"), "AddHoverLabel"), Hook("StartTip"), Hook("DockTip"));
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("TooltipRuntime"),"PlateRgb"),
            postfix:Hook(nameof(BrightenTooltip)));
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("UiTooltips"), "WidgetSize"), null, Hook("Wrap"));
        context.Harmony.Patch(AccessTools.Method(NativeHud.Ui("UiTooltips"),"Widest"),postfix:Hook(nameof(FillWidth)));
        NativeInventory.InstallComparison(context);
        static HarmonyMethod Hook(string name)
        {
            return new HarmonyMethod(typeof(InventoryPage), name);
        }
    }

    private static Dictionary<string, float> Offsets(object layout)
    {
        return (Dictionary<string, float>)Scroll.GetValue(Bars.GetValue(LayoutPlayer.GetValue(layout)))!;
    }

    private static void SaveScroll(object __instance, string id, out float __state)
    {
        __state = (!OverviewInventory.NativeWindows &&
            (id == "bag" || id == "loot-bag" || OverviewInventory.IsTradeBag(id) || id is "storage" or "bench")
            ? Offsets(__instance).GetValueOrDefault(id) : 0f);
    }

    private static void RestoreScroll(object __instance, string id, float __state)
    {
        if (__state > 0f)
        {
            Offsets(__instance)[id] = __state;
        }
    }

    private static string? scrollSite;
    internal static void Grid(object player, string id, List<UiControl> controls, CharacterSnapshot owner, UiRect area, float s,
        CharacterId? trader=null,string? site=null)
    {
        if (id=="inventory") TrashTarget=default;
        string key=id is "inventory" or "loot" || OverviewInventory.IsTradeSlot(id) ? "main" : "backpack_content";
        if (controls.Find(c=>c.Name==key) is not {} control) return;
        // Vendor stock has its own controls even while the customer grid refreshes.
        var grid=owner.ItemGrid;
        if (grid==null && !trader.HasValue) return;
        var identity=trader??owner.Id;
        // Container scroll belongs to the site, independent of the selected squad member.
        if (site!=null ? site!=scrollSite : !owners.TryGetValue(id,out var previous) || previous!=identity)
        {
            if (site!=null) scrollSite=site;
            else owners[id]=identity;
            horizontal[id]=0;
            ((Dictionary<string,float>)Scroll.GetValue(Bars.GetValue(player))!).Remove(id);
        }
        var source=control.Bounds;
        if (source.Width<=0 || source.Height<=0) return;
        float cell=Convert.ToSingle(Cell.GetValue(player));
        float gutter=source.Height>area.Height ? 24*Convert.ToSingle(AccessTools.Property(Player,"UiScale").GetValue(player)) : 0;
        if (id=="inventory" && !OverviewInventory.TradingPage && area==Current.Main)
        {
            float edge=138*s;
            float right=area.X+Math.Min(area.Width,source.Width+gutter);
            TrashTarget=new(right+(Current.Storage.X+Current.Storage.Width-right-edge)/2,
                area.Y+(area.Height-edge)/2,edge,edge);
        }
        // The native drop calculation derives cell size from the section bounds.
        // Scale the section and all of its item controls in the same coordinates.
        float fit=1;
        if (TradeLayout.Count>=3 && key=="main" && !EquipmentLayout.ExtraSlots && trader==null && site==null && area.Width>1 && area.Height>1)
        {
            gutter=0;
            fit=Math.Min(1,Math.Min((area.Width-1)/source.Width,(area.Height-1)/source.Height));
            cell*=fit;
        }
        else if (TradeLayout.Count>=3 && key=="backpack_content" && area.Width>gutter+1)
        {
            // Fit every column, leaving room for vertical scrolling on tall packs.
            fit=Math.Min(1,(area.Width-gutter-1)/source.Width);
            cell*=fit;
        }
        float contentHeight=source.Height*fit;
        float contentWidth=source.Width*fit;
        if (contentWidth>area.Width-gutter) area=area with {Height=area.Height-20*s};
        if (cell>0 && contentHeight>area.Height && area.Height>=cell)
            area=area with {Height=MathF.Floor(area.Height/cell)*cell};
        object[] args=[id,"inventory-scroll",controls,area,contentHeight,cell,area];
        float dy=(float)Viewport.Invoke(Bars.GetValue(player),args)!;
        area=(UiRect)args[3];
        views[id]=area;
        float maximum=limits[id]=Math.Max(0,contentWidth-area.Width);
        float dx=horizontal[id]=Math.Clamp(horizontal.GetValueOrDefault(id),0,maximum);
        float x=area.X-dx;
        string prefix=site!=null?"machine-item-":trader.HasValue?"trade-item-":$"inventory-item-{owner.Id}-";
        var names=site!=null || trader.HasValue || grid==null?null:grid.Items.Where(item=>item.Section==key).Select(item=>prefix+item.Index).ToHashSet();
        for(int i=0;i<controls.Count;i++)
        {
            var c=controls[i];
            if (c.Name!=key)
            {
                if (!c.Name.StartsWith(prefix,StringComparison.Ordinal)) continue;
                int suffix=c.Name.IndexOf('-',prefix.Length);
                if (names!=null && !names.Contains(suffix<0 ? c.Name : c.Name[..suffix])) continue;
            }
            var b=c.Bounds;
            var props=c.Properties;
            if (fit<1 && props.TryGetValue("TileSize",out var tile))
            {
                var parts=tile.Split(' ',StringSplitOptions.RemoveEmptyEntries);
                var culture=System.Globalization.CultureInfo.InvariantCulture;
                if (parts.Length==2 && float.TryParse(parts[0],culture,out float w) && float.TryParse(parts[1],culture,out float h))
                    props=new Dictionary<string,string>(props){["TileSize"]=FormattableString.Invariant($"{w*fit} {h*fit}")};
            }
            controls[i]=c with {Bounds=new UiRect(x+(b.X-source.X)*fit,area.Y+(b.Y-source.Y)*fit-dy,
                b.Width*fit,b.Height*fit),Clip=area,Properties=props};
        }
    }

    internal static bool Track(string id, out UiRect area, out float offset, out float maximum)
    {
        area = views.GetValueOrDefault(id);
        offset = horizontal.GetValueOrDefault(id);
        maximum = limits.GetValueOrDefault(id);
        if (maximum > 0f)
        {
            return area.Width > 0f;
        }
        return false;
    }

    internal static void Pan(string id, float offset)
    {
        horizontal[id] = offset;
    }

    private static void BrightenTooltip(ref string __result)
    {
        // Only replace Meitou's neutral body text on the unframed Overview tooltip.
        if (docking && __result=="afa68b") __result="f5ead2";
    }

    private static void StartTip(object __instance, List<UiControl> controls, out int __state)
    {
        Paragraphs.Clear();
        __state = controls.Count;
        docking = false;
        if (Active)
        {
            var value = TooltipPlayer.GetValue(__instance);
            if (value != null && (Barter || OverviewInventory.Embedded(value)))
            {
                Vector2 vector = (Vector2)Mouse.GetValue(value)!;
                docking = (Barter?TradeLayout.Area:Current.Area).Contains(vector.X, vector.Y);
                if ((Barter || OverviewInventory.TradingPage) && TradeLayout.Count==4) docking=false;
                HoveringTradeLeft=OverviewInventory.TradingPage && vector.X<TradeLayout.Middle.X;
            }
        }
    }

    internal static bool HoveringTradeLeft {get;private set;}
    internal static bool Docking=>docking;
    private const float TipScale=1.24f;
    internal static readonly List<int> Paragraphs=[];
    private static string? shownTip;
    private static long tipStart,lastTip;
    private static readonly MethodInfo MeasureText=AccessTools.Method(Player,"MeasureUiText");
    private static readonly PropertyInfo Standard=AccessTools.Property(Player,"StandardPixels");

    private static void Wrap(ref (float Width,float Height) __result)
    {
        if (docking) __result.Width=Current.Tip.Width/TipScale;
    }
    private static void FillWidth(ref float __result)
    {
        if (docking) __result=Current.Tip.Width/TipScale;
    }

    private static void DockTip(object __instance,List<UiControl> controls,int __state)
    {
        if (!docking) return;
        docking=false;
        if (controls.Count<=__state) return;
        var area=Current.Tip;
        if (area.Height<=0)
        {
            controls.RemoveRange(__state,controls.Count-__state);
            return;
        }
        var rows=controls.GetRange(__state,controls.Count-__state);
        // Keep the native text and its colours, without the floating tooltip chrome.
        rows.RemoveAll(c=>c.Name is "tooltip-plate" or "tooltip-panel" or "tooltip-box");
        if (rows.Count==0) return;
        controls.RemoveRange(__state,controls.Count-__state);
        controls.AddRange(rows);
        float x=rows.Min(c=>c.Bounds.X), y=rows.Min(c=>c.Bounds.Y);
        float w=rows.Max(c=>c.Bounds.X+c.Bounds.Width)-x, h=rows.Max(c=>c.Bounds.Y+c.Bounds.Height)-y;
        var player=TooltipPlayer.GetValue(__instance)!;
        float minimum=(float)Standard.GetValue(player)!;
        UiPainter.TextSize Measure(string text,float width)=>
            (UiPainter.TextSize)MeasureText.Invoke(player,["Kenshi_StandardFont_Medium",text,width,minimum,null])!;

        // Shorten native paragraph rows before reducing the font for a tall stat list.
        foreach(int index in Paragraphs.AsEnumerable().Reverse())
        {
            float excess=h-area.Height/TipScale;
            if (excess<=0) break;
            int at=rows.FindIndex(c=>c.Name.EndsWith($"-key-{index}",StringComparison.Ordinal));
            if (at<0) continue;
            var paragraph=rows[at];
            var box=paragraph.Bounds;
            float budget=box.Height-excess;
            string text=paragraph.Caption;
            int lo=0,hi=text.Length;
            while (lo<hi)
            {
                int mid=(lo+hi+1)/2;
                if (Measure(text[..mid]+"...",box.Width).Height<=budget) lo=mid;
                else hi=mid-1;
            }
            if (lo>0 && char.IsHighSurrogate(text[lo-1])) lo--;
            string shorter=lo==0?"":text[..lo].TrimEnd()+"...";
            float height=lo==0?0:Measure(shorter,box.Width).Height;
            float cut=box.Height-height;
            rows[at]=paragraph with {Caption=shorter,Bounds=box with {Height=height}};
            for(int j=0;j<rows.Count;j++)
            {
                var r=rows[j].Bounds;
                if (r.Y>=box.Y+box.Height) r=r with {Y=r.Y-cut};
                else if (r.Y<box.Y && r.Y+r.Height>=box.Y+box.Height) r=r with {Height=r.Height-cut};
                rows[j]=rows[j] with {Bounds=r};
            }
            h-=cut;
        }
        float sx=(area.Width-20*Current.Scale)/Math.Max(1,w);
        float scale=Math.Min(TipScale,Math.Min(sx,area.Height/Math.Max(1,h)));
        long now=Environment.TickCount64;
        string title=rows.FirstOrDefault(row=>!string.IsNullOrEmpty(row.Caption))?.Caption??"";
        if (shownTip!=title || now-lastTip>160) tipStart=now;
        shownTip=title;
        lastTip=now;
        float elapsed=OverviewInventory.AnimateTips?(now-tipStart)/OverviewInventory.AnimationDuration:1000;
        float reveal=Math.Clamp(elapsed/140,0,1);
        float slide=6*scale*MathF.Pow(1-reveal,3);
        int compareRow=0;
        for(int i=0;i<rows.Count;i++)
        {
            var c=rows[i];
            var b=c.Bounds;
            var target=new UiRect(area.X+10*Current.Scale+(b.X-x)*sx,area.Y+(b.Y-y)*scale+slide,b.Width*sx,b.Height*scale);
            var placed=c with {Bounds=target,Clip=area,TextScale=c.TextScale*scale};
            bool difference=c.Name.Contains("-value-") && c.Caption is ['↑' or '↓',' ',..];
            float alpha=difference?Math.Clamp((elapsed-45-Math.Min(10,compareRow++)*18)/120,0,1):reveal;
            if (alpha<1)
                placed=placed with {Properties=new Dictionary<string,string>(c.Properties)
                    {["Alpha"]=(alpha*alpha*(3-2*alpha)).ToString(System.Globalization.CultureInfo.InvariantCulture)}};
            // Draw arrows independently of the installed font's Unicode coverage.
            if (difference && c.Properties.TryGetValue("TextColour",out var colour))
            {
                string value=c.Caption[2..];
                var size=Measure(value,0);
                float unit=size.Height*scale/12;
                float right=target.X+target.Width-size.Width*scale;
                var tint=colour=="0.45 0.85 0.35"?new Vector4(.45f,.85f,.35f,1):new Vector4(1,.32f,.25f,1);
                bool up=c.Caption[0]=='↑';
                for(int k=0;k<5;k++)
                {
                    float width=k==4?3:1+2*k;
                    float top=k==4?(up?4:0):(up?k:6-k);
                    var strip=new UiRect(right-(6+width/2)*unit,target.Y+(2+top)*unit,width*unit,(k==4?3:1)*unit);
                    controls.Add(new UiControl(c.Name+"-arrow-"+k,"Widget",strip,"","","",true,placed.Properties,tint,
                        Pickable:false,Clip:area));
                }
                placed=placed with {Caption=value};
            }
            controls[__state+i]=placed;
        }
    }
}
