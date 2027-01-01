"""Project the display-layer worklist independently of OCR and ordinary PNG decisions."""
from collections import Counter, defaultdict
import argparse
import hashlib
import json
import re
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
    url, query, revision = value.partition("?")
    return url if gpu.URL.fullmatch(url) and (not query or gpu.REV.fullmatch(revision)) else None


def _slots(data):
    if data.get("schema") != 1 or not isinstance(data.get("slots"), list) or not data["slots"]:
        raise ValueError("Missing gacha slot evidence")
    seen = set()
    for row in data["slots"]:
        key = gpu.identity(row)
        if key in seen:
            raise ValueError(f"Duplicate gacha slot: {key}")
        seen.add(key)
        if (row.get("status") in ("revision_conflict", "source_conflict", "measurement_required")
                or row.get("measurement", "measured") != "measured"
                or not gpu.HASH.fullmatch(str(row.get("probeGpu", "")))):
            raise ValueError(f"Refresh gacha measurement: {key}")
        yield gpu.source(row), row


def require(root, build, observations=()):
    """Replay reviews and fresh measurements against compiled routes, never a status count."""
    root, ko = Path(root), Path(build)/"translations/ko"
    if not (root/"review/gacha_labels.json").is_file():
        raise ValueError("Missing review/gacha_labels.json")
    review = read(root/"review/gacha_labels.json")
    reviewed = dict(_slots(review))
    no_text = {gpu.source(s) for s in read(root/"review/gacha_no_text.json")["slots"]}
    compiled = read(ko/"display/gacha.json")
    routes = {gpu.source(r): r for r in compiled["routes"].values()}
    images = read(ko/"images.json")["images"]
    errors = []
    mains = {key[1].rsplit("/", 1)[0] for key in reviewed if not key[2]}
    for entry in images.values():
        url = entry.get("url", "")
        if (re.search(r"/mgacha/[0-9]+/(?:banner_)?logo$", url)
                and url.rsplit("/", 1)[0] not in mains
                and review.get("legacy_logos", {}).get(url) != entry["sha256"]):
            errors.append("unreviewed main for " + url)
    for evidence in observations:
        for key, row in _slots(evidence):
            if key not in reviewed or reviewed[key]["probeGpu"] != row["probeGpu"]:
                errors.append("unreviewed measurement " + key[1])
    for key, row in reviewed.items():
        route = routes.get(key)
        texts = row.get("required_labels")
        if key in no_text and route is None and texts == []:
            continue
        if not route or not compiled.get("enabled") or route.get("observedGpu") != row["probeGpu"]:
            errors.append("missing route/GPU " + key[1])
            continue
        labels = route.get("labels", [])
        replacement = row.get("required_replacement")
        if route.get("replacement") != replacement or (replacement and
                images.get("url:"+key[1], {}).get("sha256") != replacement):
            errors.append("unexpected artwork replacement " + key[1])
        if (not isinstance(texts, list) or (not texts and not replacement) or key in no_text
                or any(not isinstance(t, str) or not t.strip() for t in texts)
                or Counter(texts) != Counter(label[5] for label in labels)):
            errors.append("label occurrences " + key[1])
        for label in labels:
            sha = label[7]
            name = f"display/gacha/plates/{sha}.png"
            if (not gpu.HASH.fullmatch(sha) or compiled["plates"].get(sha, {}).get("file") != name
                    or not (ko/name).is_file() or hashlib.sha256((ko/name).read_bytes()).hexdigest() != sha):
                errors.append("missing/changed plate " + key[1])
    if errors:
        raise ValueError("Gacha review incomplete: " + ", ".join(errors))
    return len(reviewed)


