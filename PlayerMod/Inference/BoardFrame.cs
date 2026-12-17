using System;
using System.IO;
using System.Runtime.InteropServices;
using static TowerPair.Inference.PolicyData;

namespace TowerPair.Inference;

// One independent snapshot per request. The game and its objects never leave the main thread.
internal sealed class BoardFrame
{
    internal const int Seats=0,Cards=1,Vars=2,Creatures=3,Powers=4,Intents=5,Relics=6,Potions=7,
        Orbs=8,Arrows=9,Nodes=10,Edges=11,Options=12,Refs=13,Cells=14,Actions=15,
        Forecast=16,Turns=17,Foes=18,RoutesTable=19,StructRefs=20,PubRun=21,PubCard=22,
        PubFoe=23,PubExtra=24,PubOdds=25,PubMenu=26;
    private readonly int[] words;
    private readonly int[] offsets=new int[27],widths=new int[27];
    internal readonly int[] N=new int[27];
    internal int Episode=>words[5];
    internal int Count=>N[Actions];
    internal int Mode=>Global(G.KIND);
    internal int Seat=>Global(G.ACTING_SEAT);
    internal int Global(int column)=>words[16+column];
    internal int At(int table,int row,int col)=>words[offsets[table]+row*widths[table]+col];
    internal int Act(int row,int col)=>At(Actions,row,col);
    internal ReadOnlySpan<int> Row(int t,int r)=>words.AsSpan(offsets[t]+r*widths[t],widths[t]);
    internal ReadOnlySpan<int> Globals=>words.AsSpan(16,64);

    internal BoardFrame(byte[] bytes)
    {
        if(!BitConverter.IsLittleEndian || bytes.Length<640 || bytes.Length%4!=0 || bytes.Length>16*1024*1024)
            throw new InvalidDataException("Bad board length");
        words=MemoryMarshal.Cast<byte,int>(bytes).ToArray();
        int total=words[8];
        if(words[0]!=1112494163 || words[1]!=1 || words[3]!=Vocabulary || words[4]!=Catalog ||
           words[7]!=bytes.Length || total is <20 or >27 || words[9]!=64)
            throw new InvalidDataException("Incompatible observation schema");
        int end=160;
        for(int i=0;i<total;i++)
        {
            int p=i<16?80+5*i:end;
            if(i>=16)end+=5;
            if(p+5>words.Length || words[p]!=i || words[p+3]!=4*end || words[p+1] is <0 or >65535 ||
               words[p+2] is <1 or >128)throw new InvalidDataException("Invalid table "+i);
            N[i]=words[p+1];widths[i]=words[p+2];offsets[i]=end;
            end=checked(end+N[i]*widths[i]);
            if(end>words.Length)throw new InvalidDataException("Incomplete observation");
        }
        if(end!=words.Length || Count<1 || Count!=words[12] || N[Seats] is <1 or >4)
            throw new InvalidDataException("Missing legal actions or seats");
    }

    // Summarize reachable paths before dropping the map inside combat.
    internal int[] Ahead()
    {
        int[] result=new int[4+AheadTypes.Length+2*AheadPairs.Length];
        int n=N[RoutesTable],boss=1+AheadTypes.Length;
        result[0]=n;
        result[boss+1]=-1;
        int[] max=new int[AheadPairs.Length];
        Array.Fill(max,int.MinValue);
        Array.Fill(result,-1,boss+2,AheadPairs.Length*2);
        for(int i=0;i<n;i++)
        {
            var route=Row(RoutesTable,i);
            var node=Row(Nodes,route[RouteCol.OWNER_ROW]);
            int which=Array.IndexOf(AheadTypes,node[MapNodeCol.POINT_TYPE]);
            if(which>=0)result[1+which]++;
            int flags=node[MapNodeCol.FLAGS];
            if((flags&(MapNodeFlag.BOSS|MapNodeFlag.SECOND_BOSS))!=0)result[boss]++;
            if((flags&MapNodeFlag.QUEST)!=0)result[^1]++;
            MinNonnegative(ref result[boss+1],route[RouteCol.ROWS_TO_BOSS]);
            for(int j=0;j<AheadPairs.Length;j++)
            {
                int x=route[AheadPairs[j]],k=boss+2+2*j;
                MinNonnegative(ref result[k],x);
                max[j]=x==-1 || max[j]==-1?-1:Math.Max(max[j],x);
                result[k+1]=max[j];
            }
        }
        return result;
    }
    private static void MinNonnegative(ref int v,int x){if(x>=0 && (v<0 || x<v))v=x;}
}
