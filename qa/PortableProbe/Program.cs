using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Text.Json;
using System.Collections.Generic;
using TowerPair.Inference;
internal static class Program
{
    static int Main(string[] args)
    {
        if(args[0] is "inputs" or "infer")return Replay.Run(args[1],args[0]=="infer");
        using var doc=JsonDocument.Parse(File.ReadAllBytes(args[0]));
        var row=doc.RootElement.GetProperty(args[1]);
        var profile=row.GetProperty("profile").GetString()!;
        using var input=File.OpenRead(Path.Combine(Path.GetDirectoryName(args[0])!,row.GetProperty("data").GetString()!));
        T[] weights=T.LoadWeights(input);
        int total=0,mismatch=0;double worst=0;
        foreach(string file in args.Skip(2))
        {
            using var r=new BinaryReader(File.OpenRead(file));
            var b=new Dictionary<string,T>();
            int count=r.ReadInt32();
            for(int i=0;i<count;i++){string k=r.ReadString();b[k]=T.From(r);}
            var expected=T.From(r);
            var watch=Stopwatch.StartNew();
            using var arena=new Scratch();
            T logits=MathOps.Forward(profile,b,weights);
            watch.Stop();
            if(logits.Count!=expected.Count)throw new Exception($"Shape {logits} expected {expected}");
            int gold=0,best=0;
            double delta=0;
            for(int i=0;i<logits.Count;i++)
            {
                if(double.IsNaN(logits[i]))throw new Exception("NaN logit");
                if(logits[i]>logits[best])best=i;
                if(expected[i]>expected[gold])gold=i;
                if(logits[i]!=expected[i])delta=Math.Max(delta,Math.Abs(expected[i]-logits[i]));
            }
            total++;if(best!=gold)mismatch++;worst=Math.Max(worst,delta);
            string Sample(T a)=>string.Join(" ",Enumerable.Range(0,Math.Min(4,a.Count)).Select(j=>a[j].ToString("F4")));
            Console.WriteLine($"{Path.GetFileName(file)} {watch.Elapsed.TotalMilliseconds:F1}ms {best}/{gold} diff {delta:F6} actual {Sample(logits)} expected {Sample(expected)}");
        }
        Console.WriteLine($"checked {total} mismatches {mismatch} worst logit delta {worst:F7}");
        return mismatch;
    }
}
