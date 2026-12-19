using System;
using System.Linq;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.GameActions;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Rooms;
using SpireHost.Driver;
using SpireHost.Driver.Combat;
using TowerPair.Observations;

namespace TowerPair.Local;
internal sealed partial class PairSession : IDisposable
{
    internal RunState Run {get;}
    private readonly SeatLink? companion;
    private SeatLink Link=>companion is {} offline && offline.Owns(Run)
        ?offline:throw new InvalidOperationException("真人队友禁止代操作");
    internal bool HasBot=>companion!=null;
    private readonly PairSession owner;
    internal PairSession[] Team {get;}
    internal int LocalSeat {get;}
    internal int PartnerSeat {get;}
    private readonly int count;
    internal Player Left {get;}
    internal Player Right {get;}
    private readonly object network;
    internal bool Bound=>ReferenceEquals(network,Manager.NetService) && Run.Players.Count==count &&
        Run.Players[LocalSeat]==Left && Run.Players[PartnerSeat]==Right &&
        Left.NetId==Manager.NetService.NetId && (companion?.Owns(Run)??Entry.HumanPair(Run));
    internal bool Watches(Player? p)=>p!=null && Bound && (p==Left || (HasBot && Team.Any(s=>s.Right==p)));
    private readonly RunContext episode;
    private readonly Worker actor;
    private static RunManager Manager=>RunManager.Instance;
    private static CombatManager Fight=>CombatManager.Instance;
    private Task<int>? answer;
    private int ticket;
    private int planned=-1,planTicket;
    private ulong performAt;
    private ulong next, lastProgress, leaveAfter;
    private AbstractRoom? entered;
    private bool stale,awaitingReward;
    private string status="";
    private void State(string text)
    {
        if(status==text)return;
        status=text;Entry.Log($"Status S{PartnerSeat+1} {text}");
    }
    internal PairSession(RunState run,SeatLink? link,PairSession? leader=null,int partner=1)
    {
        Run=run;companion=link;network=Manager.NetService;count=run.Players.Count;
        owner=leader??this;
        LocalSeat=Enumerable.Range(0,count).Single(i=>run.Players[i].NetId==Manager.NetService.NetId);
        PartnerSeat=HasBot?partner:(LocalSeat+1)%count;
        Left=run.Players[LocalSeat];Right=run.Players[PartnerSeat];
        episode=new RunContext(run,LocalSeat,PartnerSeat);
        if(!Bound || Left==Right)throw new InvalidOperationException("本机座位不匹配");
        if(leader!=null)
        {
            Team=leader.Team;actor=leader.actor;
            return;
        }
        Team=new PairSession[HasBot?count-1:1];Team[0]=this;
        string[] roles=run.Players.Select(p=>p.Character.Id.Entry).ToArray();
        Entry.Log($"Seats={string.Join("+",roles)} local={LocalSeat+1} bot={HasBot}");
#if BUNDLED_MODEL
        actor=new Worker(roles,LocalSeat,PartnerSeat,HasBot);
#else
        actor=new Worker(roles[0],roles[1]);
#endif
        if(HasBot)
        {
            PairMenu.LastRole=roles[1];
            for(int seat=2;seat<count;seat++)Team[seat-1]=new PairSession(run,link,this,seat);
        }
    }
    public void Dispose()
    {
        if(this!=owner)return;
        actor.Dispose();
        if(Godot.GodotObject.IsInstanceValid(overlay))overlay!.QueueFree();
        overlay=null;
    }
    private void InvalidateParty()
    {
        foreach(var session in Team)session.Invalidate();
    }
    private void ResetNote(){ClearTip("等局面稳定");nextPlay="";}
    private void Invalidate(){if(answer!=null)stale=true;planned=-1;nextPlay="";}
    private int Stamp(Decision board)
    {
        var hash=new HashCode();
        hash.Add(Manager.ActionQueueSet.NextActionId);
        hash.Add(Run.TotalFloor);hash.Add(Run.CurrentRoom);
        hash.Add(board.Kind);hash.Add(board.SubKind);
        foreach(var player in Run.Players)
        {
            hash.Add(player.Creature.CurrentHp);hash.Add(player.Creature.Block);
            hash.Add(player.PlayerCombatState?.Energy);
            hash.Add(player.PlayerCombatState?.TurnNumber);
            hash.Add(player.PlayerCombatState?.Hand.Cards.Count);
        }
        foreach(var row in board.Actions)
        {
            hash.Add(row.Verb);hash.Add(row.Aux);
            hash.Add(row.Source.Object);hash.Add(row.Source.Index);hash.Add(row.Target.Object);hash.Add(row.Target.Index);
        }
        return hash.ToHashCode();
    }
    private bool Choose(Decision d,out LegalAction move)
    {
        move=default;
        d.Episode=episode;
        if (!HasBot || d.ActingSeat!=PartnerSeat || d.Actions.Count==0 || d.Actions.Any(a=>a.Seat!=PartnerSeat))return false;
        d.Seal(false);
        if (d.Actions.Count==0)return false;
        if(actor.Waiting){State("加载双人模型");return false;}
        int id=Stamp(d);
        if(planned>=0)
        {
            int pick=planned;
            if(id==planTicket && d.Kind==DecisionKind.Combat && pick<d.Actions.Count)
            {
                if(Godot.Time.GetTicksMsec()<performAt)return false;
                planned=-1;nextPlay="";
                move=d.Actions[pick];actor.Accepted(pick,PartnerSeat);
                Entry.Log($"Model {d.Kind} row {pick}/{d.Actions.Count} {move.Verb} S{move.Seat+1}");
                return true;
            }
            planned=-1;nextPlay="";
        }
        if(answer!=null)
        {
            if(ticket!=id)stale=true;
            if(!answer.IsCompleted)return false;
            var completed=answer;
            answer=null;
            if(completed.IsFaulted||completed.IsCanceled)
                actor.UseRules(completed.Exception?.GetBaseException()??new TimeoutException("等待超时"));
            if(stale){stale=false;Entry.Log("stale reply ignored");return false;}
            if(completed.IsCompletedSuccessfully && (uint)completed.Result<(uint)d.Actions.Count)
            {
                int n=completed.Result;
                move=d.Actions[n];
                if(!owner.pilot && d.Kind==DecisionKind.Combat && PairMenu.Pace!=Pacing.Quick)
                {
                    planned=n;planTicket=id;
                    nextPlay="准备"+NameAction(move,Right);
                    performAt=Godot.Time.GetTicksMsec()+420;
                    return false;
                }
                actor.Accepted(n,PartnerSeat);
                Entry.Log($"Model {d.Kind} row {n}/{d.Actions.Count} {move.Verb} S{move.Seat+1}");
                return true;
            }
            if(completed.IsCompletedSuccessfully&&completed.Result>=0)
                actor.UseRules(new InvalidOperationException("无效动作"));
            move=Reserve(d);return true;
        }
        ticket=id;stale=false;
        try {answer=actor.Ask(d);}
        catch(Exception ex){Entry.Log("Encode fault: "+ex);move=Reserve(d);return true;}
        return false;
    }
    private LegalAction Reserve(Decision d)
    {
        var r=d.Actions.OrderByDescending(a=>a.Verb switch{
            Verb.PlayCard when a.Source.Object is CardModel{Type:CardType.Attack}=>5,
            Verb.PlayCard=>4,Verb.EndTurn=>3,Verb.Skip=>2,Verb.Proceed=>1,_=>0}).First();
        Entry.Log("Fallback "+d.Kind+" "+r.Verb);
        return r;
    }
    internal void Frame(ulong now)
    {
        if (!Bound)return;
        if(!ReferenceEquals(entered,Run.CurrentRoom))
        {
            entered=Run.CurrentRoom;committed=null;ResetNote();EnterVisit();episode.TrackRooms(false);episode.PartnerCampDone=false;next=now+350;leaveAfter=now+1250;awaitingReward=entered is CombatRoom;Invalidate();lastProgress=now;
            if(this==owner)Entry.Log("Floor "+Run.TotalFloor+" "+entered?.GetType().Name);
        }
        if(entered==null || Manager.NetService.IsGameLoading)return;
        liveMenu=null;
        if(Fight.IsInProgress)leaveAfter=now+8500;
        if(this==owner)
        {
            CoachTick(now);
            Entry.Guard(RenderHud);
        }
        if(owner.paused || Manager.IsPaused || Manager.IsCleaningUp || Manager.IsAbandoned)return;
        if(HasBot && questions.Any(q=>!q.Completion.IsCompleted))
        {
            if(now>=next)Prompt(now);
            return;
        }
        if(this==owner && pilot)
        {
            try{if(DriveOwner(now))return;}
            catch(Exception ex){Entry.Log("Owner error "+ex);GiveBack("这一步请你处理");return;}
        }
        if(!HasBot || now<next)return;
        if(Fight.IsInProgress)
        {
            leaveAfter=now+8500;Combat(now);return;
        }
        if(Visits(now)||(awaitingReward && now<leaveAfter))return;
        if(episode.ActVote==Run.CurrentActIndex)
        {
            episode.ActVote=-1;State("一起去下一幕");
            Link.Play(Run,new VoteToMoveToNextActAction(Right,Run.CurrentActIndex));
            next=now+1800;return;
        }
        var council=Manager.MapSelectionSynchronizer;
        if (council?.GetVote(Left) is not {} choice || choice.mapGenerationCount!=council.MapGenerationCount ||
            council.GetVote(Right)!=null){State("等你选路");return;}
        next=now+1050;
        State("跟你走");
        Link.Play(Run,new VoteForMapCoordAction(Right,Run.MapLocation,choice));
    }
    internal void FollowAct()=>episode.ActVote=Run.CurrentActIndex;
    private bool Hold()
    {
        if(!Left.Creature.IsAlive || !Fight.IsPartOfPlayerTurn(Left)||Fight.IsPlayerReadyToEndTurn(Left))return false;
        if(PairMenu.Pace==Pacing.Wait)return true;
        if(PairMenu.Pace==Pacing.Quick)return false;
        bool Boost(Player p)=>p.PlayerCombatState?.Hand.Cards.Any(c=>c.Id.Entry is
          "FLANKING" or "TAG_TEAM" or "KNOCKDOWN" or "SHOCKWAVE" or "BEAM_CELL" or "BASH" or "THUNDERCLAP" && c.CanPlay())==true;
        return !Boost(Right) && Boost(Left) && Right.PlayerCombatState?.Hand.Cards.Any(c=>c.Type==CardType.Attack && c.CanPlay())==true;
    }
    private void Combat(ulong now)
    {
        if(!Right.Creature.IsAlive || Fight.IsPlayerReadyToEndTurn(Right)){State("本回合已结束");return;}
        if(CombatReadiness.Engine(Fight,Manager,out _)!=NotReady.Ready||
            CombatReadiness.Seat(Fight,Manager,Right,false)!=NotReady.Ready)return;
        if(now<owner.jointAfter || (owner.pilot && owner.NextCombatSeat()!=PartnerSeat))return;
        if(!owner.pilot && Hold()){Invalidate();State("等你先出");return;}
        var ctx=new CombatContext();
        var d=new Decision(DecisionKind.Combat,null,PartnerSeat,context:ctx);
        if(BoardMoves.Enumerate(Fight,Manager,Run.Players,Left,ctx,d,out _,episode)!=NotReady.Ready)return;
        d.Actions.RemoveAll(a=>a.Seat!=PartnerSeat || a.Verb==Verb.UndoEndTurn);
        if(!Choose(d,out var a))return;
        if(a.Seat!=PartnerSeat||!Link.Owns(Run))return;
        var target=a.Target.Object as Creature;
        GameAction? action=null;
        switch(a.Verb)
        {
            case Verb.PlayCard when a.Source.Object is CardModel card && card.Owner==Right && card.CanPlayTargeting(target):
                State(NameAction(a,Right));action=new PlayCardAction(card,target);break;
            case Verb.EndTurn:
                State("结束回合");action=new EndPlayerTurnAction(Right,Right.PlayerCombatState!.TurnNumber);break;
            case Verb.UsePotion when Right.GetPotionAtSlotIndex(a.Source.Index) is {} pot:
                State(NameAction(a,Right));action=new UsePotionAction(pot,pot.TargetType==TargetType.Self?Right.Creature:target,true);break;
            case Verb.DiscardPotion:
                State("丢弃药水");action=new DiscardPotionGameAction(Right,(uint)a.Source.Index,true);break;
        }
        if(action!=null)
        {
            next=now+(owner.pilot || PairMenu.Pace==Pacing.Quick?215UL:475UL);
            lastProgress=now;
            Link.Play(Run,action);
            owner.Committed(PartnerSeat,now+(owner.pilot?330UL:170UL));
        }
    }

    
}