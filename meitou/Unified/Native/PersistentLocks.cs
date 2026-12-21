using System.Text.Json;
using Meitou.Simulation;

namespace Nue.Unified;

internal sealed partial class NativeInventory
{
    private const string LockFile="item-locks.json";
    private static WeakReference<object>? lockSource;
    private static int lockFaction;
    private static ulong lockSeed;
    private static bool canWriteLocks;
    private static Dictionary<ulong,List<LockOwner>> savedLocks=[];
    private static List<LockOwner> campaignLocks=[];
    private static readonly Dictionary<CharacterId,LockOwner> boundOwners=[];

    private sealed class LockOwner
    {
        public ulong LastingId {get;set;}
        public string Record {get;set;}="";
        public string Name {get;set;}="";
        public int Slot {get;set;}
        public List<LockItem> Items {get;set;}=[];
    }

    // Omit mutable properties such as rotation, charges, stack size and grid index.
    private readonly record struct LockItem(string Section,int X,int Y,string Record,string Material,
        float Quality,string Tags,string ModTag,string Crafter,int Level)
    {
        internal static LockItem From(InventoryItemView i)=>new(i.Section,i.X,i.Y,i.Record,i.Material,
            i.Quality,i.Tags,i.ModTag,i.Crafter,i.Level);
    }

    private static void LoadLocks(Meitou.Game.Host.ClientSession session)
    {
        var world=(session as Meitou.Game.Host.WorldSession)?.World;
        object source=(object?)world??session;
        int faction=session.CurrentSnapshot.Viewer.Faction;
        ulong seed=world?.Seed??0;
        if (lockSource!=null && lockSource.TryGetTarget(out var loaded) && ReferenceEquals(loaded,source)
            && lockSeed==seed && lockFaction==faction) return;
        lockSource=new(source);
        lockSeed=seed;
        lockFaction=faction;
        lockGrids.Clear();
        boundOwners.Clear();
        protectedItems.Clear();
        // A replica has no stable local campaign key. Never mix its locks with a save.
        if (world==null)
        {
            canWriteLocks=false;
            savedLocks=[];
            campaignLocks=[];
            return;
        }
        canWriteLocks=true;
        try
        {
            savedLocks=NueFiles.Read<Dictionary<ulong,List<LockOwner>>>(LockFile)??[];
            if (savedLocks.Values.Any(list=>list==null || list.Any(owner=>owner?.Items==null)))
                throw new JsonException("Invalid lock owner list.");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // Never replace an unreadable file with a partial set of campaigns.
            canWriteLocks=false;
            savedLocks=[];
            Preferences.Log?.Invoke($"NUE is using session-only item locks: {e.Message}");
        }
        campaignLocks=savedLocks.GetValueOrDefault(lockSeed)??[];
    }

    private static void SaveLocks()
    {
        if (!canWriteLocks) return;
        if (campaignLocks.Count==0) savedLocks.Remove(lockSeed);
        else savedLocks[lockSeed]=campaignLocks;
        NueFiles.Write(LockFile,savedLocks);
    }

    private static LockOwner? FindLocks(CharacterSnapshot member,WorldSnapshot snapshot)
    {
        if (boundOwners.TryGetValue(member.Id,out var bound)) return bound;
        // Read existing IDs only. Requesting a new LastingId would modify the save.
        ulong lasting=member.LastingId.Value;
        var match=lasting==0?null:campaignLocks.Find(o=>o.LastingId==lasting);
        if (match==null)
        {
            var candidates=campaignLocks.Where(o=>o.Record==member.RecordId && o.Name==member.Name &&
                (lasting==0 || o.LastingId==0) && !boundOwners.ContainsValue(o)).ToArray();
            if (candidates.Length==0) return null;
            bool ambiguous=candidates.Length>1 || snapshot.Characters.Any(c=>c.IsPlayer && c.Id!=member.Id &&
                c.Name==member.Name && c.RecordId==member.RecordId);
            match=ambiguous?Array.Find(candidates,o=>o.Slot==member.Id.Slot):candidates[0];
        }
        if (match!=null) boundOwners[member.Id]=match;
        return match;
    }

    private static void MatchLocks(CharacterSnapshot member,InventoryView grid,WorldSnapshot snapshot)
    {
        var owner=FindLocks(member,snapshot);
        if (owner==null) return;
        bool changed=owner.Name!=member.Name || owner.Slot!=member.Id.Slot ||
            (member.LastingId.Value!=0 && member.LastingId.Value!=owner.LastingId);
        if (changed)
        {
            owner.Name=member.Name;
            owner.Slot=member.Id.Slot;
            if (member.LastingId.Value!=0) owner.LastingId=member.LastingId.Value;
        }
        if (!ReferenceEquals(lockGrids.GetValueOrDefault(member.Id),grid))
        {
            lockGrids[member.Id]=grid;
            protectedItems.RemoveWhere(k=>k.Owner==member.Id);
            var available=grid.Items.Select(LockItem.From).ToHashSet();
            var moved=new List<int>();
            for(int i=0;i<owner.Items.Count;i++)
            {
                var saved=owner.Items[i];
                if (available.Remove(saved)) protectedItems.Add(new(member.Id,saved));
                else moved.Add(i);
            }
            // Reserve stationary duplicates first. Arrange can change all indices
            // and positions in one pass, including items in backpack_content.
            foreach(int i in moved)
            {
                var saved=owner.Items[i];
                var matches=available.Where(a=>a==(saved with {X=a.X,Y=a.Y}));
                var nearest=matches.OrderBy(a=>Math.Abs(a.X-saved.X)+Math.Abs(a.Y-saved.Y))
                    .ThenBy(a=>a.Y).ThenBy(a=>a.X).FirstOrDefault();
                if (nearest.Record==null) continue;
                available.Remove(nearest);
                owner.Items[i]=nearest;
                protectedItems.Add(new(member.Id,nearest));
                changed=true;
            }
        }
        if (changed) SaveLocks();
    }

    private static void ToggleLock(CharacterSnapshot member,InventoryItemView item,WorldSnapshot snapshot)
    {
        var owner=FindLocks(member,snapshot);
        if (owner==null)
        {
            owner=new(){LastingId=member.LastingId.Value,Record=member.RecordId,Name=member.Name,Slot=member.Id.Slot};
            campaignLocks.Add(owner);
            boundOwners[member.Id]=owner;
        }
        var key=KeyOf(member.Id,item);
        if (protectedItems.Remove(key))
        {
            owner.Items.Remove(key.Item);
            if (owner.Items.Count==0)
            {
                campaignLocks.Remove(owner);
                boundOwners.Remove(member.Id);
            }
        }
        else
        {
            protectedItems.Add(key);
            owner.Items.Add(key.Item);
        }
        lockGrids.Remove(member.Id);
        SaveLocks();
    }
}
