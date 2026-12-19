using System;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Messages.Game;
using MegaCrit.Sts2.Core.Rooms;
using SpireHost.Driver;
namespace TowerPair.Local;

internal sealed partial class PairSession
{
    private Task<bool>? exchange;
    private bool mend,stopAtShop,chestOpened;
    private int campActions,purchases,chestGold;
    private RestSiteOption? campPick;
    private int voteRound=int.MinValue;
    private void EnterVisit()
    {
        ResetExtras();exchange=null;campPick=null;mend=false;stopAtShop=false;chestOpened=false;
        campActions=0;purchases=0;voteRound=int.MinValue;
        taking=null;pickup=null;passed.Clear();ownerSkipped.Clear();
    }
    private string WaypointName(LegalAction a)
    {
        string? result=a.Source.Object switch{
            MerchantCardEntry card=>"买"+card.CreationResult?.Card.Title,
            MerchantCardRemovalEntry=>"删牌",
            MerchantRelicEntry relic=>"买"+relic.Model?.Title.GetFormattedText(),
            MerchantPotionEntry pot=>"买"+pot.Model?.Title.GetFormattedText(),
            MendRestSiteOption=>"给队友回血",
            RestSiteOption fire=>fire.Title?.GetFormattedText(),
            RelicModel relic=>relic.Title.GetFormattedText(),
            _=>null
        };
        return result??$"第 {a.Source.Index+1} 项";
    }
    private int MendTarget(int seat) => Enumerable.Range(0,count)
        .Where(i=>i!=seat && Run.Players[i].Creature.IsAlive)
        .OrderBy(i=>(double)Run.Players[i].Creature.CurrentHp/Math.Max(1,Run.Players[i].Creature.MaxHp))
        .FirstOrDefault(seat==LocalSeat?PartnerSeat:LocalSeat);
    private int mendSeat;
    private Decision? CampChoices(int seat)
    {
        var options=Manager.RestSiteSynchronizer?.GetOptionsForPlayer(Run.Players[seat]);
        if(options==null||options.Count==0)return null;
        var ctx=new RestContext{Options=options,Successes=HasBot && seat==PartnerSeat?campActions:0};
        var d=new Decision(DecisionKind.Rest,null,seat,context:ctx);
        for(int i=0;i<options.Count;i++)
        {
            var o=options[i];
            if(!o.IsEnabled || (HasBot && seat==PartnerSeat&&o==campPick))continue;
            d.Add(Verb.ChooseOption,seat,GameRef.OfRestOption(o,i),aux:o is MendRestSiteOption?MendTarget(seat):0);
        }
        if(HasBot && seat==PartnerSeat && campActions>0)d.Add(Verb.Proceed,seat);
        return d.Actions.Count>0?d:null;
    }
    private Decision? ShopChoices(int seat)
    {
        var p=Run.Players[seat];
        var market=GameApi.Inventory(Run,p);
        if(market==null || GameApi.Busy(market))return null;
        var d=new Decision(DecisionKind.Shop,null,seat,context:new ShopContext{Inventory=market});
        var entries=GameApi.Entries(market);
        for(int i=0;i<entries.Count;i++)
        {
            var item=entries[i];
            if(!item.IsStocked || !item.EnoughGold || !GameApi.Listed(item))continue;
            if(item is MerchantPotionEntry pot && (pot.Model==null || !p.HasOpenPotionSlots ||
                    !Hook.ShouldProcurePotion(Run,p.Creature.CombatState,pot.Model,p)))continue;
            d.Add(Verb.ChooseOption,seat,GameRef.OfShopEntry(item,i));
        }
        d.Add(Verb.Proceed,seat);return d;
    }
    private bool Trade(ulong now)
    {
        if(exchange!=null)
        {
            if(!exchange.IsCompleted)return true;
            if(!exchange.IsCompletedSuccessfully || !exchange.Result)
            {
                if(exchange.IsFaulted)Entry.Log("Room option failed "+exchange.Exception?.GetBaseException());
                stopAtShop=true;
            }
            else if(entered is RestSiteRoom){campActions++;episode.PartnerCampDone=true;}
            exchange=null;mend=false;
        }
        if(stopAtShop)return false;
        bool camp=entered is RestSiteRoom;
        var d=camp?CampChoices(PartnerSeat):ShopChoices(PartnerSeat);
        if(d==null)return false;
        if(!Choose(d,out var a))return true;
        if(a.Verb==Verb.Proceed)
        {
            stopAtShop=true;State("准备出发");return false;
        }
        State(WaypointName(a));next=now+540;
        if(a.Source.Object is RestSiteOption option)
        {
            campPick=option;
            mend=option is MendRestSiteOption;
            if(mend)mendSeat=a.Aux;
            exchange=Manager.RestSiteSynchronizer.ChooseOption(Right,a.Source.Index);
        }
        else if(a.Source.Object is MerchantEntry item && GameApi.Listed(item) && item.IsStocked && item.EnoughGold)
        {
            exchange=GameApi.Buy(Run,Right,item,false);
            if(++purchases>=32)stopAtShop=true;
        }
        return true;
    }
    private Decision? ChestChoices(int seat)
    {
        var sync=Manager.TreasureRoomRelicSynchronizer;
        if(entered is not TreasureRoom room || sync?.CurrentRelics is not {Count:>0} relics)return null;
        var owner=sync.GetPlayerVote(Run.Players[seat]);
        if(owner?.voteReceived==true)return null;
        var ctx=new TreasureContext{Room=room,Relics=relics,GoldGained=HasBot && seat==PartnerSeat?Right.Gold-chestGold:0};
        var d=new Decision(DecisionKind.Treasure,null,seat,subKind:(int)TreasurePhase.Relic,context:ctx);
        foreach(var guest in Run.Players)
        {
            var pick=sync.GetPlayerVote(guest);
            ctx.SeatVotes.Add(pick?.voteReceived==true?pick.index??-1:-1);
        }
        for(int i=0;i<relics.Count;i++)d.Add(Verb.ChooseOption,seat,GameRef.OfTreasureRelic(relics[i],i));
        return d;
    }
    private bool Chest(ulong now)
    {
        var sync=Manager.TreasureRoomRelicSynchronizer;
        if(!chestOpened)
        {
            chestOpened=true;chestGold=Right.Gold;
            Link.Receive(Run,Right.NetId,new TreasureChestOpenedMessage{Location=Manager.RunLocationTargetedBuffer.CurrentLocation});
            next=now+510;State("开宝箱");return true;
        }
        if(sync==null || GameApi.Round(sync)==voteRound)return false;
        var d=ChestChoices(PartnerSeat);
        if(d==null)return false;
        // Resolve in seating order so two bots cannot reserve the same relic.
        // The first pick always belongs to the player, including a deliberate skip.
        for(int i=0;i<PartnerSeat;i++)
        {
            var earlier=sync.GetPlayerVote(Run.Players[i]);
            if(earlier?.voteReceived!=true){State(i==0?"等你先挑遗物":"等队友挑遗物");return true;}
            if(d.Actions.Count>1 && earlier.index is int taken)d.Actions.RemoveAll(a=>a.Source.Index==taken);
        }
        if(!Choose(d,out var a))return true;
        voteRound=GameApi.Round(sync);
        Link.Play(Run,GameApi.Relic(Right,a.Source.Index,voteRound));
        State(WaypointName(a));next=now+490;return true;
    }
}
