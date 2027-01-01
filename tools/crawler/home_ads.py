"""Track home promotions independently of login popup visibility, OCR and catalog dates."""
from collections import Counter
from datetime import datetime, timezone, timedelta
import json
from pathlib import Path
import re

if __package__:
    from .auth_assets import contract
    from .image_recheck import exclusions
else:
    from auth_assets import contract
    from image_recheck import exclusions

BASE = "https://lilyange.webaccel.saikyo.biz/"
URL = re.compile(r"img/(banner|landing)/[A-Za-z0-9_+./-]+")
PAIR = re.compile(r"(?:home|popup)_bnr_([A-Za-z0-9_-]+)(?:\.\w+)?")
PATHS = {"banner": "home_canvas.banner_url[*]", "popup": "home_canvas.landing_all[*].url"}


def read(path):
    return json.loads(path.read_bytes())


def timestamp(value):
    if not isinstance(value, str):
        raise ValueError("missing home capture time")
    t = datetime.fromisoformat(value.replace("Z", "+00:00"))
    if t.tzinfo is None:
        raise ValueError("ambiguous home capture time")
    return t.astimezone(timezone.utc)


def project(dirs):
    """Select a verified /home_index by capture time. Export only public image paths."""
    latest = None
    invalid = 0
    for folder in map(Path, dirs):
        selection = folder / "latest_input.json"
        allowed = read(selection)["sha256"] if selection.is_file() else None
        for f in folder.glob("home_index*.sanitized.json"):
            if allowed is not None and f.name not in allowed:
                continue
            try:
                cap = contract.read_capture(f)
                if cap["endpoint"] != "/home_index":
                    continue
                digest = cap["input_sha256"]
                if allowed is not None and allowed[f.name] != digest:
                    raise ValueError("changed since pull")
                key = (timestamp(cap["captured_at_utc"]), digest)
                if latest is None or key > latest[0]:
                    latest = key, cap["payload"]
            except (TypeError, KeyError, ValueError):
                invalid += 1
    result = dict(captured_at_utc=None, input_sha256=None, slots=[], invalid=invalid, missing_fields=[])
    if latest is None:
        return result
    (time, digest), payload = latest
    result.update(captured_at_utc=time.isoformat(), input_sha256=digest)
    home = payload.get("home_canvas") if isinstance(payload, dict) else None
    home = home if isinstance(home, dict) else {}
    for field, role in (("banner_url", "banner"), ("landing_all", "popup"), ("landing", "popup")):
        items = home.get(field)
        if not isinstance(items, list):
            if field != "landing":
                result["missing_fields"].append(field)
            continue
        for entry in items:
            value = entry.get("url") if isinstance(entry, dict) else entry
            if not isinstance(value, str):
                result["invalid"] += 1
                continue
            path = value.removeprefix(BASE).lstrip("/")
            if not URL.fullmatch(path) or ".." in path or "//" in path or path.endswith("/"):
                result["invalid"] += 1
                continue
            route = dict(role=role, url=BASE+path, path=PATHS[role].replace("landing_all",field))
            if route not in result["slots"]:
                result["slots"].append(route)
    return result


def observations(snapshot):
    for slot in snapshot["slots"]:
        yield dict(url=slot["url"], endpoint="/home_index", path=slot["path"],
                   first_seen=snapshot["captured_at_utc"], last_seen=snapshot["captured_at_utc"],
                   observations=1, input_sha256=snapshot["input_sha256"])


def original_hashes(row, png_dir):
    """Some early records hashed the lossless RGBA re-save, newer ones the downloaded PNG."""
    digest = row.get("original_sha256")
    hashes = {digest} if digest else set()
    name = row.get("file")
    if not png_dir or not name or name != Path(name).name or not digest:
        return hashes
    from io import BytesIO
    from PIL import Image
    file = png_dir/name
    if not file.is_file() or file.is_symlink():
        return set()
    data = file.read_bytes()
    if contract.digest(data) != digest:
        return set()
    with Image.open(BytesIO(data)) as image:
        if image.width*image.height > 24000000:
            return set()
        canonical = BytesIO()
        image.convert("RGBA").save(canonical, format="PNG")
    hashes.add(contract.digest(canonical.getvalue()))
    return hashes


