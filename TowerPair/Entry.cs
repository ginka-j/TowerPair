using System;
using System.Reflection;
using System.Linq;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Runs;
using TowerPair.Local;
namespace TowerPair;

[ModInitializer(nameof(Start))]
public static class Entry
{
    internal static void Log(string s) => MegaCrit.Sts2.Core.Logging.Log.Info("[TowerPair] " + s);
    private static SceneTree? loop;
    private static ulong nextTick, nextError;
    internal static PairSession? Current;
    internal static PairSession? BotFor(Player? player) =>
        player!=null && Current is {HasBot:true,Bound:true} head
        ? head.Team.FirstOrDefault(session=>ReferenceEquals(player,session.Right)) : null;
    internal static SeatLink? Connection => (RunManager.Instance?.NetService as NetHostGameService)?.NetHost as SeatLink;
    internal static bool Here(out SeatLink channel, out RunState state)
    {
        channel=Connection!;
        state=RunManager.Instance?.DebugOnlyGetState()!;
        return state != null && channel != null && channel.Owns(state);
    }
    // In a live lobby control only the identity assigned by the game's own service.
    // No local transport is created for such a run. Recheck the identities after reconnects.
    internal static bool HumanPair(RunState? run)
    {
        var service=RunManager.Instance?.NetService;
        if(run?.Players.Count is not (>=2 and <=SeatLink.Capacity) || service==null || !service.IsConnected ||
            service.Type is not (NetGameType.Host or NetGameType.Client) || Connection!=null ||
            !ReferenceEquals(run,RunManager.Instance?.DebugOnlyGetState()))return false;
        return run.Players.Any(p=>p.NetId==service.NetId) &&
            !run.Players.Any(p=>SeatLink.IsBotId(p.NetId)) &&
            run.Players.Select(p=>p.NetId).Distinct().Count()==run.Players.Count;
    }
    public static void Start()
    {
        var game = MegaCrit.Sts2.Core.Debug.ReleaseInfoManager.Instance.ReleaseInfo;
        if (game is not { Version: "v0.114.0", MainAssemblyHash: -1918903744 }
#if BUNDLED_MODEL
            and not { Version: "v0.111.1", MainAssemblyHash: 28247836 }
            and not { Version: "v0.115.0", MainAssemblyHash: 241414375 }
#endif
            )
        {
            Log($"当前游戏版本或程序集不匹配（{game?.Version}），已跳过加载。请查看 TowerPair 发布页。"); return;
        }
        var hooks=new Harmony("towerpair.local");
        try
        {
            GameApi.Install(hooks, game.Version);
            hooks.PatchAll(typeof(Entry).Assembly);
            SpireHost.Driver.Combat.SelectionCapture.Install();
#if BUNDLED_MODEL
            Log($"Mod ready {typeof(Entry).Assembly.GetName().Version!.ToString(3)} (in-process, CPU, online local seat only, {game.Version})");
#elif PLAYER_BUILD
            Log("Mod ready 0.3.0 (in-process)");
#else
            Log("Mod ready 0.2.1");
#endif
        }
        catch(Exception problem)
        {
            hooks.UnpatchAll(hooks.Id);
            Log("Init error "+problem);
        }
    }
    [HarmonyPatch(typeof(NMainMenu),nameof(NMainMenu._Ready))]
    private static class Menu
    {
        static void Postfix(NMainMenu __instance)
        {
            if (loop == __instance.GetTree()) return;
            if(AppDomain.CurrentDomain.GetAssemblies().Any(a=>string.Equals(a.GetName().Name,"Sts2LiveCoach",StringComparison.OrdinalIgnoreCase)))
            {Log("检测到另一套自动操作，跳过双排面板。请单独启用 TowerPair。");return;}
            loop=__instance.GetTree();
            loop.ProcessFrame += Poll;
            loop.Root.TreeExiting += Close;
            Log("Menu attached");
        }
    }
    private static void Close()
    {
        Current?.Dispose(); Current=null;
    }
    internal static void Guard(Action action)
    {
        try { action(); }
        catch(Exception problem)
        {
            var t=Time.GetTicksMsec();
            if (t<nextError) return;
            nextError=t+4000;
            Log("Error "+problem);
        }
    }
    private static void Poll()
    {
        ulong now=Time.GetTicksMsec();
        if (now<nextTick) return;
        nextTick=now+48;
        Guard(() => {
            var rm=RunManager.Instance;
            bool local=Here(out var ch,out var run);
            if (rm.IsGameOver || (!local && !HumanPair(run)))
            {
                if (Current!=null) Close();
                if (NGame.Instance?.MainMenu is {} main)PairMenu.Home(main);
                #if BUNDLED_MODEL
                if(NGame.Instance?.MainMenu is {} active && active.SubmenuStack?.Peek() is NSubmenu screen &&
                   screen is NSingleplayerSubmenu or NMultiplayerHostSubmenu)
                    PairMenu.ModeEntry(active,screen);
#endif
                if (NGame.Instance?.MainMenu?.SubmenuStack?.Peek() is NMultiplayerSubmenu menu)
                    PairMenu.Attach(menu);
                else if(NGame.Instance?.MainMenu?.SubmenuStack?.Peek() is MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect.NCharacterSelectScreen pick)
                    PairMenu.ShowSeat(pick);
                return;
            }
            if (Current==null || !ReferenceEquals(Current.Run,run) || !Current.Bound)
            {
                Close();
                Current=new PairSession(run,local?ch:null);
            }
            if(local)ch.Flush();
            if (!rm.NetService.IsGameLoading)
                foreach(var session in Current.Team) Guard(()=>session.Frame(now));
        });
    }

