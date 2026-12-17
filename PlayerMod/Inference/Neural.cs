using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using System.Runtime.CompilerServices;
namespace TowerPair.Inference;

internal static class VMath
{
    internal static void Combine(Bin op,ReadOnlySpan<float> x,ReadOnlySpan<float> y,Span<float> output)
    {
        int i=0,d=Vector<float>.Count;
        for(;i<=output.Length-d;i+=d)
        {
            var a=new Vector<float>(x[i..]);var b=new Vector<float>(y[i..]);
            (op==Bin.Add?a+b:op==Bin.Sub?a-b:a*b).CopyTo(output[i..]);
        }
        for(;i<output.Length;i++)output[i]=op==Bin.Add?x[i]+y[i]:op==Bin.Sub?x[i]-y[i]:x[i]*y[i];
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static float Dot(float[] x,int p,float[] y,int q,int d)
    {
        var v=Vector<float>.Zero;int i=0;
        for(;i<=d-Vector<float>.Count;i+=Vector<float>.Count)
            v+=new Vector<float>(x,p+i)*new Vector<float>(y,q+i);
        float result=Vector.Sum(v);
        for(;i<d;i++)result+=x[p+i]*y[q+i];
        return result;
    }
    internal static void LinearRows(T x,T w,T? bias,T dst,int from,int to)
    {
        int width=w.S[1],channels=w.S[0],rows=width==0?0:x.Count/width;
        int block=Vector<float>.Count;
        // Reuse each vector of a projection over six rows of input.
        for(int col=from;col<to;col++)
        {
            float shift=bias==null?0:bias.F[bias.Offset+col];
            int j=w.Offset+col*width,row=0;
            if(width%block==0)for(;row+5<rows;row+=6)
            {
                int k=x.Offset+row*width;
                var v0=Vector<float>.Zero;var v1=v0;var v2=v0;var v3=v0;var v4=v0;var v5=v0;
                for(int a=0;a<width;a+=block)
                {
                    var b=new Vector<float>(w.F,j+a);
                    int u=k+a;
                    v0+=new Vector<float>(x.F,u)*b;v1+=new Vector<float>(x.F,u+width)*b;
                    v2+=new Vector<float>(x.F,u+2*width)*b;v3+=new Vector<float>(x.F,u+3*width)*b;
                    v4+=new Vector<float>(x.F,u+4*width)*b;v5+=new Vector<float>(x.F,u+5*width)*b;
                }
                int h=row*channels+col;
                dst.F[h]=Vector.Sum(v0)+shift;dst.F[h+channels]=Vector.Sum(v1)+shift;
                dst.F[h+channels*2]=Vector.Sum(v2)+shift;dst.F[h+channels*3]=Vector.Sum(v3)+shift;
                dst.F[h+channels*4]=Vector.Sum(v4)+shift;dst.F[h+channels*5]=Vector.Sum(v5)+shift;
            }
            for(;row<rows;row++)dst.F[row*channels+col]=Dot(x.F,x.Offset+row*width,w.F,j,width)+shift;
        }
    }
}

internal static partial class MathOps
{
    private static readonly ParallelOptions Threads=new(){MaxDegreeOfParallelism=2};
    internal static T Linear(T input,T weight,T? bias)
    {
        var x=Dense(input);var w=Dense(weight);
        if(!x.Float || !w.Float || x.S[^1]!=w.S[1])throw new ArgumentException($"Linear {x} by {w}");
        var shape=x.S.ToArray();shape[^1]=w.S[0];
        var y=new T(6,shape);
        if(y.Count*(long)w.S[1]>2000000 && w.S[0]>24)
            Parallel.For(0,2,Threads,i=>VMath.LinearRows(x,w,bias,y,i*w.S[0]/2,(i+1)*w.S[0]/2));
        else VMath.LinearRows(x,w,bias,y,0,w.S[0]);
        return y;
    }
    internal static T LayerNorm(T input,int[] dims,T? w,T? b,double eps)
    {
        T x=Dense(input),y=new(6,input.S);
        int d=T.Product(dims);
        if(!x.Float||x.S[^1]!=d)throw new ArgumentException("Layer norm "+x);
        for(int start=0;start<x.Count;start+=d)
        {
            double mean=0,ss=0;
            for(int j=0;j<d;j++){double a=x.F[x.Offset+start+j];mean+=a;ss+=a*a;}
            mean/=d;
            double gain=1/Math.Sqrt(Math.Max(0,ss/d-mean*mean)+eps);
            for(int j=0;j<d;j++)y.F[start+j]=(float)(((x.F[x.Offset+start+j]-mean)*gain)*(w?[j]??1)+(b?[j]??0));
        }
        return y;
    }
    internal static T Gelu(T a,string mode)
    {
        var y=new T(6,a.S);var x=Dense(a);
        if(mode!="tanh")throw new ArgumentException(mode);
        for(int i=0;i<x.Count;i++)
        {
            float v=x.F[x.Offset+i];
            y.F[i]=0.5f*v*(1f+MathF.Tanh(.79788456f*(v+.044715f*v*v*v)));
        }
        return y;
    }
    internal static T Attention(T q,T k,T v,T? mask,double? scale)
    {
        if(q.Rank!=4 || q.S[0]!=1 || q.Steps[^1]!=1 || k.Steps[^1]!=1 || v.Steps[^1]!=1)
            throw new ArgumentException("Attention input "+q);
        int n=q.S[2],m=k.S[2],d=q.S[3],heads=q.S[1];
        float factor=(float)(scale??(1/Math.Sqrt(d)));
        var result=new T(6,q.S,true);
        var flags=mask?.As(new[]{1,heads,n,m});
        var logits=new float[m];
        for(int h=0;h<heads;h++)for(int i=0;i<n;i++)
        {
            int ix=q.Offset+h*q.Steps[1]+i*q.Steps[2];
            int origin=(h*n+i)*d;
            float max=float.NegativeInfinity;
            for(int j=0;j<m;j++)
            {
                int other=k.Offset+h*k.Steps[1]+j*k.Steps[2];
                float score=VMath.Dot(q.F,ix,k.F,other,d)*factor;
                if(flags!=null)
                {
                    double flag=flags[(h*n+i)*m+j];
                    if(flags.Kind==11){if(flag==0)score=float.NegativeInfinity;}
                    else score+=(float)flag;
                }
                logits[j]=score;max=Math.Max(max,score);
            }
            if(!float.IsFinite(max))continue;
            float total=0;
            for(int j=0;j<m;j++){logits[j]=MathF.Exp(logits[j]-max);total+=logits[j];}
            for(int j=0;j<m;j++)
            {
                float p=logits[j]/total;
                int pos=v.Offset+h*v.Steps[1]+j*v.Steps[2];
                for(int z=0;z<d;z++)result.F[origin+z]+=p*v.F[pos+z];
            }
        }
        return result;
    }
}
