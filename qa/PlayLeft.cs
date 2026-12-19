using System;
using System.Linq;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Rooms;
using System.Collections.Generic;
namespace TowerPair.Tests;

[ModInitializer(nameof(Boot))]
public static partial class PlayLeft
{
    static string Arg(string name,string d="")=>System.Environment.GetEnvironmentVariable("TQ_"+name)??d;
    static void Log(string m)=>MegaCrit.Sts2.Core.Logging.Log.Info("[LeftCheck] "+m);
    public static void Boot()
    {
        if(Arg("RUN")!="isolated" || !CommandLineHelper.HasArg("force-steam") || DisplayServer.GetName()!="headless" ||
           !OS.GetUserDataDir().Contains("/TowerPair/.run/",StringComparison.OrdinalIgnoreCase)) return;
        new Harmony("TowerPair.qaonly").PatchAll(typeof(PlayLeft).Assembly);
        Log("sandbox "+OS.GetUserDataDir());
    }
    private static SceneTree? tree;
    [HarmonyPatch(typeof(NMainMenu),nameof(NMainMenu._Ready))]
    private static class Driver
    {
        static void Postfix(NMainMenu __instance)
        {
            if (__instance.GetTree()==tree) return;
            tree=__instance.GetTree();
            if(Arg("WIDE")=="yes")
            {
                tree.Root.ContentScaleSize=new Vector2I(1920,1080);
                tree.Root.ContentScaleAspect=Window.ContentScaleAspectEnum.Keep;
            }
            tree.ProcessFrame+=Update;
            next=Time.GetTicksMsec()+1150;
        }
    }
    static int stage;
    static int seatsWanted=>int.Parse(Arg("SIZE","2"));
    static int editStep;
    static bool configured;
    static bool EditParty(NCharacterSelectScreen view)
    {
        var lobby=view.Lobby!;
        if(Arg("BUILD")=="old" || (seatsWanted==2 && Arg("RESIZE")!="yes" && Arg("EDIT")!="yes"))return true;
        if(view.FindChild("PairJoin",true,false) is not Control panel || !panel.IsVisibleInTree())return false;
        if(!view.GetViewportRect().Encloses(panel.GetGlobalRect()))throw new Exception("party panel clipped");
        var targets=Arg("RESIZE")=="yes"?new[]{4,2,3,4,seatsWanted}:new[]{seatsWanted};
        if(editStep<targets.Length)
        {
            int target=targets[editStep++];
            if(editStep==1)
            {
                var field=(LineEdit)view.FindChild("PairSeed",true,false);
                field.Text="CHECKTEAM";field.EmitSignal(LineEdit.SignalName.TextChanged,field.Text);
            }
            if(lobby.Players.Count!=target)
            {
                var button=(Button)view.FindChild("Party"+target,true,false);
                if(!button.IsVisibleInTree() || button.Disabled)throw new Exception("missing size button "+target);
                button.EmitSignal(BaseButton.SignalName.Pressed);
                if(lobby.Players.Count!=target)throw new Exception("size did not change");
                return false;
            }
        }
        if(editStep<targets.Length)return false;
        if(!configured)
        {
            if(lobby.Seed!=SeedHelper.CanonicalizeSeed("CHECKTEAM"))throw new Exception("resize lost seed");
            if(Arg("A10")=="yes" && lobby.Ascension!=10)throw new Exception("resize lost ascension");
            Log("party panel "+panel.GetGlobalRect()+" A"+lobby.Ascension);
            for(int seat=1;seat<seatsWanted;seat++)
            {
                var pick=(OptionButton)view.FindChild(seat==1?"AddRole":"AddRole"+(seat+1),true,false);
                var role=Arg(seat==1?"PARTNER":"P"+(seat+1),seat==2?"猎手":"机器人");
                int index=Enumerable.Range(0,pick.ItemCount).Single(i=>pick.GetItemText(i)==role);
                pick.Select(index);pick.EmitSignal(OptionButton.SignalName.ItemSelected,index);
                if(!lobby.Players[seat].isReady)throw new Exception("changed role not ready");
                Log($"position {seat+1} {role} -> {lobby.Players[seat].character.Id.Entry}");
            }
            configured=true;
            return false;
        }
        return true;
    }
    static ulong next,diag;
    static string last="";
    static object? voted,screenRef,opened;
    static ulong decideBy;
    static object? routeRoom;
    static ulong voteAt;
    static int scripted;
    static bool campUsed;
    static int hudStage;
    static bool autoClicked;
    static ulong runButtons, gameOverAt;
    static string prevText="";
    static (int gold, MegaCrit.Sts2.Core.Models.CardModel[] deck)? beforeShop;
    private static void CheckShopOwner(RunState run)
    {
        if(Arg("KEEPDECK")!="yes")return;
        if(Arg("AUTO")=="yes" || UsingRelay || peerTest)throw new Exception("KEEPDECK needs a manual local seat");
        var player=run.Players[0];
        if(run.CurrentRoom is MerchantRoom)
        {
            beforeShop??=(player.Gold,player.Deck.Cards.ToArray());
            if(NOverlayStack.Instance?.Peek() is NDeckCardSelectScreen)
                throw new Exception("companion opened a removal on the human seat");
        }
        if(beforeShop is not {} baseline)return;
        if(player.Gold!=baseline.gold || !player.Deck.Cards.SequenceEqual(baseline.deck))
            throw new Exception("manual seat spent gold or lost a card during an AI purchase");
        if(run.CurrentRoom is not MerchantRoom)
        {
            Log($"merchant boundary verified gold={baseline.gold} cards={baseline.deck.Length}");
            beforeShop=null;
        }
    }
    static ulong slowEnemyUntil;
    static void Update()
    {
        ulong t=Time.GetTicksMsec();
        if(t<next)return;
        next=t+155;
        try{Run(t);}catch(Exception ex){Log("FAIL "+ex);next=ulong.MaxValue;tree?.Quit(13);}
    }
    static void Run(ulong now)
    {
        var game=NGame.Instance!;
        var menu=game.MainMenu;
        var view=menu?.SubmenuStack?.Peek();
        var rm=RunManager.Instance;
        var run=rm.DebugOnlyGetState();
        var combat=CombatManager.Instance;
        // Regression fixture only. Keep a real enemy phase running for >16 s
        // without blocking frames, editing decisions or changing player state.
        if (Arg("LONGFOE")=="yes")
        {
            if (slowEnemyUntil==0 && combat.IsInProgress &&
                combat._turnState?.State?.CurrentSide.ToString()=="Enemy")
            {
                slowEnemyUntil=now+19000;
                Engine.TimeScale=0.01;
                Log("slow enemy start "+now);
            }
            else if (slowEnemyUntil!=0 && now>=slowEnemyUntil)
            {
                slowEnemyUntil=ulong.MaxValue;
                Engine.TimeScale=3.75;
                Log("slow enemy complete "+now);
            }
        }
        var m=NMapScreen.Instance;
        string tag=$"phase {stage} {view?.GetType().Name} f={run?.TotalFloor} room={run?.CurrentRoom?.GetType().Name} loading={rm.NetService?.IsGameLoading} combat={combat.IsInProgress} map={m?.IsTravelEnabled} popup={NModalContainer.Instance?.OpenModal?.GetType().Name} ui={NOverlayStack.Instance?.Peek()?.GetType().Name}";
        if(last!=tag||now>diag) {Log(tag);diag=now+6000;last=tag;}
        if(Arg("A10")=="yes" && NModalContainer.Instance?.OpenModal is MegaCrit.Sts2.Core.Nodes.Ftue.NAscensionMultiplayerFtue firstAscension)
        {
            Log("test fixture: acknowledge first ascension tutorial");
            firstAscension.CloseFtue(null!);next=now+650;return;
        }
        if (NModalContainer.Instance?.OpenModal is NMultiplayerWarningPopup) {NModalContainer.Instance.Clear();next=now+500;return;}
        if(UsingRelay && join?.IsFaulted==true)throw join.Exception!;
        if(run==null)
        {
            switch(stage,view)
            {
              case (0,null) when menu!=null:
                if(Arg("VERSION")=="yes"){VerifyVersions();return;}
                Engine.TimeScale=3.75;
                SaveManager.Instance.SetFtuesEnabled(false);
                if(Arg("PROFILE")=="sample" && OS.GetUserDataDir().Contains("/TowerPair/.run/checks/",StringComparison.OrdinalIgnoreCase))
                {
                    var mock=SaveManager.Instance.Progress;
                    foreach(var epoch in MegaCrit.Sts2.Core.Timeline.EpochModel.AllEpochIds)
                        mock.ObtainEpochOverride(epoch,EpochState.Revealed);
                    if(Arg("A10")=="yes")mock.PreferredMultiplayerAscension=mock.MaxMultiplayerAscension=10;
                    Log("progress fixture ready");
                }
                if(Arg("HOME")=="yes")
                {
                    if(menu.FindChild("TowerPairStart",true,false) is not Button {Visible:true} button)return;
                    var rect=button.GetGlobalRect();
                    var mp=menu._multiplayerButton.GetGlobalRect();
                    if(rect.End.X>menu.GetViewportRect().Size.X || rect.Position.X<0 ||
                        Math.Abs(rect.GetCenter().Y-mp.GetCenter().Y)>4)throw new Exception("Home alignment "+rect+" / "+mp);
                    Log("Home click "+button.Text+" hit "+rect+" MP "+mp);
                    button.EmitSignal(BaseButton.SignalName.Pressed);
                    stage=Arg("LOAD")=="yes"?4:2;next=now+1420;break;
                }
                if(Arg("MODES")=="solo" || (Arg("DIRECT")=="yes" && !peerTest))menu.OpenSingleplayerSubmenu();
                else menu.OpenMultiplayerSubmenu();
                stage++;next=now+1100;break;
              case (1,NMultiplayerSubmenu hostModes) when Arg("MODES")=="host":
                hostModes.OnHostPressed(hostModes._hostButton);next=now+1280;break;
              // Before the first completed run, the game skips mode selection.
              case (1,NCharacterSelectScreen) when Arg("MODES")=="host":
                Log("new profile opened host character selection directly");
                stage=2;next=now+350;break;
              case (1,NSubmenu modes) when Arg("MODES")!="" && modes is NSingleplayerSubmenu or NMultiplayerHostSubmenu:
                if(modes.GetNodeOrNull<Button>("TowerPairMode") is not {Visible:true} link)return;
                var mrect=link.GetGlobalRect();
                var choices=modes is NSingleplayerSubmenu sm?sm._standardButton:((NMultiplayerHostSubmenu)modes)._standardButton;
                var firstMode=choices.GetGlobalRect();
                var viewport=modes.GetViewportRect();
                if(!viewport.Encloses(mrect) || Math.Abs(mrect.GetCenter().X-viewport.GetCenter().X)>3 ||
                   mrect.End.Y>firstMode.Position.Y)
                    throw new Exception("Mode overlap "+mrect+" vs "+firstMode);
                Log("Mode click "+modes.GetType().Name+" "+link.Text+" "+mrect+" vs "+firstMode);
                link.EmitSignal(BaseButton.SignalName.Pressed);
                stage=Arg("LOAD")=="yes"?4:2;next=now+1390;break;
              case (1,NSingleplayerSubmenu solo):
                solo.OpenCharacterSelect(solo._standardButton);stage++;next=now+1290;break;
              case (1,NMultiplayerSubmenu online):
                if(UsingRelay){OpenRelay(online);stage++;next=now+500;break;}
                if(peerTest){OpenPeer(online);stage++;next=now+1000;break;}
                var start=online.FindChild("TeamStart",true,false)as Button;
                if(Arg("LOAD")=="yes" && online._loadButton?.IsEnabled==true)
                {
                    Log("resume via menu");online.StartLoad(online._loadButton);stage=4;next=now+1260;break;
                }
                if (start==null) return;
                var choice=(OptionButton)online.FindChild("TeamRole",true,false)!;
                var speed=(OptionButton)online.FindChild("TeamPace",true,false)!;
                var index=Enumerable.Range(0,choice.ItemCount).Single(i=>choice.GetItemText(i).EndsWith(Arg("PARTNER","战士")));
                choice.Select(index);
                speed.Select(int.Parse(Arg("PACE","0")));
                Log("click "+choice.GetItemText(index)+" "+start.GetGlobalRect());
                start.EmitSignal(BaseButton.SignalName.Pressed);
                next=now+980;stage++;break;
              case (2,NCharacterSelectScreen select):
                if(UsingRelay && select.Lobby?.Players.Count!=seatsWanted)return;
                var p=select._charButtonContainer.GetChildren().OfType<NCharacterSelectButton>().Single(x=>x.Character?.Id.Entry==Arg("LEFT","IRONCLAD"));
                if(p.IsLocked)throw new Exception("role not unlocked for QA");
                p.Select();
                if(Arg("UISEED")!="yes")game.DebugSeedOverride=Arg("SEED","TOWERPAIR");
                if(Arg("A10")=="yes")
                {
                    select._ascensionPanel.SetAscensionLevel(10);
#if !PUBLIC_111
                    select.Lobby!.SetAscensionInternal(10,true);
#else
                    select.Lobby!.SyncAscensionChange(10);
#endif
                }
                stage++;next=now+820;break;
              case (3,NCharacterSelectScreen select):
                var lobby=select.Lobby!;
                if(UsingRelay)
                {
                    if(lobby.Players.Count!=seatsWanted || select.FindChild("PairJoin",true,false) is Control pane && pane.IsVisibleInTree())
                        throw new Exception("invalid relay lobby");
                    Log("paired lobby, both players present");
                    stage++;lobby.SetReady(true);next=now+700;break;
                }
                if(peerTest && Arg("PEER")!="empty")
                {
                    if(lobby.Players.Count==1)
                    {
                        if(select.FindChild("AddCompanion",true,false) is not Button {Disabled:false} offer || !offer.IsVisibleInTree())
                            throw new Exception("missing offer in an empty host");
                        JoinPeer(select);next=now+750;break;
                    }
                    if(select.FindChild("AddCompanion",true,false) is Button stale)
                    {
                        if(stale.IsVisibleInTree())throw new Exception("offer left enabled in occupied room");
                        stale.EmitSignal(BaseButton.SignalName.Pressed);
                    }
                    if(select.Lobby!=lobby || lobby.Players.All(x=>x.id!=Guest))throw new Exception("stale add replaced a guest");
                    if(lobby.Players.Count!=PeerCount || select.FindChild("PairSeed",true,false) is LineEdit entry && entry.IsVisibleInTree())
                        throw new Exception("offline controls in online lobby");
                    Log("QA offer removed after friend joined");
                    lobby.SetReady(true);stage++;next=now+1000;break;
                }
                if((Arg("DIRECT")=="yes" || Arg("MODES")=="host") && lobby.Players.Count==1)
                {
                    var button=select.FindChild("AddCompanion",true,false) as Button;
                    if(button==null || button.Disabled || !button.IsVisibleInTree())return;
                    if(Arg("CONTINUE")=="yes")
                    {
                        if(button.Text!="继续双排" || select.FindChild("AddRole",true,false) is OptionButton {Visible:true})
                            throw new Exception("expected resume, got "+button.Text);
                        Log("resume from selection");button.EmitSignal(BaseButton.SignalName.Pressed);
                        stage=4;next=now+1450;break;
                    }
                    var roles=(OptionButton)select.FindChild("AddRole",true,false);
                    roles.Select(Enumerable.Range(0,roles.ItemCount).First(i=>roles.GetItemText(i)==Arg("PARTNER","战士")));
                    Log("select direct "+lobby.LocalPlayer.character.Id.Entry+" button="+button.GetGlobalRect());
                    button.EmitSignal(BaseButton.SignalName.Pressed);next=now+1450;break;
                }
                if(!EditParty(select)){next=now+490;break;}
                if(lobby.Players.Count!=seatsWanted || lobby.Players[0].id!=lobby.NetService.NetId ||
                    lobby.Players.Select(p=>p.id).Distinct().Count()!=seatsWanted ||
                    !lobby.Players.Skip(1).All(p=>p.isReady))throw new Exception("invalid local seats");
                Log("confirm "+string.Join(" + ",lobby.Players.Select(p=>p.character.Id.Entry)));
                if(Arg("UISEED")=="yes")
                {
                    if(select.FindChild("PairSeed",true,false) is not LineEdit {Visible:true} seed || !seed.IsVisibleInTree())
                        throw new Exception("missing local seed entry");
                    void InputSeed(string v){seed.Text=v;seed.EmitSignal(LineEdit.SignalName.TextChanged,seed.Text);}
                    InputSeed("ABC");InputSeed("");
                    if(lobby.Seed!=null)throw new Exception("clearing seed should restore random");
                    InputSeed(Arg("SEED").ToLowerInvariant());
                    if(lobby.Seed!=SeedHelper.CanonicalizeSeed(Arg("SEED")) || game.DebugSeedOverride!=null)throw new Exception("bad local seed");
                    Log("Seed entry "+lobby.Seed+" "+seed.GetGlobalRect());
                }
                if(Arg("STARTONLY")=="yes")
                {
                    Log($"PASS selection seats={lobby.Players.Count}");
                    next=ulong.MaxValue;tree!.Quit();return;
                }
                lobby.SetReady(true);stage++;next=now+1100;break;
              case (_,NMultiplayerLoadGameScreen load) when load._runLobby?.Players.Count==seatsWanted:
                stage=4;Engine.TimeScale=3.75;load._runLobby.SetReady(true);next=now+1200;break;
            }
            return;
        }
        if(!UsingRelay && (!peerTest || Arg("PEER")=="empty") && run.Players.Count!=seatsWanted)
            throw new Exception("run lost seats: "+run.Players.Count);
        if (Arg("FULLRUN")=="yes" && rm.IsGameOver)
        {
            if (gameOverAt==0)gameOverAt=now;
            if (now-gameOverAt<5000)return;
            Log($"PASS game over floor={run.TotalFloor} winTime={rm.WinTime} hp={string.Join(",",run.Players.Select(p=>p.Creature.CurrentHp))}");
            next=ulong.MaxValue;tree!.Quit();return;
        }
        if(peerTest && CheckPeer(now,run))return;
        if(rm.NetService?.IsGameLoading!=false||run.CurrentRoom==null)return;
        if(Arg("UISEED")=="yes" && run.Rng.StringSeed!=SeedHelper.CanonicalizeSeed(Arg("SEED")))throw new Exception("run seed mismatch");
        CheckShopOwner(run);
        int goal=int.Parse(Arg("GOAL","1"));
        if((Arg("ACT")=="yes" && run.CurrentActIndex>0) || (Arg("ACT")!="yes" && run.TotalFloor>=goal && (goal!=1||combat.IsInProgress)))
        {
            if(Arg("LAYOUT")=="yes" && wrappedTargets==0)throw new Exception("no multi-enemy hint tested");
            Log("PASS floor="+run.TotalFloor+" hp="+string.Join(",",run.Players.Select(p=>p.Creature.CurrentHp))+" decks="+string.Join(",",run.Players.Select(p=>p.Deck.Cards.Count)));
            next=ulong.MaxValue;tree!.Quit();return;
        }
        var left=UsingRelay?run.Players.Single(p=>p.NetId==rm.NetService.NetId):run.Players[0];
        if(UsingRelay && CheckRelay(now,run))return;
        var hud=tree!.Root.GetNodeOrNull<CanvasLayer>("TowerPairHud");
        if(hud!=null)
        {
            var box=hud.GetNode<PanelContainer>("Duo");
            var caption=(box.FindChild("Tip",true,false) as Label)?.Text??"";
            var bot=(box.FindChild("Partner",true,false) as Label)?.Text??"";
            if(caption+"|"+bot!=prevText)
            {
                prevText=caption+"|"+bot;
                Log("HUD "+prevText.Replace("\n"," / ")+" "+box.GetGlobalRect());
                foreach(var name in new[]{"PickCard","PickTarget"})
                {
                    var pointer=hud.GetNodeOrNull<Node2D>(name);
                    if(pointer?.Visible==true)Log("Marker "+name+" "+pointer.Position);
                }
            }
            if(Arg("LAYOUT")=="yes")CheckLayout(hud,box,caption,bot,now);
            if(Arg("BUTTONS")=="yes" && now>runButtons && combat.IsInProgress && hudStage<9 && ((Label)box.FindChild("Grip",true,false)).Text.Contains("双人模型"))
            {
                var key=new[]{"Fold","Fold","Pace","Pace","Pace","Hints","Hints","Pause","Pause"}[hudStage++];
                ((Button)box.FindChild(key,true,false)).EmitSignal(BaseButton.SignalName.Pressed);
                runButtons=now+400;
            }
            else if(hudStage==8 && now>runButtons)
            {
                ((Button)box.FindChild("Pause",true,false)).EmitSignal(BaseButton.SignalName.Pressed);hudStage++;
            }
        }
        if(Arg("AUTO")=="yes")
        {
            if(!autoClicked && hud?.FindChild("Auto",true,false) is Button take)
            {
                Log("enable automatic | "+take.Text);
                if(take.Text!="全自动")throw new InvalidOperationException("Unexpected automation default");
                take.EmitSignal(BaseButton.SignalName.Pressed);
                autoClicked=true;
            }
            if(Arg("SWAP")=="yes" && autoClicked && combat.IsInProgress && hud!=null)
                CheckSwap(now,hud);
            if(Arg("BUNDLE")=="yes")BundleOffer(now,run);
            return;
        }
        var visible=NOverlayStack.Instance?.Peek();
        if(!ReferenceEquals(visible,screenRef))
        {screenRef=visible;decideBy=now+790;}
        if(Samples(now,run,visible))return;
        if(visible is NChooseACardSelectionScreen chooseCard && chooseCard._completionSource?.Task.IsCompleted==false)
        {
            if(now<decideBy)return;
            var holder=chooseCard._cardRow.FindChildren("*","Control",true,false)
                .OfType<MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder>().FirstOrDefault(h=>h.CardNode?.Model!=null);
            if(holder!=null){chooseCard.SelectHolder(holder);Log("manual test chose an offered card");next=now+600;}
            return;
        }
        if(visible is NCardGridSelectionScreen || visible is NCardRewardSelectionScreen)
        {
            if(now<decideBy)return;
        }
        if(Arg("LOOT")=="yes" && visible is NCardRewardSelectionScreen offered)
        {
            if(offered._completionSource?.Task.IsCompleted==false && offered._options.Count>0)
                offered.SelectCard(offered.GetCardHolder(offered._options[0].Card));
            next=now+590;return;
        }
        if(Arg("LOOT")=="yes" && m?.IsOpen!=true && visible is MegaCrit.Sts2.Core.Nodes.Screens.NRewardsScreen result)
        {
            if(now<decideBy)return;
            var loot=result._rewardButtons.OfType<MegaCrit.Sts2.Core.Nodes.Rewards.NRewardButton>()
                .FirstOrDefault(b=>b.IsEnabled && b.Reward!=null && !b.Reward.SuccessfullySelected &&
                  b.Reward is MegaCrit.Sts2.Core.Rewards.CardReward or MegaCrit.Sts2.Core.Rewards.GoldReward);
            if(loot!=null)loot.OnRelease();
            else if(result._proceedButton.IsEnabled)result.OnProceedButtonPressed(result._proceedButton);
            next=now+920;return;
        }
        if(visible is NDeckUpgradeSelectScreen up && up._completionSource?.Task.IsCompleted==false)
        {
            if(up._selectedCards.Count<up._prefs.MaxSelect)
            {
                var option=up._cards.FirstOrDefault(c=>c.IsUpgradable&&!up._selectedCards.Contains(c));
                if(option!=null)up.OnCardClicked(option);
            }
            else up.ConfirmSelection(null!);
            next=now+510;return;
        }
        if(visible is NDeckCardSelectScreen del && del._completionSource?.Task.IsCompleted==false)
        {
            if(del._selectedCards.Count<Math.Max(1,del._prefs.MinSelect))
            {
                var option=del._cards.FirstOrDefault(c=>!del._selectedCards.Contains(c));
                if(option!=null)del.OnCardClicked(option);
            }
            else del.ConfirmSelection(del._previewConfirmButton);
            next=now+580;return;
        }
        if(visible is NDeckTransformSelectScreen trans && trans._completionSource?.Task.IsCompleted==false)
        {
            if(trans._selectedCards.Count<Math.Max(1,trans._prefs.MinSelect))
            {
                var option=trans._cards.FirstOrDefault(c=>!trans._selectedCards.Contains(c));
                if(option!=null)trans.OnCardClicked(option);
            }
            else trans.CompleteSelection(trans._previewConfirmButton);
            next=now+580;return;
        }
        if(visible is NCombatPileCardSelectScreen pile && pile._completionSource?.Task.IsCompleted==false)
        {
            var c=pile._cards.FirstOrDefault(x=>!pile._selectedCards.Contains(x));
            if(c!=null && pile._selectedCards.Count<pile._prefs.MaxSelect) pile.OnCardClicked(c);
            if(pile._completionSource.Task.IsCompleted==false && pile._selectedCards.Count>=pile._prefs.MinSelect)pile.CompleteSelection();
            next=now+400;return;
        }
        if(run.CurrentRoom is RestSiteRoom && NRestSiteRoom.Instance is {} fire && m?.IsTravelEnabled!=true)
        {
            if(!ReferenceEquals(opened,run.CurrentRoom)){opened=run.CurrentRoom;campUsed=false;next=now+955;return;}
            if(campUsed)
            {
                if(fire.ProceedButton?.IsEnabled==true){fire.OnProceedButtonReleased(fire.ProceedButton);next=now+1140;}
                return;
            }
            var choices=rm.RestSiteSynchronizer.GetOptionsForPlayer(left);
            var i=Enumerable.Range(0,choices.Count).FirstOrDefault(j=>choices[j].IsEnabled,-1);
            if(i>=0 && fire.GetButtonForOption(choices[i]) is {} fireButton){campUsed=true;fireButton.OnRelease();Log("rest #"+i);next=now+1350;}
            return;
        }
        if(run.CurrentRoom is MerchantRoom && NMerchantRoom.Instance is {} store && m?.IsTravelEnabled!=true)
        {
            if(!ReferenceEquals(opened,run.CurrentRoom)){opened=run.CurrentRoom;next=now+2350;return;}
#if !PUBLIC_111
            if(store.ProceedButton?.IsEnabled==true){store.OnProceedButtonReleased(store.ProceedButton);next=now+1070;}
#else
            if(store.ProceedButton?.IsEnabled==true){store.ProceedButton.ForceClick();next=now+1070;}
#endif
            return;
        }
        if(run.CurrentRoom is TreasureRoom && m?.IsTravelEnabled!=true)
        {
            var chest=tree!.Root.FindChildren("*",nameof(NTreasureRoom),true,false).OfType<NTreasureRoom>().FirstOrDefault();
            if(chest==null)chest=tree.Root.FindChildren("*","Control",true,false).OfType<NTreasureRoom>().FirstOrDefault();
            if(chest==null)return;
            if(!ReferenceEquals(opened,run.CurrentRoom))
            {opened=run.CurrentRoom;_ = chest.OpenChest(); next=now+1400;return;}
            var board=rm.TreasureRoomRelicSynchronizer;
            if(board.CurrentRelics?.Count>0 && board.GetPlayerVote(left)?.voteReceived!=true)
            {board.PickRelicLocally(0);next=now+1320;return;}
            if(chest.ProceedButton?.IsEnabled==true){chest.OnProceedButtonReleased(chest.ProceedButton);next=now+1200;}
            return;
        }
        if(run.CurrentRoom is EventRoom && NEventRoom.Instance is {} ev && m?.IsTravelEnabled!=true)
        {
            var own=rm.EventSynchronizer.GetEventForPlayer(left);
            if(own==null)return;
            if(own.IsFinished)
            {
                if(!ReferenceEquals(voted,own)){voted=own;_ = NEventRoom.Proceed();next=now+860;}
                return;
            }
            var options=own.CurrentOptions;
            var k=Enumerable.Range(0,options.Count).FirstOrDefault(i=>!options[i].IsLocked,-1);
            if(k>=0 && !ReferenceEquals(voted,options[k]))
            {
                voted=options[k];ev.OptionButtonClicked(options[k],k);next=now+1300;
                Log("event #"+k);
            }
            return;
        }
        if(combat.IsInProgress)
        {
            if(NPlayerHand.Instance is {IsInCardSelection:true,CurrentMode:NPlayerHand.Mode.SimpleSelect} hand && hand._selectionCompletionSource?.Task.IsCompleted==false){
                var match=hand.ActiveHolders.FirstOrDefault(x=>x.CardNode?.Model is {} c && c.Owner==left && (hand._currentSelectionFilter?.Invoke(c)??true));
                if(match!=null){hand.SelectCardInSimpleMode(match);if(hand._selectionCompletionSource?.Task.IsCompleted==false)hand.CheckIfSelectionComplete();}
                return;
            }
            if(left.Creature.IsDead || combat.IsPlayerReadyToEndTurn(left)||!combat.IsPartOfPlayerTurn(left))return;
            var pc=left.PlayerCombatState;
            if(pc==null || pc.Phase.ToString()!="Play" || combat.PlayerActionsDisabled || rm.ActionExecutor.IsPaused || rm.ActionExecutor.IsRunning || !rm.ActionQueueSet.IsEmpty)return;
            var foes=combat.DebugOnlyGetState()!.Enemies.Where(e=>e.IsAlive).ToList();
            if(foes.Count==0)return;
            var pick=pc.Hand.Cards.Where(c=>c.CanPlay()).OrderByDescending(c=>c.Type.ToString()=="Attack").FirstOrDefault();
            if(pick!=null && pick.TryManualPlay(pick.TargetType.ToString()=="AnyEnemy"?foes[0]:null))
                Log("left "+pick.Id.Entry);
            else rm.ActionQueueSynchronizer.RequestEnqueue(new EndPlayerTurnAction(left,pc.TurnNumber));
            next=now+ulong.Parse(Arg("INTERVAL","340"));return;
        }
        if(m?.IsTravelEnabled==true && rm.MapSelectionSynchronizer.GetVote(left)==null)
        {
            if(!ReferenceEquals(routeRoom,run.CurrentRoom))
            {routeRoom=run.CurrentRoom;voteAt=now+ulong.Parse(Arg("MAPWAIT","800"));}
            if(now<voteAt)return;
            if(Arg("LOOT")=="yes" && !m.IsOpen && run.CurrentRoom is CombatRoom && now<voteAt+6100)return;
            var dest=run.VisitedMapCoords.Count==0 ? run.Map.StartingMapPoint : run.CurrentMapPoint?.Children.OrderBy(c=>c.coord.col).FirstOrDefault();
            if(Arg("ACT")=="yes" && run.CurrentActIndex==0 && !bossTest && run.CurrentMapPoint!=null)
            {
                dest=run.Map.BossMapPoint;
                run.CurrentMapPoint.Children.Add(dest);bossTest=true;Log("fixture to act boundary");
            }
            if(dest==null)return;
            var route=Arg("ROOMS").Split(',',StringSplitOptions.RemoveEmptyEntries);
            if(scripted<route.Length && Enum.TryParse<MegaCrit.Sts2.Core.Map.MapPointType>(route[scripted++],out var type))
            {
                Log("room fixture "+type);
                dest.PointType=type;
            }
#if !PUBLIC_111
            rm.MapSelectionSynchronizer.OnLocalPlayerVotedFor(dest.coord);
#else
            var choice=new MegaCrit.Sts2.Core.Multiplayer.Game.MapVote{
                coord=dest.coord,mapGenerationCount=rm.MapSelectionSynchronizer.MapGenerationCount};
            rm.ActionQueueSynchronizer.RequestEnqueue(new VoteForMapCoordAction(left,run.MapLocation,choice));
#endif
            next=now+1400;
        }
    }
}