def audit(root, out, snapshot, inventory=(), *, now=None, png_dir=None):
    """Missing or old input must never be reported as zero new ads on the live service."""
    now = now or datetime.now(timezone.utc)
    stamp = snapshot["captured_at_utc"]
    issues = []
    if not stamp:
        issues.append("no_home_index")
    elif not timedelta(minutes=-5) <= now - timestamp(stamp) <= timedelta(hours=24):
        issues.append("renew_home_index")
    else:
        local = now.astimezone(timezone(timedelta(hours=9)))
        for hour in (0, 5, 12):
            boundary = local.replace(hour=hour, minute=0, second=0, microsecond=0)
            if timestamp(stamp) < boundary <= local:
                issues.append(f"home_predates_{hour:02d}_kst")
    if snapshot["invalid"] or snapshot["missing_fields"] or (stamp and not snapshot["slots"]):
        issues.append("incomplete_home_input")
    bindings = {}
    if snapshot["slots"]:
        catalog = root/"authoring/ko/images/catalog.json"
        routes = root/"bindings/images.json"
        if catalog.is_file() and routes.is_file():
            images = {r["id"]: r for r in read(catalog)["images"] if r.get("publication") == "publish"}
            bindings = {r["url"]: images[r["image_id"]] for r in read(routes)["bindings"]
                        if r["kind"] == "url" and r["image_id"] in images}
        else:
            issues.append("missing_image_catalog")
    exclude = exclusions()
    observed = {x["url"]: x for x in inventory if x.get("url")}
    work, pairs = {}, {}
    for slot in snapshot["slots"]:
        url = slot["url"]
        name = url.rsplit("/", 1)[-1]
        match = PAIR.fullmatch(name)
        if match:
            pairs.setdefault(match[1], set()).add(slot["role"])
        asset = observed.get(url, {})
        record = bindings.get(url)
        digest = asset.get("original_sha256")
        hashes = original_hashes(asset, png_dir)
        if asset.get("mode") in ("archive", "missing") or asset.get("source") == "archive" or (digest and not hashes):
            state = "refetch"
        elif hashes.intersection(exclude):
            state = "excluded"
        elif not record:
            state = "review" if digest else "collect"
        elif not digest:
            state = "bound_unverified"
        elif record.get("source_png_sha256") not in hashes:
            state = "source_changed"
        else:
            state = "matched"
        row = work.setdefault(url, dict(url=url, paths=[], state=state, original_sha256=digest,
                                        binding=record["id"] if record else None))
        row["paths"].append(slot["path"])
    unpaired = sorted(key for key, roles in pairs.items() if len(roles) == 1)
    if unpaired:
        issues.append("check_unpaired_campaigns")
    pending = [r for r in work.values() if r["state"] not in ("matched", "bound_unverified", "excluded")]
    popups = []
    for row in work.values():
        if "/img/landing/" not in row["url"] or row["state"] in ("matched", "excluded"):
            continue
        pair = PAIR.fullmatch(row["url"].rsplit("/", 1)[-1])
        banner = BASE + "img/banner/home_bnr_" + pair[1] if pair else None
        popups.append(dict(row, banner_bound=banner in bindings, action="verify_popup_binding"))
    summary = dict(captured_at_utc=stamp, input_issues=issues, observed=len(work),
                   states=dict(Counter(r["state"] for r in work.values())), pending=len(pending),
                   unpaired=unpaired, popup_checks=len(popups), auto_publish=False)
    out.mkdir(parents=True, exist_ok=True)
    report = dict(summary=summary, input_sha256=snapshot["input_sha256"], rows=list(work.values()))
    (out/"home_ads.json").write_text(json.dumps(report, indent=2, ensure_ascii=False)+"\n", encoding="utf8")
    (out/"popup_followup.json").write_text(json.dumps(dict(schema=1, tasks=popups),
        indent=2, ensure_ascii=False)+"\n", encoding="utf8")
    # Include already bound routes too, to detect content replaced at the same URL.
    (out/"home_ads_urls.jsonl").write_text("".join(json.dumps(r)+"\n" for r in observations(snapshot)), encoding="utf8")
    if issues or pending:
        print("Home ads:", issues, len(pending), "pending;", out/"home_ads.json")
    return summary


if __name__ == "__main__":
    import argparse
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--capture-dir", type=Path, action="append", required=True)
    parser.add_argument("--root", type=Path, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--inventory", type=Path, help="observed_images index.json with sibling png/")
    args = parser.parse_args()
    source = args.inventory
    print(json.dumps(audit(args.root, args.out, project(args.capture_dir),
                           read(source) if source else (),
                           png_dir=source.parent/"png" if source else None), indent=2))
