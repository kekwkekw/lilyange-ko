"""Optional local-only sidecar for replaying older, immutable collection snapshots."""
import argparse
import hashlib
import json
from pathlib import Path
import zipfile

if __package__:
    from . import quest_links as links, source_inventory as inv, static_unity, catalog_links
else:
    import quest_links as links, source_inventory as inv, static_unity, catalog_links

FILES=("quest_evidence.jsonl","quest_archive.jsonl","apk_ja.json")


def digest(p):
    with p.open("rb") as f:
        return hashlib.file_digest(f,"sha256").hexdigest()


def signature(local):
    return {s:digest(local/s) for s in ("obs/quest_rows.jsonl","apk/texts.json","obs/inventory.json")
            if (local/s).is_file()}


def capture(local, captures, archive, apk, dest):
    dest.mkdir(parents=True,exist_ok=False)
    selected=list(links.projections(captures))
    if captures:
        expected={(r["endpoint"],r["input_sha256"]) for r in inv.lines(local/"obs/quest_rows.jsonl")}
        actual={(r["endpoint"],r["input_sha256"]) for r in selected
                if r["role"] in ("list","detail") and not r.get("story")}
        if expected and actual!=expected:
            raise ValueError("stage observations do not match the selected run")
    inv.dump(dest/FILES[0],links.compact(selected))
    inv.dump(dest/FILES[1],links.compact(links.projections(archive)))
    info={}
    if apk:
        try:
            info=static_unity.apk_literals(apk)
        except (ValueError,KeyError,zipfile.BadZipFile) as e:
            info={"error":type(e).__name__}
        try:
            info["catalog"]=catalog_links.installed(apk)
        except (ValueError,KeyError,zipfile.BadZipFile) as e:
            info["catalog"]={"state":"unavailable","error":type(e).__name__}
    (dest/FILES[2]).write_text(json.dumps(info,ensure_ascii=False),encoding="utf8")
    report=dict(version=1, inputs=signature(local), projections={p:digest(dest/p)for p in FILES},
                apk=digest(apk) if apk else None, historical_folders=len(archive))
    (dest/"proof.json").write_text(json.dumps(report,indent=2),encoding="utf8")
    return report


def check(local,dest):
    proof=inv.read(dest/"proof.json")
    if (not proof or proof.get("version")!=1 or signature(local)!=proof.get("inputs")
            or {p:digest(dest/p)for p in FILES}!=proof.get("projections")):
        raise ValueError("supplement input mismatch")


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--local",type=Path,required=True)
    parser.add_argument("--captures",type=Path,action="append",default=[])
    parser.add_argument("--archive",type=Path,action="append",default=[])
    parser.add_argument("--apk",type=Path)
    parser.add_argument("--out",type=Path,required=True)
    a=parser.parse_args()
    if (not (a.local/"obs/inventory.json").is_file() or a.out.exists()
            or a.out.resolve().is_relative_to(a.local.resolve())
            or a.out.resolve().is_relative_to(Path(__file__).resolve().parents[2])
            or not all(p.is_dir() for p in a.captures+a.archive)):
        parser.error("use existing input directories and a new private output outside the repository")
    print(json.dumps(capture(a.local,a.captures,a.archive,a.apk,a.out)))
