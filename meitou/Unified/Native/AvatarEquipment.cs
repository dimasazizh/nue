using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Nue.Unified;

internal sealed partial class NativeInventory
{
    private static readonly Dictionary<string,IReadOnlyList<UiControl>> avatarSlots=[];
    private static readonly List<(UiRect View,CharacterId Owner,string Panel)> avatarTargets=[];
    private static readonly MethodInfo SendHeld=AccessTools.Method(NativeHud.Ui("InventoryWindows"),"SayHeld"),
        CancelHeld=AccessTools.Method(NativeHud.Ui("InventoryWindows"),"ReturnHeldItem");
    private static readonly FieldInfo SentSerial=AccessTools.Field(NativeHud.Ui("InventoryWindows"),"HeldSerial");
    private sealed record Swap(object Windows,long Serial,CharacterId Owner,string Record,string Section,int X,int Y);
    private static Swap? awaitingSwap;

    private static void RegisterAvatar(CharacterSnapshot member,UiRect view)
    {
        if (!InventoryPage.Active || OverviewInventory.FadingInventory || itemPlayer==null) return;
        var windows=Inventory.GetValue(itemPlayer);
        foreach(var id in avatarSlots.Keys)
            if (Owner.Invoke(windows,[id]) is CharacterSnapshot current && current.Id==member.Id)
            {
                avatarTargets.Add((view,member.Id,id));
                return;
            }
    }

    internal static bool DropOnAvatar(object windows,Vector2 p)
    {
        if (!itemScreen || !InventoryPage.Active || itemPlayer==null || Inventory.GetValue(itemPlayer)!=windows ||
            LimbInput.Held.GetValue(windows) is not HeldItemView held ||
            NativeSubject.Session(itemPlayer) is not {} session) return false;
        foreach(var (view,id,panel) in avatarTargets)
        {
            if (!view.Contains(p.X,p.Y) || Owner.Invoke(windows,[panel]) is not CharacterSnapshot member ||
                member.Id!=id || member.ItemGrid is not {} grid) continue;
            var owner=ItemOwner.Of(id);
            var slots=avatarSlots[panel];
            // Prefer an unused compatible slot, then replace in equipment order.
            foreach(bool replace in new[]{false,true})
            foreach(string key in EquipmentLayout.LeftSlots.Concat(EquipmentLayout.RightSlots))
            {
                var slot=slots.FirstOrDefault(c=>c.Name==key);
                if (slot==null || !slot.Enabled || slot.Properties.GetValueOrDefault("State")=="disabled") continue;
                string section=key=="back_2"?"back":key;
                int y=key=="back_2"?1:0;
                var rect=slot.Bounds;
                var spot=LimbInput.Spot.Invoke(windows,[owner,section,slot,new Vector2(rect.X,rect.Y),held]);
                if (LimbInput.Shows.GetValue(spot) is not true) continue;
                int height=held.Rotated?held.Width:held.Height;
                var occupied=grid.Items.Where(i=>i.Section==section &&
                    (section!="back" || i.Y<y+height && y<i.Y+i.Height)).ToArray();
                if (occupied.Length>1 || replace!=(occupied.Length==1)) continue;
                if (replace && IsProtected(id,occupied[0])) continue;
                var space=replace?StowSpace(member,grid,occupied[0]):null;
                if (replace && space==null) continue;
                SendHeld.Invoke(windows,[new PlaceHeld(owner,section,0,y){Tick=session.CommandTick}]);
                LimbInput.Held.SetValue(windows,null);
                if (space is {} dest)
                    awaitingSwap=new(windows,(long)SentSerial.GetValue(windows)!,id,occupied[0].Record,
                        dest.Section,dest.X,dest.Y);
                if (MoveFx || GearFx) pendingDrop=new(held.Record,Centre(rect),NowMs,false);
                return true;
            }
            CancelHeld.Invoke(windows,null);
            if ((MoveFx || GearFx) && liftedCell.Hit!=null && liftedCell.Kind.Record==held.Record)
                failedReturn=new(liftedCell,NowMs,0,null);
            return true;
        }
        return false;
    }

