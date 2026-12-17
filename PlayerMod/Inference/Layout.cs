using System;
using System.Linq;
using System.Runtime.CompilerServices;
namespace TowerPair.Inference;

internal static partial class MathOps
{
    internal static T Num(int number)=>number;
    internal static T Cast(T a,int kind)
    {
        if(kind==a.Kind)return a;
        T v=new(kind,a.S);
        for(int i=0;i<v.Count;i++)v[i]=a[i];
        return v;
    }
    internal static T Range(int start,int end,int step,int? kind)
    {
        int n=Math.Max(0,(int)Math.Ceiling((end-start)/(double)step));
        var a=new T(kind??4,new[]{n});for(int i=0;i<n;i++)a[i]=start+step*i;return a;
    }
    internal static T Create(int[] shape,int? kind,int fill=0)
    {
        var a=new T(kind??6,shape,fill==0);
        if(fill!=0)Fill(a,fill);
        return a;
    }
    internal static T Full(int[] shape,T fill,int? kind)=>Fill(new T(kind??fill.Kind,shape),fill);
    internal static T Like(T a,int? kind,int fill)=>Create(a.S,kind??a.Kind,fill);
    internal static T Zeros(T a,int[] shape,int? kind)=>Create(shape,kind??a.Kind);
    internal static T Fill(T a,T fill)
    {
        double val=fill.Scalar;
        if(a.Plain && a.Float)Array.Fill(a.F,(float)val,a.Offset,a.Count);
        else if(a.Plain)Array.Fill(a.L,(long)val,a.Offset,a.Count);
        else for(int i=0;i<a.Count;i++)a[i]=val;
        return a;
    }
    internal static T Copy(T dst,T src)
    {
        src=src.As(dst.S);
        if(dst.Kind==src.Kind && dst.Plain && src.Plain)
        {
            if(dst.Float)Array.Copy(src.F,src.Offset,dst.F,dst.Offset,dst.Count);
            else Array.Copy(src.L,src.Offset,dst.L,dst.Offset,dst.Count);
        }
        else for(int i=0;i<dst.Count;i++)dst[i]=src[i];
        return dst;
    }
    internal static T Dense(T a,bool copy=false)=>a.Plain&&!copy?a:Copy(new T(a.Kind,a.S),a);
    internal static T Reshape(T a,int[] shape)
    {
        if(shape.Contains(-1))
        {
            shape=shape.ToArray();
            int j=Array.IndexOf(shape,-1);shape[j]=1;shape[j]=a.Count/T.Product(shape);
        }
        if(T.Product(shape)!=a.Count)throw new ArgumentException($"Reshape {a} to "+string.Join(',',shape));
        a=Dense(a);
        return new T(a,a.Offset,shape,T.Layout(shape));
    }
    internal static T Expand(T a,int[] shape)
    {
        var sizes=shape.ToArray();
        for(int i=0;i<sizes.Length;i++)if(sizes[i]==-1)sizes[i]=a.S[i+a.Rank-sizes.Length];
        return a.As(sizes);
    }
    internal static T Permute(T a,int[] axes)=>new(a,a.Offset,axes.Select(i=>a.S[a.Dim(i)]).ToArray(),axes.Select(i=>a.Steps[a.Dim(i)]).ToArray());
    internal static T Transpose(T a,int i,int j)
    {
        var axes=Enumerable.Range(0,a.Rank).ToArray();
        i=a.Dim(i);j=a.Dim(j);(axes[i],axes[j])=(axes[j],axes[i]);
        return Permute(a,axes);
    }
    private static int[] Insert(int[] s,int d,int v)
    {
        var n=new int[s.Length+1];Array.Copy(s,n,d);n[d]=v;Array.Copy(s,d,n,d+1,s.Length-d);return n;
    }
    private static int[] Without(int[] s,int d)
    {
        var n=new int[s.Length-1];Array.Copy(s,n,d);Array.Copy(s,d+1,n,d,s.Length-d-1);return n;
    }
    internal static T Unsqueeze(T a,int d)
    {
        if(d<0)d+=a.Rank+1;
        return new T(a,a.Offset,Insert(a.S,d,1),Insert(a.Steps,d,0));
    }
    internal static T Squeeze(T a,int d)=>a.S[a.Dim(d)]==1?Select(a,d,0):a;
    internal static T Select(T a,int d,int j)
    {
        d=a.Dim(d);if(j<0)j+=a.S[d];
        if((uint)j>=(uint)a.S[d])throw new IndexOutOfRangeException($"Select {a} d={d} at {j}");
        return new T(a,a.Offset+j*a.Steps[d],Without(a.S,d),Without(a.Steps,d));
    }
    internal static T Slice(T a,int d,int? begin,int? end,int step=1)
    {
        d=a.Dim(d);
        int n=a.S[d];
        int clamp(int v)=>Math.Clamp(v<0?n+v:v,0,n);
        int x=clamp(begin??0),y=clamp(end??n);
        if(x==0 && y==n && step==1)return a;
        if(step<1)throw new ArgumentException("Slice step");
        int[] sizes=a.S.ToArray();sizes[d]=Math.Max(0,(y-x+step-1)/step);
        var strides=a.Steps;
        if(step!=1){strides=strides.ToArray();strides[d]*=step;}
        return new T(a,a.Offset+x*strides[d],sizes,strides);
    }
    internal static T[] Split(T a,int[] lengths,int d)
    {
        var set=new T[lengths.Length];int start=0;
        for(int i=0;i<set.Length;i++){set[i]=Slice(a,d,start,start+lengths[i]);start+=lengths[i];}
        if(start!=a.S[a.Dim(d)])throw new ArgumentException("Split "+a);
        return set;
    }
    internal static T[] Chunk(T a,int parts,int d)
    {
        int n=a.S[a.Dim(d)],size=(n+parts-1)/parts;
        return Enumerable.Range(0,parts).Select(i=>Slice(a,d,size*i,size*(i+1))).ToArray();
    }
    internal static T[] Unbind(T a,int d)=>Enumerable.Range(0,a.S[a.Dim(d)]).Select(i=>Select(a,d,i)).ToArray();
    internal static T Cat(T[] arrays,int d)
    {
        var first=arrays[0];d=first.Dim(d);
        var sizes=first.S.ToArray();sizes[d]=arrays.Sum(t=>t.S[d]);
        var result=new T(arrays.Any(t=>t.Float)?6:first.Kind,sizes);
        int start=0;
        foreach(var src in arrays)
        {
            Copy(Slice(result,d,start,start+src.S[d]),src);
            start+=src.S[d];
        }
        return result;
    }
    internal static T Stack(T[] arrays,int d)=>Cat(arrays.Select(a=>Unsqueeze(a,d)).ToArray(),d);
    internal static T Repeat(T a,T repeats,int? axis)
    {
        if(axis==null)a=Reshape(a,new[]{a.Count});
        int d=a.Dim(axis??0);
        int n=a.S[d];
        var counts=Enumerable.Range(0,n).Select(i=>(int)repeats[repeats.Count==1?0:i]).ToArray();
        var sizes=a.S.ToArray();sizes[d]=counts.Sum();
        var result=new T(a.Kind,sizes);
        int k=0;
        for(int j=0;j<n;j++)for(int i=0;i<counts[j];i++)Copy(Select(result,d,k++),Select(a,d,j));
        return result;
    }
}
