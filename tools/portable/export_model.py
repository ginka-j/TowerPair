"""Build ordinary, inspectable C# forward methods and separate plain tensor data offline.
Only used by the developer. No JIT, scripts, serialized Python models or operators in the shipped data.
Derived from the MIT SpireNet inference model by YuuLuo (see SpireNet-LICENSE.txt).
"""
import argparse, collections, gc, hashlib, json, math, os, re, struct, sys, warnings
from pathlib import Path
base=Path(__file__).resolve().parents[2]
sys.path.insert(0,str(base/'runtime'))
os.environ['CUDA_VISIBLE_DEVICES']=''
import torch
import torch.nn as nn
import brain
res=base/'.local/Policy'
target=base/'.cache/mnet'
target.mkdir(exist_ok=True)
out=base/'PlayerMod/Inference/Compiled'
out.mkdir(parents=True,exist_ok=True)
routes=brain.get(res/'pairs.json')
brain.boot(res/'sdk')
def policy(pair):
    return brain.Policy(routes[pair],res/'models',res/'sdk')
original=torch.Tensor.scatter_
def put(self,dim,index,src,*a,**kw):
 if isinstance(src,bool): src=int(src)
 return original(self,dim,index,src,*a,**kw)
torch.Tensor.scatter_=put
def fix_bool(fn):
 def wrapped(self,other):
  if isinstance(other,bool):other=torch.as_tensor(other,dtype=torch.bool)
  return fn(self,other)
 return wrapped
for name in ['__and__','__or__','__xor__','__iand__','__ior__','__rand__','__ror__']:
 setattr(torch.Tensor,name,fix_bool(getattr(torch.Tensor,name)))
warnings.filterwarnings("ignore")
class Probe(nn.Module):
 def __init__(self,m):super().__init__();self.m=m
 def forward(self,b):return self.m(b)['logits']
def tracemod(p,b):
 net=Probe(p.net).eval()
 with torch.inference_mode():
  trace=torch.jit.trace(net,(b,),check_trace=False).eval()
  trace=torch.jit.freeze(trace,optimize_numerics=False)
 return trace

def trace_input():
    # Representative dimensions deliberately different from any normal bucket. Batch is always one.
    nt,na,nc,nv=137,59,229,83
    n=nt+na+nc+nv
    return dict(types=torch.zeros(n,dtype=torch.long),raw=torch.zeros(n,32,dtype=torch.int16),
                rel=torch.zeros(n,3,dtype=torch.long),dest=torch.arange(n,dtype=torch.long),
                edges=torch.zeros(103,3,dtype=torch.long),tok_mask=torch.ones(1,nt,dtype=torch.bool),
                act_mask=torch.ones(1,na,dtype=torch.bool),kid_mask=torch.zeros(nc,dtype=torch.bool),
                var_mask=torch.zeros(nv,dtype=torch.bool),cond=torch.zeros(1,6,dtype=torch.long),
                history=torch.zeros(1,197,dtype=torch.int16))

def sha(f):
    with f.open('rb')as z:return hashlib.file_digest(z,'sha256').hexdigest()

def tensor(f,value,half=False):
    v=value.detach().cpu().contiguous()
    if half and v.dtype==torch.float and v.numel()>=50000 and float(v.abs().max())<64000: v=v.half()
    k={torch.bool:11,torch.uint8:0,torch.int8:1,torch.int16:2,torch.int32:3,torch.int64:4,
       torch.float16:5,torch.float32:6,torch.float64:7}[v.dtype]
    f.write(struct.pack('<BB'+'i'*v.ndim,k,v.ndim,*v.shape))
    f.write(v.numpy().tobytes())

def literal(v):
    if v is None:return 'null'
    if isinstance(v,bool):return 'true' if v else 'false'
    if isinstance(v,str):return json.dumps(v)
    if isinstance(v,torch.device):return 'null'
    if isinstance(v,float):
        if not math.isfinite(v):return 'double.NegativeInfinity' if v<0 else 'double.PositiveInfinity'
        return str(v)+'d'
    if isinstance(v,int):
        if v==2**63-1:return 'int.MaxValue'
        return str(v)+('L' if abs(v)>=2**31 else '')
    if isinstance(v,(tuple,list)):
        # Tensor assignment internally emits the two static broadcast shapes of the route DP.
        if list(v) in [[137,1],[137,6]]:return 'new int[]{b["tok_mask"].S[1],'+str(v[1])+'}'
        return 'new int[]{'+','.join(literal(x)for x in v)+'}'
    raise ValueError((type(v),repr(v)[:61]))

