using System.Numerics;
using HarmonyLib;
using Meitou.Data.Ui;
using Meitou.Game.Host.Input;
using Meitou.Simulation;
using Meitou.Simulation.Items;

namespace Nue.Unified;

internal sealed partial class NativeInventory
{
    private const ulong ShortcutId=0x4e55c900UL;
    private static float inventoryScroll,tradeScroll;
    private static bool shortcutsExpanded;
    private static string? shortcutScreen;
    private static float CompactHeight=>Math.Min(TradeLayout.Middle.Height*.34f,218*TradeLayout.S);
    internal static UiRect TradeTip=>TradeLayout.Middle with
    {
        Height=shortcutsExpanded?0:Math.Max(0,TradeLayout.Middle.Height-CompactHeight-8*TradeLayout.S)
    };

    internal static void TradeShortcuts(object canvas,object player,string screen,CharacterSnapshot left,CharacterSnapshot? right)
    {
        if (TradeLayout.Count==4) return;
        if (shortcutScreen!=screen)
        {
            shortcutScreen=screen;
            shortcutsExpanded=false;
            tradeScroll=0;
        }
        float s=TradeLayout.S;
        var middle=TradeLayout.Middle;
        if (TradeLayout.Count==2 && screen=="barter" && !OverviewInventory.Motion.Closing(player) &&
            right!=null && left.Id!=right.Id && left.IsPlayer && right.IsPlayer &&
            LimbInput.Held.GetValue(Inventory.GetValue(player))==null)
        {
            TransferButton(canvas,player,left,right,false,s);
            TransferButton(canvas,player,right,left,true,s);
        }
        if (InventoryPage.ExpandedTip && !shortcutsExpanded) return;
        float height=shortcutsExpanded?middle.Height:CompactHeight;
        Shortcuts(canvas,player,middle with {Y=middle.Y+middle.Height-height,Height=height},s,screen);
    }

    private static readonly System.Reflection.MethodInfo SendQuickMove=
        AccessTools.Method(Game("PlayerInterface"),"Say",[typeof(SimCommand)]);

    private static void TransferButton(object canvas,object player,CharacterSnapshot from,CharacterSnapshot to,bool reverse,float s)
    {
        if (from.ItemGrid is not {} grid || to.ItemGrid==null || NativeSubject.Session(player) is not {} session) return;
        var side=new TradeLayout(reverse).Side;
        var button=new UiRect(side.X+4*s,side.Y+2*s,side.Width*.24f-6*s,31*s);
        if (!InventoryButton(canvas,ShortcutId+(reverse?2UL:1UL),button,reverse?"<< TRANSFER ALL":"TRANSFER ALL >>",false)) return;
        // Native quick moves validate distance, ownership and remaining capacity.
        // Remove higher indices first so later tokens still identify their items.
        foreach(var item in grid.Items.Where(i=>i.Section is "main" or "backpack_content").OrderByDescending(i=>i.Index))
        {
            if (IsProtected(from.Id,item)) continue;
            SendQuickMove.Invoke(player,[new QuickMoveItem(from.Id,InventoryItemToken.Of(item),true,false)
            {
                Tick=session.CommandTick,Into=to.Id,IntoBag=to.ItemGrid.BagWidth>0
            }]);
        }
    }

