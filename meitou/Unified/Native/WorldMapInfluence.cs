using System.Numerics;
using System.Runtime.InteropServices;
using HarmonyLib;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Population;

namespace Nue.Unified;

internal static partial class WorldMapRegions
{
    private readonly record struct Settlement(int Cell,int Faction,int Budget,bool Outpost);
    private readonly record struct BannerStyle(int Faction,string Name,string Dye);
    private sealed record Claims(Settlement[] Towns,Dictionary<int,LegendEntry> Styles);

    // Track changes after the first map opening, even while it is closed.
    private static void AfterTick(World __instance)
    {
        if (Worlds.TryGetValue(__instance,out var state) && __instance.Snapshot is {} snapshot &&
            __instance.SystemOf<PopulationSystem>() is {} system)
            state.Tracker.Read(__instance,system.Data,snapshot);
    }

    private sealed class ClaimTracker
    {
        // Meitou increments SitesVersion for settlement replacements, transfers
        // and removal. If unavailable, compare the actual sites each tick.
        private static readonly Func<PopulationData,int>? Version =
            AccessTools.PropertyGetter(typeof(PopulationData),"SitesVersion")?.CreateDelegate<Func<PopulationData,int>>();
        private PopulationData? source;
        private int sitesVersion,placedCount;
        private readonly List<Settlement> towns=[];
        private object? outposts;
        private readonly List<BannerStyle> players=[];
        private BannerStyle[] previous=[];
        private Claims? published;
        private long tick=long.MinValue;

        internal Claims Read(World world,PopulationData data,WorldSnapshot snapshot)
        {
            lock (towns)
            {
                int version=Version?.Invoke(data) ?? 0;
                if (published!=null && tick==snapshot.Tick && sitesVersion==version &&
                    ReferenceEquals(outposts,snapshot.Outposts)) return published;
                players.Clear();
                foreach (var faction in world.Players.Factions)
                    players.Add(new(faction.Index,faction.FactionName ?? "",faction.FactionColour ?? ""));

                if (Version==null || data!=source || sitesVersion!=version)
                {
                    towns.Clear();
                    var sites=data.Sites;
                    for (int i=0;i<sites.Count;i++)
                    {
                        var site=sites[i];
                        if (site.Town is not {} town) continue;
                        int budget=town.Type switch
                        {
                            TownType.Town => town.Radius>=5000 ? 15 : town.Radius>=3000 ? 10 : 6,
                            TownType.Village or TownType.Military or TownType.Prison => 4,
                            TownType.Outpost => 2,
                            _ => 0
                        };
                        if (budget==0) continue;
                        int faction=data.FactionOfSite(site.Index);
                        if (faction<0 || faction>=data.Factions.Count || faction==data.WildlifeFaction) continue;
                        int cell=CellAt(site.Position.X,site.Position.Z);
                        if (cell>=0) towns.Add(new(cell,faction,budget,false));
                    }
                    placedCount=towns.Count;
                    source=data;
                    sitesVersion=version;
                }
                else towns.RemoveRange(placedCount,towns.Count-placedCount);

                // Use the same position, ownership and tier as WorldMap.AddPlaces.
                foreach (var town in snapshot.Outposts)
                {
                    int cell=CellAt(town.Position.X,town.Position.Z);
                    if (cell<0 || town.Owner<0 || town.Owner==data.WildlifeFaction) continue;
                    int budget=town.Level switch { >=4=>15, 3=>10, 2=>6, 1=>4, _=>2 };
                    towns.Add(new(cell,town.Owner,budget,true));
                }

                var old=published;
                bool moved=old==null || !CollectionsMarshal.AsSpan(towns).SequenceEqual(old.Towns);
                bool changed=!CollectionsMarshal.AsSpan(players).SequenceEqual(previous);
                if (moved || changed)
                {
                    var current=moved ? towns.ToArray() : old!.Towns;
                    if (changed) previous=players.ToArray();
                    var styles=new Dictionary<int,LegendEntry>();
                    foreach (var settlement in current)
                    {
                        int f=settlement.Faction;
                        if (!styles.ContainsKey(f)) styles[f]=Style(data,f);
                    }
                    published=new(current,styles);
                }
                tick=snapshot.Tick;
                outposts=snapshot.Outposts;
                return published!;
            }
        }

