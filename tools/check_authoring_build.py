"""Rebuild in a temporary directory and require exact published byte equality."""
import argparse
from pathlib import Path
import tempfile
from lily_cdn import compile_cdn

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--root',type=Path,default=Path(__file__).resolve().parents[1])
    a=p.parse_args();root=a.root.resolve()
    with tempfile.TemporaryDirectory() as d:
        out=Path(d)/'cdn';report=compile_cdn(root,out);mismatches=[];count=0
        for f in out.rglob('*'):
            if f.is_file():
                count+=1;rel=f.relative_to(out);existing=root/rel
                if not existing.is_file() or existing.read_bytes()!=f.read_bytes():mismatches.append(rel.as_posix())
        if mismatches:raise SystemExit('Generated CDN differs from authoring: '+', '.join(mismatches[:20]))
        print(f'PASS: {count} generated files match; {report["entries"]} authoring entries')
if __name__=='__main__':main()
