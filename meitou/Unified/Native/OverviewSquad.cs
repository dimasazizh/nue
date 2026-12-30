using System.Numerics;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Simulation;

namespace Nue.Unified;

internal sealed partial class NativeInventory
{
    private static readonly System.Reflection.MethodInfo SelectMember=AccessTools.Method(Game("PlayerInterface"),"Select",
        [typeof(IReadOnlyList<CharacterId>),typeof(bool),typeof(bool)]);
    private static class Portraits
    {
        internal static readonly System.Reflection.PropertyInfo Bar=AccessTools.Property(Game("PlayerInterface"),"PortraitBar"),
            Size=AccessTools.Property(Bar.PropertyType,"PortraitSize");
        internal static readonly System.Reflection.MethodInfo Cells=AccessTools.Method(Bar.PropertyType,"MemberCellsById"),
            // Select the shared overload without the newer prison and slave flags.
            Tile=AccessTools.Method(NativeHud.Ui("Kit.KitCanvas"),"PortraitTile",
                [typeof(ulong),typeof(UiRect),typeof(float),typeof(Meitou.Game.Rendering.Gpu.SampledTexture?),
                 typeof(Vector4),typeof(bool),typeof(string),typeof(bool),typeof(bool),typeof(bool),
                 typeof(bool),typeof(bool),typeof(string),typeof(string),typeof(bool),typeof(bool),
                 typeof(float),typeof(bool),typeof(bool),typeof(bool)]);
        // Reflection requires an argument for every optional parameter. Meitou
        // 0.34 appended four status effects to the 15-argument portrait call.
        internal static readonly object?[] StatusDefaults=Tile.GetParameters().Skip(15)
            .Select(p=>p.DefaultValue).ToArray();
        internal static Dictionary<CharacterId,int> Index=[];
        internal static object? Atlas;
        internal static int Width,Height,Pixels;
    }

    internal static void LoadPortraits(object player,object? atlas,int width,int height)
    {
        var bar=Portraits.Bar.GetValue(player);
        Portraits.Atlas=atlas;
        Portraits.Width=width;
        Portraits.Height=height;
        Portraits.Pixels=(int)Portraits.Size.GetValue(bar)!;
        Portraits.Index=(Dictionary<CharacterId,int>)Portraits.Cells.Invoke(bar,null)!;
    }

    private static bool MemberButton(object canvas,ulong id,UiRect rect,CharacterSnapshot member,string title,bool selected,bool expanded=false,bool selector=false)
    {
        if (Portraits.Atlas==null || Portraits.Width<=0 || Portraits.Height<=0 ||
            !Portraits.Index.TryGetValue(member.Id,out var cell))
            return InventoryButton(canvas,id,rect,title,selected);
        // Match SquadDock's atlas stride and use Kit for selection, injury and combat states.
        float x=cell%16*256,y=cell/16*256;
        var uv=new Vector4(x/Portraits.Width,y/Portraits.Height,
            (x+Portraits.Pixels)/Portraits.Width,(y+Portraits.Pixels)/Portraits.Height);
        float side=expanded?Math.Min(rect.Height*.80f,rect.Width):Math.Min(rect.Height,rect.Width*.4f);
        var tile=rect with {X=expanded?rect.X+(rect.Width-side)/2:rect.X,Width=side,Height=side};
        RegisterOverlay.Invoke(Input.GetValue(canvas),[tile]);
        bool down=member.Body is {Dead:true} or {Unconscious:true};
        bool hurt=member.HealthParts.Any(p=>p.Flesh-p.Stun<p.Maximum);
        var hit=((bool,bool,bool))Portraits.Tile.Invoke(canvas,[id+0x100000UL,tile,side,Portraits.Atlas,uv,
            true,"",selected,true,hurt,member.CombatMode,down,"clip",expanded?null:selector?SelectorHelp:title,false,
            ..Portraits.StatusDefaults])!;
        NativeArtwork.PortraitStatus(canvas,member,tile);
        var label=expanded?rect with {Y=rect.Y+side+2,Height=rect.Height-side-2}:
            rect with {X=rect.X+side+2,Width=rect.Width-side-2};
        return InventoryButton(canvas,id,label,title,selected) || hit.Item1;
    }

    private static readonly System.Reflection.MethodInfo SelectorHint=AccessTools.Method(
        NativeHud.Ui("Kit.KitInput"),"SetTooltip",[typeof(UiRect),typeof(string)]);
    private const ulong RosterSearch=0x4e556014UL;
    private static readonly System.Reflection.PropertyInfo RosterRight=AccessTools.Property(
        NativeHud.Ui("Kit.KitInput"),"RightJustPressed");
    private static readonly System.Reflection.MethodInfo FocusSearch=AccessTools.Method(
        NativeHud.Ui("Kit.KitInput"),"BeginEdit");
    private static readonly System.Reflection.MethodInfo BlurSearch=AccessTools.Method(
        NativeHud.Ui("Kit.KitInput"),"CancelEdit");
    private const string SelectorHelp="Left-click to search squad members. Right-click to open squad member selection.";
    private static object? rosterInput;
    private static bool rosterOpen,quickSearch;
    private static int rosterPage,rosterFilter,rosterTab=-1;
    private static string rosterQuery="";

