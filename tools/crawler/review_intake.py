"""Read-only cross-check after text assembly. Keep each channel's runtime identity intact."""
import argparse
import hashlib
import json
import shutil
import sys
from pathlib import Path
from collections import Counter, defaultdict

sys.path.insert(0,str(Path(__file__).resolve().parents[1]))
from crawler.field_review import verify_split, sheet
from crawler.news_queue import audit_news
from crawler.route_replay import export as export_replay
from lily_cdn import ReviewIndex


def read(path):
    return json.loads(path.read_bytes())


def rows(path):
    with path.open("rb") as fp:
        for line in fp:
            if line.strip():
                yield json.loads(line)


def write(path, obj):
    path.write_text(json.dumps(obj, ensure_ascii=False, indent=2), encoding="utf8")


def audit(ready, cdn, official, slots, prior=()):
    text = ready / "Text"
    review = text / "02_review"
    registry = ReviewIndex(cdn)
    news = audit_news(official, cdn, ready, prior)
    units = [row for file in sorted((text/"01_translate").glob("*.jsonl")) for row in rows(file)]
    if len({x["unit_id"] for x in units}) != len(units) or len(units) != read(text/"SUMMARY.json")["units"]:
        raise ValueError("stale draft or duplicate unit")
    fields = list(rows(review/"field_review.jsonl"))
    verify_split(fields, units, registry.excluded)
    ticket = []
    for channel, values in [("game", units), ("notice", rows(review/"notice_pending.jsonl"))]:
        for x in values:
            h = x["source_sha256"]
            if (not x["source_jp"].strip() or h in registry.excluded or x.get("translation_ko")
                    or hashlib.sha256(x["source_jp"].encode()).hexdigest()!=h or not x["contexts"]):
                raise ValueError("invalid source in translation intake")
            ticket.append((channel, x["category"], x["source_jp"], len(x["contexts"]),
                           x.get("notice_match",""), bool(x.get("requires_route_review")),
                           h, x.get("unit_id",""), False))
    sheet(text/"INTAKE.csv",
          ("channel","category","source_jp","contexts","notice_reference","requires_route_review",
           "source_sha256","unit_id","auto_publish"),ticket)
    unresolved = defaultdict(list)
    from crawler.reuse_routes import pending
    reuse = list(rows(review/"path_reuse.jsonl"))
    gaps = list(pending(reuse))
    with (review/"reuse_gaps.jsonl").open("w", encoding="utf8", newline="\n") as fp:
        for row in gaps:
            fp.write(json.dumps(row, ensure_ascii=False) + "\n")
    for row in reuse:
        if not row["ui_runtime_hit"]:
            unresolved[row["source_jp"]].append(row)
    sheet(review/"route_checks.csv", ("source_jp","contexts","routes","approved_suggestion","auto_publish"),
          ((jp,len(items)," | ".join(sorted({i["context"].get("endpoint","")+" "+i["context"].get("path_pattern","")
                                             for i in items})),
            any(bool(i.get("translation_ko_suggestion")) for i in items),False) for jp,items in sorted(unresolved.items())))
    audit = read(slots)
    if audit.get("schema")!="lily-slot-audit-v1":
        raise ValueError("missing scoped display audit")
    if slots.resolve()!=(review/"slot-audit.json").resolve():
        shutil.copyfile(slots, review/"slot-audit.json")
    report = dict(game=len(units), news=news, unique_sources=len({r[6] for r in ticket}),
                  field_review=read(review/"field_summary.json"),
                  game_news_matches=Counter(x["notice_match"] for x in units if x.get("notice_match")),
                  reuse_gaps=len(gaps),
                  reuse_without_ui_hit=dict(sources=len(unresolved),contexts=sum(map(len,unresolved.values()))),
                  display=audit["summary"], review=registry.counts, auto_publish=False,
                  all_game_assets_verified=False)
    report["unbound_replay"] = export_replay(audit, slots.with_name("unbound.jsonl"), review)
    write(text/"INTAKE.json", report)
    return report


if __name__=="__main__":
    parser=argparse.ArgumentParser(description=__doc__)
    for key in ("ready","cdn","official","slots"):
        parser.add_argument("--"+key,required=True,type=Path)
    parser.add_argument("--prior", type=Path, action="append", default=[])
    args=parser.parse_args()
    target=args.ready.resolve()
    if target.is_relative_to(args.cdn.resolve()) or any((d/".git").exists() for d in (target,*target.parents)):
        parser.error("use a private handoff directory outside the checkout")
    print(json.dumps(audit(**vars(args)),ensure_ascii=False))