    [HarmonyPatch(typeof(RunManager),"InitializeShared")]
    private static class Inputs
    {
        static void Postfix(RunManager __instance)
        {
            if (__instance.NetService is NetHostGameService {NetHost:SeatLink})
                foreach(var player in __instance.DebugOnlyGetState()!.Players.Skip(1))
                    if (SeatLink.IsBotId(player.NetId)) _=__instance.InputSynchronizer.GetScreenType(player.NetId);
        }
    }

    [HarmonyPatch(typeof(CombatStateSynchronizer),nameof(CombatStateSynchronizer.StartSync))]
    private static class Share
    {
        static void Postfix(CombatStateSynchronizer __instance)
        {
            if (!Here(out var ch,out var run) || __instance.IsDisabled ||
                __instance!=RunManager.Instance.CombatStateSynchronizer) return;
            ch.Later(() => {
                if (!ch.Owns(run)) return;
                for (int i=1;i<run.Players.Count && ch.Owns(run);i++)
                {
                    var player=run.Players[i];
                    ch.Receive(run,player.NetId,new SyncPlayerDataMessage{player=player.ToSerializable()});
                    Log($"S{i+1} data sync");
                }
            });
        }
    }

    [HarmonyPatch(typeof(ActionQueueSynchronizer),nameof(ActionQueueSynchronizer.RequestEnqueue))]
    private static class TurnGate
    {
        static void Postfix(GameAction __0)
        {
            if (__0 is not (ReadyToBeginEnemyTurnAction or VoteToMoveToNextActAction) ||
                !Here(out var ch,out var run) || __0.OwnerId!=ch.NetId) return;
            if(__0 is VoteToMoveToNextActAction)
            {
                if(Current is {HasBot:true,Bound:true} head)
                    foreach(var session in head.Team)session.FollowAct();
                return;
            }
            ch.Later(() => {
                for (int i=1;i<run.Players.Count && ch.Owns(run) && CombatManager.Instance.IsInProgress;i++)
                    ch.Play(run,new ReadyToBeginEnemyTurnAction(run.Players[i]));
            });
        }
    }
}
