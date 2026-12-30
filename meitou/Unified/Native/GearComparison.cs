using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using HarmonyLib;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Construction;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Trading;

namespace Nue.Unified;

internal sealed partial class NativeInventory
{
    private static class Comparison
    {
        internal static readonly Type Runtime=NativeHud.Ui("TooltipRuntime");
        internal static readonly Type Tip=AccessTools.Inner(Runtime,"ItemTip");
        internal static readonly MethodInfo? WithMods=AccessTools.Method(Runtime,"ItemLines",[Tip,typeof(bool)]);
        internal static readonly MethodInfo Lines=WithMods ?? AccessTools.Method(Runtime,"ItemLines",[Tip]);
        internal static readonly MethodInfo Of=AccessTools.Method(Tip,"Of",
            [typeof(InventoryItemView),typeof(TradeItemView),typeof(string)]);
        internal static readonly PropertyInfo Record=AccessTools.Property(Tip,"Record");
        internal static readonly FieldInfo Player=AccessTools.Field(Runtime,"<player>P"),
            Last=AccessTools.Field(Runtime,"_modRowsShownFor");
        internal static readonly MethodInfo Section=AccessTools.Method(typeof(ItemFactory),"SectionOf"),
            Owner=AccessTools.Method(NativeHud.Ui("InventoryWindows"),"InventoryOwner");
        internal static bool Reading;
    }

    private static Dictionary<string,string>? craftingUses;

    private static IEnumerable<(string Input,GameRecord Product)> Recipes(GameDatabase db)
    {
        foreach (var building in db.OfType(FcsRecordType.Building))
        {
            var machine=MachineData.From(db,building);
            if (machine?.Craft is {} bench)
            {
                foreach (var option in bench.Options)
                {
                    if (db.Find(option.Item) is not {} item) continue;
                    var recipe=bench.Recipe(db,GameConstants.Default,option,machine.Inputs);
                    foreach (var input in recipe.Inputs)
                        yield return (input.Item,item);
                }
            }
            else if (machine?.Output is {} output && db.Find(output.Item) is {} product)
            {
                foreach (var input in machine.Inputs)
                    yield return (input.Item,product);
            }
        }
    }

    private static string CraftingProducts(IEnumerable<GameRecord> products)
    {
        static string? Category(GameRecord item)=>item.Type switch
        {
            FcsRecordType.Armour=>"Armors",
            FcsRecordType.LimbReplacement=>"Limb Replacements",
            FcsRecordType.Weapon or FcsRecordType.Crossbow=>"Weapons",
            FcsRecordType.Item when item.GetInt("item function",0)==16=>"Ranged ammo",
            _=>null
        };

        var names=new List<string>();
        foreach (var group in products.DistinctBy(p=>p.StringId).GroupBy(Category))
            if (group.Key is {} label && group.Count()>1) names.Add(label);
            else names.AddRange(group.Select(p=>p.ShownName()));
        return string.Join(", ",names.Distinct().Order());
    }

    private static void InstallComparison(ModContext context) =>
        context.Harmony.Patch(Comparison.Lines,postfix:new HarmonyMethod(typeof(NativeInventory),
            Comparison.WithMods==null ? nameof(CompareGear) :
            Comparison.Lines.ReturnType==typeof(List<TooltipLine>) ? nameof(CompareGearList) : nameof(CompareGearWithMods)));

    // Meitou also requests a second tooltip for the equipped item with mods disabled.
    private static void CompareGearWithMods(object __instance,object __0,bool __1,ref IReadOnlyList<TooltipLine> __result)
    {
        if (__1) CompareGear(__instance,__0,ref __result);
    }

    // 0.47 returns a concrete list. Harmony needs the exact by-ref return type.
    private static void CompareGearList(object __instance,object __0,bool __1,ref List<TooltipLine> __result)
    {
        if (!__1) return;
        IReadOnlyList<TooltipLine> lines=__result;
        CompareGear(__instance,__0,ref lines);
        __result=(List<TooltipLine>)lines;
    }

