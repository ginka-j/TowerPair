using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MegaCrit.Sts2.Core.Modding;
using SpireHost.Driver;
using SpireHost.Obs.Encoding;
using SpireHost.Obs.Vocab;
using TowerPair.Inference;

namespace TowerPair.Observations;

internal sealed class Worker : IDisposable
{
    private sealed record Seat(ObsEncoder Encoder,Policy Model);
    private readonly SemaphoreSlim gate=new(1,1);
    private readonly CancellationTokenSource stop=new();
    private readonly TablePlay reserve=new();
    private readonly Task<Seat?[]> model;
    private readonly int localSeat;
    private readonly int[] previous;
    private bool offline;
    private int sequence;
    internal string Status{get;private set;}="加载双人模型";
    internal bool HasPolicy=>!offline && model.IsCompletedSuccessfully && !stop.IsCancellationRequested;
    internal Worker(string[] roles,int local,int partner,bool bots)
    {
        localSeat=local;
        previous=Enumerable.Repeat(-1,roles.Length).ToArray();
        try
        {
            // The game resolves both local and Workshop installs. Do not assume a Steam library path.
            var mod=ModManager.GetLoadedMods().Single(x=>x.manifest?.id=="TowerPair");
            string dir=mod.path;
            if(string.IsNullOrEmpty(dir))throw new DirectoryNotFoundException("找不到 MOD 目录");
            if(!Directory.Exists(dir))dir=Path.GetDirectoryName(dir)??throw new DirectoryNotFoundException("找不到安装目录");
            string root=Path.Combine(Path.GetFullPath(dir),"Weights");
            var token=stop.Token;
            model=Task.Run(()=>Load(root,roles,local,partner,bots,token),token);
        }
        catch(Exception e){model=Task.FromException<Seat?[]>(e);}
    }
    private static Seat?[] Load(string root,string[] roles,int local,int partner,bool bots,CancellationToken token)
    {
        using var content=typeof(Worker).Assembly.GetManifestResourceStream("TowerPair.vocab")!;
        using var input=new StreamReader(content);
        var vocab=VocabSet.FromJson(CanonicalJson.Parse(input.ReadToEnd()));
        if(vocab.Hash!=PolicyData.Vocabulary)throw new InvalidDataException("词表版本不匹配");
        // Feed the full 2-4 seat board. Only model selection uses a pair:
        // each bot with the host, the owner with the next player in the lobby.
        // Share immutable weight tensors but never a policy's history or encoder.
        var seats=new Seat?[roles.Length];
        for(int i=0;i<roles.Length;i++)
        {
            if(i!=local && !bots)continue;
            token.ThrowIfCancellationRequested();
            int teammate=i==local?partner:local;
            string pair=roles[teammate]+"/"+roles[i];
            var spec=PolicyData.Routes[pair];
            var opt=EncoderOptions.FromResetFlags(spec.Flags,0,-1);
            opt.KnownDrawPositions=false;
            var encoder=new ObsEncoder(vocab,new Templates()){Options=opt,CatalogHash=PolicyData.Catalog};
            var same=seats.FirstOrDefault(seat=>seat?.Model.Spec.Sha==spec.Sha);
            seats[i]=new Seat(encoder,new Policy(root,spec,same?.Model));
        }
        return seats;
    }
    internal bool Waiting
    {
        get
        {
            if(offline || stop.IsCancellationRequested)return false;
            if(!model.IsCompleted)return true;
            if(!model.IsCompletedSuccessfully)UseRules(model.Exception?.GetBaseException()??new IOException("无法加载双人模型"));
            else if(Status!="双人模型"){Status="双人模型";Entry.Log("Bundled models ready, CPU");}
            return false;
        }
    }
    internal Task<int> Ask(Decision board)
    {
        if(stop.IsCancellationRequested)return Task.FromResult(-1);
        if(offline)
        {
            try{return Task.FromResult(reserve.Choose(board));}
            catch(Exception e){Entry.Log("Rules unavailable "+e.Message);return Task.FromResult(-1);}
        }
        if(!model.IsCompletedSuccessfully)return Task.FromResult(-1);
        int i=board.ActingSeat;
        if((uint)i>=(uint)model.Result.Length || model.Result[i] is not {} seat)
            throw new InvalidOperationException("该位置未启用 AI");
        seat.Encoder.EncodeDecision(board,1,++sequence,0);
        byte[] blob=seat.Encoder.Payload.ToArray();
        int prev=previous[i];previous[i]=-1;
        var token=stop.Token;
        return Task.Run(async ()=>
        {
            await gate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                int pick=seat.Model.Choose(blob,prev,i==localSeat && prev<0);
                token.ThrowIfCancellationRequested();
                return pick;
            }
            finally{gate.Release();}
        },token);
    }
    internal void Accepted(int row,int seat=1)
    {
        if(offline)reserve.Accepted(row,seat);
        else previous[seat]=row;
    }
    internal void UseRules(Exception e)
    {
        if(offline)return;
        offline=true;Status="模型异常 · 规则托管";
        Entry.Log("Model unavailable, rules active: "+e.GetBaseException());
    }
    public void Dispose(){stop.Cancel();}
}
