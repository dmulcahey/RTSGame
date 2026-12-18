"""Mutation controls for example.json. Keep the original raw evidence unchanged."""
import contextlib,io,sys,tempfile
from pathlib import Path
from verify import check

source=Path(sys.argv[1]).resolve()
preset=Path(__file__).with_name('example.json')
raw=(source/'metal.log').read_text()

def verify(folder):
    with contextlib.redirect_stdout(io.StringIO()):
        check(folder,preset)

verify(source)
with tempfile.TemporaryDirectory() as d:
    folder=Path(d)
    for f in [*source.glob('*.jpg'),source/'native.csv']:
        (folder/f.name).symlink_to(f)
    for marker,field,new,reason in [
            ('ATLASPART fx-water-0-1-12 layer=0','remaining','2.707','state drift'),
            ('ATLASPART fx-water-0-0-92 layer=0','count','1','age or occupancy'),
            ('ATLASPART fx-water-0-0-12 layer=1','count','88','age or occupancy'),
            ('ATLASFX fx-basalt-2-1-19','quality','2','detail mismatch'),
            ('ATLASFX fx-basalt-1-1-12','hash','0000','state drift')]:
        line,=[row for row in raw.splitlines() if row.startswith(marker+' ')]
        old,=[token for token in line.split() if token.startswith(field+'=')]
        mutated=raw.replace(line,line.replace(old,field+'='+new))
        if mutated==raw:raise ValueError((marker,'unchanged input'))
        (folder/'metal.log').write_text(mutated)
        try:verify(folder)
        except ValueError as error:
            if reason not in str(error):raise
            print('Rejected',marker,field,reason)
        else:raise ValueError('Accepted '+marker+' '+field)
