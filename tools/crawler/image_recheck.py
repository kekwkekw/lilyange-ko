"""Reconcile an OCR inventory with observed references, even when no PNG changed.

Purely offline. The output is a review list, never permission to publish. Keep
all observed URL bindings while grouping the artwork by dimensions and pixels.
"""
from collections import defaultdict
from pathlib import Path
import argparse
import hashlib
import json
import re

JP = re.compile("[ぁ-ゖァ-ヺ一-鿿]")
BADGE_NAME = re.compile(r"namecard/badge[0-9]{6}(?:_[0-9]+)?(?:\.png)?", re.I)
DISPLAY = re.compile(
    r"^(?:help/|chapter/(?:(?:event)?chapter|stage)[^/]*(?:mainvisual|banner|logo)|"
    r"(?:landing|banner|mexchange|mloginbonus|mloginpass|news)/|mshop/shopset|"
    r"mgacha/\d+/(?:banner(?:_logo)?|logo)(?:[._]|$))",
    re.I,
)
SHA = re.compile("[0-9a-f]{64}")
CURRENT = {"same_pixels", "same_png", "phrase"}


def pixels(row):
    return row["width"], row["height"], row["rgba"]


def conflict(row, decision):
    """Require strong evidence on a *single* OCR line, not two separate maxima."""
    return decision == "no_japanese_seen" and any(
        line["confidence"] >= 0.90 and len(JP.findall(line["text"])) >= 2
        for line in row.get("ocr", ())
    )


def likely_display(row):
    """Low-OCR banners and guides are important. Portrait reuse alone is not text evidence."""
    return BADGE_NAME.fullmatch(row["name"]) or DISPLAY.search(row["name"]) or any(
        line["confidence"] >= 0.65 and len(JP.findall(line["text"])) >= 2
        for line in row.get("ocr", ())
    )


def _decisions():
    return json.loads(Path(__file__).with_name("image_exclusions.json").read_bytes())


def exclusions():
    return {k: v for k, v in _decisions().items() if SHA.fullmatch(k)}


def prior_reviews():
    """Old artwork decisions are review evidence, not source-level exclusions."""
    return _decisions().get("_prior_review_only", {})


def approved_routes(rows, local, root, author, registry):
    """Find physically present approved artwork independently of the guessed runtime key.

    Require an accepted author record, the exact original bytes and dimensions,
    and one deployed target with matching metadata and bytes. A device cache
    alias also needs the approved ID on an actual, identical inventory sibling.
    No path is inferred or authorized by this check.
    """
    def matches(path, digest):
        return path.is_file() and hashlib.sha256(path.read_bytes()).hexdigest() == digest

    records = defaultdict(list)
    for entry in author:
        if (entry.get("publication") == "publish" and entry.get("review_status") == "accepted"
                and entry.get("source_png_sha256") and entry.get("id")):
            records[entry["source_png_sha256"]].append(entry)
    routes = defaultdict(list)
    for key, value in registry.items():
        routes[Path(value["file"]).name].append((key, value))
    siblings = defaultdict(set)
    for row in rows:
        digest = row.get("original_sha256")
        if digest in records:
            siblings[digest, pixels(row)].add(row["asset_id"])

    verified = {}
    result = {}
    for row in rows:
        digest = row.get("original_sha256")
        if (row["state"] != "check" or row["source"] == "archive"
                or digest not in records):
            continue
        for entry in records[digest]:
            size = [row["width"], row["height"]]
            identity = entry["id"]
            if entry.get("size") != size:
                continue
            if identity != row["asset_id"] and not (
                row["source"] == "device" and identity in siblings[digest, pixels(row)]
            ):
                continue
            if not matches(local / row["ref"], digest):
                continue
            if identity not in verified:
                author_png = root / entry["file"]
                sha = entry["sha256"]
                paths = []
                if matches(author_png, sha):
                    for key, runtime in routes.get(author_png.name, ()):
                        if (runtime.get("sha256") == sha
                                and [runtime.get("width"), runtime.get("height")] == size
                                and matches(root / "translations/ko" / runtime["file"], sha)):
                            paths.append(key)
                verified[identity] = sorted(paths)
            if verified[identity]:
                result[row["asset_id"]] = dict(
                    approved_id=identity, original_sha256=digest, size=size,
                    approved_paths=verified[identity], review="approved_route_only",
                    match="same_id" if identity == row["asset_id"] else "indexed_device_alias",
                )
                break
    return result


