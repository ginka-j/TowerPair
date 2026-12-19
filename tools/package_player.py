"""Create a Steam mods-folder archive using only the declared player files."""
from pathlib import Path
import argparse, hashlib, json, re, shutil, zipfile
root=Path(__file__).resolve().parents[1]
src=root/'PlayerMod'

def sha(path):
    with path.open('rb') as f:return hashlib.file_digest(f,'sha256').hexdigest()

def package(full,source=None):
    build=src/('bin/Universal' if full else 'bin/Release/net9.0')
    release=root/'发布'
    release.mkdir(exist_ok=True)
    assert release.resolve().is_relative_to(root)
    manifest=json.loads((build/'TowerPair.json').read_bytes())
    assert manifest['id']=='TowerPair' and manifest['has_dll'] and not manifest['has_pck']
    assert manifest==json.loads((src/('Full.json' if full else 'TowerPair.json')).read_bytes())
    edition='Full' if full else 'Lite'
    name=f"TowerPair-{manifest['version']}-{edition}.zip"
    files={'TowerPair.dll':build/'TowerPair.dll','TowerPair.json':build/'TowerPair.json',
           'README.md':src/('README.Full.md' if full else 'README.md'),
           'LICENSE':root/'LICENSE','SpireNet-LICENSE.txt':root/'TowerPair/Sdk/LICENSE.txt'}
    blob=files['TowerPair.dll'].read_bytes()
    for needle in [b'NamedPipeServerStream',b'System.IO.Pipes',b'System.Diagnostics.Process',
                   b'LeftCheck',b'PlayLeft',b'ProcessStartInfo',b'python.exe',b'kernel32.dll',b'WS2_32.dll',b'HttpClient',
                   b'AssemblyLoadContext',b'LoadFromStream',b'Mono.Cecil',b'TowerPair.Runtime111',b'TowerPair.Runtime115',
                   b'AssemblyBuilder',b'NativeLibrary',b'DynamicMethodDefinition',b'DllImportAttribute',b'LoadFromAssemblyPath',
                   b'System.Reflection.Emit',b'Microsoft.CodeAnalysis',b'TowerPair.Cpu.',b'WebClient',b'ProcessStartInfo',
                   b':\\Users\\',b'ai-video\\',b'/AppData/']:
        if needle in blob or needle.decode('ascii').encode('utf-16-le') in blob:
            raise ValueError(f'Unexpected dependency {needle}')
    for key in [b'TablePlay',b'TowerPair',b'PairSession',b'GameApi',b'FromHome',b'DriveOwner']:
        if key not in blob:raise ValueError(f'Wrong DLL, missing {key}')
    assert (b'PolicyData' in blob and b'LoadWeights' in blob)==full
    if full:
        # Only our own seat may act in a real lobby. Keep game version checks intact.
        assert manifest.get("affects_gameplay") is False
        for forbidden in (b"HandshakeManager", b"HandshakeMessageReceived", b"VerifyVersions", b"ProbePeer", b"DummyRoom", b"LeftCheck"):
            if forbidden in blob:raise ValueError("Test-only or handshake code in player assembly")
        base=(source or root/'.cache/mnet').resolve()
        model=(src/'Inference/Compiled/PolicyData.g.cs').read_text(encoding='utf-8')
        rows=re.findall(r'\["([A-Z_]+/[A-Z_]+)"\]=new\("[0-9a-f]+","([0-9a-f]{22}\.(?:half|fp32)\.tpw)","([0-9a-f]{64})"',model)
        pairs={k for k,_,_ in rows};roles={r for k in pairs for r in k.split('/')}
        weights={f:expected for _,f,expected in rows}
        assert len(roles)==6 and len(rows)==36 and pairs=={u+'/'+v for u in roles for v in roles}
        assert len(weights)==34 and all(weights[f]==h for _,f,h in rows)
        for f,expected in sorted(weights.items()):
            disk=base/f
            assert disk.resolve().parent==base and not disk.is_symlink()
            with disk.open('rb')as data:assert data.read(4)==b'TPW1'
            if sha(disk)!=expected:raise ValueError(f'Hash mismatch: {disk.name}')
            if f.encode('utf-16-le') not in blob or expected.encode('utf-16-le') not in blob:
                raise ValueError('Rebuild the DLL after model export')
            files['Weights/'+f]=disk
    dest=release/name
    stage=dest.with_suffix('.zip.partial')
    if stage.is_symlink() or dest.is_symlink():raise ValueError('Invalid output path')
    with zipfile.ZipFile(stage,'w',compression=zipfile.ZIP_DEFLATED,compresslevel=3)as z:
        for path,source in sorted(files.items()):
            if not path.startswith('Weights/'):assert source.resolve().is_relative_to(root)
            z.write(source,'TowerPair/'+path)
    with zipfile.ZipFile(stage)as z:
        assert len(z.infolist())==len(files)
        assert set(z.namelist())=={'TowerPair/'+name for name in files}
        for path,source in files.items():
            with z.open('TowerPair/'+path)as s:
                if hashlib.file_digest(s,'sha256').hexdigest()!=sha(source):
                    raise ValueError('Archive verification failed '+path)
    assert stage.stat().st_size<2**31
    if dest.exists() and not zipfile.is_zipfile(dest):raise ValueError('Refusing to replace non-archive')
    stage.replace(dest)
    print(dest.name,len(files),'verified files',dest.stat().st_size,sha(dest),flush=True)
if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('--full',action='store_true')
    p.add_argument('--weights',type=Path,help='Weights directory, e.g. from an extracted release')
    args=p.parse_args()
    package(args.full,args.weights)
