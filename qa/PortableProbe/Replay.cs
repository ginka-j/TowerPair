using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using TowerPair.Inference;

internal static class Replay
{
    internal static int Run(string root,bool usePolicy)
    {
        var errors=new Dictionary<string,int>();int total=0,failed=0,drift=0,history=0;
        var durations=new List<double>();
        var profiles=new HashSet<string>();var roles=new HashSet<string>();
        foreach(var dir in Directory.GetDirectories(Path.Combine(root,"fixtures")).Order())
        {
            var files=Directory.GetFiles(dir,"*.case").Order().ToArray();
            if(files.Length==0)continue;
            string label=Path.GetFileName(dir);
            var weightsByPair=new Dictionary<string,T[]>();
            var seats=new[]{new History(),new History()};
            int bad=0,wrong=0;double topDelta=0;
            foreach(string file in files)
            {
                using var arena=new Scratch();
                using var r=new BinaryReader(File.OpenRead(file));
                string key=Encoding.UTF8.GetString(r.ReadBytes(r.ReadInt32()));
                var row=PolicyData.Routes[key];profiles.Add(row.Graph);roles.Add(key);
                int prev=r.ReadInt32(),seat=r.ReadInt32();
                var bytes=r.ReadBytes(r.ReadInt32());
                var frame=new BoardFrame(bytes);
                var b=Tokenizer.Encode(frame,row);
                if(seat==0 && prev<0)seats[0]=new History();
                seats[seat].Observe(frame,row,b,prev);
                int n=r.ReadInt32();
                bool err=false;
                if(n!=b.Count)throw new Exception($"Bad fields {label}: {n} != {b.Count}");
                for(int j=0;j<n;j++)
                {
                    string id=r.ReadString();var expected=T.From(r);var actual=b[id];
                    if(!expected.S.SequenceEqual(actual.S) || expected.Kind!=actual.Kind)
                        throw new Exception($"Input shape {label} {id} {expected} != {actual} kind {expected.Kind} / {actual.Kind}");
                    if(id=="history" && Enumerable.Range(0,expected.Count).Any(i=>expected[i]!=0))history++;
                    if(expected.L.AsSpan(0,expected.Count).SequenceEqual(actual.L.AsSpan(0,actual.Count)))continue;
                    int ix=Enumerable.Range(0,expected.Count).First(i=>expected[i]!=actual[i]);
                    errors[id]=errors.GetValueOrDefault(id)+1;err=true;
                    int type=id switch{"raw"=>(int)b["types"][ix/32],"rel"=>(int)b["types"][ix/3],_=>-1};
                    if(errors[id]<=7)Console.WriteLine($"Input {label}/{Path.GetFileName(file)} {id}[{ix}] entity={type} expected={expected[ix]} got={actual[ix]}");
                }
                total++;
                if(err){bad++;failed++;}
                var gold=T.From(r);
                if(!usePolicy)continue;
                if(!weightsByPair.TryGetValue(key,out T[]? weights))
                {
                    using var src=File.OpenRead(Path.Combine(root,row.File));
                    weightsByPair[key]=weights=T.LoadWeights(src);
                }
                var watch=Stopwatch.StartNew();
                var logits=MathOps.Forward(row.Graph,b,weights);
                watch.Stop();durations.Add(watch.Elapsed.TotalMilliseconds);
                int best=0,reference=0;
                if(!gold.S.SequenceEqual(logits.S))throw new Exception("Logits shape "+logits+" / "+gold);
                for(int i=0;i<frame.Count;i++)
                {
                    if(double.IsNaN(logits[i]))throw new Exception("NaN logit");
                    if(logits[i]>logits[best])best=i;
                    if(gold[i]>gold[reference])reference=i;
                    if(double.IsFinite(gold[i])!=double.IsFinite(logits[i]))throw new Exception($"Mask differed {label}/{Path.GetFileName(file)} {i} {gold[i]} vs {logits[i]}");
                    if(double.IsFinite(gold[i]))topDelta=Math.Max(topDelta,Math.Abs(logits[i]-gold[i]));
                }
                if(reference!=best)
                {
                    wrong++;drift++;
                    Console.WriteLine($"Different {key} {label}/{Path.GetFileName(file)} got={best} expected={reference} gap={gold[reference]-gold[best]:g5} delta={logits[best]-logits[reference]:g5}");
                }
            }
            Console.WriteLine($"{label} {files.Length} inputs_failed={bad} choices_different={wrong} largest_difference={topDelta:g5}");
        }
        durations.Sort();
        if(durations.Count>0)Console.WriteLine($"Median {durations[durations.Count/2]:F1} ms p95 {durations[(int)(durations.Count*0.95)]:F1} ms");
        Console.WriteLine($"Checked {total} across {roles.Count} pairs {profiles.Count} profiles. Bad inputs {failed} history {history} differing choices {drift}. {string.Join(" ",errors)}");
        return total>0 && failed==0 && drift==0?0:1;
    }
}
