"""Compose proof-only overlays once in scratch. Preserve the original bytes for checked restoration."""
import argparse
from pathlib import Path
import json
from hashlib import sha256
import subprocess
import tempfile
import sys

HERE = Path(__file__).resolve().parent
DRIVER = 'Client/SpectatorProof.cs'
FILES = [DRIVER,'Valley/Resources/Valley/ValleySurface.shader','Valley/Resources/Valley/RidgeGlass.shader',
         'Walkers/Resources/WalkerSurface.hlsl']
EXTRA = ['Client/RidgeWake.cs','Client/RidgeVessels.cs']
OVERLAYS = ['Client/AtlasAssembly.cs','Client/AtlasDrawWitness.cs','Client/AtlasInspection.cs']

def require(ok, why):
    if not ok:
        raise ValueError(why)

def stamp(p):
    return sha256(p.read_bytes()).hexdigest() if p.is_file() else None

def compose(root, archive, effects, restore=False):
    root,archive=root.resolve(),archive.resolve()
    require(root.name=='Crossing' and root.is_relative_to('/private/tmp') and
            not archive.is_relative_to(root) and archive.is_relative_to('/private/tmp'), 'disposable checkout required')
    live=root/'Assets'
    receipt=archive/'assembly.json'
    if restore:
        manifest=json.loads(receipt.read_text())
        require(manifest['root']==str(root),'project changed')
        effects=manifest['effects']
    inputs=FILES+(EXTRA if effects else [])
    added=OVERLAYS+(['Client/AtlasEffects.cs'] if effects else [])
    for name in inputs+added:
        f=live/name
        require(f.resolve()==f and (archive/name).resolve()==archive/name,'symlink')
    if restore:
        for name in inputs+added:
            require(stamp(live/name)==manifest['after'][name],f'changed overlay {name}')
            if name in inputs:
                require(stamp(archive/name)==manifest['before'][name],f'changed original {name}')
        for name in inputs:
            (live/name).write_bytes((archive/name).read_bytes())
        for name in added:
            for suffix in ('','.meta'):
                f=live/(name+suffix)
                if f.exists():
                    f.rename(archive/f.name)
        require(all(stamp(live/n)==manifest['before'][n] for n in inputs+added),'restore failed')
        print(json.dumps({'restored':str(root)}))
        return
    require(not archive.exists(),'choose new archive')
    require(all((live/n).is_file() for n in inputs),'missing proof fixture')
    for name in added:
        require(not any((live/(name+s)).exists() for s in ('','.meta')),f'occupied {name}')
    before={name:stamp(live/name) for name in inputs+added}
    with tempfile.TemporaryDirectory(dir='/private/tmp') as t:
        scratch=Path(t)/'Crossing'
        folder=scratch/'Assets'
        for name in inputs:
            (folder/name).parent.mkdir(parents=True,exist_ok=True)
            (folder/name).write_bytes((live/name).read_bytes())
        for tool in ([HERE.parent/'effects/stage.py'] if effects else [])+[HERE/'stage.py']:
            subprocess.run([sys.executable,'-B',str(tool),str(scratch)],check=True,stdout=subprocess.PIPE)
        p=folder/DRIVER
        src=p.read_text()
        for anchor,hook in [
            ('            Save("menu");','            AtlasAssembly.Begin(root,field.Lens);\n'),
            ('            foreach(var c in cameras)if(c.enabled&&c.targetTexture!=null)','            AtlasAssembly.Observe();\n')]:
            require(src.count(anchor)==1,'proof interface changed '+anchor)
            src=src.replace(anchor,hook+anchor)
        anchor='                File.WriteAllBytes(root+"/"+label+".jpg",image.EncodeToJPG(95));'
        require(src.count(anchor)==1,'proof readback changed')
        p.write_text(src.replace(anchor,anchor+'\n                AtlasAssembly.Capture(label,Diagnostic,field.Company.Draw);'))
        for name in OVERLAYS[:2]:
            (folder/name).write_bytes((HERE/Path(name).name).read_bytes())
        after={n:stamp(folder/n) for n in inputs+added}
        require(all(after.values()) and all(stamp(live/n)==before[n] for n in before),'stale staging')
        archive.mkdir(parents=True)
        for name in inputs:
            (archive/name).parent.mkdir(parents=True,exist_ok=True)
            (archive/name).write_bytes((live/name).read_bytes())
        receipt.write_text(json.dumps(dict(root=str(root),effects=effects,before=before,after=after),indent=2))
        try:
            for name in inputs+added:
                (live/name).write_bytes((folder/name).read_bytes())
        except OSError:
            for name in inputs:
                (live/name).write_bytes((archive/name).read_bytes())
            for name in added:
                if (live/name).exists():
                    (live/name).rename(archive/Path(name).name)
            raise
    print(json.dumps({'receipt':str(receipt),'effects':effects}))

if __name__=='__main__':
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('action', choices=['stage','restore'])
    p.add_argument('project',type=Path)
    p.add_argument('archive',type=Path)
    p.add_argument('--effects',action='store_true')
    args=p.parse_args()
    compose(args.project,args.archive,args.effects,args.action=='restore')
