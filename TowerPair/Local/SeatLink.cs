using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Multiplayer.Transport;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.TestSupport;

namespace TowerPair.Local;

// The game's test transport allows one in-process partner with no listener and no Steam lobby.
// All player-initiated actions below pass through the host's ordinary request handlers.
internal sealed class SeatLink : AbstractTestNetHost
{
    internal const ulong Companion = 0x544F57455232UL;
    internal NetHostGameService Service { get; }
    public override ulong NetId { get; } = PlatformUtil.GetLocalPlayerId(PlatformUtil.PrimaryPlatform);
    private bool active;
    private readonly Queue<Action> pending = new();
    private SeatLink(NetHostGameService service) : base(service) { Service = service; }
    internal static SeatLink Create()
    {
        var service = new NetHostGameService(PeerVersionInfo.LocalDefault());
        var local = new SeatLink(service);
        var started = service.StartTestHost(local, 1);
        if (!started.IsCompletedSuccessfully || started.Result.HasValue || !local.IsConnected)
            throw new InvalidOperationException("无法建立本地双人房间");
        return local;
    }
    public override Task<NetErrorInfo?> StartHost(int maxClients)
    {
        if (maxClients != 1 || NetId == Companion) throw new InvalidOperationException("双人座位分配异常");
        active = true;
        return Task.FromResult<NetErrorInfo?>(null);
    }
    public override bool IsConnected => active;
    public override IEnumerable<ulong> ConnectedPeerIds => Array.Empty<ulong>();
    public override void StopHost(NetError reason, bool now = false) { active = false; pending.Clear(); }
    public override void DisconnectClient(ulong peerId, NetError reason, bool now = false, string? debugReason = null) { }
    public override void SetHostIsClosed(bool isClosed) { }
    public override string? GetRawLobbyIdentifier() => null;
    public override void SendMessageToAll(byte[] bytes, int length, NetTransferMode mode, int channel = 0) { }
    public override void SendMessageToClient(ulong peerId, byte[] bytes, int length, NetTransferMode mode, int channel = 0) { }
    public override void Update() { }

    // Only an offline service with no actual peer may accept companion input.
    internal bool PrivateRoom => active && ReferenceEquals(Service.NetHost,this) &&
        Service.ConnectedPeers.Count==0;
    internal bool Owns(RunState state) =>
        PrivateRoom && ReferenceEquals(RunManager.Instance.NetService, Service) &&
        state.Players.Count == 2 && state.Players[0].NetId == NetId && state.Players[1].NetId == Companion &&
        ReferenceEquals(RunManager.Instance.DebugOnlyGetState(),state);

    internal void Later(Action a) { if (active) pending.Enqueue(a); }
    internal void Flush()
    {
        // Deliver without nesting a second dispatch inside the game's current callback.
        int n = Math.Min(pending.Count, 16);
        while (n-- > 0 && active && pending.TryDequeue(out var f)) f();
    }
    internal void Receive<T>(RunState state, T msg) where T : INetMessage
    {
        if (!Owns(state)) throw new InvalidOperationException("本机双排房间已结束");
        Service._messageBus.SendMessageToAllHandlers(msg, Companion);
    }
    internal void Play(RunState state, GameAction action)
    {
        if (action.OwnerId != Companion || !Owns(state))
            throw new InvalidOperationException("禁止替玩家操作");
        var request = new RequestEnqueueActionMessage {
            location = RunManager.Instance.RunLocationTargetedBuffer.CurrentLocation, action = action.ToNetAction()
        };
        Receive(state, request);
        Entry.Log("S2 " + action.GetType().Name);
    }
}
