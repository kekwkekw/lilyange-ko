"""Project the display-layer worklist independently of OCR and ordinary PNG decisions."""
from collections import Counter, defaultdict
import argparse
import json
from pathlib import Path

if __package__:
    from . import gacha_gpu as gpu
else:
    import gacha_gpu as gpu


def read(path):
    return json.loads(Path(path).read_bytes())


def write(path, data):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def normalized(value):
    if not isinstance(value, str):
        return None
    url, _, revision = value.partition("?")
    return url if gpu.URL.fullmatch(url) and (not revision or gpu.REV.fullmatch(revision)) else None


def project(dirs):
    """Only the newest complete gacha index is active. Never copy its payload."""
    latest = None
    for folder in dirs:
        for file in Path(folder).glob("gacha_index*.sanitized.json"):
            data = read(file)
            if data.get("endpoint") != "/gacha_index":
                continue
            rows = data["payload"]["gacha_canvas"]["gacha_list"]
            if not isinstance(rows, list):
                raise ValueError("Invalid gacha list")
            current = (str(data.get("captured_at_utc", "")), file.name)
            if latest is None or current > latest[0]:
                latest = current, rows
    result = []
    if latest:
        for row in latest[1]:
            sub = row.get("gacha_image_sub_url") or []
            if not isinstance(sub, list):
                raise ValueError("Unexpected alternate image list")
            for index, raw in enumerate([row.get("gacha_image_url"), *sub]):
                if not raw:
                    continue
                url = normalized(raw)
                if not url:
                    raise ValueError("Unexpected gacha artwork URL. Review slot format before handoff.")
                slot = dict(id=row["id"], url=url, sub=index > 0)
                if "?" in raw:
                    slot["revision"] = raw.partition("?")[2]
                gpu.identity(slot)
                result.append(slot)
    return result


