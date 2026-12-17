using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Connection;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;

namespace TowerPair.Tests;

// Isolated test assembly only. Two in-memory peers, no network and no changes
// to ModManager, to the game's handshake methods or to a live game service.
public static partial class PlayLeft
{
    sealed class ProbePeer(NetGameType type) : IHandshakeHandler
    {
        public NetGameType Type=>type;
        public bool Accepted;
        public string Error="";
        public void SendHandshakeMessage(ulong id,PacketWriter writer) {}
        public void HandshakeFailed(ulong id,NetErrorInfo error)=>Error=error.GetReason().ToString();
        public void HandshakeSucceeded(ulong id,PeerVersionInfo remote)=>Accepted=true;
    }
    static void VerifyVersions()
    {
        var loaded=PeerVersionInfo.LocalDefault();
        // The QA driver is present only in this separate test sandbox.
        PeerVersionInfo Fixture(List<string> required,List<string> optional)=>new() {
            version=loaded.version,branch=loaded.branch,idDatabaseHash=loaded.idDatabaseHash,
            gameplayAffectingMods=required, otherMods=optional
        };
        var actual=Fixture((loaded.gameplayAffectingMods??new()).Where(s=>!s.StartsWith("LeftCheck-")).ToList(),
            (loaded.otherMods??new()).Where(s=>!s.StartsWith("LeftCheck-")).ToList());
        var stock=Fixture(new(),new());
        var old=Fixture(new(){"TowerPair-0.4.1"},new());
        var different=Fixture(new(){"OtherRules-1"},new());
        Log($"Version {actual.version} db={actual.idDatabaseHash} required={string.Join(",",actual.gameplayAffectingMods!)} optional={string.Join(",",actual.otherMods!)}");
        if(actual.gameplayAffectingMods!.Count!=0 || actual.otherMods!.Count!=1 ||
           !actual.otherMods.Single().StartsWith("TowerPair-"))throw new Exception("Expected a local-only build");
        void Check(string key,PeerVersionInfo host,PeerVersionInfo client,bool ok)
        {
            foreach(var direction in new[]{NetGameType.Host,NetGameType.Client})
            {
                var receiving=direction==NetGameType.Host?host:client;
                var sending=direction==NetGameType.Host?client:host;
                var handler=new ProbePeer(direction);
                var handshake=new HandshakeManager(handler,receiving,new PacketWriter());
                var packet=new PacketWriter();
                handshake.BeginHandshakeFor(Guest);
                HandshakeManager.WriteHandshakeMessage(Guest,sending,packet);
                var input=new PacketReader{Buffer=packet.Buffer,BitPosition=0};
                handshake.HandshakeMessageReceived(Guest,input);
                var result=handler.Accepted?"Success":handler.Error;
                Log($"Check {key} {direction} {result}");
                if(result!=(ok?"Success":"ModMismatch"))throw new Exception("Unexpected handshake "+key+" "+result);
            }
        }
        Check("installed-host",actual,stock,true);
        Check("installed-guest",stock,actual,true);
        Check("both-installed",actual,actual,true);
        Check("old-vs-stock",old,stock,false);
        Check("old-vs-new",old,actual,false);
        Check("other-rules",actual,different,false);
        Log("PASS built-in version checks in both directions");
        next=ulong.MaxValue;tree!.Quit();
    }
}