def project(dirs):
    """Only the newest complete gacha index is active. Never copy its payload."""
    indexes = (gpu.latest_index(folder) for folder in dirs)
    latest = max((item for item in indexes if item), key=gpu.CaptureIndex.rank, default=None)
    result = []
    if latest:
        for row in latest.rows:
            sub = row.get("gacha_image_sub_url")
            if sub is None:
                sub = []
            elif isinstance(sub, str):
                sub = [sub]
            elif not isinstance(sub, list):
                raise ValueError("Unexpected alternate image list")
            for index, raw in enumerate([row.get("gacha_image_url"), *sub]):
                if raw is None or raw == "":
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
    for row in gpu.collect(dirs).values():
        key = gpu.identity(row)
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
    ledger = root/"review/gacha_labels.json"
    reviewed = dict(_slots(read(ledger))) if ledger.is_file() else {}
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
            if ledger.is_file() and status in ("registered", "no_text"):
                record = reviewed.get(gpu.source(hit))
                if not record or record["probeGpu"] != hit["probeGpu"]:
                    status = "review_required"
                elif (Counter(record["required_labels"]) != Counter(x[5] for x in (match or {}).get("labels", []))
                      or (match or {}).get("replacement") != record.get("required_replacement")):
                    status = "review_mismatch"
            rows.append(dict(id=key[0], url=url, sub=key[2], sourcePng=png,
                             probeGpu=hit["probeGpu"] if measured else None,
                             revision=hit["revision"] if hit else None,
                             expected_revisions=sorted(expected),
                             measurement=hit["state"] if hit else "absent",
                             observed_on_screen=bool(hit and hit["visible"]),
                             status=status, label_count=len(match.get("labels", [])) if match else 0))
    summary = dict(scope="observed" if rows else "not_observed", slots=len(rows),
                   pending=sum(r["status"] not in ("registered", "no_text") for r in rows),
                   states=dict(Counter(r["status"] for r in rows)))
    write(out / "gacha_layers.json", dict(schema=1, summary=summary, slots=rows))
    # Keep the work item even when OCR, direct PNG editing or the logo pass skipped the art.
    tasks = []
    for row in rows:
        if row["status"] in ("no_text", "registered"):
            continue
        hints = {}
        for route in obj["routes"].values():
            if route["sub"] != row["sub"]:
                continue
            for label in route.get("labels", []):
                if label[7] in obj.get("plates", {}):
                    hints[label[7]] = dict(text=label[5], style=label[6], sha256=label[7])
        tasks.append(dict(slot=row, action="review_labels" if row["status"] in
                          ("review_layer", "changed_source", "check_direct_png", "empty_layer")
                          else row["status"], reuse_candidates=list(hints.values())))
    write(out / "gacha_label_tasks.json", dict(schema=1, auto_publish=False, tasks=tasks))
    note = [
        "# 가챠 표시 레이어 검토", "",
        f"관측 경로 {len(rows)}개 중 사전 대조가 더 필요한 경로는 {summary['pending']}개입니다."
        if rows else "관측한 경로가 없습니다. 수집 범위부터 확인하세요.",
        "일반 PNG 판정과 별도로 메인·교대별 이름, 한정, 효과, 특효 제목, 기간 주석, 스킨 안내를 확인합니다.",
        "등록 여부와 실제 한국어 표시 여부를 구분합니다. observed_on_screen은 원본을 관측한 기록입니다.",
        "no_text는 선택 ID·URL·메인/교대·리비전·원본 해시가 모두 일치하는 무문자 검토 기록입니다.",
        "revision_conflict는 목록이나 원본 URL의 리비전과 측정값이 충돌한 경우입니다. 최신 자료로 다시 측정하세요.",
        "동일 문구도 모든 출현 위치를 확인합니다. 기존 라벨을 우선하고 원화는 그대로 둡니다.",
        "gacha_label_tasks.json에서 기본·교대별 재사용 후보를 확인하세요. 자동 적용하지 않습니다.",
        "로고·라벨 파일만으로 완료 처리하지 않습니다. review/gacha_labels.json에 위치별 문구를 중복 포함 기록하고 --gacha-check로 대조합니다.",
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
