using System;
using System.Threading.Tasks;
using SpireHost.Driver;

namespace TowerPair.Observations;

#if !BUNDLED_MODEL
// No subprocess, IPC, remote calls or game input emulation in the player distribution.
internal sealed partial class Worker : IDisposable
{
    private bool disposed;
    private readonly TablePlay rules=new();
    internal string Status{get;private set;}="本地策略";
    internal bool HasPolicy=>!disposed;
    internal bool Waiting=>false;
    internal Worker(string left,string right)
    {
        Entry.Log("Local planner "+left+"/"+right);
    }
    internal Task<int> Ask(Decision d)
    {
        if(disposed)return Task.FromResult(-1);
        int n;
        try{n=rules.Choose(d);}
        catch(Exception e){Entry.Log("Planner error "+e);n=-1;}
        return Task.FromResult(n);
    }
    internal void Accepted(int row,int seat=1)=>rules.Accepted(row,seat);
    internal void UseRules(Exception e)=>Entry.Log("Planner fallback "+e.Message);
    public void Dispose(){disposed=true;}
}
#endif
