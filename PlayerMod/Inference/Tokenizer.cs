using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using static TowerPair.Inference.PolicyData;
using static TowerPair.Inference.BoardFrame;

namespace TowerPair.Inference;

// Single-frame, pooled tokenizer. See SpireNet's MIT tokenizer for the training format.
// Entity order is the wire contract. Relations use the destination of the padded row.
internal static class Tokenizer
{
    private static readonly (int Table,int Entity)[] Tokens=[
        (Seats,Ent.SEAT),(Cards,Ent.CARD),(Creatures,Ent.CREATURE),(Relics,Ent.RELIC),
        (Potions,Ent.POTION),(Orbs,Ent.ORB),(Arrows,Ent.ARROW),(Nodes,Ent.MAP_NODE),
        (Options,Ent.OPTION),(Cells,Ent.CELL)];
    private static readonly (int Table,int Entity)[] Children=[
        (Powers,Ent.POWER),(Intents,Ent.INTENT),(Refs,Ent.REF),(Forecast,Ent.FORECAST),
        (Turns,Ent.TURN),(Foes,Ent.FOE),(RoutesTable,Ent.ROUTE),(-1,Ent.AHEAD),
        (StructRefs,Ent.STRUCT_REF),(PubRun,Ent.PUB_RUN),(PubCard,Ent.PUB_CARD_META),
        (PubFoe,Ent.PUB_FOE_PASSIVE),(PubExtra,Ent.PUB_CARD_ROW_EXTRA),
        (PubOdds,Ent.PUB_MAP_NODE_ODDS),(PubMenu,Ent.PUB_PARENT_MENU)];
    private const int Width=32;
    private static int Align(int n,int block=64)=>Math.Max(1,(n+block-1)/block)*block;
    private static int Resolve(int[] offsets,int[] rows,int cat,int value)
    {
        cat=Math.Clamp(cat,0,rows.Length-1);
        return value>0 && rows[cat]>0?offsets[cat]+value:0;
    }
    private static int Clip(int x)=>Math.Clamp(x,short.MinValue,short.MaxValue);
    private static T Mask(int n,int actual,bool batch=false)
    {
        T v=new(11,batch?[1,n]:[n],true);
        Array.Fill(v.L,1L,0,actual);
        return v;
    }
    internal static Dictionary<string,T> Encode(BoardFrame f,ModelInfo spec)
    {
        var count=(int[])f.N.Clone();
        if(!spec.Public)Array.Clear(count,PubRun,6);
        if(!spec.Structured)count[StructRefs]=0;
        if(f.Global(G.IN_COMBAT)==1 && f.Mode!=Kind.MAP)
            count[Nodes]=count[Edges]=count[RoutesTable]=count[PubOdds]=0;

        int[] start=new int[count.Length];
        Array.Fill(start,-1);
        int m=2;
        foreach(var (t,_) in Tokens){start[t]=m;m+=count[t];}
        int nt=m;
        foreach(var (t,_) in Children)
        {
            if(t<0){m++;continue;}
            if(t<16)start[t]=m;
            m+=count[t];
        }
        int nk=m-nt,nv=count[Vars],na=count[Actions],ne=count[Edges],act0=m+nv;
        m+=nv+na;
        int bt=Array.Find(TokenBuckets,n=>n>=nt);
        if(bt==0)bt=Align(nt);
        int bk=Align(nk),bv=Align(nv),ba=Align(na,8),be=Align(2*ne);
        int absent=bt+bk+bv+ba;
        if(absent>32768 || be>32768)throw new InvalidDataException("Excessive observation");
        T types=new(4,[m]),raw=new(2,[m,Width],true),rel=new(4,[m,3]),dest=new(4,[m]),
          edges=new(4,[be,3],true),cond=new(4,[1,6],true),history=new(2,[1,HistoryWidth],true);
        Array.Fill(rel.L,(long)absent,0,rel.Count);
        for(int i=0;i<m;i++)
            dest.L[i]=i<nt?i:i<nt+nk?bt+i-nt:i<act0?bt+bk+i-nt-nk:bt+bk+bv+i-act0;

        int Link(int t,int r)
        {
            if(t<0 || t>=16 || start[t]<0)return -1;
            return start[t]+r;
        }
        int Valid(int t,int r)=>t>=0 && t<16 && r>=0 && r<count[t]?Link(t,r):-1;
        void Set(int row,int col,int value)=>raw.L[row*Width+col]=Clip(value);
        void To(int row,int slot,int idx)
        {
            if(idx<0)return;
            if(idx>=m)throw new InvalidDataException("Bad entity reference");
            rel.L[row*3+slot]=dest.L[idx];
        }
        int bs=start[Seats],bc=start[Cards],bcr=start[Creatures];
        int votes=0;
        var targeted=new Dictionary<(int table,int row,int target),int>();
        for(int i=0;i<na;i++)
        {
            var a=f.Row(Actions,i);
            votes|=1<<a[ActionCol.SEAT];
            int src=a[ActionCol.SRC_TABLE],target=a[ActionCol.TGT_ROW];
            if(src>=0 && target>=0)targeted.TryAdd((src,a[ActionCol.SRC_ROW],target),act0+i);
        }
        int next=0;
        void Add(int entity,int row,ReadOnlySpan<int> data)
        {
            int at=next++;
            types.L[at]=entity;
            int[] columns=entity==Ent.FORECAST && !spec.Structured?LegacyForecast:Cols[entity];
            for(int i=0;i<columns.Length;i++)Set(at,i,data[columns[i]]);
            switch(entity)
            {
                case Ent.GLOBAL:
                    Set(at,Slot.GLOBAL_KIND_SUB,16*f.Mode+Math.Clamp(f.Global(G.KIND_SUB),0,15));break;
                case Ent.DECISION:
                    int cat=f.Global(G.PROMPT_SOURCE_CAT);
                    if(cat>0 && cat<RefRows.Length)
                        Set(at,Slot.DECISION_PROMPT_SOURCE,Resolve(RefOff,RefRows,cat,f.Global(G.PROMPT_SOURCE_ID)));
                    break;
                case Ent.SEAT:
                    int id=data[SeatCol.SEAT],cre=data[SeatCol.CREATURE_ROW];
                    Set(at,Slot.SEAT_ACTS,((votes>>row)&1) | (f.Global(G.SEAT_SCREEN0+id)<<1) | (f.Global(G.SEAT_STATUS0+id)<<5));
                    if(cre>=0)To(at,1,bcr+cre);
                    break;
                case Ent.CARD:
                    int zone=data[CardCol.ZONE],aux=data[CardCol.AUX],linked=data[CardCol.LINK_ROW];
                    Set(at,Slot.CARD_STATIC,CardStart+data[CardCol.CARD_ID]*Levels+Math.Min(data[CardCol.UPGRADE_LEVEL],Levels-1));
                    Set(at,Slot.CARD_PILE,zone==Zone.CHOICE?aux:0);
                    Set(at,Slot.CARD_GROUP,zone==Zone.OFFER?aux:-1);
                    if(linked>=0)To(at,1,bc+linked);
                    break;
                case Ent.CREATURE:
                    int kind=data[CreatureCol.KIND],mid=data[CreatureCol.MODEL_ID],hp=data[CreatureCol.HP];
                    Set(at,Slot.CREATURE_MODEL,Resolve(CreatureOff,CreatureRows,kind,mid));
                    Set(at,Slot.CREATURE_STATIC,kind==CreatureKind.PLAYER?0:MonsterStart+mid);
                    Set(at,Slot.CREATURE_POISON_LETHAL,hp>0 && data[CreatureCol.POISON_NEXT_TURN]>=hp?1:0);break;
                case Ent.RELIC:Set(at,Slot.RELIC_STATIC,RelicStart+data[RelicCol.RELIC_ID]);break;
                case Ent.POTION:Set(at,Slot.POTION_STATIC,PotionStart+data[PotionCol.POTION_ID]);break;
                case Ent.MAP_NODE:Set(at,Slot.MAP_NODE_DROW,data[MapNodeCol.ROW]-f.Global(G.CUR_ROW));break;
                case Ent.OPTION:
                    Set(at,Slot.OPTION_KEY,Resolve(OptionOff,OptionRows,data[OptionCol.KIND],data[OptionCol.KEY_ID]));
                    Set(at,Slot.OPTION_VOTE_COUNT,BitOperations.PopCount(((uint)data[OptionCol.FLAGS]>>7)&15));
                    To(at,1,Link(data[OptionCol.REF_TABLE],data[OptionCol.REF_ROW]));break;
                case Ent.POWER:
                    int applier=data[PowerCol.APPLIER_ROW];
                    Set(at,Slot.POWER_STATIC,PowerStart+data[PowerCol.POWER_ID]);
                    To(at,0,bcr+data[PowerCol.OWNER_ROW]);
                    if(applier>=0)
                    {
                        Set(at,Slot.POWER_APPLIER_KIND,f.At(Creatures,applier,CreatureCol.KIND));
                        To(at,1,bcr+applier);
                    }
                    break;
                case Ent.INTENT:To(at,0,bcr+data[IntentCol.OWNER_ROW]);break;
                case Ent.FORECAST:To(at,0,bcr+data[ForecastCol.OWNER_ROW]);break;
                case Ent.TURN:To(at,0,bcr+data[TurnCol.OWNER_ROW]);break;
                case Ent.FOE:To(at,0,bcr+data[FoeCol.OWNER_ROW]);break;
                case Ent.ROUTE:To(at,0,start[Nodes]+data[RouteCol.OWNER_ROW]);break;
                case Ent.AHEAD:case Ent.PUB_RUN:case Ent.PUB_PARENT_MENU:To(at,0,0);break;
                case Ent.STRUCT_REF:To(at,0,Valid(data[StructRefCol.OWNER_TABLE],data[StructRefCol.OWNER_ROW]));break;
                case Ent.PUB_CARD_META:To(at,0,Valid(data[PubCardMetaCol.OWNER_TABLE],data[PubCardMetaCol.OWNER_ROW]));break;
                case Ent.PUB_FOE_PASSIVE:To(at,0,Valid(Creatures,data[PubFoePassiveCol.OWNER_ROW]));break;
                case Ent.PUB_CARD_ROW_EXTRA:To(at,0,Valid(Cards,data[PubCardRowExtraCol.OWNER_CARD_ROW]));break;
                case Ent.PUB_MAP_NODE_ODDS:To(at,0,Valid(Nodes,data[PubMapNodeOddsCol.OWNER_MAP_NODE_ROW]));break;
                case Ent.REF:
                    Set(at,Slot.REF_VOCAB,Resolve(RefOff,RefRows,data[RefCol.CATEGORY],data[RefCol.VOCAB_ID]));
                    To(at,0,Link(data[RefCol.OWNER_TABLE],data[RefCol.OWNER_ROW]));
                    To(at,1,Link(data[RefCol.ENT_TABLE],data[RefCol.ENT_ROW]));break;
                case Ent.VAR:
                    int ot=data[VarCol.OWNER_TABLE],orow=data[VarCol.OWNER_ROW],vt=data[VarCol.TARGET_ROW];
                    if(vt>=0 && targeted.TryGetValue((ot,orow,vt),out int ix))To(at,0,ix);
                    else
                    {
                        To(at,0,Link(ot,orow));
                        if(spec.Structured && ot==Cards)To(at,1,Valid(Creatures,vt));
                    }
                    break;
                case Ent.ACTION:
                    int src=data[ActionCol.SRC_TABLE],sr=data[ActionCol.SRC_ROW],target=data[ActionCol.TGT_ROW];
                    To(at,0,Link(src,sr));
                    if(target>=0)To(at,1,bcr+target);
                    To(at,2,Valid(Seats,data[ActionCol.SEAT]));
                    if(src==Options && f.At(Options,sr,OptionCol.KIND)==OptionKind.REST_OPTION &&
                       f.At(Options,sr,OptionCol.KEY_ID)==Mend)To(at,1,bs+data[ActionCol.AUX]);
                    break;
            }
        }
        Add(Ent.GLOBAL,0,f.Globals);Add(Ent.DECISION,0,f.Globals);
        void Table(int t,int e){for(int r=0;r<count[t];r++)Add(e,r,f.Row(t,r));}
        foreach(var (t,e) in Tokens)Table(t,e);
        foreach(var (t,e) in Children){if(t<0)Add(e,0,f.Ahead());else Table(t,e);}
        Table(Vars,Ent.VAR);Table(Actions,Ent.ACTION);
        if(next!=m)throw new InvalidDataException("Row count mismatch");
        for(int i=0;i<ne;i++)
        {
            long s=start[Nodes]+f.At(Edges,i,0),d=start[Nodes]+f.At(Edges,i,1);
            edges.L[3*i]=s;edges.L[3*i+1]=d;
            int j=3*(i+ne);edges.L[j]=d;edges.L[j+1]=s;edges.L[j+2]=1;
        }
        for(int i=ne*2;i<be;i++)edges.L[3*i]=edges.L[3*i+1]=absent;
        cond.L[0]=f.Global(G.ASCENSION);cond.L[1]=f.Global(G.N_SEATS);
        for(int i=0;i<Math.Min(4,count[Seats]);i++)cond.L[2+i]=f.At(Seats,i,SeatCol.CHARACTER_ID);
        return new()
        {
            ["types"]=types,["raw"]=raw,["rel"]=rel,["dest"]=dest,["edges"]=edges,
            ["tok_mask"]=Mask(bt,nt,true),["act_mask"]=Mask(ba,na,true),
            ["kid_mask"]=Mask(bk,nk),["var_mask"]=Mask(bv,nv),
            ["cond"]=cond,["history"]=history
        };
    }
}
