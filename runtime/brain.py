"""Local CPU reference for training and game QA. A decision is an index, never a command.
This process opens a same-user Windows named pipe. No socket, no game memory reads.
"""
import uuid,typing,types,copy,argparse,dataclasses,hashlib,json,os,pathlib,sys,time,struct,traceback
from pathlib import Path
os.environ.update(CUDA_VISIBLE_DEVICES="",OMP_NUM_THREADS="2",MKL_NUM_THREADS="2",OPENBLAS_NUM_THREADS="1",PYTHONNOUSERSITE="1")
HERE=Path(__file__).resolve().parent
VER=0x54503202
PACK=HERE.parent/'.local/Policy'
FROZEN=(PACK/'personal.json').is_file()
def get(path):return json.loads(path.read_bytes())
def digest(p):
    with p.open('rb') as f:return hashlib.file_digest(f,'sha256').hexdigest()

def boot(src):
    global torch,CycleBan,parse_frame,load_rule
    sys.path.insert(0,str(src/'py'))
    os.environ['SPIREHOST_LOCALIZATION']=str(src/'host/game/fair-localization-eng.json')
    import torch
    torch.set_num_threads(2)
    torch.set_num_interop_threads(1)
    from spire.cycle import CycleBan
    from spire.proto import parse_frame
    from spire.removal import load_rule

# Inference-only adapter to SpireNet (YuuLuo, MIT, see TowerPair/Sdk/LICENSE.txt).
# No import of the training CLI or evaluation harness is needed to play.
def materialize(typ,value):
    if value is None:return None
    if dataclasses.is_dataclass(typ) and isinstance(value,dict):
        hints=typing.get_type_hints(typ)
        return typ(**{k:materialize(hints[k],v) for k,v in value.items()})
    origin=typing.get_origin(typ)
    args=typing.get_args(typ)
    if origin in (typing.Union,types.UnionType):
        shapes=[t for t in args if t is not type(None)]
        if len(shapes)==1:return materialize(shapes[0],value)
    if origin is tuple:
        if args and args[-1] is Ellipsis:
            return tuple(materialize(args[0],v) for v in value)
        return tuple(materialize(t,v) for t,v in zip(args,value))
    return float(value) if typ is float else value

def load_local(path,src):
    from spire.model import ModelConfig,SpireNet
    from spire.vocab import Vocab,Catalog
    from spire.tokenize import Tokenizer,TokenizerConfig
    from spire.tactical_mech import require_localization_tables
    saved=torch.load(path,map_location='cpu',weights_only=True,mmap=True)
    desc=saved['extra']
    vocab=Vocab.load(str(src/'host/vocab/vocab.json'))
    catalog=Catalog.load(str(src/'host/vocab/catalog.json'),vocab)
    if (vocab.hash,catalog.hash)!=(desc['vocab_hash'],desc['catalog_hash']):
        raise ValueError('Policy vocabulary mismatch')
    config=materialize(ModelConfig,desc['model_config'])
    tokens=Tokenizer(vocab,materialize(TokenizerConfig,desc['tokenizer']))
    if config.tactical_mech or config.class_deck_mech:require_localization_tables()
    model=SpireNet(tokens.layout,config,catalog)
    model.load_state_dict(saved['ema'],strict=True)
    return model.eval(),tokens,int(saved['counters']['version']),desc

class Policy:
    def __init__(self,spec,base,src):
        path=(base/spec['data']).resolve()
        if not path.is_relative_to(base.resolve()) or digest(path)!=spec['sha256']:
            raise ValueError('Local weight hash mismatch')
        self.net,self.tok,self.version,e=load_local(path,src)
        ratings=str(src/'py/configs/removal-ratings.json')
        self.tok.config=c=dataclasses.replace(self.tok.config,commit_select=True,removal_rule=True,
                                               removal_ratings=ratings,rules_mode='free')
        self.net.rules_mode='free'
        self.flags=int(e['actor_reset_flags']) & ~1024
        self.vocab,self.catalog=int(e['vocab_hash']),int(e['catalog_hash'])
        self.rules=load_rule(self.tok.vocab, ratings)
        self.reset()
    def reset(self):
        c=self.tok.config
        self.cycle=CycleBan(self.tok.vocab,commit_select=True,removal=self.rules,mode='free',
                            mask_dominated_potion_discard=c.mask_dominated_potion_discard,
                            mask_reward_relic_before_card=c.mask_reward_relic_before_card)
        self.last=None
        self.uncommitted=None
    def score(self,blob,prev):
        f=parse_frame(blob)
        if f.vocab_hash!=self.vocab or f.catalog_hash!=self.catalog or f.n_actions<1:
            raise ValueError('Wrong vocabulary or action count')
        if self.last is not None:
            if 0<=prev<self.last.n_actions:self.cycle.record(self.last,prev)
            elif prev == -1:self.cycle=self.uncommitted
            else:raise ValueError("Invalid acknowledged action")
        self.uncommitted=self.cycle.fork()
        self.last=f
        sample=self.tok.encode(f)
        self.cycle.observe(f,sample)
        b=self.tok.collate([sample])
        with torch.inference_mode():
            logits=self.net(b)['logits'][0,:f.n_actions].float()
            legal=logits.isfinite()
            if not legal.any():raise ValueError("No legal model choice")
            return int(logits.masked_fill(~legal,float('-inf')).argmax())