    private static (string Section,int X,int Y)? StowSpace(CharacterSnapshot member,InventoryView grid,InventoryItemView old)
    {
        // A loaded backpack can go into main, never into its own contents.
        bool bag=old.Section=="backpack_attach";
        foreach(string section in new[]{"main","backpack_content"})
        {
            bool main=section=="main";
            if (main?member.ClosedSlots.Contains(section):bag) continue;
            int width=main?grid.Width:grid.BagWidth, height=main?grid.Height:grid.BagHeight;
            for(int y=0;y+old.Height<=height;y++)
            for(int x=0;x+old.Width<=width;x++)
                if (!grid.Items.Any(i=>i.Section==section && x<i.X+i.Width && i.X<x+old.Width &&
                    y<i.Y+i.Height && i.Y<y+old.Height)) return (section,x,y);
        }
        return null;
    }

    // A native swap leaves the previous equipment in hand. Never send a second
    // placement for an unrelated pickup or a rejected exchange.
    private static void FinishAvatarSwap(object __instance)
    {
        if (awaitingSwap is not {} swap || swap.Windows!=__instance || itemPlayer==null ||
            NativeSubject.Session(itemPlayer) is not {} session) return;
        long serial=(long)SentSerial.GetValue(__instance)!;
        if (serial==swap.Serial) return;
        awaitingSwap=null;
        var owner=ItemOwner.Of(swap.Owner);
        if (serial!=0 || session.CurrentSnapshot.HeldSerial!=swap.Serial ||
            LimbInput.Held.GetValue(__instance) is not HeldItemView other ||
            other.Record!=swap.Record || !other.From.Equals(owner)) return;
        SendHeld.Invoke(__instance,[new PlaceHeld(owner,swap.Section,swap.X,swap.Y){Tick=session.CommandTick}]);
        LimbInput.Held.SetValue(__instance,null);
    }

    private static Cell liftedCell;
    private sealed record Failure(Cell Source,long Requested,long Start,string? Icon);
    private static Failure? failedReturn;

    private static void TrackFailedReturn()
    {
        if (failedReturn is not {} f) return;
        var cell=cells.Values.FirstOrDefault(c=>SamePlace(c,f.Source));
        if (cell.Hit==null)
        {
            if (f.Start!=0 || NowMs-f.Requested>2000) failedReturn=null;
            return;
        }
        if (flights.ContainsKey(cell.Hit.Name)) return;
        if (f.Start!=0 && NowMs-f.Start>=1000) failedReturn=null;
        else if (f.Icon!=cell.Icon.Name) failedReturn=f with {Start=f.Start==0?NowMs:f.Start,Icon=cell.Icon.Name};
    }

    private static class ReturnArtMethods
    {
        internal static readonly MethodInfo Sample=AccessTools.Method(LimbInput.Textures.PropertyType,"TryGetTextureSampled");
        internal static readonly TextureDraw Rotate=new(Renderer.PropertyType,"RotatedTexture");
    }

    private static bool DrawReturnedIcon(object canvas,object? textures,UiControl c)
    {
        var icon=c;
        if (failedReturn is not {Start:>0} f || icon.Name!=f.Icon || textures==null ||
            !icon.Properties.TryGetValue("ImageTexture",out var texture) ||
            ReturnArtMethods.Sample.Invoke(textures,[texture]) is not System.Runtime.CompilerServices.ITuple image) return true;
        float t=Math.Clamp((NowMs-f.Start)/1000f,0,1);
        if (t>=1) return true;
        float red=MathF.Pow(MathF.Sin(3*MathF.PI*t),2);
        var b=icon.Bounds;
        float shift=Math.Min(7,b.Width*.14f)*Shake(t*3%1);
        float.TryParse(icon.Properties.GetValueOrDefault("ImageAngle"),System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture,out float angle);
        bool flip=string.Equals(icon.Properties.GetValueOrDefault("ImageFlipV"),"true",StringComparison.OrdinalIgnoreCase);
        ReturnArtMethods.Rotate.Invoke(Renderer.GetValue(canvas),[image[0],b with {X=b.X+shift},
            new Vector4(0,0,1,1),angle,new Vector4(1,1-red,1-red,1),flip]);
        return false;
    }
}
