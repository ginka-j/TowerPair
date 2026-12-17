using System;
using System.IO;
using System.Security.Cryptography;

namespace TowerPair.Inference;

// Fixed, local data files only. Never deserialize executable model formats in the game.
internal sealed class Policy
{
    internal readonly ModelInfo Spec;
    private readonly T[] weights;
    private History history=new();

    internal Policy(string folder,ModelInfo spec,Policy? same=null)
    {
        Spec=spec;
        if(same?.Spec.Sha==spec.Sha){weights=same.weights;return;}
        if(Path.GetFileName(spec.File)!=spec.File)throw new InvalidDataException("Invalid model name");
        string file=Path.Combine(folder,spec.File);
        using var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,65536,FileOptions.SequentialScan);
        if(input.Length is <=8 or >167772160 ||
           !Convert.ToHexString(SHA256.HashData(input)).Equals(spec.Sha,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("权重校验失败，请重新解压完整版。");
        input.Position=0;
        weights=T.LoadWeights(input);
    }
    internal int Choose(byte[] blob,int previous,bool clear)
    {
        using var scratch=new Scratch();
        BoardFrame frame=new(blob);
        if(clear)history=new();
        var data=Tokenizer.Encode(frame,Spec);
        history.Observe(frame,Spec,data,previous);
        T logits=MathOps.Forward(Spec.Graph,data,weights);
        if(logits.Rank!=2 || logits.S[0]!=1 || logits.Count<frame.Count)
            throw new InvalidDataException("Incompatible outputs");
        double highest=double.NegativeInfinity;
        int best=-1;
        for(int i=0;i<frame.Count;i++)
        {
            double x=logits[i];
            if(double.IsFinite(x) && x>highest){best=i;highest=x;}
        }
        return best>=0?best:throw new InvalidOperationException("没有可选的动作");
    }
}
