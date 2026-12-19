using System;
using System.Collections.Generic;
using System.Linq;
using MegaCrit.Sts2.Core.Saves;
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

// The game's test transport allows in-process partners with no listener and no Steam lobby.
// All player-initiated actions below pass through the host's ordinary request handlers.
internal sealed class SeatLink : AbstractTestNetHost
{
    internal const ulong Companion = 0x544F57455232UL;
#if BUNDLED_MODEL
    internal const int Capacity = 4;
#else
    internal const int Capacity = 2;
#endif
    // Retain seat 2's original id for 0.4 saves. Only the exact, ordered set
    // created by our offline host is eligible, never a remote user's seat.
    internal static ulong IdAt(int seat) => seat > 0 && seat < Capacity
        ? Companion + (ulong)(seat - 1) : throw new ArgumentOutOfRangeException(nameof(seat));
    internal static bool IsBotId(ulong id) => id >= Companion && id < Companion + Capacity - 1;
    internal static bool IsParty([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] SerializableRun? save, ulong owner)
    {
        if (save?.Players is not {Count:>=2 and <=Capacity} seats || seats[0].NetId!=owner || IsBotId(owner)) return false;
        for(int i=1;i<seats.Count;i++) if(seats[i].NetId!=IdAt(i))return false;
        return true;
    }
    internal NetHostGameService Service { get; }
    public override ulong NetId { get; } = PlatformUtil.GetLocalPlayerId(PlatformUtil.PrimaryPlatform);
    private bool active;
    private readonly Queue<Action> pending = new();
    private SeatLink(NetHostGameService service) : base(service) { Service = service; }
    internal static SeatLink Create()
    {
        var service = new NetHostGameService(PeerVersionInfo.LocalDefault());
        var local = new SeatLink(service);
        var started = service.StartTestHost(local, Capacity - 1);
        if (!started.IsCompletedSuccessfully || started.Result.HasValue || !local.IsConnected)
            throw new InvalidOperationException("无法建立本地 AI 房间");
        return local;
    }
    public override Task<NetErrorInfo?> StartHost(int maxClients)
    {
        if (maxClients != Capacity - 1 || IsBotId(NetId)) throw new InvalidOperationException("AI 座位分配异常");
        active = true;
        return Task.FromResult<NetErrorInfo?>(null);
    }
    public override bool IsConnected => active;
    public override IEnumerable<ulong> ConnectedPeerIds => Array.Empty<ulong>();
    public override void StopHost(NetError reason, bool now = false) { active = false; pending.Clear(); }
    // Each client implements one of these overloads. This host has no connected peers.
    public override void DisconnectClient(ulong peerId, NetError reason, bool now) { }
    public override void DisconnectClient(ulong peerId, NetError reason, bool now, string? debugReason) { }
    public override void SetHostIsClosed(bool isClosed) { }
    public override string? GetRawLobbyIdentifier() => null;
    public override void SendMessageToAll(byte[] bytes, int length, NetTransferMode mode, int channel = 0) { }
    public override void SendMessageToClient(ulong peerId, byte[] bytes, int length, NetTransferMode mode, int channel = 0) { }
    public override void Update() { }

    // Only an offline service with no actual peer may accept companion input.
    internal bool PrivateRoom => active && ReferenceEquals(Service.NetHost,this) &&
        GameApi.Empty(Service);
    internal bool Owns(RunState state)
    {
        if (!PrivateRoom || !ReferenceEquals(RunManager.Instance.NetService, Service) ||
            !ReferenceEquals(RunManager.Instance.DebugOnlyGetState(),state) ||
            state.Players.Count is <2 or >Capacity || state.Players[0].NetId != NetId) return false;
        for(int i=1;i<state.Players.Count;i++) if(state.Players[i].NetId!=IdAt(i))return false;
        return true;
    }
    internal bool Controls(RunState state,ulong id) =>
        Owns(state) && IsBotId(id) && state.Players.Skip(1).Any(p=>p.NetId==id);

    internal void Later(Action a) { if (active) pending.Enqueue(a); }
    internal void Flush()
    {
        // Deliver without nesting a second dispatch inside the game's current callback.
        int n = Math.Min(pending.Count, 16);
        while (n-- > 0 && active && pending.TryDequeue(out var f)) f();
    }
    internal void Receive<T>(RunState state, ulong sender, T msg) where T : INetMessage
    {
        if (!Controls(state,sender)) throw new InvalidOperationException("AI 座位已失效");
        Service._messageBus.SendMessageToAllHandlers(msg, sender);
    }
    internal void Play(RunState state, GameAction action)
    {
        if (!Controls(state,action.OwnerId))
            throw new InvalidOperationException("禁止替玩家操作");
        var request = new RequestEnqueueActionMessage {
            location = RunManager.Instance.RunLocationTargetedBuffer.CurrentLocation, action = action.ToNetAction()
        };
        Receive(state, action.OwnerId, request);
        Entry.Log($"S{action.OwnerId-Companion+2} {action.GetType().Name}");
    }
}