        private LegendEntry Style(PopulationData data,int faction)
        {
            string? name=null,dye=null;
            foreach (var p in players)
                if (p.Faction==faction) {name=p.Name; dye=p.Dye; break;}
            bool known=(uint)faction<data.Factions.Count;
            if (string.IsNullOrWhiteSpace(name))
                name=known ? data.ShownFactionName(faction,null) : $"Faction {faction}";

            var scheme=string.IsNullOrEmpty(dye) ? null : ItemColours.Find(data.Db,dye);
            if (scheme==null && known && data.Db.Find(data.Factions[faction].Id) is {} record)
                scheme=ItemColours.Of(data.Db,record);
            if (scheme==null) return new(name,Colour(faction));
            int rgb=scheme.GetInt("color 1",0);
            return new(name,new Vector3((rgb>>16)&255,(rgb>>8)&255,rgb&255)/255f);
        }
    }

    private static int CellAt(float x,float z)
    {
        int col=(int)MathF.Floor((x+extent)*Cells/(2*extent));
        int row=(int)MathF.Floor((z+extent)*Cells/(2*extent));
        return (uint)col<Cells && (uint)row<Cells ? row*Cells+col : -1;
    }

    private static readonly (int X,int Z)[] Steps =
        [(-1,0),(1,0),(0,-1),(0,1),(-1,-1),(1,1),(-1,1),(1,-1)];

    // Cache directed edge costs in kilometres. Consecutive pairs are reverse
    // directions, so both sides of a pass have exactly the same travel cost.
    private static float[] TravelCosts(OverlayState state,PopulationData data)
    {
        var regions=state.Regions;
        var heights=state.Heights;
        var roads=new bool[regions.Length];
        float spacing=2*extent/Cells;
        if (data.Roads is {} network)
            for (int r=0;r<network.Count;r++)
            {
                var points=network.PointsOf(r);
                for (int j=1;j<points.Length;j++)
                {
                    var a=points[j-1];
                    var b=points[j];
                    int count=Math.Max(1,(int)MathF.Ceiling(Vector2.Distance(a,b)*3/spacing));
                    for (int k=0;k<=count;k++)
                    {
                        var point=Vector2.Lerp(a,b,(float)k/count);
                        int index=CellAt(point.X,point.Y);
                        if (index>=0) roads[index]=true;
                    }
                }
            }

        var factors=data.Biomes!.Groups.Select(group=>
        {
            var name=group.Name;
            if (name.Contains("forest",StringComparison.OrdinalIgnoreCase)) return 1.4f;
            if (name.Contains("desert",StringComparison.OrdinalIgnoreCase)) return 1.2f;
            return 1f;
        }).ToArray();
        var costs=new float[regions.Length*Steps.Length];
        for (int i=0;i<regions.Length;i++)
        {
            if (regions[i]<0) continue;
            int x=i%Cells,z=i/Cells;
            for (int d=0;d<Steps.Length;d+=2)
            {
                var (dx,dz)=Steps[d];
                if ((uint)(x+dx)>=Cells || (uint)(z+dz)>=Cells) continue;
                int n=i+dx+dz*Cells;
                if (regions[n]<0) continue;
                bool diagonal=dx!=0 && dz!=0;
                if (diagonal && (regions[i+dx]<0 || regions[i+dz*Cells]<0)) continue;
                float distance=spacing*(diagonal ? MathF.Sqrt(2) : 1);
                float mid=terrain.HeightAt((x+.5f+dx*.5f)*spacing-extent,(z+.5f+dz*.5f)*spacing-extent);
                float slope=2*Math.Max(Math.Abs(heights[i]-mid),Math.Abs(heights[n]-mid))/distance;
                if (slope>=.85f) continue;
                bool road=roads[i] && roads[n];
                float factor=road ? .6f : (factors[regions[i]]+factors[regions[n]])*.5f;
                if (mid<SeaLevel || heights[i]<SeaLevel || heights[n]<SeaLevel) factor*=2.5f;
                factor*=1+Math.Min(3.5f,6*slope);
                float cost=distance/10000f*factor;
                if (regions[i]!=regions[n]) cost+=.65f;
                costs[i*8+d]=cost;
                costs[n*8+(d^1)]=cost;
            }
        }
        // A diagonal must not bypass a blocked pass or cut across a cape.
        for (int i=0;i<regions.Length;i++)
            for (int d=4;d<8;d++)
            {
                if (costs[i*8+d]==0) continue;
                var (dx,dz)=Steps[d];
                if (costs[i*8+(dx<0?0:1)]>0 && costs[i*8+(dz<0?2:3)]>0) continue;
                costs[i*8+d]=0;
                costs[(i+dx+dz*Cells)*8+(d^1)]=0;
            }
        return costs;
    }

