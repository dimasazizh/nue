using System.Numerics;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Simulation;

namespace Nue.Unified;

internal sealed partial class NativeInventory
{
    private static readonly System.Reflection.MethodInfo SelectMember=AccessTools.Method(Game("PlayerInterface"),"Select",
        [typeof(IReadOnlyList<CharacterId>),typeof(bool),typeof(bool)]);
    private static bool rosterOpen;
    private static int rosterPage,rosterFilter,rosterTab=-1;
    private static string rosterQuery="";

    internal static void ResetRoster()
    {
        rosterOpen=false;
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

        NativeHud.Panel(canvas,area with {Height=44*s});
        if (Button(0,Box(8,6,34,32),"<") && count>0)
            Pick(members[current<=0 ? count-1 : current-1]);
        if (Button(1,Box(48,6,196,32),(current<0?"Select member":name(members[current]))+"   v",true))
            rosterOpen=!rosterOpen;
        if (Button(2,Box(250,6,34,32),">") && count>0)
            Pick(members[(current+1)%count]);
        if (count<6)
        {
            int slot=0;
            for(int i=0;i<count;i++)
                if (i!=current && Button(10+i,Box(300+slot++*200,6,194,32),name(members[i]))) Pick(members[i]);
        }
        else Caption(canvas,$"{current+1} / {count}      Click the name to open the squad list",Box(292,6,396,32),14*s);
        if (!rosterOpen) return false;

        // Replace the page while picking so the underlying grids cannot take a drop.
        var cover=area with {Y=area.Y+46*s,Height=area.Height-46*s};
        RegisterOverlay.Invoke(input,[cover]);
        var panel=Box(48,48,864,340);
        NativeHud.Panel(canvas,panel);
        var pointer=(Vector2)Pointer.GetValue(input)!;
        if (!fading && JustPressed.GetValue(input) is true && pointer.Y>=cover.Y &&
            (pointer.X<panel.X || pointer.X>panel.X+panel.Width || pointer.Y>panel.Y+panel.Height))
        {
            ResetRoster();
            return true;
        }
        var field=Box(60,60,410,32);
        const ulong search=key+20;
        if (Edit.Invoke(canvas,[search,field,rosterQuery,true,12f,null]) is string result) rosterQuery=result;
        bool editing=Editing.GetValue(input) is ulong active && active==search;
        string query=(editing?(string)Buffer.GetValue(input)!:rosterQuery).Trim();
        if (!editing && query.Length==0) Caption(canvas,"Search squad",field,14*s);
        string[] labels=["All","Injured","Idle","Selected group"];
        for(int i=0;i<labels.Length;i++)
            if (Button(21+i,Box(480+105*i,60,101,32),labels[i],rosterFilter==i))
            {
                rosterFilter=i;
                rosterPage=0;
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
        int pages=Math.Max(1,(cards.Length+11)/12);
        rosterPage=Math.Min(rosterPage,pages-1);
        for(int i=0;i<12 && rosterPage*12+i<cards.Length;i++)
        {
            var card=cards[rosterPage*12+i];
            float x=60+211*(i%4),y=102+78*(i/4);
            if (Button(32+i,Box(x,y,205,34),card.Name,card.Member.Id==selected.FirstOrDefault()?.Id))
                Pick(card.Member);
            Caption(canvas,card.Status,Box(x,y+34,205,24),13*s);
            Gauge(canvas,Box(x+8,y+59,189,4),card.Health,card.Injured?
                new Vector4(.91f,.53f,.22f,1):new Vector4(.55f,.71f,.39f,1));
        }
        if (cards.Length==0) Caption(canvas,"No matching members",Box(60,120,840,32),15*s);
        if (pages>1)
        {
            if (Button(26,Box(330,342,44,32),"<")) rosterPage=(rosterPage+pages-1)%pages;
            Caption(canvas,$"{rosterPage+1} / {pages}",Box(374,342,212,32),14*s);
            if (Button(27,Box(586,342,44,32),">")) rosterPage=(rosterPage+1)%pages;
        }
        return true;
    }
}