def review(rows, decisions, observations=(), *, excluded=None, layers=None):
    """Annotate a copy of inventory rows. Do not invent an asset by numeric ID.

    Unresolved URL-only observations do not prove a pixel match. A second URL
    may reactivate the same artwork only when both original files were indexed
    or a download record supplies the exact same wire digest.
    """
    excluded = exclusions() if excluded is None else excluded
    layers = set() if layers is None else layers
    routes = defaultdict(set)
    wire = defaultdict(set)
    for item in observations:
        url = item["url"]
        routes[url].add((item.get("endpoint", ""), item.get("path", "")))
        h = item.get("wire_sha256")
        if h and SHA.fullmatch(h):
            wire[url].add(h)
    by_wire = defaultdict(set)
    for url, hashes in wire.items():
        if len(hashes) == 1:
            by_wire[next(iter(hashes))].add(url)

    records = []
    groups = defaultdict(list)
    sprites = defaultdict(set)
    for item in rows:
        row = dict(item)
        if row["source"] == "apk":
            sprites[row["name"], row["width"], row["height"]].add(row["rgba"])
        url = row.get("url")
        active = set()
        if url in routes and (not wire[url] or wire[url] == {row.get("wire_sha256")}):
            active.add(url)
        if row.get("wire_sha256"):
            active.update(by_wire.get(row["wire_sha256"], ()))
        if row["source"] != "archive" and url:
            active.add(url)
        if active:
            row["observed_urls"] = sorted(active)
            row["observed_routes"] = sorted({pair for x in active for pair in routes.get(x, ())})
        groups[pixels(row)].append(row)
        records.append(row)

    summary = []
    for group in groups.values():
        urls = sorted({u for r in group for u in r.get("observed_urls", ())})
        blocked = sorted({excluded[h] for r in group
                          if (h := r.get("original_sha256")) in excluded})
        mapped = {r["url"] for r in group if r.get("url") and r["state"] in CURRENT}
        # A PNG can be re-encoded on the wire. Only an actually observed,
        # indexed alias with identical dimensions and RGBA can revive it.
        alias_urls = sorted({
            r["url"] for r in group
            if r.get("url") in routes and r.get("url") in r.get("observed_urls", ())
            and r["state"] in {"archive", "check"} and r["url"] not in layers
            and r["asset_id"] not in decisions
        } - mapped)
        for row in group:
            reasons = []
            if row["source"] == "apk":
                siblings = sprites[row["name"], row["width"], row["height"]]
                if len(siblings) > 1:
                    row["sprite_key_collision"] = len(siblings)
            if blocked:
                row["excluded_sources"] = blocked
                continue
            if row["source"] == "archive":
                if not likely_display(row):
                    continue
                if not row.get("observed_urls"):
                    if not alias_urls:
                        continue
                    row["observed_urls"] = alias_urls
                    row["observed_routes"] = sorted({pair for u in alias_urls for pair in routes[u]})
                    reasons.append("observed_pixel_alias")
                row["source"] = "reactivated"
            if row["state"] in CURRENT and not (set(row.get("observed_urls", ())) - mapped):
                continue
            if row.get("url") in layers:
                continue
            decision = decisions.get(row["asset_id"])
            if conflict(row, decision):
                reasons.append("ocr_conflicts_with_no_japanese")
            # Tiny lettering is often misread. Matching pixels elsewhere do not
            # establish that this specific sprite key works in the mission list.
            if (row["source"] == "apk" and re.search(r"_defaulticon[0-9]*$", row["name"], re.I)
                    and row["state"] not in CURRENT):
                reasons.append("default_icon_needs_review")
            if (BADGE_NAME.fullmatch(row["name"]) and not row.get("approved_route")
                    and row["state"] not in CURRENT):
                reasons.append("character_badge_needs_review")
            if row["source"] == "reactivated" or (
                row.get("mode") == "archive" and row.get("observed_urls") and likely_display(row)
            ):
                reasons.append("archive_referenced_again")
            if row["state"] in CURRENT and set(row.get("observed_urls", ())) - mapped:
                reasons.append("unmapped_wire_alias")
            if (row.get("observed_urls") and DISPLAY.search(row["name"])
                    and decision is None and row["state"] in {"check", "archive"}):
                reasons.append("observed_display_reference")
            if (row["source"] == "device" and row["state"] == "check"
                    and not decision and not row.get("approved_route")
                    and DISPLAY.search(row["name"]) and not urls and not mapped):
                reasons.append("device_display_without_url")
            if reasons:
                if row.get("sprite_key_collision"):
                    reasons.append("sprite_key_collision")
                row["review_reasons"] = reasons
                summary.append(dict(asset_id=row["asset_id"], name=row["name"],
                                    reasons=reasons, urls=urls, source=row["source"],
                                    prior=decision))
    return records, summary


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("inventory", type=Path, help="image_inventory all.json")
    parser.add_argument("decisions", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument("observations", type=Path, nargs="*", help="obs/urls.jsonl")
    args = parser.parse_args()
    obs = (json.loads(line) for f in args.observations
           for line in f.read_text("utf8").splitlines() if line)
    _, summary = review(json.loads(args.inventory.read_bytes()),
                        json.loads(args.decisions.read_bytes()), obs)
    args.out.parent.mkdir(parents=True, exist_ok=True)
    args.out.write_text(json.dumps(summary, ensure_ascii=False, indent=2) + "\n", "utf8")


if __name__ == "__main__":
    main()