    internal static void ResetRoster()
    {
        if (rosterInput!=null && Editing.GetValue(rosterInput) is ulong active && active==RosterSearch)
            BlurSearch.Invoke(rosterInput,null);
        rosterInput=null;
        tradePickerSide=0;
        rosterOpen=quickSearch=false;
        rosterPage=rosterFilter=0;
        rosterQuery="";
    }

    internal static bool Roster(object canvas,object player,IReadOnlyList<CharacterSnapshot> selected,
        UiRect area,float s,int tab,bool fading,Func<CharacterSnapshot,string> name)
    {
        if (rosterTab!=tab) ResetRoster();
        rosterTab=tab;
        if (NativeSubject.Session(player) is not {} session) return false;
        var snapshot=session.CurrentSnapshot;
        var ids=snapshot.PlayerSquads.SelectMany(group=>group.Members).Distinct().ToArray();
        var wanted=ids.ToHashSet();
        var available=snapshot.Characters.Where(c=>wanted.Contains(c.Id)).ToDictionary(c=>c.Id);
        var members=ids.Where(available.ContainsKey).Select(id=>available[id]).ToArray();
        int count=members.Length;
        int current=Array.FindIndex(members,c=>c.Id==selected.FirstOrDefault()?.Id);
        const ulong key=0x4e556000UL;
        var input=Input.GetValue(canvas)!;
        UiRect Box(float x,float y,float w,float h)=>new(area.X+x*s,area.Y+y*s,w*s,h*s);
        bool Button(int index,UiRect rect,string text,bool on=false)=>
            InventoryButton(canvas,key+(ulong)index,rect,text,on) && !fading;
        bool Member(int index,UiRect rect,CharacterSnapshot member,bool on=false)=>
            MemberButton(canvas,key+(ulong)index,rect,member,name(member),on) && !fading;
        void Pick(CharacterSnapshot c)
        {
            SelectMember.Invoke(player,[new CharacterId[]{c.Id},false,false]);
            ResetRoster();
        }

        var pointer=(Vector2)Pointer.GetValue(input)!;
        var selector=Box(48,6,196,32);
        var header=area with {Height=44*s};
        NativeHud.Panel(canvas,header);
        if (!fading && RosterRight.GetValue(input) is true && header.Contains(pointer.X,pointer.Y))
        {
            bool expand=!rosterOpen;
            ResetRoster();
            rosterOpen=expand;
        }
        if (Button(0,Box(8,6,34,32),"<") && count>0)
            Pick(members[current<=0 ? count-1 : current-1]);
        if (Button(2,Box(250,6,34,32),">") && count>0)
            Pick(members[(current+1)%count]);
        if (!quickSearch && (current<0?Button(1,selector,"Select member",true):Member(1,selector,members[current],true)))
        {
            ResetRoster();
            quickSearch=true;
            FocusSearch.Invoke(input,[RosterSearch,"",selector]);
        }
        if (!quickSearch && selector.Contains(pointer.X,pointer.Y))
            SelectorHint.Invoke(input,[selector,SelectorHelp]);
        if (!quickSearch)
        {
            if (count<6)
            {
                int slot=0;
                for(int i=0;i<count;i++)
                    if (i!=current && Member(10+i,Box(300+slot++*200,6,194,32),members[i])) Pick(members[i]);
            }
            else
            {
                Caption(canvas,$"{current+1} / {count}",Box(288,6,76,32),14*s);
                float space=area.Width/s-376;
                int visible=Math.Min(count-1,(int)(space/146));
                float pitchX=space/visible;
                for(int i=0;i<visible;i++)
                {
                    int index=(current+1+i)%count;
                    if (Member(1000+index,Box(366+i*pitchX,6,pitchX-5,32),members[index]))
                        Pick(members[index]);
                }
            }
        }
        if (!rosterOpen && !quickSearch) return false;
        return RosterChoices(canvas,area,s,selector,members,selected,name,Pick,fading,false);
    }

