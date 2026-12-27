"""Offline reconciliation of public shop tiles, independent of OCR and login passes."""
from collections import Counter
from datetime import datetime, timedelta, timezone
import argparse
import json
from pathlib import Path
import re

if __package__:
    from .home_ads import BASE, contract, original_hashes, read, timestamp, exclusions
    from .event_coverage import records
else:
    from home_ads import BASE, contract, original_hashes, read, timestamp, exclusions
    from event_coverage import records

PREFIX = BASE + "img/mshop/"
TILE = re.compile(r"shopset[0-9]{1,12}\.png")
CACHE = re.compile(r"(shopset[0-9]{1,12})(?:_[0-9]{1,14})?(?:\.png)?")
FIELD = "shop_canvas.shop_list2[*].m_shop_item[*].image_url"


def tile(value):
    if not isinstance(value, str):
        return None
    path = value.split("?", 1)[0]
    if path.startswith(("img/", "/img/")):
        path = BASE + path.lstrip("/")
    if path.startswith(PREFIX) and TILE.fullmatch(path[len(PREFIX):]):
        return path


def cache(folder):
    if folder is None:
        return {}
    folder = Path(folder)
    if not folder.is_dir() or folder.is_symlink():
        raise ValueError("expected an mshop cache directory")
    return {f.name: contract.digest(f.read_bytes()) for f in sorted(folder.iterdir())
            if CACHE.fullmatch(f.name) and not f.is_symlink() and f.is_file()}


def project(dirs, before=None, after=None):
    """Keep only the newest validated store response and actual cache file evidence."""
    if before and (not after or Path(before).resolve() == Path(after).resolve()):
        raise ValueError("separate before and after caches required")
    latest = None
    invalid = 0
    for folder in map(Path, dirs):
        selection = folder / "latest_input.json"
        allowed = read(selection)["sha256"] if selection.is_file() else None
        for f in folder.glob("shop_index*.sanitized.json"):
            if allowed is not None and f.name not in allowed:
                continue
            try:
                cap = contract.read_capture(f)
                digest = cap["input_sha256"]
                if cap["endpoint"] != "/shop_index" or (allowed is not None and allowed[f.name] != digest):
                    raise ValueError("wrong shop input")
                key = timestamp(cap["captured_at_utc"]), digest
                if latest is None or key > latest[0]:
                    latest = key, cap["payload"]
            except (KeyError, TypeError, ValueError):
                invalid += 1
    issues = []
    urls = set()
    when = ""
    if invalid:
        issues.append("invalid_shop_input")
    if latest:
        (time, _), payload = latest
        when = time.isoformat()
        canvas = payload.get("shop_canvas") if isinstance(payload, dict) else None
        for group in records(canvas.get("shop_list2")) if isinstance(canvas, dict) else ():
            for item in records(group.get("m_shop_item")):
                url = tile(item.get("image_url"))
                if url:
                    urls.add(url)
                elif "shopset" in str(item.get("image_url", "")):
                    issues.append("unknown_shop_format")
        if not urls:
            issues.append("no_shop_tiles")
    else:
        issues.append("no_shop_index")
    old, current = cache(before), cache(after)
    if before is None:
        issues.append("missing_before_cache")
    if not current:
        issues.append("missing_after_tiles")
    if old.keys() - current.keys():
        issues.append("cache_entries_disappeared")
    changes = {}
    for name, digest in current.items():
        url = PREFIX + CACHE.fullmatch(name)[1] + ".png"
        if old.get(name) == digest and url not in urls:
            continue
        changes.setdefault(url, []).append(digest)
    return dict(captured_at_utc=when, urls=sorted(urls), cache_candidates=changes,
                paired=before is not None and after is not None, issues=sorted(set(issues)))


def observations(snapshot):
    for url in sorted(set(snapshot["urls"]) | set(snapshot["cache_candidates"])):
        if not url or tile(url) != url:
            raise ValueError("invalid shop tile")
        observed = url in snapshot["urls"]
        ts = snapshot["captured_at_utc"] if observed else ""
        yield dict(url=url, endpoint="/shop_index" if observed else "device_cache",
                   path=FIELD if observed else "mshop/cache_candidate", first_seen=ts, last_seen=ts)


