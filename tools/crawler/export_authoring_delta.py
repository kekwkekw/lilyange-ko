"""Connect a verified LilyAnge unified-master crawl to the CDN authoring catalog.

Example: python tools/crawler/export_authoring_delta.py --root . --master <run>/hybrid/unified-master --out <delta> --apply-reuse
New or changed scenarios retain their source guard and require positional review.
"""
import argparse
import json
from pathlib import Path
import sys

sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from lily_cdn import ingest

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument('--root',type=Path,required=True)
    p.add_argument('--master',type=Path,required=True)
    p.add_argument('--out',type=Path,required=True)
    p.add_argument('--apply-reuse',action='store_true')
    a=p.parse_args()
    print(json.dumps(ingest(a.root,a.master,a.out,a.apply_reuse),ensure_ascii=False,indent=2))
if __name__=='__main__':main()