def take(stream,count):
    payload=bytearray()
    while len(payload)<count:
        part=stream.read(count-len(payload))
        if not part:raise EOFError
        payload.extend(part)
    return bytes(payload)

def serve(options):
    personal=get(options.config)
    src=Path(personal['training_src'])
    models=Path(personal['checkpoints'])
    routes=get(options.routes)
    boot(src)
    key=active=coach=None
    if options.preload:
        key=options.preload
        active=Policy(routes[key],models,src)
        print('Preloaded',key,active.flags,flush=True)
    name=r'\\.\pipe\TowerPair.Cpu.01'
    token=os.environ.get("TOWERPAIR_SESSION","")
    if token:name+="."+uuid.UUID(hex=token).hex
    until=time.monotonic()+options.idle
    print("Ready for local co-op",flush=True)
    while time.monotonic()<until:
        try:pipe=open(name,'r+b',buffering=0)
        except OSError:time.sleep(.32);continue
        try:
            with pipe:
                head,n=struct.unpack('<ii',take(pipe,8))
                if head!=VER or n<1 or n>48:raise ValueError('Pipe protocol')
                pair=take(pipe,n).decode('ascii')
                if pair not in routes:raise ValueError('Unknown pair')
                if key!=pair or active is None:
                    active=coach=None
                    active=Policy(routes[pair],models,src)
                    key=pair
                active.reset()
                mirror='/'.join(reversed(pair.split('/')))
                if coach is None:
                    # Identical characters share immutable weights, never an action history.
                    coach=copy.copy(active) if routes[pair]['sha256']==routes[mirror]['sha256'] else Policy(routes[mirror],models,src)
                if (active.vocab, active.catalog)!=(coach.vocab,coach.catalog):
                    raise ValueError("Coach vocabulary mismatch")
                coach.reset()
                print('Loaded',pair,'step',active.version,'flags',active.flags,flush=True)
                pipe.write(struct.pack('<iiiii',VER,active.vocab,active.catalog,active.flags,coach.flags))
                while True:
                    seq,seat,prev,sz=struct.unpack('<iiii',take(pipe,16))
                    if seat not in (0,1):raise ValueError('Seat')
                    if seq<1 or not 632<=sz<=12_000_000:raise ValueError('Invalid decision')
                    data=take(pipe,sz)
                    t=time.perf_counter()
                    if seat==0:
                        # Suggestions don't imply the player accepted them.
                        if prev<0:coach.reset()
                        result=coach.score(data,prev)
                    else:
                        result=active.score(data,prev)
                    ms=(time.perf_counter()-t)*1000
                    if options.trace:
                        options.trace.mkdir(parents=True,exist_ok=True)
                        (options.trace/f"{seq:05}_s{seat}_{prev}_{result}.obs").write_bytes(data)
                    print(seq,"partner" if seat else "tip",result,round(ms,2),flush=True)
                    pipe.write(struct.pack('<ii',seq,result))
        except (EOFError,ConnectionError,BrokenPipeError):pass
        except OSError as e:
            if e.errno!=22 and getattr(e,'winerror',None) not in (109,232):traceback.print_exc(limit=4)
        except Exception:traceback.print_exc(limit=6)
        if options.once:break
        until=time.monotonic()+options.idle
if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('--config',type=Path,default=PACK/'personal.json' if FROZEN else HERE.parent/'.cache/personal.json')
    p.add_argument('--routes',type=Path,default=PACK/'pairs.json' if FROZEN else HERE/'pairs.json')
    p.add_argument('--preload')
    p.add_argument('--trace',type=Path)
    p.add_argument('--idle',type=int,default=600)
    p.add_argument('--once',action='store_true')
    serve(p.parse_args())