    private static void CompareGear(object __instance,object __0,ref IReadOnlyList<TooltipLine> __result)
    {
        if (Comparison.Reading || data==null ||
            Comparison.Record.GetValue(__0) is not string id || data.Find(id) is not {} record) return;
        craftingUses ??= Recipes(data).GroupBy(r=>r.Input)
            .ToDictionary(g=>g.Key,g=>CraftingProducts(g.Select(r=>r.Product)));
        if (craftingUses.TryGetValue(id,out var products))
        {
            var rows=__result.ToList();
            int at=rows.FindLastIndex(row=>row.Paragraph);
            at=at<0 ? rows.Count : at+1;
            // Reserve a full line in both floating and docked tooltip layouts.
            if (at>0) rows.Insert(at++,new TooltipLine("\u00a0",""));
            rows.Insert(at,new TooltipLine("Used for crafting:",""){KeyColour="0.909804 0.741176 0.447059"});
            rows.Insert(at+1,new TooltipLine(products,""){Paragraph=true});
            __result=rows;
            System.Diagnostics.Debug.Assert(rows[at+1].Paragraph && products.Length>0);
        }
        if (!InventoryPage.Docking) return;
        for (int i=0;i<__result.Count;i++)
            if (__result[i].Paragraph) InventoryPage.Paragraphs.Add(i);
        string section=record.Type switch
        {
            FcsRecordType.Weapon or FcsRecordType.Crossbow=>"back",
            FcsRecordType.Container=>"backpack_attach",
            FcsRecordType.Armour or FcsRecordType.Item=>(string)Comparison.Section.Invoke(null,[record])!,
            _=>""
        };
        if (!InventoryCommands.IsEquipmentSection(section)) return;
        var player=Comparison.Player.GetValue(__instance);
        var windows=Inventory.GetValue(player);
        var target=InventoryPage.HoveringTradeLeft && OverviewInventory.TradeSlot is {} partnerSlot
            ? Owner.Invoke(windows,[partnerSlot]) : Comparison.Owner.Invoke(windows,null);
        if (target is not CharacterSnapshot {ItemGrid:{} grid} receiver) return;
        var equipped=grid.Items.FirstOrDefault(i=>i.Section==section)
            ?? (section=="back"?grid.Items.FirstOrDefault(i=>i.Section=="hip"):null);
        if (equipped==null) return;

        // Ask the game for the same quality, material and modifier calculations as the hover.
        var previous=Comparison.Last.GetValue(__instance);
        IReadOnlyList<TooltipLine> worn;
        try
        {
            Comparison.Reading=true;
            var other=Comparison.Of.Invoke(null,[equipped,null,null]);
            worn=(IReadOnlyList<TooltipLine>)Comparison.Lines.Invoke(__instance,
                Comparison.WithMods==null ? [other] : [other,false])!;
        }
        finally
        {
            Comparison.Last.SetValue(__instance,previous);
            Comparison.Reading=false;
        }
        var changes=Differences(__result,worn);
        if (changes.Count==0) return;
        var combined=__result.ToList();
        if (OverviewInventory.TradingPage)
        {
            combined.Add(new TooltipLine("GEAR COMPARE","",TooltipTone.Title));
            combined.Add(new TooltipLine(receiver.Name,equipped.Name));
        }
        else combined.Add(new TooltipLine("GEAR COMPARE",equipped.Name,TooltipTone.Title));
        combined.AddRange(changes);
        __result=combined;
    }

    private const string Numeric=@"[+−-]?\d+(?:[.,]\d+)?";
    private static readonly Regex StatValue=new(
        $@"^\s*({Numeric})(?:\s*[-–/]\s*({Numeric}))?\s*(%|[a-z]+(?:/[a-z]+)?)?\s*$",
        RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);

    private static List<TooltipLine> Differences(IReadOnlyList<TooltipLine> hovered,IReadOnlyList<TooltipLine> worn)
    {
        var result=new List<TooltipLine>();
        static bool Modifier(TooltipLine r)=>r.Key.StartsWith('-') &&
            (r.ValueTone is TooltipTone.Good or TooltipTone.Bad || r.Value.EndsWith('%'));
        static Dictionary<string,TooltipLine> Stats(IReadOnlyList<TooltipLine> rows)=>
            rows.Where(r=>r.Key.Length>0 && StatValue.IsMatch(r.Value))
                .DistinctBy(r=>r.Key).ToDictionary(r=>r.Key);
        static double Number(Group g)=>double.Parse(g.Value.Replace('−','-').Replace(',','.'),CultureInfo.InvariantCulture);
        var next=Stats(hovered);
        var old=Stats(worn);
        foreach(string key in next.Keys.Union(old.Keys))
        {
            bool hasNext=next.TryGetValue(key,out var candidate), hasOld=old.TryGetValue(key,out var original);
            if ((!hasNext && !Modifier(original!)) || (!hasOld && !Modifier(candidate!))) continue;
            string sample=hasNext?candidate!.Value:original!.Value;
            string unit=StatValue.Match(sample).Groups[3].Value;
            string neutral=(unit=="x"?"1":"0")+unit;
            string a=hasNext?candidate!.Value:neutral,b=hasOld?original!.Value:neutral;
            var x=StatValue.Match(a).Groups;
            var y=StatValue.Match(b).Groups;
            if (x[3].Value!=y[3].Value || x[2].Success!=y[2].Success) continue;
            int direction=Number(x[1]).CompareTo(Number(y[1]));
            if (direction==0 && x[2].Success) direction=Number(x[2]).CompareTo(Number(y[2]));
            if (direction==0) continue;
            string label=key.TrimStart('-').Trim();
            bool lighter=label.TrimEnd(':').Equals("Weight",StringComparison.OrdinalIgnoreCase);
            bool better=lighter?direction<0:direction>0;
            result.Add(new TooltipLine(label,a+"  ("+b+") "+(direction>0?"▲":"▼"))
                {ValueColour=better?"0.45 0.85 0.35":"1 0.32 0.25"});
        }
        return result;
    }
}
