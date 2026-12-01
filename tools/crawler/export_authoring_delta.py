"""Connect a verified LilyAnge unified-master crawl to the CDN authoring catalog.

Example: python tools/crawler/export_authoring_delta.py --root . --master <run>/hybrid/unified-master --out <delta> --apply-reuse
New or changed scenarios retain their source guard and require positional review.
"""
import argparse
import json
from pathlib import Path
import sys

sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from lily_cdn import ingest,verified_master,write,read,rows,jsonlines,load_authoring,binding_source,norm,withheld_sources
from connect_existing_translations import connect
from observed_text_routes import expand,eligible_records

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--root',type=Path,required=True)
    source=p.add_mutually_exclusive_group(required=True)
    source.add_argument('--master',type=Path)
    source.add_argument('--capture-dir',type=Path,help='Import broad/strict Android captures before authoring reuse; no network requests')
    p.add_argument('--out',type=Path,required=True)
    p.add_argument('--apply-reuse',action='store_true')
    a=p.parse_args()
    if a.capture_dir:
        from auth_assets.pipeline import auth_import,unified_master
        crawl=a.out.resolve()/'crawl'
        if any((x/'.git').exists() for x in (crawl,*crawl.parents)):
            p.error('Capture-derived output must be outside the Git checkout')
        auth_import(crawl,a.capture_dir);unified_master(crawl)
        a.master=crawl/'unified-master'
    report=ingest(a.root,a.master,a.out,a.apply_reuse)
    records=verified_master(a.master)
    if (a.root/'policy/observed_text_fields.json').exists():
        report['observed_routes']=expand(a.root,a.out/'observed_routes',records,a.apply_reuse)
    if (a.root/'policy/display_routes.json').exists():
        report['display_routes']=connect(a.root,a.out/'display_routes',a.apply_reuse,eligible_records(a.root,records))
    if a.apply_reuse:
        # The first pass's pending list predates route expansion. Publish a final
        # pending list so already-connected sources are not sent for translation.
        import re
        from observed_text_routes import compile_patterns,JP
        _,entries=load_authoring(a.root)
        connected={(b['endpoint'],norm(b['path']),binding_source(a.root,b,entries[b['entry_id']][1]))
                   for b in read(a.root/'bindings/runtime.json')['bindings'] if b['kind']=='api'}
        patterns=compile_patterns(a.root,entries);remaining=[];held=withheld_sources(a.root)
        for row in rows(a.out/'pending.jsonl'):
            if (row['endpoint'],norm(row['path']),row['source_jp']) in connected:continue
            value=row['source_jp'].translate(str.maketrans('０１２３４５６７８９','0123456789'))
            if any(t['endpoint'] in (row['endpoint'],'*') and norm(row['path']) in [norm(p) for p in t['paths']]
                   and re.fullmatch(t['source_regex'],value) for t in patterns):continue
            row['requires_translation_review']=row['source_sha256'] not in held and bool(JP.search(row['source_jp']))
            if row['source_sha256'] in held:row['reason']='withheld_source'
            elif not JP.search(row['source_jp']):row['reason']='no_japanese_text'
            remaining.append(row)
        jsonlines(a.out/'remaining_pending.jsonl',remaining)
        report['remaining_pending_sources']=len(remaining)
        report['remaining_japanese_unique_sources']=len({r['source_jp'] for r in remaining if r['requires_translation_review']})
    write(a.out/'report.json',report)
    print(json.dumps(report,ensure_ascii=False,indent=2))
if __name__=='__main__':main()
