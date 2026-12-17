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
    private readonly record struct Protection(float Coverage, float Cut, float Blunt, float Harpoon, float Efficiency=0);

    private void Inspector(object canvas, CharacterSnapshot owner, UiRect box, float s, Action<string,UiRect,float> label)
    {
        if (data is not {} database || owner.ItemGrid==null) return;
        var gear=EquippedArmour(database,owner);
        NativeHud.Panel(canvas,box);
        var parts=owner.HealthParts;
        var estimates=parts.Select(p=>Estimate(p.Id,gear)).ToArray();
        int selected=Array.FindIndex(parts.ToArray(),p=>p.Id==selectedPart);
        var value=selected<0 ? Average(estimates) : estimates[selected];
        var row=box with {Height=26*s};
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

    private static List<Gear> EquippedArmour(GameDatabase database,CharacterSnapshot owner)
    {
        var gear = new List<Gear>();
        foreach (var item in owner.ItemGrid!.Items)
        {
            if (!InventoryCommands.IsEquipmentSection(item.Section) ||
                database.Find(item.Record) is not { Type: FcsRecordType.Armour } record) continue;

            var piece = ArmourData.From(record);
            gear.Add(new(item, ArmourPiece.Create(piece, ArmourPiece.QualityOf(piece, item.Level), ArmourPiece.Graded(piece, item.Level))));
        }
        return gear;
    }

    private static UnifiedMod.Options? inspectorSettings;
    private static readonly string[] Views=["Empty","Spider chart","Armor stack graph","Health bars"];
    private int inspectorView;
    private static readonly System.Reflection.FieldInfo SplitStacks=AccessTools.Field(NativeHud.Ui("InventoryWindows"),"SplitStacks"),
        RotateItems=AccessTools.Field(NativeHud.Ui("InventoryWindows"),"RotateItems");
    internal static void ResetInspector() =>
        primary.inspectorView=Math.Max(0,Array.IndexOf(Views,inspectorSettings?.InventoryInspector));

    private static void Shortcuts(object canvas,object player,UiRect box,float s)
    {
        var windows=Inventory.GetValue(player);
        bool split=SplitStacks.GetValue(windows) is true;
        float y=box.Y+8*s;
        Caption(canvas,"INVENTORY SHORTCUTS",new(box.X,y,box.Width,28*s),16*s);
        y+=34*s;
        void Row(string key,string action)
        {
            float half=box.Width/2;
            Caption(canvas,key,new(box.X,y,half,26*s),14*s);
            Caption(canvas,action,new(box.X+half,y,half,26*s),14*s);
            y+=27*s;
        }
        Row("Left click",split?"Pick up stack":"Pick up one");
        if (split)
        {
            Row("Shift + left click","Pick up half");
            Row("Alt + left click","Pick up one");
            Row("Shift + Alt + left click","Choose quantity");
        }
        else Row("Shift or Ctrl + left click","Pick up stack");
        Row("Right click","Cancel drag");
        if (RotateItems.GetValue(windows) is true && NativeSubject.Session(player) is {} session)
        {
            string key=session.Bindings.Format(Meitou.Game.Host.Input.InputAction.RotateItem);
            if (key.Length>0) Row(key,"Rotate item");
        }
    }

    private void OverviewChart(object canvas,object player,CharacterSnapshot owner,UiRect box,float s)
    {
        var limbs=InventoryPage.Current.LimbButton;
        var toggle=limbs with {X=box.X+box.Width-limbs.Width};
        var input=Input.GetValue(canvas);
        var pointer=(Vector2)Pointer.GetValue(input)!;
        int next=(inspectorView+1)%Views.Length;
        bool forward=InventoryButton(canvas,Id+24,toggle,next==0?"Close":Views[next],false);
        if (!OverviewInventory.FadingInventory)
        {
            if (toggle.Contains(pointer.X,pointer.Y) && RosterRight.GetValue(input) is true)
                inspectorView=(inspectorView+Views.Length-1)%Views.Length;
            else if (forward) inspectorView=next;
        }
        float unit=Math.Min(s,box.Width/340);
        if (inspectorView==0)
        {
            Shortcuts(canvas,player,box,unit);
            return;
        }
        if (inspectorView==3)
        {
            HealthBars(canvas,owner,box with {Height=toggle.Y-box.Y-6*s},unit);
            return;
        }
        if (data is not {} database || owner.ItemGrid==null || owner.HealthParts.Count==0) return;
        var gear=EquippedArmour(database,owner);
        var parts=owner.HealthParts;
        var estimates=parts.Select(p=>Estimate(p.Id,gear)).ToArray();
        if (inspectorView==1 && parts.Count>=3)
        {
            var plot=new UiRect(box.X+(box.Width-340*unit)/2,toggle.Y-244*unit,340*unit,243*unit);
            Radar(canvas,plot,unit,parts.Select(p=>(p.Name,Shape(database,p.Id))).ToArray(),estimates,-1,
                (title,rect,size)=>Caption(canvas,title,rect,size*unit));
            return;
        }

        ChartLegend(canvas,box,unit);
        float step=(toggle.Y-box.Y-32*s)/parts.Count;
        float names=92*unit, width=box.Width-names-6*unit;
        var renderer=Renderer.GetValue(canvas);
        for(int i=0;i<parts.Count;i++)
        {
            float y=box.Y+28*s+i*step;
            Caption(canvas,parts[i].Name,new(box.X,y,names,step),13*unit);
            var track=new UiRect(box.X+names,y+step*.17f,width,step*.66f);
            Meter.Invoke(renderer,[track,new Vector4(.06f,.05f,.04f,.75f),0f,null,1f,0f]);
            var p=estimates[i];
            // Each metric has a 0-100% range. Keep a common 300-point axis for all rows.
            float x=track.X;
            for(int k=0;k<3;k++)
            {
                float value=Math.Clamp(k switch {0=>p.Coverage,1=>p.Blunt,_=>p.Efficiency},0,1);
                if (value<=0) continue;
                var segment=track with {X=x,Width=width*value/3};
                Meter.Invoke(renderer,[segment,Palette[colours[k]],0f,null,1f,0f]);
                if (segment.Width>=36*unit)
                    Text.Invoke(canvas,[$"{value:P0}",segment,11*unit,new Vector4(.08f,.06f,.04f,1),0f,false]);
                x+=segment.Width;
            }
        }
    }

    private static void HealthBars(object canvas,CharacterSnapshot owner,UiRect area,float s)
    {
        inventoryTrends.Select(owner.Id);
        var rows=new List<(string Label,float Value,float Max,string Rate)>();
        if (owner.Hud is {} hud)
            rows.Add((hud.Robot?"Oil":"Blood",hud.Blood,hud.BloodCapacity,
                new string('<',Math.Min(5,(int)MathF.Ceiling(Math.Abs(hud.Bleeding)/.05f)))));
        float? ko=owner.Hud?.KoPoint??owner.Hud?.Extended?.KoPoint;
        foreach(var part in owner.HealthParts)
            rows.Add((part.Name,part.Flesh-part.Stun,part.Maximum,
                ((string)PartArrows.Invoke(null,[part,ko])!).Trim()));
        if (owner.Hud is {Robot:false} && owner.Body is {} body)
            rows.Add(("Hunger",body.Hunger*100,300,owner.Hud.Fed>0?">":body.Hunger<2?"<!":owner.InBed?"":"<"));
        if (rows.Count==0) return;
        float step=area.Height/rows.Count;
        float font=Math.Min(13*s,step*.7f);
        for(int i=0;i<rows.Count;i++)
        {
            var (title,value,max,rate)=rows[i];
            float ratio=max>0?Math.Clamp(value/max,0,1):0;
            var row=new UiRect(area.X,area.Y+i*step,area.Width,step);
            var track=new UiRect(row.X+96*s,row.Y+.2f*step,row.Width-154*s,.6f*step);
            Gauge(canvas,track,ratio,ratio<.3f?new Vector4(.82f,.28f,.18f,1):
                ratio<.65f?new Vector4(.88f,.61f,.23f,1):new Vector4(.56f,.73f,.39f,1));
            Caption(canvas,title,row with {Width=92*s},font);
            if (rate.StartsWith('!')) Caption(canvas,rate,track,font);
            else DrawArrows(canvas,track,rate,inventoryTrends.Update(title,ratio),0);
            Caption(canvas,$"{value:0}",row with {X=track.X+track.Width,Width=58*s},font);
        }
    }

    private static readonly string[] Metrics=["Coverage","Blunt","Cut efficiency"];
    private void ChartLegend(object canvas,UiRect box,float s)
    {
        var input=Input.GetValue(canvas);
        for(int k=0;k<Metrics.Length;k++)
        {
            var cell=new UiRect(box.X+k*box.Width/3,box.Y,box.Width/3,26*s);
            RegisterOverlay.Invoke(input,[cell]);
            var hit=((bool,bool,bool,bool,bool))Interact.Invoke(input,
                [Id+20+(ulong)k,cell,"Left-click for next color, right-click for previous",false,false])!;
            if (!OverviewInventory.FadingInventory)
            {
                int direction=hit.Item5?-1:hit.Item3?1:0;
                colours[k]=(colours[k]+Palette.Length+direction)%Palette.Length;
            }
            Text.Invoke(canvas,[Metrics[k],cell,13*s,Palette[colours[k]],0f,false]);
        }
    }

    private static Protection Estimate(string part, List<Gear> gear)
    {
        float uncovered = 1, cutRemaining = 1, bluntRemaining = 1, harpoon = 0, prevented = 0;
        foreach (var item in gear)
        {
            var piece = item.Armour;
            float chance = Math.Clamp(piece.Data.CoverageOf(part), 0, 100) / 100f;
            // Coverage rolls are independent, while cut and blunt stack on damage remaining.
            uncovered *= 1 - chance;
            prevented += cutRemaining * chance * piece.CutDefence * (1 - piece.CutIntoStun);
            cutRemaining *= 1 - chance * piece.CutDefence;
            bluntRemaining *= 1 - chance * piece.BluntDefence;
            harpoon += chance * piece.PierceDefence;
        }
        return new(1 - uncovered, 1 - cutRemaining, 1 - bluntRemaining, harpoon,
            cutRemaining<1 ? prevented/(1-cutRemaining) : 0);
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
        ChartLegend(canvas,box,s);
        var centre=new Vector2(box.X+box.Width/2,box.Y+134*s);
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
            values[i]=Vector3.Clamp(new(p.Coverage,p.Blunt,p.Efficiency),Vector3.Zero,Vector3.One);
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
            var ink=Palette[colours[k]];
            for(int i=0;i<n;i++)
            {
                int j=(i+1)%n;
                Line(centre+axes[i]*values[i][k],centre+axes[j]*values[j][k],2,ink);
            }
        }
    }
}