def expression(k,a):
    def op(name,*args):
        return name+'('+','.join(args or a)+')'
    if k=='__getitem__':return 'b['+a[1]+']'
    if k=='size':return a[0]+'.S['+a[1]+']'
    if k=='numel':return a[0]+'.Count'
    if k=='Int' or k=='ScalarImplicit':return a[0]+'.ScalarInt()'
    if k=='NumToTensor':return 'Num('+a[0]+')'
    if k=='to':return op('Cast',*a[:2])
    if k=='arange':
        vals=a[:-4]
        if len(vals)==1:vals=['0']+vals
        if len(vals)==2:vals+=['1']
        return op('Range',*vals,a[-4])
    if k in ('zeros','ones','empty'):return op('Create',*a[:2],'1' if k=='ones' else '0')
    if k in ('zeros_like','ones_like'):return op('Like',*a[:2],'1' if k=='ones_like' else '0')
    if k=='new_zeros':return op('Zeros',*a[:3])
    if k=='full':return op('Full',*a[:3])
    if k in ('contiguous','clone'):return op('Dense',a[0],'true' if k=='clone' else 'false')
    if k=='detach':return a[0]
    if k in ('view','reshape'):return op('Reshape',*a[:2])
    if k=='expand':return op('Expand',*a[:2])
    if k in ('mul','div','floor_divide','remainder','__rshift__','__and__','__or__','minimum','maximum','eq','ne','lt','gt','ge','le','add','sub','rsub'):
        return op('Binary','Bin.'+k.strip('_').title().replace('_',''),*a)
    if k in ('neg','sign','abs','log1p','bitwise_not','round'):
        return op('Unary','Una.'+k.title().replace('_',''),a[0])
    if k in ('clamp','clamp_'):return op('Clamp',*a,'true' if k.endswith('_') else 'false')
    if k in ('clamp_min','clamp_max'):return op('Clamp',a[0],a[1] if k=='clamp_min' else 'null',a[1] if k=='clamp_max' else 'null','false')
    if k=='masked_fill':return op('Where',a[1],a[2],a[0])
    if k=='slice':return op('Slice',*a)
    if k=='embedding':return op('Rows',*a[:2])
    if k=='embedding_bag':return op('Bag',*a[:3],a[4],a[6],a[7],a[8])
    if k=='copy_':return op('Copy',*a[:2])
    if k=='zero_':return op('Fill',a[0],'0')
    if k=='fill_':return op('Fill',*a)
    if k=='linear':return op('Linear',*a)
    if k=='layer_norm':return op('LayerNorm',*a[:5])
    if k=='scaled_dot_product_attention':
        assert a[4] in ('0.0d','0') and a[5]=='false' and a[7]=='false',a
        return op('Attention',*a[:4],a[6])
    if k in ('scatter_reduce','scatter_reduce_'):
        return op('Scatter',*a,'true' if k.endswith('_') else 'false')
    if k=='scatter_':return op('Scatter',*a,'"set"','true','true')
    if k=='gather':return op('Gather',*a[:3])
    if k=='addcmul':return op('AddMul',*a)
    if k=='mul_':return op('MultiplyInPlace',*a)
    if k=='repeat_interleave':return op('Repeat',*a[:3])
    if k=='split_with_sizes':return op('Split',*a)
    if k in ('index_select','index','cat','stack','select','where','unsqueeze','squeeze','permute','transpose','sum','any','index_add','index_copy','gelu','sort','unbind','chunk','cumsum'):
        return op(k.title().replace('_',''),*a)
    raise KeyError((k,a))