    private static int[] Influence(OverlayState state,Settlement[] towns)
    {
        var regions=state.Regions;
        var costs=state.Costs!;
        var sources=new List<Settlement>();
        foreach (var town in towns)
        {
            int cell=town.Cell;
            // Coastal town centres can round onto the sea side of the mask.
            if (regions[cell]<0)
            {
                int x=cell%Cells,z=cell/Cells,best=int.MaxValue;
                for (int dz=-2;dz<=2;dz++)
                for (int dx=-2;dx<=2;dx++)
                {
                    if ((uint)(x+dx)>=Cells || (uint)(z+dz)>=Cells) continue;
                    int candidate=(z+dz)*Cells+x+dx;
                    int distance=dx*dx+dz*dz;
                    if (regions[candidate]<0 || distance>=best) continue;
                    cell=candidate;
                    best=distance;
                }
            }
            if (regions[cell]>=0) sources.Add(town with {Cell=cell});
        }

        // Existing settlements keep the biome majority outside contested
        // areas. A new player outpost never acquires a whole biome by default.
        var result=new int[regions.Length];
        Array.Fill(result,-1);
        var settled=sources.Where(t=>!t.Outpost).ToLookup(t=>t.Cell);
        var area=new List<int>();
        var votes=new Dictionary<int,int>();
        foreach (var origin in settled)
        {
            if (result[origin.Key]!=-1) continue;
            area.Clear();
            votes.Clear();
            area.Add(origin.Key);
            result[origin.Key]=-2;
            for (int k=0;k<area.Count;k++)
            {
                int i=area[k];
                foreach (var town in settled[i])
                    votes[town.Faction]=votes.GetValueOrDefault(town.Faction)+1;
                for (int d=0;d<Steps.Length;d++)
                {
                    if (costs[i*8+d]<=0) continue;
                    int n=i+Steps[d].X+Steps[d].Z*Cells;
                    if (result[n]!=-1 || regions[n]!=regions[i]) continue;
                    result[n]=-2;
                    area.Add(n);
                }
            }
            int majority=votes.OrderByDescending(v=>v.Value).ThenBy(v=>v.Key).First().Key;
            foreach (int i in area) result[i]=majority;
        }
        var strength=new float[result.Length];
        var distanceTo=new float[result.Length];
        var nearest=new int[result.Length];
        var queue=new PriorityQueue<int,(float Cost,int Faction)>();

        // One multi-source search per budget tier keeps a small settlement
        // strongest at its centre even beside a much larger city's frontier.
        foreach (var tier in sources.GroupBy(t=>t.Budget))
        {
            Array.Fill(distanceTo,float.PositiveInfinity);
            void Relax(int cell,int faction,float distance)
            {
                if (distance>=tier.Key || distance>distanceTo[cell] ||
                    (distance==distanceTo[cell] && faction>=nearest[cell])) return;
                distanceTo[cell]=distance;
                nearest[cell]=faction;
                queue.Enqueue(cell,(distance,faction));
            }
            foreach (var source in tier) Relax(source.Cell,source.Faction,0);
            while (queue.TryDequeue(out int i,out var priority))
            {
                var (distance,faction)=priority;
                if (distance!=distanceTo[i] || faction!=nearest[i]) continue;
                float score=1-distance/tier.Key;
                if (score>strength[i] || (score==strength[i] && faction<result[i]))
                {
                    strength[i]=score;
                    result[i]=faction;
                }
                for (int d=0;d<Steps.Length;d++)
                {
                    float cost=costs[i*8+d];
                    if (cost<=0) continue;
                    var (dx,dz)=Steps[d];
                    Relax(i+dx+dz*Cells,faction,distance+cost);
                }
            }
        }
        return result;
    }
}
