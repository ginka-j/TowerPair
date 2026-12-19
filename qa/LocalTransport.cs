using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Connection;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;

namespace TowerPair.Tests;

// QA only. Two independent headless sandboxes, local files instead of sockets.
// Messages are relayed byte for byte. Both games construct their own version
// info and execute the normal lobby, handshake and action synchronizers.
public static partial class PlayLeft
{
    static bool UsingRelay=>Arg("RELAY") is "host" or "client";
    static bool SendingHost=>Arg("RELAY")=="host";
    static string relayRoot="";
    static int outgoing,incoming;
    static string Mark(string name)=>Path.Combine(relayRoot,name);
    static void Signal(string name)=>File.WriteAllText(Mark(name),"1");
    static bool Has(string name)=>File.Exists(Mark(name));
    static string Packet(bool host,int i)=>Mark((host?"host":"client")+i.ToString("D7")+".dat");
    static void Emit(byte[] data,int length,NetTransferMode mode,int channel)
    {
        string path=Packet(SendingHost,outgoing++);
        using(var writer=new BinaryWriter(new FileStream(path+".new",FileMode.CreateNew,System.IO.FileAccess.Write)))
        {
            writer.Write((int)mode);writer.Write(channel);writer.Write(data,0,length);
        }
        File.Move(path+".new",path);
    }
    static void PollPackets(INetHandler sink,ulong id)
    {
        for(int i=0;i<64;i++)
        {
            var path=Packet(!SendingHost,incoming);
            if(!File.Exists(path))return;
            // On Windows a renamed file can be observed while the OS still
            // has an exclusive handle. Retry the same packet next frame.
            FileStream data;
            try {data=new FileStream(path,FileMode.Open,System.IO.FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);}
            catch(IOException){return;}
            using var input=new BinaryReader(data);
            var mode=(NetTransferMode)input.ReadInt32();
            int channel=input.ReadInt32();
            int size=checked((int)input.BaseStream.Length-8);
            if(size<0 || size>16777216)throw new Exception("Invalid sandbox message size");
            var bytes=input.ReadBytes(size);
            if(bytes.Length!=size)throw new EndOfStreamException();
            ++incoming;
            sink.OnPacketReceived(id,bytes,mode,channel);
        }
    }
    sealed class LocalHost:AbstractTestNetHost
    {
        readonly INetHostHandler host;
        public LocalHost(INetHostHandler handler):base(handler)=>host=handler;
        public override ulong NetId=>1;
        bool active,linked,ended;
        public override bool IsConnected=>active;
        public override IEnumerable<ulong> ConnectedPeerIds=>linked?new ulong[]{2}:Array.Empty<ulong>();
        public override Task<NetErrorInfo?> StartHost(int clients)
        {active=true;return Task.FromResult<NetErrorInfo?>(null);}
        public override void SetHostIsClosed(bool closed){}
        public override string? GetRawLobbyIdentifier()=>null;
        public override void StopHost(NetError error,bool now=false)=>active=false;
#if PUBLIC_111
        public override void DisconnectClient(ulong id,NetError error,bool now=false)
#else
        public override void DisconnectClient(ulong id,NetError error,bool now=false,string? debugReason=null)
#endif
        {linked=false;ended=true;Log($"peer disconnected {error}");}
        public override void SendMessageToClient(ulong id,byte[] data,int length,NetTransferMode mode,int channel=0)
        {if(id!=2)throw new Exception("Unexpected client");Emit(data,length,mode,channel);}
        public override void SendMessageToAll(byte[] data,int length,NetTransferMode mode,int channel=0)
        {if(linked)Emit(data,length,mode,channel);}
        public override void Update()
        {
            if(!linked && !ended && Has("client.ready")){linked=true;host.OnPeerConnected(2);}
            if(linked)PollPackets(host,2);
        }
    }
    sealed class LocalGuest:NetClient
    {
        readonly INetClientHandler client;
        public LocalGuest(INetClientHandler handler):base(handler)=>client=handler;
        public override ulong NetId=>2;
        public override ulong HostNetId=>1;
        bool active=true;
        public override bool IsConnected=>active;
        public override string? GetRawLobbyIdentifier()=>null;
        public override void DisconnectFromHost(NetError error,bool now=false)
        {active=false;Log($"client disconnected {error}");}
        public override void Update(){if(active)PollPackets(client,1);}
        public override void SendMessageToHost(byte[] data,int length,NetTransferMode mode,int channel=0)
            =>Emit(data,length,mode,channel);
    }
    sealed class AttachLocal:IClientConnectionInitializer
    {
        public PlatformType Platform=>PlatformType.None;
        public ulong? GetHostId()=>1;
        public Task<NetErrorInfo?> Connect(INetClientGameService svc,CancellationToken token=default)
        {
            svc.Initialize(new LocalGuest(svc),PlatformType.None);
            svc.OnConnectedToHost();Signal("client.ready");
            return Task.FromResult<NetErrorInfo?>(null);
        }
    }
    static Task? join;
    static int one,two;
    static ulong finishAt;
    static void OpenRelay(NMultiplayerSubmenu menu)
    {
        var name=Arg("RELAYID");
        if(name.Length!=16 || !name.All(Uri.IsHexDigit))throw new Exception("invalid QA run id");
        var root=new DirectoryInfo(OS.GetUserDataDir()).Parent?.Parent?.Parent;
        if(root?.Name!="checks" || root.Parent?.Name!=".run" || root.Parent.Parent?.Name!="TowerPair")
            throw new Exception("not a QA sandbox");
        relayRoot=Path.Combine(root.FullName,"transport_"+name);
        var dir=new DirectoryInfo(relayRoot);
        if(!dir.Exists || (dir.Attributes&FileAttributes.ReparsePoint)!=0)throw new Exception("bad transport folder");
        var local=PeerVersionInfo.LocalDefault();
        Log($"transport {Arg("RELAY")} required={string.Join(",",local.gameplayAffectingMods??new())} optional={string.Join(",",local.otherMods??new())} hash={local.idDatabaseHash}");
        if(SendingHost)
        {
            var svc=new NetHostGameService(local);
            if(svc.StartTestHost(new LocalHost(svc),1).Result.HasValue)throw new Exception("test room");
            var select=menu._stack.GetSubmenuType<NCharacterSelectScreen>();
            select.InitializeMultiplayerAsHost(svc,2);
            menu._stack.Push(select);
            Signal("host.ready");
        }
        else join=JoinLocal(menu,local);
    }
    static async Task JoinLocal(NMultiplayerSubmenu menu,PeerVersionInfo local)
    {
        var client=new NetClientGameService(local);
#if !PUBLIC_111
        var flow=new JoinFlow(client,new AttachLocal());
        var joined=await flow.Begin(tree!);
#else
        var flow=new JoinFlow(client);
        var joined=await flow.Begin(new AttachLocal(),tree!);
#endif
        if(joined.joinResponse is not {} response)throw new Exception("expected standard lobby");
        var screen=menu._stack.GetSubmenuType<NCharacterSelectScreen>();
        screen.InitializeMultiplayerAsClient(flow.NetService,response);
        menu._stack.Push(screen);
    }
    [HarmonyPatch(typeof(GameAction),nameof(GameAction.Execute))]
    static class RecordTurn
    {
        static void Prefix(GameAction __instance)
        {
            if(!UsingRelay || __instance is not PlayCardAction)return;
            if(__instance.OwnerId==1)one++;
            else if(__instance.OwnerId==2)two++;
            else throw new Exception("third seat in paired game");
            Log($"executing card {__instance.OwnerId} totals={one},{two}");
        }
    }
    static bool CheckRelay(ulong now,RunState run)
    {
        if(join?.IsFaulted==true)throw join.Exception!;
        if(run.Players.Count!=2 || run.Players.Any(p=>p.NetId!=1 && p.NetId!=2))
            throw new Exception("incorrect players");
        var hud=tree!.Root.GetNodeOrNull<CanvasLayer>("TowerPairHud");
        if(Arg("AUTO")!="yes" && hud!=null)throw new Exception("unexpected HUD on manual client");
        if(one==0 || two==0 || (Arg("THROUGH")=="yes" && run.TotalFloor<3))return false;
        if(Arg("AUTO")=="yes" && (hud==null || !autoClicked))throw new Exception("no auto on local side");
        if(finishAt==0)
        {
            finishAt=now+1800;
            Signal(Arg("RELAY")+".played");
        }
        if(now<finishAt || !Has("host.played") || !Has("client.played"))return true;
        var battle=CombatManager.Instance.DebugOnlyGetState();
        string enemies=battle==null?"clear":string.Join(",",battle.Enemies.Select(e=>e.CurrentHp));
        string roster=string.Join(" ",run.Players.Select(p=>$"{p.Creature.CurrentHp}/{p.Deck.Cards.Count}/{p.Gold}"));
        Log($"PASS paired {Arg("RELAY")} seat={RunManager.Instance.NetService.NetId} hud={hud!=null} played={one},{two} sent={outgoing} received={incoming} floor={run.TotalFloor} enemy={enemies} roster={roster}");
        tree.Quit();next=ulong.MaxValue;return true;
    }
}
