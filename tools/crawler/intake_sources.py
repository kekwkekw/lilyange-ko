"""Pin capture windows and public reference inputs; historical data must not become a fresh hit."""
import json
import hashlib
import shutil
from collections import Counter
from pathlib import Path

if __package__:
    from . import source_inventory as inv, community_roster
    from .source_acquisition import write
else:
    import source_inventory as inv
    import community_roster
    from source_acquisition import write


def merge_observations(folder, earlier=None):
    """Archive a fresh-only slice before unioning the evidence for lookup."""
    for name in ("texts","urls","occurrences"):
        path = folder/(name+".jsonl")
        fresh = folder/("current_"+path.name)
        if not path.exists():
            path.touch()
        if not fresh.exists():
            shutil.copyfile(path,fresh)
        if not earlier:
            continue
        combined = {}
        for f in (earlier/path.name,fresh):
            for row in inv.lines(f):
                key = json.dumps({k:v for k,v in row.items() if name=="occurrences" or k not in
                                 ("first_seen","last_seen","observations","input_sha256","json_path")},
                                 sort_keys=True,ensure_ascii=False)
                previous = combined.get(key)
                if previous and name!="occurrences":
                    first = min(previous.get("first_seen",""),row.get("first_seen",""))
                    if previous.get("last_seen","")>row.get("last_seen",""):
                        row = previous
                    row["first_seen"] = first
                combined[key]=row
        inv.dump(path,combined.values())


def prepare_community(dest, official, folder):
    """Read references before acquisition. A fan ID is never a new official request."""
    if not folder:
        return {}
    out = dest/"references"
    out.mkdir(exist_ok=True,parents=True)
    try:
        snapshot = community_roster.load(folder)
        ids = {str(i["character_id"]) for i in inv.read(official/"character_ids.json")["items"]}
        refs = [dict(no=row["no"], claimed_id=row["claimed_id"],name_jp=row["name_jp"],
                     game_id=row.get("game_id") if row.get("game_id") in ids else None,
                     follow_up=row.get("game_id") not in ids, source="future",auto_publish=False)
                for row in snapshot["cards"]]
        inv.dump(out/"names.jsonl",refs)
        inv.dump(out/"equipment.jsonl",snapshot["equipment"])
        summary = dict(files=snapshot["files"], rows=len(refs), external_only=sum(r["follow_up"] for r in refs),
                       equipment=len(snapshot["equipment"]), status="pinned")
    except (ValueError,TypeError,KeyError,OSError,AttributeError,IndexError) as exc:
        summary = dict(status="unavailable",error=type(exc).__name__)
    write(out/"summary.json",summary)
    return summary


def archive_news(archive, dest):
    """Pin verified historical details. Never infer a menu URL from an integer."""
    rows = []
    for x in inv.read(archive/"coverage.json")["items"]:
        if x.get("state")!="parsed":
            continue
        raw = archive/"raw"/(str(int(x["id"]))+".json")
        if not raw.is_file() or hashlib.sha256(raw.read_bytes()).hexdigest()!=x["sha256"]:
            raise ValueError("historical article changed "+str(x["id"]))
        rows.append({k:x.get(k) for k in ("id","date","title","url","observed_at","sha256")})
    inv.dump(dest/"archive-news.jsonl",rows)
    return len(rows)


def old_news_diff(run, official, earlier):
    seen = {}
    for row in inv.lines(run/"archive-news.jsonl"):
        seen.setdefault(str(row["id"]),set()).add(row["sha256"])
    historic = len(seen)
    changes = []
    for folder in [*earlier,official]:
        for file in sorted((folder/"news/manifests").glob("*.json")):
            doc = inv.read(file)
            for item in doc.get("details",[]):
                if item.get("outcome")!="parsed":
                    continue
                cid = str(item["content"]["id"])
                digest = item.get("raw_sha256")
                variants = seen.setdefault(cid,set())
                if folder == official:
                    state = "known" if digest in variants else "revision" if variants else "new"
                    changes.append(dict(id=cid,outcome=state,digest=digest,title=item["content"]["title"],
                                        date=item["content"].get("start_date")))
                variants.add(digest)
    return changes, dict(history=historic,all_ids=len(seen),raw_versions=sum(map(len,seen.values())),
                         latest=dict(Counter(x["outcome"] for x in changes)),complete_history=False)


def scope(run, dest, earlier=()):
    official = run/"official/runs/refresh-01"
    support = run/"support/runs/support-01"
    ref = inv.read(run/"references/summary.json",{})
    history,news = old_news_diff(run,official,earlier)
    inv.dump(dest/"news_changes.jsonl",history)
    rows = {}
    for name,d in [("official",official),("web",support)]:
        for k,v in inv.read(d/"manifest.json",{}).get("stages",{}).items():
            rows[k]=dict(owner=name,status=v.get("status","unknown"),counts=v.get("counts") or {},
                         detail=v.get("scope"),report=Path(v["report"]).name if v.get("report") else None)
    rows["news-archive"] = dict(status="archived" if news["history"] else "not_supplied",
                                owner="archive_news",counts=news,detail="저장 원본을 해시로 확인한 기간만 포함")
    gear = inv.read(run/"news-equipment/equipment.json")
    if gear:
        rows["news-equipment"] = dict(status="archived",owner="news_equipment",
            counts=dict(records=len(gear["items"])), detail="확인된 과거 공지의 장비 설명 블록")
    acquired = inv.read(run/"local/images/acquisition.json",{})
    rows["auxiliary"]=dict(status="measured" if acquired else "not_supplied",
        owner="source_acquisition",counts=acquired,detail="공개된 원본과 캐시만 조회. 보호 형식과 추정 주소 제외")
    for k in ("bundles","extract-bundles","export-textures"):
        rows[k]=dict(owner="refresh_official + script_scan + remote_scan",status="shared",
            detail="두 플랫폼 번들·스크립트 대조, 텍스처 추출은 WebGL UI와 선택 범위만")
    for k in ("export-audio","export-builtin-audio"):
        rows[k]=dict(status="out_of_scope",owner="lily_full",detail="번역용 텍스트·이미지 수집에서 음성 파일 내보내기 제외")
    for k in ("webgl","web-support","builtin-resources","streaming","news-equipment","official-profiles",
              "community-equipment","community-profiles","extract-builtins"):
        rows.setdefault(k,dict(status="not_supplied",detail="수집본에 해당 단계 없음"))
    write(dest/"stage_coverage.json",dict(stages=rows,community=ref,complete_game=False))
    return dict(counts=dict(Counter(v["status"] for v in rows.values())),news=news,
                scope=acquired.get("mode","legacy"),complete_game=False)
