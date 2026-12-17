using System;
using System.Linq;
using System.Runtime.CompilerServices;
namespace TowerPair.Inference;
internal static partial class MathOps
{
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int Bound(int index,int n)
    {
        if(index<0)index+=n;
        if((uint)index>=(uint)n)throw new IndexOutOfRangeException($"Index {index} not in {n} rows");
        return index;
    }
    internal static T Index(T a,T?[] ids)
    {
        if(ids.Length==1)return Rows(a,ids[0]!);
        if(ids.Length==2 && ids[0]==null)return IndexSelect(a,1,ids[1]!);
        throw new ArgumentException("Unsupported index");
    }
    internal static T Rows(T a,T indices)=>IndexSelect(a,0,indices);
    internal static T IndexSelect(T a,int d,T indices)
    {
        d=a.Dim(d);
        var shape=a.S.Take(d).Concat(indices.S).Concat(a.S.Skip(d+1)).ToArray();
        var dst=new T(a.Kind,shape);
        int p=1,n=a.S[d],w=1;
        for(int i=0;i<d;i++)p*=a.S[i];
        for(int i=d+1;i<a.Rank;i++)w*=a.S[i];
        for(int pass=0;pass<p;pass++)for(int i=0;i<indices.Count;i++)
        {
            int start=(pass*n+Bound((int)indices[i],n))*w;
            int k=(pass*indices.Count+i)*w;
            if(w>=8 && a.Plain)
            {
                if(a.Float)Array.Copy(a.F,a.Offset+start,dst.F,k,w);
                else Array.Copy(a.L,a.Offset+start,dst.L,k,w);
            }
            else for(int x=0;x<w;x++)dst[k+x]=a[start+x];
        }
        return dst;
    }
    internal static T Bag(T weights,T ids,T offsets,int mode,T? exampleWeights,bool tail,int? padding)
    {
        if(mode!=0 || exampleWeights!=null || !weights.Float)throw new ArgumentException("Expected summed embeddings");
        int columns=weights.S[1],n=offsets.Count-(tail?1:0);
        var dst=new T(6,new[]{n,columns},true);
        for(int row=0;row<n;row++)
        {
            int end=row+1<offsets.Count?(int)offsets[row+1]:ids.Count;
            var target=dst.F.AsSpan(row*columns,columns);
            for(int i=(int)offsets[row];i<end;i++)
            {
                int index=Bound((int)ids[i],weights.S[0]);if(index==padding)continue;
                VMath.Combine(Bin.Add,target,weights.F.AsSpan(weights.Offset+index*columns,columns),target);
            }
        }
        return dst;
    }
    private static int Slot(T dst,T ids,int i,int d)
    {
        int pos=dst.Offset;
        for(int j=ids.Rank-1;j>=0;j--)
        {
            int q=i/ids.S[j];
            if(j!=d)pos+=(i-q*ids.S[j])*dst.Steps[j];
            i=q;
        }
        return pos;
    }
    internal static T Gather(T a,int d,T ids)
    {
        d=a.Dim(d);
        var y=new T(a.Kind,ids.S);
        for(int i=0;i<ids.Count;i++)
        {
            int k=Bound((int)ids[i],a.S[d]);
            y[i]=a.Read(Slot(a,ids,i,d)+k*a.Steps[d]);
        }
        return y;
    }
    internal static T Scatter(T a,int d,T index,T data,string kind,bool include,bool inplace)
    {
        d=a.Dim(d);
        var y=inplace?a:Dense(a,true);
        if(!include)throw new ArgumentException("scatter initialization");
        bool scalar=data.Count==1;
        if(!scalar && !data.S.AsSpan().SequenceEqual(index.S))
        {
            if(index.Rank!=data.Rank)throw new ArgumentException("Scatter rank");
            for(int i=0;i<index.Rank;i++)data=Slice(data,i,0,index.S[i]);
        }
        for(int i=0;i<index.Count;i++)
        {
            int pos=Slot(y,index,i,d)+Bound((int)index[i],y.S[d])*y.Steps[d];
            double v=data[scalar?0:i];
            y.Write(pos,kind switch
            {
                "set"=>v,"amin"=>Math.Min(v,y.Read(pos)),"amax"=>Math.Max(v,y.Read(pos)),
                "sum"=>v+y.Read(pos),_=>throw new ArgumentException(kind)
            });
        }
        return y;
    }
    internal static T IndexAdd(T a,int dim,T ids,T source,double alpha=1)=>IndexWrite(a,dim,ids,source,true,alpha);
    internal static T IndexCopy(T a,int dim,T ids,T source)=>IndexWrite(a,dim,ids,source,false,1);
    private static T IndexWrite(T a,int d,T ids,T source,bool add,double alpha)
    {
        if(d!=0 || source.Rank!=a.Rank || ids.Count!=source.S[0])throw new ArgumentException($"Index update {d} {a} {ids} {source}");
        var result=Dense(a,true);
        int width=result.Steps[0];
        for(int i=0;i<ids.Count;i++)
        {
            int src=i*width,dest=Bound((int)ids[i],a.S[0])*width;
            if(add&&alpha==1&&result.Float&&source.Float&&source.Plain&&width>=8)
            {
                var dst=result.F.AsSpan(dest,width);
                VMath.Combine(Bin.Add,dst,source.F.AsSpan(source.Offset+src,width),dst);
            }
            else for(int col=0;col<width;col++)result[dest+col]=(add?result[dest+col]:0)+alpha*source[src+col];
        }
        return result;
    }
}
