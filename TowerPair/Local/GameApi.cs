using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game.Sync;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Multiplayer.Game.Lobby;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Multiplayer.Serialization;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;

namespace TowerPair.Local;

// The released DLL is one ordinary C# assembly. Version-sensitive calls stay in
// separate methods so the CLR only binds APIs available in the running game.
internal static class GameApi
{
    private delegate List<DamageResult> Preview(IRunState run, ICombatState? combat,
        Creature target, decimal amount, ValueProp props, Creature? dealer, CardModel? card);
    internal static bool Classic {get;private set;}
    private static bool latest;
    private static Preview preview=null!;
    private static Func<Player,CardTag,bool>? melody;
    private static Func<MerchantInventory,IEnumerable<MerchantEntry>> items=null!;
    private static FieldInfo? spent;
    private static Func<NetHostGameService,IReadOnlyList<NetClientData>> peers=null!;
    private static Action<CardModel> upgrade=null!;
    internal static bool Empty(NetHostGameService host)=>peers(host).Count==0;
    internal static void UpgradePreview(CardModel card)=>upgrade(card);

    internal static void Install(Harmony hooks,string version)
    {
        Classic=version=="v0.111.1";
        latest=version=="v0.115.0";
        peers=typeof(NetHostGameService).GetProperty("ConnectedPeers")!.GetMethod!
            .CreateDelegate<Func<NetHostGameService,IReadOnlyList<NetClientData>>>();
        if (Classic)upgrade=typeof(CardModel).GetMethod("UpgradeInternal",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!
            .CreateDelegate<Action<CardModel>>();
        else upgrade=card=>card.UpgradeInternal();
        items=typeof(MerchantInventory).GetProperty("AllEntries")!.GetMethod!
            .CreateDelegate<Func<MerchantInventory,IEnumerable<MerchantEntry>>>();
        if(Classic)preview=ClassicDamage;
        else SetupNewCombat();
        if(latest)InstallShopExit(hooks);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetupNewCombat()
    {
        preview=latest ? Immediate : typeof(CreatureCmd).GetMethod("GetDamageResultsPreview")!.CreateDelegate<Preview>();
        melody=typeof(MelodyCmd).GetMethod(latest?"HasMelody":"PlayedThisTurn",[typeof(Player),typeof(CardTag)])!
            .CreateDelegate<Func<Player,CardTag,bool>>();
        if(!latest)spent=typeof(ConductorsBaton).GetField("_triggeredThisTurn",BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)
            ?? throw new MissingFieldException("ConductorsBaton._triggeredThisTurn");
    }
    internal static bool HasMelody(Player player,CardTag tag)=>melody?.Invoke(player,tag)==true;
    internal static bool BatonArmed(RelicModel baton)=>latest ? CompletionReady(baton) : spent?.GetValue(baton) is false;
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool CompletionReady(RelicModel baton)=>MelodyCmd.AllMelodiesCompletion(baton.Owner) is not int id ||
        !((ConductorsBaton)baton)._triggeredCompletions.Contains(id);
    internal static bool SkipEffects=>Classic ? !CombatManager.Instance.IsInProgress || CombatManager.Instance.IsOverOrEnding : SkipNew();
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SkipNew()=>CombatManager.Instance.ShouldSkipCombatEffect;
    internal static bool IsArrow(ValueProp props)=>!Classic && props.HasFlag(ValueProp.FromArrow);
    internal static List<DamageResult> Damage(IRunState run,ICombatState? combat,Creature target,decimal amount,
        ValueProp props,Creature? dealer,CardModel? card)=>preview(run,combat,target,amount,props,dealer,card);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<DamageResult> Immediate(IRunState run,ICombatState? combat,Creature target,decimal amount,
        ValueProp props,Creature? dealer,CardModel? card)=>
        CreatureCmd.GetDamageResultsPreview(run,combat,target,amount,props,dealer,card,DamagePreviewTiming.Immediate);

    // This client predates GetDamageResultsPreview. Use the already modified
    // attack and the game's own HP-loss hooks, without consuming HP or block.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<DamageResult> ClassicDamage(IRunState run, ICombatState? combat,
        Creature target, decimal amount, ValueProp props, Creature? dealer, CardModel? card)
    {
        int hit = Math.Max(0, (int)amount);
        int blocked = props.HasFlag(ValueProp.Unblockable) ? 0 : Math.Min(hit, target.Block);
        decimal loss = hit - blocked;
        var receiver = target;
        if (loss > 0 && combat != null)
        {
            loss = Hook.ModifyHpLost(run,combat,target,loss,props,dealer!,card!,HpLossHookPhase.BeforeOsty,out _);
            receiver = Hook.ModifyUnblockedDamageTarget(combat,target,loss,props,dealer);
            loss = Hook.ModifyHpLost(run,combat,receiver,loss,props,dealer!,card!,HpLossHookPhase.AfterOsty,out _);
        }
        return [new DamageResult(receiver,props){BlockedDamage=blocked,UnblockedDamage=Math.Max(0,(int)loss)}];
    }

    internal static List<MerchantEntry> Entries(MerchantInventory inv)
    {
        var entries=items(inv);
        return entries as List<MerchantEntry> ?? entries.ToList();
    }
    internal static MerchantInventory? Inventory(IRunState run,Player player)=>
        Classic?OldInventory(run,player):NewInventory(player);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MerchantInventory? OldInventory(IRunState run,Player player)=>
        (run.CurrentRoom as MerchantRoom)?.Inventories?.Find(inv=>inv.Player==player);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MerchantInventory? NewInventory(Player player)=>
        RunManager.Instance.MerchantSynchronizer?.GetInventoryFor(player);
    internal static bool Busy(MerchantInventory inventory)=>!Classic && PurchasePending(inventory);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool PurchasePending(MerchantInventory inventory)=>inventory._purchaseInFlight;
    internal static bool Listed(MerchantEntry entry)=>
        entry is not MerchantCardRemovalEntry {Used:true} && (Classic || HasId(entry));
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool HasId(MerchantEntry entry)=>entry.Id!=null;
    internal static Task<bool> Buy(RunState run,Player player,MerchantEntry entry,bool local)
    {
        var inventory=Inventory(run,player);
        var manager=RunManager.Instance;
        if(!ReferenceEquals(manager.DebugOnlyGetState(),run) || inventory==null || inventory.Player!=player ||
           entry._player!=player || !entry.IsStocked || !entry.EnoughGold || !Listed(entry) ||
           !Entries(inventory).Contains(entry) || Busy(inventory))return Task.FromResult(false);
        if(local ? manager.NetService.NetId!=player.NetId : Entry.Connection?.Controls(run,player.NetId)!=true)
            return Task.FromResult(false);
        return Classic?OldBuy(inventory,entry,local):NewBuy(player,entry,local);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<bool> OldBuy(MerchantInventory inventory,MerchantEntry entry,bool local)
    {
        if(entry is not MerchantCardRemovalEntry removal)
            return entry.OnTryPurchaseWrapper(inventory) ?? Task.FromResult(false);
        // The 0.111 removal button always targets the local player, even on
        // another inventory. Use its separate player-specific operation for AI.
        if(local)return removal.OnTryPurchaseWrapper(inventory,false,true);
        return RemoveForCompanion(inventory.Player,removal);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<bool> RemoveForCompanion(Player player,MerchantCardRemovalEntry entry)
    {
        int cost=entry.Cost;
        if(!Entry.Here(out var channel,out var run) || !channel.Controls(run,player.NetId) ||
           entry._player!=player || entry.Used || player.Gold<cost)return false;
        bool ok=await RunManager.Instance.OneOffSynchronizer.DoMerchantCardRemoval(player,cost,false);
        if(!ok || !channel.Controls(run,player.NetId))return false;
        entry.SetUsed();
        await Hook.AfterItemPurchased(run,player,entry,cost);
        if(!channel.Controls(run,player.NetId))return false;
        entry.InvokePurchaseCompleted(entry);
        Entry.Log($"Shop removal S{player.NetId-SeatLink.Companion+2}");
        return true;
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Task<bool> NewBuy(Player player,MerchantEntry entry,bool local)
    {
        var sync=RunManager.Instance.MerchantSynchronizer;
        if(local)return sync.PurchaseLocalEntry(entry);
        return entry.Id is uint id?sync.PurchaseEntry(player,id):Task.FromResult(false);
    }
    internal static void LeaveShop(NMerchantRoom store)
    {
        if (Classic)store.ProceedButton.ForceClick();
        else LeaveNew(store);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LeaveNew(NMerchantRoom store)=>store.OnProceedButtonReleased(store.ProceedButton);

    // 0.115 waits for a separate exit from each player. Never simulate a Steam peer.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void InstallShopExit(Harmony hooks)
    {
        var leaving = typeof(MerchantSynchronizer).GetMethod("BeforeLocalMerchantExited",Type.EmptyTypes)
            ?? throw new MissingMethodException("BeforeLocalMerchantExited");
        hooks.Patch(leaving,postfix:new HarmonyMethod(typeof(GameApi),nameof(ShopExit)));
    }
    private static void ShopExit(object __instance)
    {
        if (!Entry.Here(out var channel,out var run) || __instance!=RunManager.Instance.MerchantSynchronizer)return;
        var location=RunManager.Instance.RunLocationTargetedBuffer.CurrentLocation;
        channel.Later(()=>
        {
            if (!channel.Owns(run) || __instance!=RunManager.Instance.MerchantSynchronizer ||
                !location.Equals(RunManager.Instance.RunLocationTargetedBuffer.CurrentLocation))return;
            for(int i=1;i<run.Players.Count && channel.Owns(run);i++)
                channel.Receive(run,run.Players[i].NetId,new ExitingMerchantRoomMessage{Location=location});
            Entry.Log($"Companion left shop count={run.Players.Count-1}");
        });
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool PotionLocked(RunManager rm)=>rm.IsPotionUseLocked;
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool CanUndo(CombatManager cm,Player p)=>cm.CanUnEndTurn(p);
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool HasAction(PlayerChoiceContext context)=>context.GameActionType.HasValue;
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool Skippable(NChooseABundleSelectionScreen menu)=>menu._canSkip;
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static bool SkipBundle(NChooseABundleSelectionScreen menu)
    {
        if(!menu._canSkip || !menu._skipButton.IsEnabled)return false;
        menu.OnSkipButtonReleased(menu._skipButton);return true;
    }
    internal static int Round(TreasureRoomRelicSynchronizer sync)=>Classic?0:RoundIndex(sync);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int RoundIndex(TreasureRoomRelicSynchronizer sync)=>sync._currentRound;
    internal static GameAction Relic(Player player,int index,int round)=>
        Classic?OldRelic(player,index):NewRelic(player,index,round);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static GameAction OldRelic(Player player,int index)=>new PickRelicAction(player,index);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static GameAction NewRelic(Player player,int index,int round)=>new PickRelicAction(player,index,round);

    internal static int MaxDifficulty(StartRunLobbyPlayer host)=>Classic?OldMax(host):NewMax(host);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int OldMax(StartRunLobbyPlayer host)=>host.maxMultiplayerAscensionUnlocked;
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int NewMax(StartRunLobbyPlayer host)=>host.maxStandardAscension;
    internal static void Difficulty(StartRunLobby lobby,int level)
    {
        if(Classic)lobby.SyncAscensionChange(level);
        else SetNew(lobby,level);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void SetNew(StartRunLobby lobby,int level)=>lobby.SetAscensionInternal(level,true);
    internal static StartRunLobbyPlayer? Add(StartRunLobby lobby,StartRunLobbyPlayer host,ulong id)=>
        Classic?AddOld(lobby,host,id):AddNew(lobby,host,id);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static StartRunLobbyPlayer? AddOld(StartRunLobby lobby,StartRunLobbyPlayer host,ulong id)=>
        lobby.TryAddPlayerInFirstAvailableSlot(host.unlockState,host.maxMultiplayerAscensionUnlocked,true,id);
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static StartRunLobbyPlayer? AddNew(StartRunLobby lobby,StartRunLobbyPlayer host,ulong id)=>
        lobby.TryAddPlayerInFirstAvailableSlot(host.unlockState,host.maxStandardAscension,host.maxBlitzAscension,true,id);
}
