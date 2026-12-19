using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Lobby;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;

namespace TowerPair.Tests;

// A second, inert human identity. No network. This test transport has no code that plays the guest.
public static partial class PlayLeft
{
    static bool peerTest=>Arg("PEER") is "first" or "second" or "empty" or "three" or "four";
    static int PeerCount=>Arg("PEER") switch {"three"=>3,"four"=>4,_=>2};
    const ulong Guest=887321;
    static bool syncing,friendVoted;
    static string? guestHand;
    static ulong waiting;
    static int guestEnergy;
    static ulong gotVote;
    static int requests;
    static ulong seen;
    sealed class DummyRoom(NetHostGameService host):AbstractTestNetHost(host)
    {
        public override ulong NetId {get;}=PlatformUtil.GetLocalPlayerId(PlatformUtil.PrimaryPlatform);
        bool active;
        public override Task<NetErrorInfo?> StartHost(int maxClients)
        {active=true;return Task.FromResult<NetErrorInfo?>(null);}
        public override bool IsConnected=>active;
        public override IEnumerable<ulong> ConnectedPeerIds=>Array.Empty<ulong>();
        public override void StopHost(NetError reason,bool now=false)=>active=false;
#if PUBLIC_111
        public override void DisconnectClient(ulong peerId,NetError reason,bool now=false){}
#else
        public override void DisconnectClient(ulong peerId,NetError reason,bool now=false,string? debugReason=null){}
#endif
        public override void SetHostIsClosed(bool isClosed){}
        public override string? GetRawLobbyIdentifier()=>null;
        public override void SendMessageToAll(byte[] bytes,int length,NetTransferMode mode,int channel=0){}
        public override void SendMessageToClient(ulong peerId,byte[] bytes,int length,NetTransferMode mode,int channel=0){}
        public override void Update(){}
    }
    static void OpenPeer(NMultiplayerSubmenu menu)
    {
        var service=new NetHostGameService(PeerVersionInfo.LocalDefault());
        var net=new DummyRoom(service);
        if(service.StartTestHost(net,PeerCount-1).Result.HasValue)throw new Exception("room fixture failed");
        var select=menu._stack.GetSubmenuType<NCharacterSelectScreen>();
        select.InitializeMultiplayerAsHost(service,PeerCount);
        menu._stack.Push(select);
        Log("QA host created");
    }
    static void JoinPeer(NCharacterSelectScreen select)
    {
        var lobby=select.Lobby!;
        var who=lobby.LocalPlayer;
        for(int i=0;i<PeerCount-1;i++)
        {
            ulong id=Guest+(ulong)i;
#if !PUBLIC_111
            var guest=lobby.TryAddPlayerInFirstAvailableSlot(who.unlockState,who.maxStandardAscension,who.maxBlitzAscension,false,id)
#else
            var guest=lobby.TryAddPlayerInFirstAvailableSlot(who.unlockState,who.maxMultiplayerAscensionUnlocked,false,id)
#endif
                ??throw new Exception("no guest seat");
            lobby.LobbyListener.PlayerConnected(guest);
            var key=new[]{"SILENT","DEFECT","REGENT"}[i];
            var other=select._charButtonContainer.GetChildren().OfType<NCharacterSelectButton>()
                .Single(x=>x.Character?.Id.Entry==key).Character!;
            lobby.ChangeCharacter(id,other,false);
            lobby.HandlePlayerReadyMessage(new LobbyPlayerSetReadyMessage{ready=true},id);
        }
        if(Arg("PEER")=="second" || Arg("LAST")=="yes")lobby.Players.Reverse();
        Log($"QA ready with {PeerCount-1} unmodded guest(s)");
    }
    [HarmonyPatch(typeof(CombatStateSynchronizer),nameof(CombatStateSynchronizer.StartSync))]
    static class WaitSync
    {
        static void Postfix(CombatStateSynchronizer __instance)
        {
            if(peerTest && !__instance.IsDisabled && RunManager.Instance.NetService is NetHostGameService {NetHost:DummyRoom})syncing=true;
        }
    }
    [HarmonyPatch(typeof(ActionQueueSynchronizer),nameof(ActionQueueSynchronizer.RequestEnqueue))]
    static class RequestAudit
    {
        static void Prefix(GameAction __0)
        {
            if(!peerTest || RunManager.Instance.NetService is not NetHostGameService {NetHost:DummyRoom})return;
            if(__0.OwnerId>=Guest && __0.OwnerId<Guest+3){Log("FAIL guest action "+__0.GetType().Name);tree!.Quit(18);}
            else requests++;
        }
    }
    static bool CheckPeer(ulong now,RunState run)
    {
        var manager=RunManager.Instance;
        if(manager.NetService is not NetHostGameService {NetHost:DummyRoom} server)return false;
        var local=run.Players.Single(p=>p.NetId==manager.NetService.NetId);
        var friend=run.Players.Single(p=>p.NetId==Guest);
        if(syncing)
        {
            syncing=false;
            foreach(var guest in run.Players.Where(p=>p!=local))
                server._messageBus.SendMessageToAllHandlers(new SyncPlayerDataMessage{player=guest.ToSerializable()},guest.NetId);
            Log("QA guest sync");
        }
        if(run.CurrentRoom==null || server.IsGameLoading)return true;
        if(run.Players.Count!=PeerCount)throw new Exception("wrong number of peers");
        int localSeat=Arg("LAST")=="yes" || Arg("PEER")=="second"?PeerCount-1:0;
        if(run.Players[localSeat]!=local)throw new Exception("seat order not exercised");
        var overlay=tree!.Root.GetNodeOrNull<CanvasLayer>("TowerPairHud");
        if(overlay==null)return true;
        if(overlay.FindChild("Pace",true,false) is Button {Visible:true})throw new Exception("guest pace button visible");
        var title=(Label)overlay.FindChild("Grip",true,false);
        if(!title.Text.Contains($"{PeerCount} 人联机"))throw new Exception("guest not marked");
        var toggle=(Button)overlay.FindChild("Auto",true,false);
        if(seen==0){seen=now;Log($"QA local seat {localSeat+1}/{PeerCount}");}
        if(!autoClicked)
        {
            if(toggle.Text!="全自动")throw new Exception("opt-in expected");
            if(now<seen+1600)return true;
            toggle.EmitSignal(BaseButton.SignalName.Pressed);autoClicked=true;
            return true;
        }
        var battle=MegaCrit.Sts2.Core.Combat.CombatManager.Instance;
        if(friendVoted)
        {
            if(!battle.IsInProgress || !battle.IsPartOfPlayerTurn(friend) || friend.PlayerCombatState==null)return true;
            var hand=friend.PlayerCombatState.Hand;
            if(hand.Cards.Count==0 || manager.ActionExecutor.IsRunning || !manager.ActionQueueSet.IsEmpty)return true;
            string signature=string.Join("|",run.Players.Where(p=>p!=local).Select(p=>
                p.PlayerCombatState!.Energy+":"+string.Join(",",p.PlayerCombatState.Hand.Cards.Select(c=>c.Id.Entry))));
            if(guestHand==null)
            {
                guestEnergy=friend.PlayerCombatState.Energy;guestHand=signature;Log("guest hand "+signature+" energy="+guestEnergy);
            }
            if(run.Players.Any(p=>p!=local && battle.IsPlayerReadyToEndTurn(p)) || guestHand!=signature || guestEnergy!=friend.PlayerCombatState.Energy)
                throw new Exception("guest hand or turn changed");
            if(battle.IsPlayerReadyToEndTurn(local))
            {
                if(waiting==0){waiting=now;Log("host ended own turn");}
                if(now>waiting+2300)
                {
                    toggle.EmitSignal(BaseButton.SignalName.Pressed);
                    Log("PASS local combat only, guest hand/energy/turn unchanged, requests="+requests);
                    tree.Quit();next=ulong.MaxValue;
                }
            }
            return true;
        }
        var sync=manager.MapSelectionSynchronizer;
        if(run.Players.Any(p=>p!=local && sync?.GetVote(p)!=null))throw new Exception("guest vote");
        if(sync?.GetVote(local)!=null)
        {
            if(gotVote==0){gotVote=now;Log("local voted, guest abstained");}
            if(now>=gotVote+2900)
            {
                if(Arg("PEERBATTLE")=="yes" && sync.GetVote(local) is {} choice)
                {
                    friendVoted=true;
                    foreach(var guest in run.Players.Where(p=>p!=local))
                    {
                        var command=new VoteForMapCoordAction(guest,run.MapLocation,choice);
                        var eventMessage=new RequestEnqueueActionMessage {
                            location=manager.RunLocationTargetedBuffer.CurrentLocation,action=command.ToNetAction()};
                        server._messageBus.SendMessageToAllHandlers(eventMessage,guest.NetId);
                    }
                    Log($"QA {PeerCount-1} guests cast matching map votes");return true;
                }
                toggle.EmitSignal(BaseButton.SignalName.Pressed);
                Log("PASS owner only, guest still idle, requests="+requests);tree.Quit();next=ulong.MaxValue;
            }
        }
        return true;
    }
}