def build(m):
    g=m.graph
    env={};attrs={next(g.inputs()):m};weights=[];program=[];slots=0;lists=0;indices=0
    for node in g.nodes():
        k=node.kind().split('::')[-1]
        ins=list(node.inputs());outs=list(node.outputs());y=outs[0]
        if k in ('Constant','GetAttr'):
            if k=='Constant':v=y.toIValue()
            else:
                v=getattr(attrs[ins[0]],node.s('name'))
                if not isinstance(v,torch.Tensor):attrs[y]=v;continue
            if isinstance(v,torch.Tensor):
                env[y]='w[%d]'%len(weights);weights.append(v)
            else:env[y]=literal(v)
            continue
        a=[env.get(x,'b')for x in ins]
        if k=='ListConstruct':
            typ='int' if str(y.type())=='List[int]' else 'T'
            env[y]='new '+typ+'[]{'+','.join(a)+'}'
            continue
        if k=='ListUnpack':
            for i,v in enumerate(outs):env[v]=a[0]+'['+str(i)+']'
            continue
        if k=='embedding_bag':
            assert not any(list(z.uses()) for z in outs[1:])
        expr=expression(k,a)
        if k=='sort':
            for i,v in enumerate(outs):env[v]='arr[%d][%d]'%(lists,i)
            lhs='arr[%d]'%lists;lists+=1
        elif str(y.type())=='List[Tensor]':
            lhs=env[y]='arr[%d]'%lists;lists+=1
        elif str(y.type()) in ('int','number','Scalar'):
            lhs=env[y]='idx[%d]'%indices;indices+=1
        else:
            assert str(y.type())=='Tensor',(k,str(y.type()))
            lhs=env[y]='t[%d]'%slots;slots+=1
        program.append(lhs+' = '+expr+';')
    ret=env[next(g.outputs())]
    return program,weights,slots,lists,indices,ret

def code(program,weights,slots,lists,indices,ret):
    gs='\n'.join(program);signature=hashlib.sha256(gs.encode()).hexdigest()[:12]
    lines=['// Generated offline from the MIT SpireNet policy by tools/portable/export_model.py.',
           '// Static numeric forward pass. Only float and integer arrays are loaded from the model file.',
           'using System.Collections.Generic;',
           'namespace TowerPair.Inference;',
           'internal static partial class MathOps','{',
           '    internal static T Network_'+signature+'(Dictionary<string,T> b,T[] w)',
           '    {', '        var t=new T['+str(slots)+']; var arr=new T['+str(lists)+'][]; var idx=new int['+str(indices)+'];']
    phases=[]
    for i in range(0,len(program),84):
        method='Part_'+signature+'_'+str(i//84)
        lines.append('        '+method+'(b,w,t,arr,idx);')
        phases+=['    private static void '+method+'(Dictionary<string,T> b,T[] w,T[] t,T[][] arr,int[] idx)','    {']
        phases+=['        '+s for s in program[i:i+84]]
        phases+=['    }']
    lines+=['        return '+ret+';','    }']+phases+['}']
    return signature,'\n'.join(lines)+'\n'

def export(pair,half):
    p=policy(pair)
    probe=tracemod(p,trace_input())
    result=build(probe)
    signature,text=code(*result)
    path=out/f'Network_{signature}.g.cs'
    if not path.exists() or path.read_text(encoding='utf8')!=text:path.write_text(text,encoding='utf8',newline='\n')
    filename=routes[pair]['data'].split('.')[0]+('.half' if half else '.fp32')+'.tpw'
    path=target/filename
    with path.open('wb')as stream:
        stream.write(b'TPW1');stream.write(struct.pack('<i',len(result[1])))
        for t in result[1]:tensor(stream,t,half)
    print(pair,signature,len(result[0]),len(result[1]),path.stat().st_size,flush=True)
    return dict(profile=signature,data=filename,sha=sha(path),flags=p.flags,
          tokenizer={k:getattr(p.tok.config,k)for k in ['structured_obs','public_inputs_v2','mask_reward_relic_before_card','mask_dominated_potion_discard']})

def main():
    ap=argparse.ArgumentParser()
    ap.add_argument('--fp32',action='store_true')
    ap.add_argument('pairs',nargs='*')
    args=ap.parse_args()
    cache={};mapping={}
    for pair in args.pairs or routes:
        key=routes[pair]['sha256']
        if key not in cache:
            cache[key]=export(pair,not args.fp32);gc.collect()
        mapping[pair]=cache[key]
    (target/('profiles-fp32.json' if args.fp32 else 'profiles.json')).write_text(json.dumps(mapping,indent=2))
    profiles=sorted(set(row['profile']for row in mapping.values()))
    (out/'NetworkRegistry.g.cs').write_text(
        'using System;\nusing System.Collections.Generic;\nnamespace TowerPair.Inference;\ninternal static partial class MathOps\n{\n'
        '    internal static T Forward(string network,Dictionary<string,T> b,T[] w)=>network switch\n    {\n'+
        ''.join('        "'+key+'"=>Network_'+key+'(b,w),\n'for key in profiles)+
        '        _=>throw new ArgumentOutOfRangeException(nameof(network))\n    };\n}\n',encoding='utf8',newline='\n')
if __name__=='__main__':main()
