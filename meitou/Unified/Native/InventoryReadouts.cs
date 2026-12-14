using Meitou.Data.Gameplay.Bodies;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Items;
using System.Numerics;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Host;
using Meitou.Simulation;

namespace Nue.Unified;

internal sealed partial class NativeInventory
{
    private static readonly Type Panels = NativeHud.Ui("HudPanels");
    private static readonly Type PlayerType = Game("PlayerInterface");
    private static readonly System.Reflection.MethodInfo StatsLines = AccessTools.Method(Panels,"StatsLines");
    private static readonly System.Reflection.PropertyInfo Session = AccessTools.Property(PlayerType,"Session"),
        Colour = AccessTools.Property(PlayerType,"StatLabelColour");

    private static void Caption(object canvas,string title,UiRect rect,float size,bool paper=false)
    {
        var fit=Fit.Invoke(Renderer.GetValue(canvas),[title,rect.Width,size,0f,false]);
        Text.Invoke(canvas,[fit,rect,size,paper?new Vector4(.11f,.075f,.04f,1):new Vector4(.95f,.87f,.72f,1),0f,false]);
    }

    private static readonly System.Reflection.MethodInfo Burden=AccessTools.Method(NativeHud.Ui("InventoryLayout"),"BurdenText");
    private void Vitals(object canvas,object player,CharacterSnapshot owner,UiRect box,float s)
    {
        UiRect Header(float x,float w)=>new(box.X+x*s,box.Y+6*s,w*s,25*s);
        if (Session.GetValue(player) is WorldSession session)
            Caption(canvas,$"c.{session.World.Player.Money:N0}",Header(180,110),13*s,true);
        if (owner.ItemGrid is {} grid)
        {
            var burden=((string,string?))Burden.Invoke(null,[owner.Hud?.Encumbrance ?? grid.Burden])!;
            Caption(canvas,$"{grid.TotalWeight:0}/{grid.CarryCapacity:0}  {burden.Item1}",Header(290,225),13*s,true);
        }
        string disguise=owner.Disguise?.Faction ?? "";
        Caption(canvas,"Disguise: "+(disguise.Length==0?"None":disguise),Header(515,210),13*s,true);
        if (owner.Hud is not {} hud) return;
        var tab=new UiRect(box.X+12*s,box.Y+681*s,87*s,36*s);
        if (InventoryButton(canvas,Id+13,tab,stats?"Stats":"Health",false)) stats=!stats;
        var lines=new List<string>();
        if (stats)
        {
            foreach(var line in (Array)StatsLines.Invoke(null,[owner,Colour.GetValue(player)])!)
            {
                if (line==null) continue;
                var type=line.GetType();
                lines.Add($"{AccessTools.Property(type,"Label").GetValue(line)} {AccessTools.Property(type,"Value").GetValue(line)}");
            }
        }
        else
        {
            lines.Add($"{(hud.Robot?"Oil":"Blood")} {hud.Blood:0}");
            lines.AddRange(owner.HealthParts.Select(p=>$"{p.Name} {p.Flesh-p.Stun:0}"));
            if (!hud.Robot && owner.Body is {} status) lines.Add($"Hunger {status.Hunger*100:0}");
        }
        int cols=Math.Max(1,lines.Count>5 ? (lines.Count+1)/2 : lines.Count);
        float w=574*s/cols;
        for (int i=0;i<lines.Count;i++)
            Caption(canvas,lines[i],new UiRect(box.X+103*s+(i%cols)*w,box.Y+(lines.Count>5?678+21*(i/cols):688)*s,w-3*s,20*s),12*s);
    }

    private static GameDatabase? data;
    private string? selectedPart;
    private sealed record Gear(InventoryItemView Item, ArmourPiece Armour);
    private readonly record struct Protection(float Coverage, float Cut, float Blunt, float Harpoon);

    private void Inspector(object canvas, CharacterSnapshot owner, UiRect box, float s, Action<string,UiRect,float> label)
    {
        if (data is not {} database || owner.ItemGrid is not {} grid) return;
        var gear = new List<Gear>();
        foreach (var item in grid.Items)
        {
            if (!InventoryCommands.IsEquipmentSection(item.Section) ||
                database.Find(item.Record) is not { Type: FcsRecordType.Armour } record) continue;

            var piece = ArmourData.From(record);
            gear.Add(new(item, ArmourPiece.Create(piece, ArmourPiece.QualityOf(piece, item.Level), ArmourPiece.Graded(piece, item.Level))));
        }


        NativeHud.Panel(canvas,box);
        var parts=owner.HealthParts;
        var estimates=parts.Select(p=>Estimate(p.Id,gear)).ToArray();
        int selected=Array.FindIndex(parts.ToArray(),p=>p.Id==selectedPart);
        var value=selected<0 ? Average(estimates) : estimates[selected];
        var row=box with {Height=26*s};
        label("Armour coverage",row,15);
        if (parts.Count>=3)
            Radar(canvas,box,s,parts.Select(p=>(p.Name,Shape(database,p.Id))).ToArray(),estimates,selected,label);
        for(int i=0;i<parts.Count;i++)
        {
            var part=parts[i];
            var cell=row with {X=box.X+8*s+162*s*(i%2),Y=box.Y+(370+30*(i/2))*s,Width=158*s,Height=26*s};
            if (InventoryButton(canvas,Id+32+(ulong)i,cell,$"{part.Name}  {estimates[i].Coverage:P0}",i==selected))
                selectedPart=i==selected ? null : part.Id;
        }
        row=row with {Y=box.Y+243*s};
        label(selected<0 ? "Estimated armour protection" : parts[selected].Name,row,15);
        foreach(string line in new[]{$"Coverage   {value.Coverage:P0}",$"Cut resistance   {value.Cut:P0}",
            $"Blunt resistance   {value.Blunt:P0}",$"Harpoon resistance   {value.Harpoon:0.#} pts"})
        {
            row=row with {Y=row.Y+24*s};
            label(line,row,14);
        }
    }

