"""Rebuild in a temporary directory and require exact published byte equality."""
import argparse
from pathlib import Path
import tempfile
from lily_cdn import compile_cdn

def differences(root, out):
    expected = {p.relative_to(out) for p in out.rglob('*') if p.is_file()}
    published = {p.relative_to(root) for name in ('translations', 'fonts')
                 for p in (root/name).rglob('*') if p.is_file()}
    if (root/'manifest.json').is_file():
        published.add(Path('manifest.json'))
    errors = []
    for rel in sorted(expected | published):
        if rel not in expected:
            errors.append('stale '+rel.as_posix())
        elif not (root/rel).is_file():
            errors.append('missing '+rel.as_posix())
        elif (root/rel).read_bytes() != (out/rel).read_bytes():
            errors.append('different '+rel.as_posix())
    return len(expected), errors

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--reuse-check',type=Path,help="Private reuse_gaps.jsonl from the initial crawl")
    p.add_argument('--root',type=Path,default=Path(__file__).resolve().parents[1])
    a=p.parse_args();root=a.root.resolve()
    with tempfile.TemporaryDirectory() as d:
        out=Path(d)/'cdn';report=compile_cdn(root,out)
        if a.reuse_check:
            from crawler.reuse_routes import require
            from lily_cdn import rows, read
            core=out/'translations/ko'
            require(rows(a.reuse_check),read(core/'api_dict.json'),read(core/'api_templates.json'))
        count,mismatches=differences(root,out)
        if mismatches:raise SystemExit('Generated CDN differs from authoring: '+', '.join(mismatches[:20]))
        print(f'PASS: {count} generated files match; {report["entries"]} authoring entries')
if __name__=='__main__':main()
