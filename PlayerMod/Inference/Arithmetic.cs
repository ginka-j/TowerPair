using System;
using System.Linq;
using System.Runtime.CompilerServices;
namespace TowerPair.Inference;

internal enum Bin { Mul,Div,FloorDivide,Remainder,Rshift,And,Or,Minimum,Maximum,Add,Sub,Rsub,Eq,Ne,Lt,Gt,Ge,Le }
internal enum Una {Neg,Sign,Abs,Log1P,BitwiseNot,Round}
internal static partial class MathOps
{
    private static int[] Broadcast(int[] x,int[] y)
    {
        if(x.Length==0)return y;
        if(y.Length==0||x.AsSpan().SequenceEqual(y))return x;
        int rank=Math.Max(x.Length,y.Length);
        var shape=new int[rank];
        for(int i=1;i<=rank;i++)
        {
            int l=x.Length>=i?x[^i]:1,r=y.Length>=i?y[^i]:1;
            if(l!=1&&r!=1&&l!=r)throw new ArgumentException($"Cannot broadcast {string.Join('x',x)} and {string.Join('x',y)}");
            shape[^i]=l==1?r:l;
        }
        return shape;
    }
    private static int Promote(T a,T b)
    {
        if(a.Float||b.Float)return 6;
        if(a.Kind==11&&b.Kind==11)return 11;
        return Math.Max(a.Kind==11?0:a.Kind,b.Kind==11?0:b.Kind);
    }
    internal static T Binary(Bin kind,T a,T b,double alpha=1,T? dest=null)
    {
        var shape=Broadcast(a.S,b.S);
        var v=dest??new T(kind>=Bin.Eq?11:kind==Bin.Div?6:Promote(a,b),shape);
        a=a.As(shape);b=b.As(shape);
        if(a.Float&&b.Float&&v.Float&&a.Plain&&b.Plain&&v.Plain&&(kind is Bin.Mul or Bin.Add or Bin.Sub)&&alpha==1)
        {
            VMath.Combine(kind,a.F.AsSpan(a.Offset,v.Count),b.F.AsSpan(b.Offset,v.Count),v.F.AsSpan(v.Offset,v.Count));return v;
        }
        for(int i=0;i<v.Count;i++)
        {
            double x=a[i],y=b[i];
            v[i]=kind switch{
                Bin.Mul=>x*y,Bin.Add=>x+alpha*y,Bin.Sub=>x-alpha*y,Bin.Rsub=>y-alpha*x,
                Bin.Div=>x/y,Bin.FloorDivide=>Math.Floor(x/y),Bin.Remainder=>x-Math.Floor(x/y)*y,
                Bin.Rshift=>(long)x>>(int)y,Bin.And=>(long)x&(long)y,Bin.Or=>(long)x|(long)y,
                Bin.Minimum=>Math.Min(x,y),Bin.Maximum=>Math.Max(x,y),
                Bin.Eq=>x==y?1:0,Bin.Ne=>x!=y?1:0,Bin.Lt=>x<y?1:0,Bin.Le=>x<=y?1:0,
                Bin.Gt=>x>y?1:0,Bin.Ge=>x>=y?1:0,_=>throw new ArgumentException()};
        }
        return v;
    }
    internal static T Unary(Una kind,T a)
    {
        var v=new T(kind==Una.Log1P?6:a.Kind,a.S);
        for(int i=0;i<v.Count;i++)
        {
            double x=a[i];
            v[i]=kind switch {Una.Neg=>-x,Una.Abs=>Math.Abs(x),Una.Sign=>Math.Sign(x),Una.Round=>Math.Round(x),
                Una.BitwiseNot=>a.Kind==11?1-x:~(long)x,Una.Log1P=>Math.Log(1+x),_=>throw new ArgumentException()};
        }
        return v;
    }
    internal static T Where(T mask,T yes,T no)
    {
        var s=Broadcast(mask.S,Broadcast(yes.S,no.S));
        var r=new T(Promote(yes,no),s);
        mask=mask.As(s);yes=yes.As(s);no=no.As(s);
        for(int i=0;i<r.Count;i++)r[i]=mask[i]!=0?yes[i]:no[i];
        return r;
    }
    internal static T Clamp(T a,T? lower,T? upper,bool inplace)
    {
        var s=Broadcast(Broadcast(a.S,lower?.S??Array.Empty<int>()),upper?.S??Array.Empty<int>());
        var v=inplace?a:new T(a.Kind,s);a=a.As(s);lower=lower?.As(s);upper=upper?.As(s);
        for(int i=0;i<v.Count;i++)v[i]=Math.Min(upper?[i]??double.PositiveInfinity,Math.Max(lower?[i]??double.NegativeInfinity,a[i]));
        return v;
    }
    internal static T MultiplyInPlace(T a,T b)=>Binary(Bin.Mul,a,b,1,a);
    internal static T AddMul(T a,T b,T c,double factor,T dst)
    {
        a=a.As(dst.S);b=b.As(dst.S);c=c.As(dst.S);
        for(int i=0;i<dst.Count;i++)dst[i]=a[i]+b[i]*c[i]*factor;
        return dst;
    }
    internal static T[] Sort(T a,int d,bool desc)
    {
        d=a.Dim(d);if(d!=a.Rank-1)throw new ArgumentException("sort axis");
        int n=a.S[d];var output=new T(a.Kind,a.S);var index=new T(4,a.S);
        if(n>0)for(int j=0;j<a.Count;j+=n)
        {
            int start=j;
            var indices=Enumerable.Range(0,n).OrderBy(i=>(desc?-1:1)*a[start+i]);
            int k=start;
            foreach(int i in indices){output[k]=a[start+i];index[k++]=i;}
        }
        return new[]{output,index};
    }
    internal static T Cumsum(T a,int d,int? kind)
    {
        var v=new T(kind??(a.Float?6:4),a.S);
        d=a.Dim(d);
        int step=v.Steps[d];
        for(int i=0;i<a.Count;i++)v[i]=a[i]+(i/step%a.S[d]==0?0:v[i-step]);
        return v;
    }
    internal static T Sum(T a,int[] dims,bool keep,int? kind)
    {
        var s=a.S.ToArray();
        foreach(int d in dims)s[a.Dim(d)]=1;
        var v=new T(kind??(a.Float?6:4),s,true);
        var p=v.As(a.S);
        for(int i=0;i<a.Count;i++)p[i]+=a[i];
        if(!keep)foreach(var d in dims.Select(a.Dim).OrderByDescending(i=>i))v=Squeeze(v,d);
        return v;
    }
    internal static T Any(T a,int d,bool keep)=>Cast(Sum(a,new[]{d},keep,4),11);
}
