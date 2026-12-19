"""Export a reviewable repository without any local game, account, settings or training artifacts."""
from pathlib import Path
import hashlib, json, re, zipfile
root=Path(__file__).resolve().parents[1]
version=json.loads((root/'PlayerMod/Full.json').read_bytes())['version']
out=root/'发布'
out.mkdir(exist_ok=True)
if not out.resolve().is_relative_to(root):raise ValueError('Bad destination')
def build():
    names={}
    for pattern in (
        '.gitignore','LICENSE','TESTING.md','界面预览.html','TowerPair/Entry.cs','TowerPair/Local/*.cs',
        'TowerPair/Observations/Session.cs','TowerPair/Observations/NoProfiling.cs',
        'TowerPair/Sdk/**/*.cs','TowerPair/Sdk/ORIGIN.json','TowerPair/Sdk/LICENSE.txt',
        'TowerPair/Sdk/vocab/vocab.json','PlayerMod/*.cs','PlayerMod/*.csproj',
        'PlayerMod/README*.md','PlayerMod/BUILD.md','PlayerMod/Full.json','PlayerMod/TowerPair.json',
        'PlayerMod/Inference/**/*.cs','tools/build_player.ps1','tools/package_player.py','tools/make_repository.py',
        'tools/CompatRef/CompatRef.csproj','tools/CompatRef/Program.cs','tools/CompatRef/packages.lock.json',
        'tools/portable/*.py','runtime/brain.py','qa/*.cs','qa/LeftCheck.csproj','qa/LeftCheck.json',
        'qa/PortableProbe/*.cs','qa/PortableProbe/PortableProbe.csproj','qa/portable_inputs.py',
        'qa/preview.test.cjs','qa/audit.py'
    ):
        for file in root.glob(pattern):
            if not file.is_file() or file.is_symlink() or not file.resolve().is_relative_to(root):raise ValueError(pattern)
            names[file.relative_to(root).as_posix()]=file
    names['README.md']=root/'PlayerMod/Repository.md' if (root/'PlayerMod/Repository.md').exists() else root/'README.md'
    assert {'LICENSE','TESTING.md','PlayerMod/Full.json','TowerPair/Sdk/LICENSE.txt','PlayerMod/Inference/Compiled/PolicyData.g.cs'}<=names.keys()
    dest=out/f'TowerPair-{version}-Source.zip'
    stage=dest.with_suffix('.zip.partial')
    if dest.is_symlink() or stage.is_symlink():raise ValueError('Bad output')
    with zipfile.ZipFile(stage,'w',compression=zipfile.ZIP_DEFLATED,compresslevel=9)as z:
        for path,p in sorted(names.items()):
            assert not set(Path(path).parts)&{'.local','.cache','.run','bin','obj','private','saves','logs','mods'}
            assert Path(path).suffix not in ('.lnk','.exe','.dll','.pck','.pt','.tpw','.obs','.case','.save','.log')
            data=p.read_bytes()
            if re.search(rb'(?i)[a-z]:[\\/](?:Users|SteamLibrary|ai-games|ai-video)[\\/]|7656119\d{10}|gh[pousr]_[A-Za-z0-9]{30,}',data) or data.startswith(b'MZ'):
                raise ValueError('Local path, binary or user identifier '+path)
            key=zipfile.ZipInfo('TowerPair/'+path,(2026,12,19,0,0,0))
            z.writestr(key,data,compress_type=zipfile.ZIP_DEFLATED,compresslevel=9)
    with zipfile.ZipFile(stage)as z:
        assert z.testzip() is None and len(z.namelist())==len(names)
    stage.replace(dest)
    print(dest.name,len(names),dest.stat().st_size,hashlib.sha256(dest.read_bytes()).hexdigest())
if __name__=='__main__':build()
