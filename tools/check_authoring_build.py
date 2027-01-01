"""Rebuild in a temporary directory and require exact published byte equality."""
import argparse
import json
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
    p.add_argument('--exchange-check',type=Path,help="Replay current exchange_logos.json against rebuilt URL bindings")
    p.add_argument('--badge-check',type=Path,action='append',default=[],help="Replay a mission_badges.json against rebuilt badge URLs (repeatable)")
    p.add_argument('--gacha-check',type=Path,action='append',default=[],
                   help="Replay fresh gacha_layers.json against compiled labels and GPU bindings")
    p.add_argument('--reuse-check',type=Path,help="Private reuse_gaps.jsonl from the initial crawl")
    p.add_argument('--root',type=Path,default=Path(__file__).resolve().parents[1])
    a=p.parse_args();root=a.root.resolve()
    with tempfile.TemporaryDirectory() as d:
        out=Path(d)/'cdn';report=compile_cdn(root,out)
        from crawler import gacha_layers
        checked=gacha_layers.require(root,out,[gacha_layers.read(f) for f in a.gacha_check])
        print(f'Gacha review: {checked} slots, {len(a.gacha_check)} fresh inventories')
        from crawler import affinity_badges, screen_review
        ko = out/'translations/ko'
        compiled = json.loads((ko/'images.json').read_bytes())['images']
        registry = json.loads((root/'tools/crawler/affinity_badges.json').read_bytes())
        badges = affinity_badges.review([], [],
            lambda routes: screen_review.check_art(root, ko, compiled, routes, 'badge'),
            screen_review.BASE, registry)
        if not badges['routes'] or badges['review']:
            raise ValueError(f"Check registered affinity rewards: {badges['review']}")
        print('Registered affinity routes:', len(badges['routes']))
        if a.exchange_check:
            from crawler.screen_review import require_exchange
            print('Exchange logos:', require_exchange(root,out,a.exchange_check))
        for snapshot in a.badge_check:
            from crawler.screen_review import require_art
            print('Mission badges:', require_art(root,out,snapshot,'badge'))
        if a.reuse_check:
            from crawler.reuse_routes import require
            from lily_cdn import rows, read
            core=out/'translations/ko'
            require(rows(a.reuse_check),read(core/'api_dict.json'),read(core/'api_templates.json'),ui=read(core/'ui.json'))
        count,mismatches=differences(root,out)
        if mismatches:raise SystemExit('Generated CDN differs from authoring: '+', '.join(mismatches[:20]))
        print(f'PASS: {count} generated files match; {report["entries"]} authoring entries')
if __name__=='__main__':main()
