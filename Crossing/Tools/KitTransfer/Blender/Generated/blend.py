"""Create isolated Blender game masters from a capture or export existing masters for clean readback."""
import argparse
import json
from pathlib import Path
import sys

HERE=Path(__file__).resolve().parent
TOOLS=HERE.parents[2]
sys.path[:0]=map(str,(HERE.parent,TOOLS/'KitTransfer',TOOLS,TOOLS.parents[1]/'benchmark'))
import background
import isolation
import kit_editor
from contract import BOOKS,read_group,need
from workspace import SEAL, input_path, sha, source_rights


def inputs(mode, source, books):
    if mode=='author':
        seal=json.loads((source/'receipt.json').read_bytes())['outputs']
        items=[p for p in (source/'meshes').iterdir()]
        need(len(items)==len(seal) and all(p.is_file() and not p.is_symlink() and
             sha(p)==seal.get(p.name) for p in items),'Incomplete or changed capture')
        for book in books:
            for group in BOOKS[book]:
                read_group(source/'meshes',group)
        return {'receipt.json':sha(source/'receipt.json')}
    return {book:sha(input_path(source,book+'.blend')) for book in books}


def source_stamp(source,selected):
    # Single-book inspections and capture recovery cannot supply a transfer.
    if selected.keys()!=BOOKS.keys():
        return None
    relative=HERE.relative_to(background.ROOT)
    need(source.parts[-len(relative.parts):]==relative.parts,'Expected a sealed generated source')
    base=source.parents[len(relative.parts)-1]
    seal=source_rights.registered_source(base)
    need(selected=={book:seal['files'].get(str(relative/(book+'.blend'))) for book in BOOKS},
         'Changed generated source master')
    return sha(input_path(base,SEAL))


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('mode',choices=['author','export'])
    parser.add_argument('source',type=Path,help='stage output for author or a Blender source folder for export')
    parser.add_argument('--out',required=True,type=Path)
    parser.add_argument('--book',choices=list(BOOKS),action='append')
    parser.add_argument('--edit',action='append',default=[])
    parser.add_argument('--wait',type=int,default=1200)
    args=parser.parse_args()
    src=args.source.resolve(strict=True)
    dest=args.out
    background.private_path(dest,src)
    books=args.book or list(BOOKS)
    need(len(set(books))==len(books),'Duplicate book')
    need(not args.edit or args.mode=='export' and len(set(args.edit))==len(args.edit),'Invalid edit list')
    need(dest.is_relative_to('/private/tmp') and dest.parent.is_dir() and not dest.exists(),'Use new private scratch')
    isolation.preflight('blender')
    before=inputs(args.mode,src,books)
    stamp=source_stamp(src,before)

    def unchanged():
        return before==inputs(args.mode,src,books) and stamp==source_stamp(src,before)

    paths=(HERE/'geometry.py',HERE/'contract.py',HERE/'blend.py',HERE.parent/'portable.py')
    scripts={p.name:sha(p) for p in paths}
    background.private_path(dest,src)
    dest.mkdir(mode=0o700)
    payload=dest/('books' if args.mode=='author' else 'meshes')
    payload.mkdir()
    options=[args.mode,src,payload,','.join(books),','.join(args.edit) or '-']
    with background.command(HERE/'geometry.py',*options) as command, (dest/'blender.log').open('xb') as out:
        with kit_editor.phase('blender',dest,args.wait):
            need(unchanged(),'Inputs changed in queue')
            isolation.command(background.scheduled(command),cwd=dest,stdout=out,stderr=-2,check=True,timeout=720)
    need(unchanged() and scripts=={p.name:sha(p) for p in paths},'Inputs changed')
    result=json.loads((dest/'result.json').read_bytes())
    need(list(result['books'])==books,'Book inventory')
    receipt=dict(inputs=before,sourceSeal=stamp,scripts=scripts,mode=args.mode,edits=args.edit,result=result,
                 outputs={p.name:sha(p) for p in payload.iterdir()})
    (dest/'receipt.json').write_text(json.dumps(receipt,indent=1,sort_keys=True))
    print(args.mode,len(books),'books',dest/'receipt.json')


if __name__=='__main__':
    main()
