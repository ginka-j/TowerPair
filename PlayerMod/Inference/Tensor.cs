using System;
using System.Buffers;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace TowerPair.Inference;

// Small strided tensor views for one policy observation. All indices remain in managed arrays.
internal sealed class T
{
    internal readonly int[] S,Steps;
    internal readonly int Offset,Count,Kind;
    internal readonly bool Plain;
    internal readonly float[] F=Array.Empty<float>();
    internal readonly long[] L=Array.Empty<long>();
    internal bool Float=>Kind==6;
    internal int Rank=>S.Length;
    internal int Dim(int n)=>n<0?n+Rank:n;
    internal static int Product(int[] shape)
    {
        int n=1;
        foreach(int dim in shape)
        {
            if(dim<0 || dim>64*1024*1024)throw new ArgumentException("Invalid tensor dimension "+dim);
            n=checked(n*dim);
        }
        if(n>64*1024*1024)throw new ArgumentException("Tensor too large");
        return n;
    }
    internal static int[] Layout(int[] shape)
    {
        int n=1;var s=new int[shape.Length];
        for(int i=shape.Length-1;i>=0;i--){s[i]=n;n=checked(n*shape[i]);}
        return s;
    }
    internal T(int kind,int[] shape,bool clear=false,bool permanent=false)
    {
        Kind=kind is 5 or 7?6:kind;
        S=shape;Steps=Layout(shape);Count=Product(shape);
        Plain=true;
        var arena=permanent?null:Scratch.Current;
        if(Float)F=arena==null || Count<512?new float[Count]:arena.Floats(Count,clear);
        else L=arena==null || Count<512?new long[Count]:arena.Ints(Count,clear);
    }
    internal T(T source,int offset,int[] shape,int[] steps)
    {
        Kind=source.Kind;F=source.F;L=source.L;
        S=shape;Steps=steps;Offset=offset;Count=Product(shape);
        int n=1;Plain=true;
        for(int i=Rank-1;i>=0;i--)
        {
            if(S[i]>1 && steps[i]!=n)Plain=false;
            n*=S[i];
        }
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal int At(int i)
    {
        if(Plain)return Offset+i;
        if(S.Length==1)return Offset+i*Steps[0];
        if(S.Length==2)
        {
            int r=i/S[1];
            return Offset+r*Steps[0]+(i-r*S[1])*Steps[1];
        }
        return Slow(i);
    }
    private int Slow(int i)
    {
        int offset=Offset;
        for(int a=S.Length-1;a>=0;a--){int q=i/S[a];offset+=(i-q*S[a])*Steps[a];i=q;}
        return offset;
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal double Read(int i)=>Kind==6?(double)F[i]:L[i];
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal void Write(int i,double x)
    {
        if(Kind==6)F[i]=(float)x;
        else if(Kind==11)L[i]=x==0?0:1;
        else L[i]=(long)x;
    }
    internal double Scalar=>Count==1?Read(Offset):throw new ArgumentException("Expected scalar: "+this);
    internal int ScalarInt()=>checked((int)Scalar);
    internal double this[int i]
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get=>Read(At(i));
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        set=>Write(At(i),value);
    }
    internal T As(int[] shape)
    {
        if(S.AsSpan().SequenceEqual(shape))return this;
        var steps=new int[shape.Length];int diff=shape.Length-S.Length;
        if(diff<0)throw new ArgumentException("Broadcast rank");
        for(int i=0;i<S.Length;i++)
        {
            if(S[i]==shape[i+diff])steps[i+diff]=Steps[i];
            else if(S[i]!=1)throw new ArgumentException($"Cannot broadcast {this} -> {string.Join('x',shape)}");
        }
        return new T(this,Offset,shape,steps);
    }
    public static implicit operator T(long x){var t=new T(4,Array.Empty<int>());t.L[0]=x;return t;}
    public static implicit operator T(int x)=>(long)x;
    public static implicit operator T(double x){var t=new T(6,Array.Empty<int>());t.F[0]=(float)x;return t;}
    public static implicit operator T(bool x){var t=new T(11,Array.Empty<int>());t.L[0]=x?1:0;return t;}
    public override string ToString()=>$"K{Kind}["+string.Join(',',S)+"]";
    internal static T From(BinaryReader r)
    {
        int k=r.ReadByte(),rank=r.ReadByte();
        if(rank>8 || k is not (0 or 1 or 2 or 3 or 4 or 5 or 6 or 7 or 11))throw new InvalidDataException("Tensor header");
        var shape=new int[rank];for(int i=0;i<rank;i++)shape[i]=r.ReadInt32();
        var t=new T(k,shape,permanent:true);
        if(k==6)r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(t.F.AsSpan()));
        else if(k==4)r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(t.L.AsSpan()));
        else if(k==5)
        {
            Span<Half> buf=stackalloc Half[1024];
            for(int i=0;i<t.Count;i+=buf.Length)
            {
                var block=buf.Slice(0,Math.Min(buf.Length,t.Count-i));
                r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(block));
                for(int j=0;j<block.Length;j++)t.F[i+j]=(float)block[j];
            }
        }
        else for(int i=0;i<t.Count;i++)t[i]=k switch{
            0 or 11=>r.ReadByte(),1=>r.ReadSByte(),2=>r.ReadInt16(),3=>r.ReadInt32(),7=>r.ReadDouble(),_=>throw new InvalidDataException()};
        return t;
    }
    internal static T[] LoadWeights(Stream input)
    {
        using var r=new BinaryReader(input,System.Text.Encoding.UTF8,true);
        if(r.ReadInt32()!=0x31575054)throw new InvalidDataException("Not TPW1");
        int n=r.ReadInt32();
        if(n<1 || n>2048)throw new InvalidDataException("Weight count");
        var values=new T[n];
        for(int i=0;i<n;i++)values[i]=From(r);
        if(input.Position!=input.Length)throw new InvalidDataException("Weight data length");
        return values;
    }
}

// A whole forward pass is synchronous on a worker. A temporary buffer cannot escape the scope.
internal sealed class Scratch : IDisposable
{
    [ThreadStatic]internal static Scratch? Current;
    private readonly List<float[]> floats=new();
    private readonly List<long[]> longs=new();
    private readonly Scratch? previous;
    internal Scratch(){previous=Current;Current=this;}
    internal float[] Floats(int count,bool clear)
    {
        var a=ArrayPool<float>.Shared.Rent(count);
        floats.Add(a);if(clear)Array.Clear(a,0,count);return a;
    }
    internal long[] Ints(int count,bool clear)
    {
        var a=ArrayPool<long>.Shared.Rent(count);
        longs.Add(a);if(clear)Array.Clear(a,0,count);return a;
    }
    public void Dispose()
    {
        Current=previous;
        foreach(var a in floats)ArrayPool<float>.Shared.Return(a);
        foreach(var a in longs)ArrayPool<long>.Shared.Return(a);
    }
}