def audit(root, out, snapshot, inventory=(), *, png_dir=None, campaign=None, now=None, cache_png=None):
    issues = list(snapshot["issues"])
    when = snapshot["captured_at_utc"]
    if when and not timedelta(minutes=-5) <= (now or datetime.now(timezone.utc)) - timestamp(when) <= timedelta(hours=24):
        issues.append("renew_shop_index")
    if campaign and campaign["state"] != "observed_after_notice":
        issues.append("revisit_shop_after_notice")
    catalog = root / "authoring/ko/images/catalog.json"
    routes = root / "bindings/images.json"
    approved = {}
    if catalog.is_file() and routes.is_file():
        author = {r["id"]: r["source_png_sha256"] for r in read(catalog)["images"]
                  if r.get("publication") == "publish" and r.get("review_status") == "accepted" and r.get("source_png_sha256")}
        approved = {r["url"]: author[r["image_id"]] for r in read(routes)["bindings"]
                    if r.get("kind") == "url" and r["image_id"] in author}
    assets = {r["url"]: r for r in inventory if tile(r.get("url"))}
    excluded = exclusions()
    rows = []
    for obs in observations(snapshot):
        url = obs["url"]
        raw = snapshot["cache_candidates"].get(url, [])
        asset = assets.get(url, {})
        hashes = original_hashes(asset, png_dir) if asset.get("mode") == "live" and asset.get("file") and png_dir else set()
        if not hashes:
            state = "refetch"
        elif raw and not {(cache_png or {}).get(d, d) for d in raw}.issubset(hashes | {asset.get("wire_sha256")}):
            state = "cache_mismatch" if all(d in (cache_png or {}) for d in raw) else "cache_unverified"
        elif hashes.intersection(excluded):
            state = "excluded"
        elif url not in approved:
            state = "review"
        else:
            state = "matched" if approved[url] in hashes else "source_changed"
        rows.append(dict(url=url, state=state, in_shop_index=url in snapshot["urls"],
                         cache_candidates=len(raw), original_sha256=asset.get("original_sha256")))
    pending = [r for r in rows if r["state"] not in {"matched", "excluded"}]
    summary = dict(captured_at_utc=when, input_issues=issues, campaign=campaign,
                   shop_urls=len(snapshot["urls"]), paired_cache=snapshot["paired"],
                   cache_only=len(set(snapshot["cache_candidates"]) - set(snapshot["urls"])),
                   states=dict(Counter(r["state"] for r in rows)), pending=len(pending),
                   requires_followup=bool(issues or pending), auto_publish=False)
    out.mkdir(parents=True, exist_ok=True)
    (out/"shop_tiles.json").write_text(json.dumps(dict(summary=summary, rows=rows), indent=2)+"\n", encoding="utf8")
    (out/"shop_pending.jsonl").write_text("".join(json.dumps(r)+"\n" for r in pending), encoding="utf8")
    (out/"shop_urls.jsonl").write_text("".join(json.dumps(r)+"\n" for r in observations(snapshot)), encoding="utf8")
    if summary["requires_followup"]:
        print("Shop: revisit limited-time tab or review tiles", issues, len(pending), out/"shop_tiles.json")
    return summary


if __name__ == "__main__":
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--root", type=Path, required=True)
    p.add_argument("--capture-dir", type=Path, action="append", default=[])
    p.add_argument("--before", type=Path)
    p.add_argument("--after", type=Path)
    p.add_argument("--inventory", type=Path)
    p.add_argument("--cache-png", type=Path, help="local/extra/shop_cache_png.json from the same collection")
    p.add_argument("--out", type=Path, required=True)
    a = p.parse_args()
    audit(a.root, a.out, project(a.capture_dir, a.before, a.after),
          read(a.inventory) if a.inventory else (), png_dir=a.inventory.parent/"png" if a.inventory else None,
          cache_png=read(a.cache_png) if a.cache_png else None)