    private static bool RosterChoices(object canvas,UiRect area,float s,UiRect selector,
        CharacterSnapshot[] members,IReadOnlyList<CharacterSnapshot> selected,
        Func<CharacterSnapshot,string> name,Action<CharacterSnapshot> pick,bool fading,bool trade)
    {
        const ulong key=0x4e556000UL;
        var input=Input.GetValue(canvas)!;
        var pointer=(Vector2)Pointer.GetValue(input)!;
        var header=area with {Height=44*s};
        UiRect Box(float x,float y,float w,float h)=>new(area.X+x*s,area.Y+y*s,w*s,h*s);
        bool Button(int index,UiRect rect,string text,bool on=false)=>
            InventoryButton(canvas,key+(ulong)index,rect,text,on) && !fading;
        void Pick(CharacterSnapshot member)
        {
            ResetRoster();
            pick(member);
        }
        string SearchBox(UiRect field)
        {
            rosterInput=input;
            if (SearchField(canvas,RosterSearch,field,rosterQuery,s) is string result) rosterQuery=result;
            bool editing=Editing.GetValue(input) is ulong active && active==RosterSearch;
            string term=(editing?(string)Buffer.GetValue(input)!:rosterQuery).Trim();
            if (!editing && term.Length==0) Caption(canvas,"Search squad",field,14*s);
            return term;
        }
        if (quickSearch)
        {
            string term=SearchBox(selector);
            var matches=members.Where(c=>name(c).Contains(term,StringComparison.OrdinalIgnoreCase)).Take(5).ToArray();
            float start=300,end=area.Width/s;
            if(trade)
            {
                float before=(selector.X-area.X)/s-50;
                float after=(selector.X+selector.Width-area.X)/s+120;
                start=before-50>end-after?50:after;
                if(start==50) end=before;
            }
            float pitchX=Math.Min(200,(end-start-52)/5);
            if (matches.Length==0) Caption(canvas,"No matches",Box(start,6,194,32),14*s);
            for(int i=0;i<matches.Length;i++)
                if (MemberButton(canvas,key+10+(ulong)i,Box(start+i*pitchX,6,pitchX-6,32),
                    matches[i],name(matches[i]),false) && !fading) Pick(matches[i]);
            if (Button(15,Box(end-48,6,40,32),"X")) ResetRoster();
            if (JustPressed.GetValue(input) is true && !header.Contains(pointer.X,pointer.Y)) ResetRoster();
            return false;
        }
        // The roster owns all pointer input below the selector while expanded.
        var panel=area with {Y=area.Y+48*s,Height=area.Height-48*s};
        RegisterOverlay.Invoke(input,[panel]);
        float width=area.Width/s, bottom=area.Height/s;
        string query=SearchBox(Box(14,62,width-646,36));
        string[] labels=["All","Injured","Idle","Selected group"];
        for(int i=0;i<labels.Length;i++)
            if (Button(21+i,Box(width-620+140*i,62,134,36),labels[i],rosterFilter==i))
            {
                rosterFilter=i;
                rosterPage=0;
            }
        if (Button(25,Box(width-50,62,36,36),"X"))
        {
            ResetRoster();
            return true;
        }
        var cards=members.Select(c=>{
            float max=c.HealthParts.Sum(p=>p.Maximum);
            float health=max>0?c.HealthParts.Sum(p=>Math.Max(0,p.Flesh-p.Stun))/max:1;
            bool injured=health<.999f || c.Body is {Unconscious:true};
            string status=c.Body is {Dead:true}?"Dead":c.Body is {Unconscious:true}?"Knocked out":
                injured?"Injured":c.Body is {Hunger:<1} && c.Hud is {Robot:false}?"Hungry":"Healthy";
            return (Member:c,Name:name(c),Status:status,Health:health,Injured:injured);
        }).Where(card=>card.Name.Contains(query,StringComparison.OrdinalIgnoreCase) && (rosterFilter switch
        {
            1=>card.Injured,
            2=>string.IsNullOrEmpty(card.Member.Activity) || card.Member.Activity=="Idle",
            3=>trade?card.Member.Selected:selected.Any(c=>c.Id==card.Member.Id),
            _=>true
        })).ToArray();
        int columns=Math.Max(4,(int)(width/160));
        int rows=Math.Max(1,(int)((bottom-164)/166));
        int capacity=columns*rows;
        int pages=Math.Max(1,(cards.Length+capacity-1)/capacity);
        rosterPage=Math.Min(rosterPage,pages-1);
        float pitch=(width-16)/columns, height=(bottom-164)/rows;
        for(int i=0;i<capacity && rosterPage*capacity+i<cards.Length;i++)
        {
            var card=cards[rosterPage*capacity+i];
            float x=14+pitch*(i%columns),y=114+height*(i/columns);
            if (MemberButton(canvas,key+32+(ulong)i,Box(x,y,pitch-12,Math.Min(height-8,158)),
                card.Member,card.Name,card.Member.Id==selected.FirstOrDefault()?.Id,true) && !fading)
            {
                Pick(card.Member);
                return true;
            }
        }
        if (cards.Length==0) Caption(canvas,"No matching members",Box(14,120,width-28,32),15*s);
        if (pages>1)
        {
            if (Button(26,Box(width/2-150,bottom-44,44,32),"<")) rosterPage=(rosterPage+pages-1)%pages;
            Caption(canvas,$"{rosterPage+1} / {pages}",Box(width/2-106,bottom-44,212,32),14*s);
            if (Button(27,Box(width/2+106,bottom-44,44,32),">")) rosterPage=(rosterPage+1)%pages;
        }
        return true;
    }
}
