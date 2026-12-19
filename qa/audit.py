"""Check controller boundaries in completed local, isolated QA logs. Does not start games."""
from pathlib import Path
import re,sys
base=Path(__file__).resolve().parents[1]/'.run/checks'

def check(label):
    if not re.fullmatch(r'[A-Za-z0-9_-]+',label):raise ValueError('invalid case')
    source=base/label/'trace.log'
    if not source.resolve().is_relative_to(base.resolve()):raise ValueError('unexpected log path')
    text=source.read_text(encoding='utf8',errors='replace')
    if '[LeftCheck] sandbox ' not in text or '[LeftCheck] PASS ' not in text:
        raise RuntimeError(f'{label} did not finish')
    if 'VRAM=0B' not in text:raise RuntimeError(f'{label} expected dummy renderer')
    paired='[LeftCheck] PASS paired ' in text
    large=bool(re.search(r'\[LeftCheck\] PASS [34] players entered room',text))  # pre-0.5 logs
    versions='[LeftCheck] PASS built-in version checks' in text
    live=' bot=False' in text
    bot=not (live or paired or large or versions)
    selection='[LeftCheck] PASS selection seats=' in text
    current='[TowerPair] Mod ready 0.5.' in text and not selection
    models='Bundled models ready, CPU' in text
    seats=2
    model_slots,played,votes=set(),set(),set()
    if current and not versions and 'Seats=' not in text:
        raise RuntimeError(f'{label} no assigned seats')
    if (current or 'Mod ready 0.4.' in text) and not versions and not large and not models:
        raise RuntimeError(f'{label} models not verified')
    pilot=paused=False
    actions=handoffs=pauses=0
    local=None
    for number,line in enumerate(text.splitlines(),1):
        def expect(condition):
            if not condition:raise RuntimeError(f'{label} line {number}: {line[:120]}')
        expect(not re.search(r'^\[ERROR\]|\[LeftCheck\] FAIL|Unhandled exception|ERROR: System\.|State divergence|\[TowerPair\] .*Exception:',line))
        if '[TowerPair] ' not in line:continue
        event=line.split('[TowerPair] ',1)[1]
        if event.startswith('Seats='):
            info=re.fullmatch(r'Seats=([^ ]+) local=([1-4]) bot=(True|False)',event)
            expect(info is not None)
            seats=1+info[1].count('+')
            local=int(info[2])
            expect(2<=seats<=4 and 1<=local<=seats)
            expect((info[3]=='True')==bot and (not bot or local==1))
        elif event.startswith('Seat1='):
            local=re.search(r' local=(\d)',event)
            local=int(local.group(1)) if local else 1
        expect(not re.match(r'Error|Init error|Rules active|Model unavailable|Rules unavailable|Fallback|Owner (handback|task error|error)|Advice unavailable|Encode fault|Room option failed|Crystal failed',event))
        if event.startswith('Owner control '):
            pilot=event.endswith(' AUTO');paused=False
            handoffs+=int(not pilot)
        elif event.startswith('HUD pace '):expect(not pilot and bot)
        elif event.startswith('HUD pause='):
            paused=event.endswith('True')
            pauses+=int(paused)
        elif event.startswith(('Owner AUTO ','Owner rule:')):
            expect(pilot and not paused)
            actions+=1
        elif event.startswith('Advice '):
            expect(local is not None and f' S{local} ' in event)
        elif match:=re.match(r'S(\d+) (.*)',event):
            seat=int(match[1])
            expect(bot and 2<=seat<=seats)
            if match[2] not in ('data sync','ReadyToBeginEnemyTurnAction'):
                expect(not paused)
            if match[2]=='PlayCardAction':played.add(seat)
            if match[2]=='VoteForMapCoordAction':votes.add(seat)
        elif event.startswith('Model '):
            seat=re.search(r' S(\d+)$',event)
            expect(bot and seat and 2<=int(seat[1])<=seats)
            model_slots.add(int(seat[1]))
        elif event.startswith('Companion left shop count='):
            expect(bot and int(event.split('=')[1])==seats-1)
    if current and bot:
        expected=set(range(2,seats+1))
        # Fresh full tests play every slot. Short resumptions can end at a
        # merchant or an event without a single combat decision.
        if '[LeftCheck] confirm ' in text and ('PASS floor=3 ' in text or 'PASS floor=6 ' in text or 'PASS game over' in text):
            if model_slots!=expected or votes!=expected or played!=expected:
                raise RuntimeError(f'{label} expected {expected} models={model_slots} votes={votes} played={played}')
    # The extra acknowledgement only exists on 0.115, and only a companion
    # may send it. Never signal for a guest in an actual multiplayer room.
    shopAck=text.count('[TowerPair] Companion left shop')
    if shopAck and (not bot or 'v0.115.0' not in text):
        raise RuntimeError(f'{label} unexpected shop companion')
    if 'v0.115.0' in text and bot and (current or '[TowerPair] Mod ready 0.4.3' in text):
        rooms=list(dict.fromkeys(re.findall(r'\[TowerPair\] Floor ([0-9]+) (\w+)',text)))
        rooms=[room for _,room in rooms]
        if rooms and shopAck < rooms[:-1].count('MerchantRoom'):
            raise RuntimeError(f'{label} missing merchant exit')
    if 'switch step' in text:
        if not ('switch PASS' in text and handoffs>=2 and pauses>=1):
            raise RuntimeError(f'{label} incomplete takeover test')
    if versions:
        for side in ['Host','Client']:
            for pair in ['installed-host','installed-guest','both-installed','old-vs-stock','old-vs-new','other-rules']:
                verdict='Success' if 'installed' in pair else 'ModMismatch'
                if f'Check {pair} {side} {verdict}' not in text:raise RuntimeError(f'{label} missing {pair} {side}')
    elif large:
        if 'no local AI or votes, requests=0' not in text or any(s in text for s in ['[TowerPair] Seat1=','[TowerPair] HUD created','[TowerPair] Owner ']):
            raise RuntimeError(f'{label} large-room interaction')
    elif paired:
        if not all(s in text for s in ['[LeftCheck] paired lobby', 'executing card 1 ', 'executing card 2 ', '[HandshakeManager] Got handshake']):
            raise RuntimeError(f'{label} did not join and play both sides')
        if 'hud=True' in text:
            if not local or not actions or f'seat={local} hud=True' not in text:raise RuntimeError(f'{label} wrong local seat')
        elif 'hud=False' not in text or '[TowerPair] ' in text:
            raise RuntimeError(f'{label} unexpected installation on unmodded side')
    elif not bot:
        for required in ['QA offer removed after friend joined','local voted, guest abstained','Owner control MANUAL']:
            if required not in text:raise RuntimeError(f'{label} missing {required}')
        if current and f'QA local seat {local}/{seats}' not in text:
            raise RuntimeError(f'{label} wrong local seat')
        if re.search('QA (guest casts one matching map vote|[123] guests cast matching map votes)',text) and 'guest hand/energy/turn unchanged' not in text:
            raise RuntimeError(f'{label} did not check guest turn')
    if not actions and 'enable automatic' in text:raise RuntimeError(f'{label} no owner action')
    mode='selection' if selection else 'paired processes' if paired else 'large group' if large else 'version checks' if versions else f'local {seats}P' if bot else f'{seats}P simulated lobby'
    print(label,mode,'owner actions',actions,'returns',handoffs,'pauses',pauses)
if __name__=='__main__':
    if len(sys.argv)==1:raise SystemExit('Usage: python qa/audit.py CASE [CASE ...]')
    for name in sys.argv[1:]:check(name)