    private static Protection Estimate(string part, List<Gear> gear)
    {
        float uncovered = 1, cutRemaining = 1, bluntRemaining = 1, harpoon = 0;
        foreach (var item in gear)
        {
            var piece = item.Armour;
            float chance = Math.Clamp(piece.Data.CoverageOf(part), 0, 100) / 100f;
            // Coverage rolls are independent, while cut and blunt stack on damage remaining.
            uncovered *= 1 - chance;
            cutRemaining *= 1 - chance * piece.CutDefence;
            bluntRemaining *= 1 - chance * piece.BluntDefence;
            harpoon += chance * piece.PierceDefence;
        }
        return new(1 - uncovered, 1 - cutRemaining, 1 - bluntRemaining, harpoon);
    }

    private static Protection Average(ICollection<Protection> estimates) => estimates.Count == 0 ? default :
        new(estimates.Average(p => p.Coverage), estimates.Average(p => p.Cut), estimates.Average(p => p.Blunt), estimates.Average(p => p.Harpoon));

    private static string Shape(GameDatabase database, string id)
    {
        if (database.Find(id) is not {} record) return "";
        var template = BodyPartTemplate.From(record);
        return (template.Type, template.Side) switch
        {
            (BodyPartType.Head, _) => "head",
            (BodyPartType.Arm, BodySide.Left) => "left arm",
            (BodyPartType.Arm, BodySide.Right) => "right arm",
            (BodyPartType.Leg, BodySide.Left) => "left leg",
            (BodyPartType.Leg, BodySide.Right) => "right leg",
            (BodyPartType.Torso, _) when id == ArmourData.ChestPartId => "chest",
            _ => record.Name.Trim().ToLowerInvariant()
        };
    }


    private static readonly string[] AxisOrder=["head","chest","right arm","right leg","left leg","left arm","stomach"];
    private static readonly Vector4[] Palette=[
        new(1,.62f,.22f,1),new(.30f,.88f,1,1),new(.57f,1,.39f,1),new(1,.45f,.81f,1),new(1,.91f,.33f,1)];
    private readonly int[] colours=[0,1,2];
    private static class Chart
    {
        internal static readonly System.Reflection.MethodInfo Line=AccessTools.Method(Renderer.PropertyType,"Line");
    }

    private void Radar(object canvas,UiRect box,float s,(string Name,string Shape)[] parts,
        Protection[] estimates,int selected,Action<string,UiRect,float> label)
    {
        var painter=Renderer.GetValue(canvas);
        var input=Input.GetValue(canvas);
        var centre=new Vector2(box.X+box.Width/2,box.Y+124*s);
        int n=parts.Length;
        var order=Enumerable.Range(0,n).OrderBy(i=>
        {
            int rank=Array.IndexOf(AxisOrder,parts[i].Shape);
            return rank<0 ? n+7 : rank;
        }).ToArray();
        var axes=new Vector2[n];
        var values=new Vector3[n];
        void Line(Vector2 a,Vector2 b,float thickness,Vector4 colour)
        {
            if (Vector2.DistanceSquared(a,b)>.001f)
                Chart.Line.Invoke(painter,[a,b,Math.Max(1f,thickness*s),colour]);
        }
        for(int i=0;i<n;i++)
        {
            float angle=MathF.Tau*i/n;
            var dir=new Vector2(MathF.Sin(angle),-MathF.Cos(angle));
            axes[i]=dir*70*s;
            var p=estimates[order[i]];
            values[i]=Vector3.Clamp(new(p.Coverage,p.Cut,p.Blunt),Vector3.Zero,Vector3.One);
            bool highlighted=order[i]==selected;
            Line(centre,centre+axes[i],highlighted?2:1,highlighted?Vector4.One:new Vector4(.8f,.72f,.6f,.45f));
            var pos=centre+new Vector2(dir.X*126*s,dir.Y*86*s);
            label(parts[order[i]].Name,new UiRect(pos.X-42*s,pos.Y-10*s,84*s,20*s),12);
        }
        for(int i=0;i<n;i++)
        {
            int j=(i+1)%n;
            for(int ring=1;ring<=4;ring++)
                Line(centre+axes[i]*(ring*.25f),centre+axes[j]*(ring*.25f),1,new Vector4(.8f,.72f,.6f,.36f));
        }
        for(int k=0;k<3;k++)
        {
            var cell=new UiRect(box.X+(5+110*k)*s,box.Y+215*s,110*s,28*s);
            RegisterOverlay.Invoke(input,[cell]);
            var hit=((bool,bool,bool,bool,bool))Interact.Invoke(input,[Id+20+(ulong)k,cell,"Click to change colour",false,false])!;
            if (hit.Item3) colours[k]=(colours[k]+1)%Palette.Length;
            var ink=Palette[colours[k]];
            string title=k switch {0=>"Coverage",1=>"Cut",_=>"Blunt"};
            Text.Invoke(canvas,[title,cell,13*s,ink,0f,false]);
            for(int i=0;i<n;i++)
            {
                int j=(i+1)%n;
                Line(centre+axes[i]*values[i][k],centre+axes[j]*values[j][k],2,ink);
            }
        }
    }
}
