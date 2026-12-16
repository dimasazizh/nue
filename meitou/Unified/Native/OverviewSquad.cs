using System.Numerics;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Simulation;

namespace Nue.Unified;

internal sealed partial class NativeInventory
{
    private static readonly System.Reflection.MethodInfo SelectMember=AccessTools.Method(Game("PlayerInterface"),"Select",
        [typeof(IReadOnlyList<CharacterId>),typeof(bool),typeof(bool)]);
    private const ulong RosterSearch=0x4e556014UL;
    private static readonly System.Reflection.PropertyInfo RosterRight=AccessTools.Property(
        NativeHud.Ui("Kit.KitInput"),"RightJustPressed");
    private static readonly System.Reflection.MethodInfo FocusSearch=AccessTools.Method(
        NativeHud.Ui("Kit.KitInput"),"BeginEdit");
    private static readonly System.Reflection.MethodInfo BlurSearch=AccessTools.Method(
        NativeHud.Ui("Kit.KitInput"),"CancelEdit");
    private static object? rosterInput;
    private static bool rosterOpen,quickSearch;
    private static int rosterPage,rosterFilter,rosterTab=-1;
    private static string rosterQuery="";

    internal static void ResetRoster()
    {
        if (rosterInput!=null && Editing.GetValue(rosterInput) is ulong active && active==RosterSearch)
            BlurSearch.Invoke(rosterInput,null);
        rosterInput=null;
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
        if (!quickSearch && Button(1,selector,current<0?"Select member":name(members[current]),true))
        {
            ResetRoster();
            quickSearch=true;
            FocusSearch.Invoke(input,[RosterSearch,"",selector]);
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
            if (matches.Length==0) Caption(canvas,"No matches",Box(300,6,194,32),14*s);
            for(int i=0;i<matches.Length;i++)
                if (Button(10+i,Box(300+i*200,6,194,32),name(matches[i]))) Pick(matches[i]);
            if (Button(15,Box(area.Width/s-48,6,40,32),"X")) ResetRoster();
            if (JustPressed.GetValue(input) is true && !header.Contains(pointer.X,pointer.Y)) ResetRoster();
            return false;
        }
        if (count<6)
        {
            int slot=0;
            for(int i=0;i<count;i++)
                if (i!=current && Button(10+i,Box(300+slot++*200,6,194,32),name(members[i]))) Pick(members[i]);
        }
        else Caption(canvas,$"{current+1} / {count}     Left-click name to search   |   Right-click for squad list",
            Box(292,6,530,32),14*s);
        if (!rosterOpen) return false;

        // The roster owns all pointer input below the selector while expanded.
        var panel=area with {Y=area.Y+48*s,Height=area.Height-48*s};
        RegisterOverlay.Invoke(input,[panel]);
        NativeHud.Panel(canvas,panel);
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
            3=>selected.Any(c=>c.Id==card.Member.Id),
            _=>true
        })).ToArray();
        int columns=Math.Max(4,(int)(width/294));
        int rows=Math.Max(1,(int)((bottom-164)/92));
        int capacity=columns*rows;
        int pages=Math.Max(1,(cards.Length+capacity-1)/capacity);
        rosterPage=Math.Min(rosterPage,pages-1);
        float pitch=(width-16)/columns, height=(bottom-164)/rows;
        for(int i=0;i<capacity && rosterPage*capacity+i<cards.Length;i++)
        {
            var card=cards[rosterPage*capacity+i];
            float x=14+pitch*(i%columns),y=114+height*(i/columns);
            if (Button(32+i,Box(x,y,pitch-12,40),card.Name,card.Member.Id==selected.FirstOrDefault()?.Id))
            {
                Pick(card.Member);
                return true;
            }
            Caption(canvas,card.Status,Box(x,y+41,pitch-12,26),14*s);
            Gauge(canvas,Box(x+10,y+71,pitch-32,5),card.Health,card.Injured?
                new Vector4(.91f,.53f,.22f,1):new Vector4(.55f,.71f,.39f,1));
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
