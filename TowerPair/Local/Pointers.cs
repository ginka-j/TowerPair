using System;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using SpireHost.Driver;

namespace TowerPair.Local;

internal sealed partial class PairSession
{
    private CardModel? cue;
    private Creature? aim;
    private static string ScreenSide(Creature target,System.Collections.Generic.List<Creature> living)
    {
        if(NCombatRoom.Instance is not {} room)return "";
        var centers=new System.Collections.Generic.List<(Creature who,float x)>();
        foreach(var monster in living)
        {
            var box=room.GetCreatureNode(monster)?.Hitbox;
            if(!GodotObject.IsInstanceValid(box) || !box!.IsVisibleInTree() || box.Size.X<=0)return "";
            var pos=box.GetGlobalTransformWithCanvas()*(box.Size*.5f);
            if(!pos.IsFinite())return "";
            centers.Add((monster,pos.X));
        }
        centers.Sort((a,b)=>a.x.CompareTo(b.x));
        int index=centers.FindIndex(item=>item.who==target);
        if(index<0 || centers.Any(e=>e.who!=target && Math.Abs(e.x-centers[index].x)<12))return "";
        if(index==0)return "左边 · ";
        if(index==centers.Count-1)return "右边 · ";
        return centers.Count==3 ? "中间 · " : $"左起第{index+1}只 · ";
    }
    private Node2D? cardMarker,enemyMarker;
    private static Node2D Pointer(CanvasLayer layer,string name,string tint)
    {
        var point=new Node2D{Name=name,Visible=false};
        layer.AddChild(point);
        // Canvas primitives have no mouse hit box, so they never intercept a card, monster or menu click.
        foreach(bool back in new[]{true,false})
        {
            float u=back?1.24f:1f;
            var triangle=new Polygon2D{
                Color=new Color(back?"#0a1721ed":tint),
                Polygon=new[]{new Vector2(-14*u,-16*u),new Vector2(0,-11*u),
                    new Vector2(14*u,-16*u),new Vector2(0,back?3:0)}
            };
            point.AddChild(triangle);
        }
        return point;
    }
    private void Cues(LegalAction a)
    {
        cue=a.Verb is Verb.PlayCard or Verb.SelectCard or Verb.PickOfferCard?a.Source.Object as CardModel:null;
        aim=a.Verb is Verb.PlayCard or Verb.UsePotion?a.Target.Object as Creature:null;
    }
    private void ShowPointer(Node2D marker,Control area)
    {
        if(!GodotObject.IsInstanceValid(area) || !area.IsVisibleInTree())return;
        var center=area.GetGlobalTransformWithCanvas()*new Vector2(area.Size.X/2,0);
        if(!center.IsFinite()||center.X<=0 || center.X>=screen.X || center.Y<=18 || center.Y>=screen.Y)return;
        marker.Position=(center-new Vector2(0,4)).Round();marker.Visible=true;
    }
    private void PointerTick()
    {
        cardMarker??=Pointer(overlay!,"PickCard","#8dffe1");
        enemyMarker??=Pointer(overlay!,"PickTarget","#ffcf7b");
        cardMarker.Visible=false;enemyMarker.Visible=false;
        if(collapsed || quiet || !displayed || NMapScreen.Instance?.IsOpen==true)return;
        var popup=NOverlayStack.Instance?.Peek();
        if(popup is NCardRewardSelectionScreen choices && cue!=null)
        {
            if(choices._options?.Any(c=>c.Card==cue)==true && choices.GetCardHolder(cue)?.Hitbox is {} hit)
                ShowPointer(cardMarker,hit);
            return;
        }
        if(popup!=null || !Fight.IsInProgress || NPlayerHand.Instance is not {} hand || hand.HasDraggedHolder)return;
        if(cue!=null)
        {
            var match=hand.ActiveHolders.FirstOrDefault(h=>h.CardNode?.Model==cue);
            if(match?.Hitbox is {} hit)ShowPointer(cardMarker,hit);
        }
        if(aim is {IsAlive:true} && aim!=Left.Creature && NCombatRoom.Instance?.GetCreatureNode(aim)?.Hitbox is {} body)
            ShowPointer(enemyMarker,body);
    }
}
