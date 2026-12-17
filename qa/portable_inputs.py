"""Build local QA vectors from the Python policy and synthetic offline replay logs."""
from pathlib import Path
import argparse, sys, copy, re, collections, gc
sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'tools/portable'))
from export_model import policy, torch, base, target, brain, tensor
def generate(name,folder):
    if not re.fullmatch(r'[A-Za-z0-9_-]+',name): raise ValueError(name)
    log=(base/'.run/checks'/name/'trace.log').read_text(encoding='utf-8',errors='replace')
    a,b=re.search(r'Seat1=([A-Z_]+) Seat2=([A-Z_]+)',log).groups()
    pair=[b+'/'+a,a+'/'+b]
    policies=[policy(pair[0]),policy(pair[1])]
    counter=collections.Counter()
    folder.mkdir(exist_ok=True,parents=True)
    def record(w,raw):
        w.write(len(raw).to_bytes(4,'little',signed=True))
        w.write(raw)
    for file in sorted((base/'.run/oracle'/name/'decisions').glob('*.obs')):
        fields=file.stem.split('_')
        if len(fields)==3:fields.insert(1,'s1') # first QA harness only recorded teammate
        seq,who,ack,out=fields
        seat=int(who[1]);prev=int(ack)
        m=policies[seat]
        if not seat and prev<0:m.reset()
        raw=file.read_bytes()
        f=brain.parse_frame(raw)
        if m.last is not None:
            if prev>=0:m.cycle.record(m.last,prev)
            else:m.cycle=m.uncommitted
        m.uncommitted=m.cycle.fork()
        m.last=f
        sample=m.tok.encode(f)
        m.cycle.observe(f,sample)
        b=m.tok.collate([sample])
        with torch.inference_mode():
            scores=m.net(b)['logits'].detach()
        if int(scores[0,:f.n_actions].argmax())!=int(out):counter['baselineMismatch']+=1
        counter['history']+=int(bool(sample.history.any()))
        counter['total']+=1
        with (folder/(file.stem+'.case')).open('wb') as w:
            record(w,pair[seat].encode())
            w.write(prev.to_bytes(4,'little',signed=True))
            w.write(seat.to_bytes(4,'little'))
            record(w,raw)
            w.write(len(b).to_bytes(4,'little'))
            for k,t in b.items():
                w.write(bytes([len(k)]));w.write(k.encode());tensor(w,t)
            tensor(w,scores)
    print(name,dict(counter),flush=True)
    assert counter['total']
if __name__=='__main__':
    ar=argparse.ArgumentParser()
    ar.add_argument('labels',nargs='+')
    for name in ar.parse_args().labels:
        generate(name,target/'fixtures'/name)
        gc.collect()
