using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Events.Custom.CrystalSphere;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace TowerPair.Tests;

// This class belongs to the separate, headless-only UI robot. It is not linked into TowerPair.
public static partial class PlayLeft
{
    static bool usedEvent,bossTest;
#if PUBLIC_111
    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.GameActions.VoteForMapCoordAction), MethodType.Constructor,
        typeof(Player),typeof(MapLocation),typeof(MegaCrit.Sts2.Core.Multiplayer.Game.MapVote?))]
    static class PlanRoom
    {
        static void Prefix(Player __0,ref MegaCrit.Sts2.Core.Multiplayer.Game.MapVote? __2)
        {
            if (__0.NetId != RunManager.Instance.NetService.NetId || __2 is not {} dest) return;
            Plan(ref dest.coord);
            __2=dest;
        }
        static void Plan(ref MapCoord __0)
#else
    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Multiplayer.Game.MapSelectionSynchronizer),"OnLocalPlayerVotedFor")]
    static class PlanRoom
    {
        static void Prefix(ref MapCoord __0)
#endif
        {
            if(Arg("AUTO")!="yes")return;
            var run=RunManager.Instance.DebugOnlyGetState()!;
            if(Arg("ACT")=="yes" && run.CurrentActIndex==0 && !bossTest && run.CurrentMapPoint!=null)
            {
                var target=run.Map.BossMapPoint;
                run.CurrentMapPoint.Children.Add(target);bossTest=true;__0=target.coord;
                Log("fixture to act boundary");return;
            }
            var route=Arg("ROOMS").Split(',',StringSplitOptions.RemoveEmptyEntries);
            if(scripted<route.Length && Enum.TryParse<MapPointType>(route[scripted++],out var type))
            {
                var dest=run.Map.GetPoint(__0);
                if(dest!=null){dest.PointType=type;Log("room fixture "+type);}
            }
        }
    }
    static int swapStage;
    static ulong swapAt;
    static string oldPace="";
    static void CheckSwap(ulong now,CanvasLayer hud)
    {
        if(now<swapAt || swapStage>=10)return;
        Button ButtonFor(string k)=>(Button)hud.FindChild(k,true,false);
        void Click(string k)=>ButtonFor(k).EmitSignal(BaseButton.SignalName.Pressed);
        var pace=ButtonFor("Pace");
        string auto=ButtonFor("Auto").Text;
        Log($"switch step {swapStage} {auto}, {pace.Text}, {ButtonFor("Pause").Text}");
        switch(swapStage++)
        {
            case 0: swapAt=now+1600;return;
            case 1:
                if(!pace.Disabled || auto!="我来操作")throw new Exception("Mode not locked");
                Click("Pace");Click("Pause");swapAt=now+1450;return;
            case 2:
                if(!ButtonFor("Pause").Text.Contains("继续"))throw new Exception("Pause did not engage");
                Click("Auto");break;
            case 3:
                if(pace.Disabled || auto!="全自动")throw new Exception("Manual mode did not restore");
                oldPace=pace.Text;Click("Hints");swapAt=now+1410;return;
            case 4: Click("Auto");break;
            case 5: Click("Fold");swapAt=now+3500;return;
            case 6: Click("Auto");break;
            case 7:
                if(auto!="全自动")throw new Exception("Cannot reclaim folded");
                Click("Fold");break;
            case 8:
                if(pace.Text!=oldPace)throw new Exception("Changed manual pace");
                Click("Hints");Click("Auto");break;
            case 9:Log("switch PASS");return;
        }
        swapAt=now+420;
    }
    [HarmonyPatch(typeof(RunManager),"CreateRoom")]
    static class OneVisit
    {
        static void Prefix(ref RoomType __0,MapPointType __1,ref AbstractModel? __2)
        {
            if(usedEvent || __1!=MapPointType.Unknown || Arg("EVENT")=="" || stage<4)return;
            var model=ModelDb.AllEvents.First(x=>x.Id.Entry==Arg("EVENT"));
            usedEvent=true;__0=RoomType.Event;__2=model;Log("fixture event="+model.Id.Entry);
        }
        static void Postfix(AbstractRoom __result)
        {
            if(Arg("ACT")=="yes" && __result is CombatRoom {RoomType:RoomType.Boss} end && stage>=4)
            {
                end.MarkPreFinished();Log("fixture start after boss");
            }
        }
    }
    static int bundleTest;
    static Task? practice;
    static bool Samples(ulong now,RunState run,object? visible)
    {
        if(visible is NChooseABundleSelectionScreen pack)
        {
            if(now<decideBy)return true;
            if(pack._selectedBundle==null)
            {
                if(pack._bundleRow.GetChildren().OfType<NCardBundle>().FirstOrDefault() is {} b)
                    pack.OnBundleClicked(b);
            }
            else pack.ConfirmSelection(pack._previewConfirmButton);
            next=now+690;return true;
        }
        if(visible is NCrystalSphereScreen sphere && MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen.Instance?.IsOpen!=true)
        {
            if(now<decideBy)return true;
            if(sphere._entity.IsFinished || sphere._entity.DivinationCount<=0)
            {
                if(sphere._proceedButton.IsEnabled)sphere.OnProceedButtonPressed(sphere._proceedButton);
            }
            else
            {
                var cell=sphere._cellContainer.GetChildren().OfType<NCrystalSphereCell>().FirstOrDefault(c=>c.Entity.IsHidden);
                if(cell!=null)_ = sphere.OnCellClicked(cell);
            }
            next=now+540;return true;
        }
        return BundleOffer(now,run);
    }
    static bool BundleOffer(ulong now,RunState run)
    {
        if(Arg("BUNDLE")=="yes" && !MegaCrit.Sts2.Core.Combat.CombatManager.Instance.IsInProgress && run.CurrentRoom is RestSiteRoom)
        {
            if(practice!=null && !practice.IsCompleted)return true;
            if(practice?.IsFaulted==true)throw practice.Exception!;
            if(bundleTest<2)
            {
                int s=1-bundleTest++;Log("bundle fixture seat="+s);
                practice=RelicCmd.Obtain<ScrollBoxes>(run.Players[s]);
                next=now+560;return true;
            }
        }
        return false;
    }
}