    private static void Shortcuts(object canvas,object player,UiRect box,float s,string? screen)
    {
        if (s<=0 || box.Height<=36*s || box.Width<=0) return;
        bool trade=screen!=null;
        var windows=Inventory.GetValue(player);
        bool split=SplitStacks.GetValue(windows) is true;
        var rows=new List<(string Key,string Action)>(12)
        {
            ("Left click",split?"Pick up stack":"Pick up one")
        };
        if (split)
        {
            rows.Add(("Shift + left click","Pick up half"));
            rows.Add(("Alt + left click","Pick up one"));
            rows.Add(("Shift + Alt + left click","Choose quantity"));
        }
        else rows.Add(("Shift or Ctrl + left click","Pick up stack"));
        rows.Add(("Right click",screen switch
        {
            "trader"=>"Buy or sell one",
            null=>"Equip or move one",
            _=>"Transfer one"
        }));
        if (trade) rows.Add(("Alt + right click",screen=="trader"?"Buy or sell one":"Transfer one"));
        rows.Add(("Shift + right click",screen=="trader"?"Buy or sell stack":trade?"Transfer stack":"Move stack"));
        rows.Add(("Shift + Alt + right click",screen=="trader"?"Buy/sell quantity":"Transfer quantity"));
        rows.Add(("Ctrl + right click","Lock / unlock item"));
        rows.Add(("Right click while held","Cancel pickup"));
        if (NativeSubject.Session(player) is {} session &&
            SessionRotation.GetValue(session) is true)
        {
            string key=session.Bindings.Format(InputAction.RotateItem);
            if (key.Length>0) rows.Add((key,"Rotate item"));
        }
        rows.Add(("Drop on avatar","Equip or replace"));
        if (TradeLayout.Count==2 && screen=="barter") rows.Add(("Transfer All","Move carried items"));
        if (!trade) rows.Add(("Drop on trash","Drop on ground"));

        var renderer=Renderer.GetValue(canvas);
        var input=Input.GetValue(canvas);
        void Label(string text,float x,float y,float width,float height,float size,bool accent)
        {
            var fit=Fit.Invoke(renderer,[text,width,size,0f,false]);
            float ink=(float)PaintMethods.Measure.Invoke(renderer,[fit,size,0f,false])!;
            var color=accent?new Vector4(1,.82f,.5f,1):new Vector4(.95f,.87f,.72f,1);
            Text.Invoke(canvas,[fit,new UiRect(x,y,ink,height),size,color,0f,false]);
        }
        float pad=6*s,button=trade?88*s:0;
        Label(trade?"SHORTCUTS":"INVENTORY SHORTCUTS",box.X+pad,box.Y,box.Width-button-2*pad,30*s,15*s,true);
        if (trade && InventoryButton(canvas,ShortcutId,new(box.X+box.Width-button,box.Y,button,28*s),
            shortcutsExpanded?"Collapse":"Expand",false))
        {
            shortcutsExpanded=!shortcutsExpanded;
            tradeScroll=0;
        }
        var view=new UiRect(box.X,box.Y+34*s,box.Width,box.Height-34*s);
        float step=23*s;
        float total=step*rows.Count,limit=Math.Max(0,total-view.Height);
        ref float offset=ref (trade?ref tradeScroll:ref inventoryScroll);
        if (limit>0)
        {
            RegisterOverlay.Invoke(input,[view]);
            offset=Math.Clamp(offset-(float)ConsumeWheel.Invoke(input,[view])!*step,0,limit);
            var track=new UiRect(view.X+view.Width-12*s,view.Y,12*s,view.Height);
            float thumb=Math.Min(track.Height*.9f,Math.Max(18*s,track.Height*track.Height/total));
            const ulong scrollId=ShortcutId+3;
            Interact.Invoke(input,[scrollId,track,"Scroll shortcuts",false,true]);
            if (ActiveId.GetValue(input) is ulong active && active==scrollId)
            {
                var pointer=(Vector2)Pointer.GetValue(input)!;
                offset=limit*Math.Clamp((pointer.Y-track.Y-thumb/2)/(track.Height-thumb),0,1);
            }
            Meter.Invoke(renderer,[track,new Vector4(.06f,.05f,.04f,.8f),2f,null,0f,0f]);
            Meter.Invoke(renderer,[track with {Y=track.Y+(track.Height-thumb)*offset/limit,Height=thumb},
                new Vector4(.65f,.54f,.39f,1),2f,null,0f,0f]);
            view=view with {Width=view.Width-15*s};
        }
        else offset=0;
        bool compact=view.Width<360*s;
        float splitX=view.Width*(compact?.49f:.54f);
        float font=Math.Min(14*s,view.Width/22);
        Meter.Invoke(renderer,[new UiRect(view.X+splitX,view.Y,Math.Max(1,s),Math.Min(total,view.Height)),
            new Vector4(.75f,.63f,.45f,.55f),0f,null,0f,0f]);
        PaintMethods.Clip.Invoke(renderer,[view]);
        try
        {
            float y=view.Y-offset;
            foreach(var (key,action) in rows)
            {
                if (y>=view.Y+view.Height) break;
                if (y+step>view.Y)
                {
                    string binding=compact?key.Replace("left click","LMB").Replace("right click","RMB")
                        .Replace("Left click","LMB").Replace("Right click","RMB").Replace(" + ","+"):key;
                    Label(binding,view.X+pad,y,splitX-2*pad,21*s,font,true);
                    Label(action,view.X+pad+splitX,y,view.Width-2*pad-splitX,21*s,font,false);
                }
                y+=step;
            }
        }
        finally { PaintMethods.Pop.Invoke(renderer,null); }
    }
}