def audit(root, out, dirs=(), inventory=(), slots=None):
    """Never infer a successful layer from URL reuse, OCR absence or a measured GPU alone."""
    root, out = Path(root), Path(out)
    dirs = [Path(d) for d in dirs]
    display = root / "authoring/ko/display/gacha.json"
    catalog = root / "authoring/ko/images/catalog.json"
    obj = read(display) if display.exists() else {"routes": {}}
    reviewed = root / "review/gacha_no_text.json"
    no_text = set()
    if reviewed.is_file():
        decisions = read(reviewed)
        if decisions.get("schema") != 1 or not isinstance(decisions.get("slots"), list):
            raise ValueError("Invalid no-text review")
        no_text = {gpu.source(r) for r in decisions["slots"]}
    known = defaultdict(list)
    for r in obj["routes"].values():
        known[gpu.identity(r)].append(r)
    direct = {x["name"] for x in read(catalog)["images"] if x.get("name")} if catalog.exists() else set()
    targets = defaultdict(set)
    revisions = defaultdict(set)
    inventory_revisions = defaultdict(set)
    for r in (project(dirs) if slots is None else slots):
        k = gpu.identity(r)
        if r.get("revision"):
            if not isinstance(r["revision"], str) or not gpu.REV.fullmatch(r["revision"]):
                raise ValueError("Invalid projected revision")
            revisions[k].add(r["revision"])
        targets[k[1]].add(k)
    measurements = {}
    for row in gpu.collect([d for d in dirs if (d / gpu.NAME).is_file()]).values():
        key = gpu.identity(row)
        if key in measurements and measurements[key]["state"] == "measured":
            if row["state"] == "measured":
                raise ValueError("Conflicting revisions for " + row["url"])
            continue
        measurements[key] = row
        targets[row["url"]].add(key)
    hashes = defaultdict(set)
    for item in inventory:
        if item.get("source") == "archive":
            continue
        raw = item.get("url") or ""
        url = normalized(raw)
        if not url and isinstance(raw, str) and "/mgacha/" in raw and "/gacha_img" in raw:
            raise ValueError("Unrecognized gacha layer URL format")
        if not url:
            continue
        if not targets[url]:
            targets[url].add((None, url, bool(gpu.URL.fullmatch(url)[1])))
        if raw.partition("?")[2]:
            inventory_revisions[url].add(raw.partition("?")[2])
        digest = item.get("original_sha256")
        if digest and gpu.HASH.fullmatch(digest):
            hashes[url].add(digest)
    rows = []
    for url, keys in sorted(targets.items()):
        for key in sorted(keys):
            hit = measurements.get(key)
            measured = hit and hit["state"] == "measured"
            local = hashes[url]
            png = hit["sourcePng"] if measured else (next(iter(local)) if len(local) == 1 else None)
            name = url.split("/img/", 1)[1]
            match = next((r for r in known[key] if measured and gpu.source(r) == gpu.source(hit)), None)
            expected = revisions[key] | inventory_revisions[url]
            if len(expected) > 1 or (expected and measured and hit["revision"] not in expected):
                status = "revision_conflict"
                match = None
            elif len(local) > 1 or (local and measured and png not in local):
                status = "source_conflict"
            elif not measured:
                status = "measurement_required"
            elif match is None and gpu.source(hit) in no_text:
                status = "no_text"
            elif match is None:
                status = "changed_source" if known[key] else ("check_direct_png" if name in direct else "review_layer")
            elif match.get("observedGpu") != hit["probeGpu"]:
                status = "gpu_unbound"
            elif not obj.get("enabled", True) or not (match.get("labels") or match.get("replacement")):
                status = "empty_layer"
            elif any(x[7] not in obj.get("plates", {}) for x in match.get("labels", [])):
                status = "missing_plate"
            else:
                status = "registered"
            rows.append(dict(id=key[0], url=url, sub=key[2], sourcePng=png,
                             revision=hit["revision"] if hit else None,
                             expected_revisions=sorted(expected),
                             measurement=hit["state"] if hit else "absent",
                             observed_on_screen=bool(hit and hit["visible"]),
                             status=status, label_count=len(match.get("labels", [])) if match else 0))
    summary = dict(scope="observed" if rows else "not_observed", slots=len(rows),
                   pending=sum(r["status"] not in ("registered", "no_text") for r in rows),
                   states=dict(Counter(r["status"] for r in rows)))
    write(out / "gacha_layers.json", dict(schema=1, summary=summary, slots=rows))
    note = [
        "# 가챠 표시 레이어 검토", "",
        f"관측 경로 {len(rows)}개 중 사전 대조가 더 필요한 경로는 {summary['pending']}개입니다."
        if rows else "관측한 경로가 없습니다. 수집 범위부터 확인하세요.",
        "일반 PNG 판정과 별도로 메인·교대별 이름, 한정, 효과, 특효 제목, 기간 주석, 스킨 안내를 확인합니다.",
        "등록 여부와 실제 한국어 표시 여부를 구분합니다. observed_on_screen은 원본을 관측한 기록입니다.",
        "no_text는 선택 ID·URL·메인/교대·리비전·원본 해시가 모두 일치하는 무문자 검토 기록입니다.",
        "revision_conflict는 목록이나 원본 URL의 리비전과 측정값이 충돌한 경우입니다. 최신 자료로 다시 측정하세요.",
        "동일 문구도 모든 출현 위치를 확인합니다. 기존 라벨을 우선하고 원화는 그대로 둡니다.",
        "개별 원본의 편집 제외와 무문자 판정을 혼동하지 않습니다. 동결 HOLD와 사용자 제외는 유지합니다.",
        "원본 변경이나 측정 누락은 별도 확인합니다. 일반 PNG 경로와 기존 예외를 신규 미번역으로 합산하지 않습니다.",
        "", "| 선택 ID | 원본 | 상태 | 등록 라벨 |", "|---|---|---|---:|",
    ]
    for r in rows:
        note.append(f"| {r['id'] or '미확인'} | {r['url'].split('/img/')[1]} | {r['status']} | {r['label_count']} |")
    (out / "GACHA_REVIEW_KO.md").write_text("\n".join(note) + "\n", encoding="utf-8")
    return summary


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--root", type=Path, required=True)
    p.add_argument("--out", type=Path, required=True)
    p.add_argument("--capture-dir", type=Path, action="append", default=[])
    p.add_argument("--inventory", type=Path, action="append", default=[])
    args = p.parse_args()
    print(audit(args.root, args.out, args.capture_dir, [r for f in args.inventory for r in read(f)]))
