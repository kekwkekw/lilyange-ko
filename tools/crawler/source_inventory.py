"""Reconcile a pinned run, device file inventories, and public reference evidence.
No network access, no account data, no URL synthesis, no publication.
"""
from collections import Counter, defaultdict
from pathlib import Path
import argparse
import hashlib
import json
import re

if __package__:
    from . import community_roster as community
else:
    import community_roster as community

ORIGIN = "https://lilyange.webaccel.saikyo.biz/"
DEVICE = "/sdcard/Android/data/jp.co.fanzagames.lilyange"
IMAGE = re.compile(r"img/[A-Za-z0-9_+.-]+(?:/[A-Za-z0-9_+.-]+)*")
FEATURED = {"banner", "bgm", "chapter", "landing", "mexchange", "mgacha", "mloginbonus",
            "mloginpass", "mshop", "help", "news", "panelmission", "stamp", "uiskin"}
PROBES = ("cdn_probe_results.json", "cdn_followup_results.json", "cdn_edge_results.json")


def read(path, default=None):
    return json.loads(path.read_bytes()) if path.is_file() else default


def lines(path):
    if path.is_file():
        with path.open("rb") as f:
            for line in f:
                if line.strip():
                    yield json.loads(line)


def dump(path, rows):
    with path.open("w", encoding="utf8", newline="\n") as f:
        for row in rows:
            f.write(json.dumps(row, ensure_ascii=False) + "\n")


def valid(path):
    stem = re.sub(r"_v=[0-9]{1,14}$", "", path)
    return bool(IMAGE.fullmatch(stem)) and not any(x in (".", "..") for x in stem.split("/"))


def relative(url):
    if isinstance(url, str) and url.startswith(ORIGIN):
        path = url[len(ORIGIN):]
        if valid(path):
            return path


def read_device(device):
    files = defaultdict(dict)
    if device is None:
        return files
    if device.is_dir():
        device = device / "a90-sha.txt"
    with device.open(encoding="utf-8-sig") as f:
        for line in f:
            digest, name = line.strip().split(None, 1)
            if not re.fullmatch("[0-9a-f]{64}", digest):
                raise ValueError("bad device digest")
            for label, suffix in (("orig", ""), ("mod", ".mod")):
                prefix = DEVICE + suffix + "/files/assets/res/"
                if name.startswith(prefix) and valid(name[len(prefix):]):
                    path = name[len(prefix):]
                    if files[path].setdefault(label, digest) != digest:
                        raise ValueError("conflicting file in one device snapshot")
                    break
            else:
                raise ValueError("unexpected device path")
    return files


def index_device(folders, output):
    """Hash only regular image cache files in already copied app-specific img roots."""
    rows = []
    for root, suffix in zip(folders, ("", ".mod"), strict=True):
        if root.name != "img" or not root.is_dir() or root.is_symlink():
            raise ValueError("expected an img folder per application")
        count = len(rows)
        for f in sorted(root.rglob("*")):
            if not f.is_file() or f.is_symlink() or not f.resolve().is_relative_to(root.resolve()):
                continue
            name = "img/" + f.relative_to(root).as_posix()
            if not valid(name):
                raise ValueError("unexpected filename in img folder")
            with f.open("rb") as fp:
                digest = hashlib.file_digest(fp, "sha256").hexdigest()
            rows.append(f"{digest}  {DEVICE}{suffix}/files/assets/res/{name}\n")
        if len(rows) == count:
            raise ValueError("empty img folder")
    with output.open("x", encoding="utf8", newline="\n") as fp:
        fp.writelines(rows)


def evidence(folder):
    if not folder:
        return {}, [], []
    if not any((folder / x).is_file() for x in (*PROBES, "a90_cache_audit.json", "a90_capture_urls.json")):
        raise ValueError("no recognized evidence in report folder")
    cache = read(folder / "a90_cache_audit.json", {})
    capture = read(folder / "a90_capture_urls.json", {}).get("urls", [])
    rows = []
    for file in PROBES:
        for item in read(folder / file, []):
            path = relative(item.get("url"))
            if not path:
                continue
            status = item.get("http_status", item.get("status"))
            kind = item.get("format") or item.get("kind")
            state = ("empty" if item.get("bytes") == 0 and status == 200 else
                     "png" if status == 200 and kind == "plain_png" else
                     "other_image" if status == 200 and kind in ("aes_cbc_png", "aes_png") else
                     "unavailable" if status == 404 else "other")
            rows.append((path, dict(report=file, status=status, state=state)))
    return cache, capture, rows


def images(run, cdn, device, reports, prior=(), device_png=()):
    files = read_device(device)
    cache, urls, samples = evidence(reports)
    sources = defaultdict(set)
    routes = defaultdict(list)
    revisions = defaultdict(set)
    cache_hints = defaultdict(set)
    bindings = defaultdict(set)
    for f in ("urls.jsonl", "shop_urls.jsonl"):
        for item in lines(run / "local/obs" / f):
            path = relative(item.get("url"))
            if path:
                sources[path].add("observed")
    for url in urls:
        path = relative(url)
        if path:
            sources[path].add("supplement")
    # A split delta's local/obs/current_urls may contain earlier sessions.
    current = next((f for f in (run / "now/urls.jsonl", run / "local/obs/current_urls.jsonl",
                                 run / "local/obs/urls.jsonl") if f.is_file()), None)
    latest = {}
    for row in lines(current) if current else ():
        path = relative(row.get("url"))
        if path:
            sources[path].add("current_capture")
            latest[path] = max(latest.get(path, ""),row.get("last_seen") or "")
    for path, sample in samples:
        routes[path].append(sample)
        sources[path].add("report")
    for item in read(cdn / "bindings/images.json")["bindings"]:
        path = relative(item.get("url"))
        if path:
            sources[path].add("binding")
            bindings[path].add(item["image_id"])
    for item in read(cdn / "translations/ko/display/gacha.json")["routes"].values():
        path = relative(item.get("url"))
        if path:
            sources[path].add("gacha_layer")
    for item in read(run / "local/images/index.json", []) + read(run / "local/extra/combined.json", []):
        path = relative(item.get("url"))
        if not path and item.get("mode") == "device_cache":
            path = "img/" + item["name"]
            guess = "img/" + (item.get("canonical_guess") or item["name"])
            if valid(guess) and guess != path:
                cache_hints[guess].add(path)
        if path and valid(path):
            sources[path].add("local" if item.get("file") else
                              "failed" if item.get("fetch_error") else "no_payload")
            if item.get("original_sha256"):
                revisions[path].add(item["original_sha256"])
    original = {i["id"]: i.get("source_png_sha256")
                for i in read(cdn / "authoring/ko/images/catalog.json")["images"]}
    prior_pixels = {}
    wanted = {original.get(k) for p in revisions.keys() | files.keys()
              for k in bindings.get(p, [])} - {None}
    wanted.update(h for versions in files.values() for h in versions.values())
    wanted.update(h for path in revisions if path in bindings for h in revisions[path])
    for folder in [*prior, run/"local/images/png", run/"local/extra/png", *device_png]:
        from PIL import Image
        for file in folder.glob("*.png"):
            if not file.is_file() or file.is_symlink():
                continue
            with file.open("rb") as f:
                digest = hashlib.file_digest(f,"sha256").hexdigest()
            if digest in wanted and digest not in prior_pixels:
                with Image.open(file) as im:
                    prior_pixels[digest] = (im.size, hashlib.sha256(im.convert("RGBA").tobytes()).hexdigest())
    device_rows = []
    for path in sorted(files.keys() | cache.keys()):
        if not valid(path):
            continue
        # Version suffixes are only hints. Restrict short suffixes to known contexts.
        hints = {path, re.sub(r"_(?:\d{10}|v=\d{1,14})$", "", path)}
        if re.fullmatch(r"img/(?:landing/popup_bnr_\d+|mloginbonus/\d+)_\d{3}", path):
            hints.add(path.rsplit("_", 1)[0])
        candidates = sorted(s for hint in hints for s in (hint, hint + ".png") if s in sources)
        versions = files.get(path, {})
        for candidate in candidates:
            if candidate != path:
                cache_hints[candidate].add(path)
        known = {original.get(k) for k in bindings.get(path, set())} - {None}
        # File bytes change on re-encoding. Compare dimensions and every RGBA byte,
        # including transparent pixels, before requesting a second manual review.
        for folder in device_png:
            file = folder / path.removeprefix("img/")
            if file.is_file() and file.resolve().is_relative_to(folder.resolve()):
                with file.open("rb") as f:
                    if f.read(8) != b"\x89PNG\r\n\x1a\n":
                        continue
                    f.seek(0)
                    digest = hashlib.file_digest(f,"sha256").hexdigest()
                if digest in versions.values() and digest not in prior_pixels:
                    with Image.open(file) as im:
                        prior_pixels[digest] = (im.size, hashlib.sha256(im.convert("RGBA").tobytes()).hexdigest())
        targets = {prior_pixels[h] for h in known if h in prior_pixels}
        same = [k for k,v in versions.items() if v not in known and prior_pixels.get(v) in targets]
        pixels_known = all(v in prior_pixels for v in versions.values())
        device_rows.append(dict(path=path, sha256=versions, report_kinds={
            k: "png" if v == "plain_png" else "other" for k,v in
            cache.get(path, {}).get("kinds", {}).items() if k in ("orig", "mod")},
            distinct_content=len(set(versions.values())) > 1,
            distinct_pixels=len({prior_pixels[v] for v in versions.values()}) > 1
                            if pixels_known and len(versions)>1 else None,
            binding_source_match=[k for k,v in versions.items() if v in known],
            binding_same_pixels=same,
            verify_content=bool(known and versions and not known.intersection(versions.values()) and not same),
            possible_paths=candidates, auto_bind=False))
    records = []
    for path, tags in sorted(sources.items()):
        observations = routes[path]
        verified = any(x["state"] in {"png","other_image"} for x in observations)
        category = path.split("/")[1]
        alternate = path.removesuffix(".png") if path.endswith(".png") else path + ".png"
        approved = {original.get(k) for k in bindings[path]}
        changed = revisions[path] - approved
        pixel_match = bool(changed and changed <= prior_pixels.keys()
                           and {prior_pixels[h] for h in changed} <= {prior_pixels.get(h) for h in approved})
        state = ("conflicting_reports" if verified and any(x["state"]=="unavailable" for x in observations)
                 else "observed_unavailable" if not verified and observations
                 and all(x["state"]=="unavailable" for x in observations)
                 else "available_after_failure" if verified and "failed" in tags and "local" not in tags
                 else "fetch_failed" if "failed" in tags and "local" not in tags
                 else "bound_same_pixels" if bindings[path] and pixel_match
                 else "recheck_binding" if bindings[path] and changed
                 else "bound" if tags & {"binding","gacha_layer"}
                 else "local_review" if "local" in tags
                 else "reported_available" if verified and tags != {"report"}
                 else "reported_only" if tags == {"report"}
                 else "cache_candidate" if cache_hints[path]
                 else "missing_local")
        records.append(dict(path=path, category=category, evidence=sorted(tags), samples=observations,
                            captured_at=latest.get(path) or None,
                            previous_sha256=sorted(revisions[path]), bindings=sorted(bindings[path]),
                            observed_alternate=alternate if alternate in sources else None,
                            possible_cache=sorted(cache_hints[path]),
                            state=state, ui_priority=category in FEATURED, auto_bind=False))
    return records, device_rows


def merge_book(roster, observations):
    # A folder label can denote a costume, rarity or event rather than an in-game name.
    books = defaultdict(set)
    dates = defaultdict(str)
    slots = defaultdict(lambda: defaultdict(set))
    for entry in observations:
        cid = str(entry.get("character_id") or "")
        if not cid or entry.get("endpoint") != "/character_book_index":
            continue
        dates[cid] = max(dates[cid],entry.get("last_seen") or "")
        field = entry.get("path_pattern")
        if field == "characters_book[*].chara_name" and entry.get("source_jp"):
            books[cid].add(entry["source_jp"])
        elif field == "characters_book[*].character_info[*].text" and entry.get("info_type"):
            slots[cid][entry["category"]].add(entry["info_type"])
    for entry in roster:
        cid = entry["game_id"]
        entry.update(book_names=sorted(books[cid]), book_file_time=dates[cid],
                     profile_slots=len(slots[cid]["character_profiles"]),
                     voice_slots=len(slots[cid]["character_voice_lines"]))
        entry["display_name"] = (next(iter(books[cid])) if len(books[cid]) == 1 else
                                 entry.get("selected") or entry.get("candidate"))
        entry["display_source"] = "book" if len(books[cid]) == 1 else entry.get("source")


def compare_previous(previous, dest, roster, assets, cached):
    if not (previous / "summary.json").is_file():
        raise ValueError("missing previous Sources summary")
    changes = []
    for name, items, key, fields in (
        ("official_roster", roster, "game_id", ("candidate","variants","name_key","skill","book_names",
                                               "profile_slots","voice_slots")),
        ("images", assets, "path", ("previous_sha256","bindings","state")),
        ("device", cached, "path", ("sha256",)),
        ("characters", list(lines(dest / "characters.jsonl")), "profile_ref",
         ("game_id","name_jp","provisional","reported_date","source_levels")),
    ):
        before = previous / (name + ".jsonl")
        if not before.is_file() or not items:
            continue
        old = {x[key]: x for x in lines(before) if x.get(key)}
        for x in items:
            if not x.get(key):
                continue
            prev = old.get(x[key])
            diff = [f for f in fields if not prev or x.get(f) != prev.get(f)]
            if name=="official_roster" and prev:
                diff.extend(f for f in ("event_names","display_name","display_source")
                            if f in prev and prev[f]!=x.get(f))
            if diff:
                changes.append(dict(source=name, id=x[key], change="changed" if prev else "first_seen",
                                    fields=diff, auto_publish=False))
        # Disappearance from a sample does not mean removal from the game.
    dump(dest / "changes.jsonl", changes)
    return dict(Counter(x["source"] for x in changes))


def check_decisions(inventory, assets, cdn):
    """Cross-check legacy OCR lanes with the actual ordinary and layered source hashes."""
    paths = defaultdict(set)
    by_path = {x["path"]: x["bindings"] for x in assets}
    for row in assets:
        for name in row["possible_cache"]:
            paths[name].add(row["path"])
    catalog = {x["id"]:x for x in read(cdn/"authoring/ko/images/catalog.json")["images"]}
    layers = defaultdict(list)
    for layer in read(cdn/"translations/ko/display/gacha.json")["routes"].values():
        if path := relative(layer.get("url")):
            layers[path].append(layer)
    for row in lines(inventory):
        lane = row.get("lane")
        if lane not in ("04_source_changed","07_unreviewed","08_gacha_layers"):
            continue
        name = "img/" + row["name"]
        digest = row.get("original_sha256")
        size = [row.get("width"),row.get("height")]
        candidates = paths[name] | {name}
        if path := relative(row.get("url")):
            candidates.add(path)
        found = []
        for path in sorted(candidates):
            for layer in layers[path]:
                if (digest and layer.get("sourcePng") == digest and layer.get("size") == size and
                        row.get("rgba") and row["rgba"] == layer.get("rgba") and
                        (not layer.get("revision") or name == path or name == path + "_" + str(layer["revision"]))):
                    found.append(dict(path=path, kind="gacha_layer", id=layer["id"], sub=layer["sub"]))
            for key in by_path.get(path, []):
                entry = catalog[key]
                if (digest and entry.get("source_png_sha256") == digest and entry.get("size") == size
                        and entry.get("publication") == "publish"):
                    found.append(dict(path=path, kind="direct", id=key))
        state = "inspect" if not found else "ambiguous" if len(found) > 1 else found[0]["kind"]
        yield dict(asset_id=row["asset_id"], name=name, lane=lane, state=state,
                   matches=found, sha256=digest, auto_bind=False)


def reconcile(run, cdn, dest, *, future=None, device=None, reports=None, positions=None, prior=(),
              previous=None, device_png=(), inventory=None):
    official = run / "official/runs/refresh-01"
    dest.mkdir(parents=True, exist_ok=False)
    assets, cached = images(run, cdn, device, reports, prior, device_png)
    dump(dest / "images.jsonl", assets)
    dump(dest / "device.jsonl", cached)
    conflicts = [x for x in cached if x["distinct_content"]]
    dump(dest / "device_variants.jsonl", conflicts)
    dump(dest / "device_recheck.jsonl", (x for x in cached if x["verify_content"]))
    dump(dest / "report_only.jsonl", (x for x in assets if x["state"] == "reported_only"))
    priority = [x for x in assets if x["ui_priority"] and x["state"] in
                {"conflicting_reports", "recheck_binding", "missing_local","fetch_failed","cache_candidate",
                 "reported_available", "available_after_failure"}]
    priority.sort(key=lambda x: ("supplement" not in x["evidence"], "current_capture" not in x["evidence"], x["path"]))
    dump(dest / "image_review.jsonl", priority)
    lookup = {x["path"]:x for x in assets}
    # A sample can supersede a previous absence. It cannot approve a graphic or a lookup key.
    recovery = [x for x in assets if x["state"] in {"reported_available","available_after_failure"}
                or (x["state"] in {"observed_unavailable","fetch_failed"} and
                    any(s["state"] in {"png","other_image"} for s in
                        lookup.get(x["observed_alternate"],{}).get("samples", [])))]
    dump(dest / "recovery_review.jsonl", recovery)
    roster = list(community.official_roster(official, cdn))
    merge_book(roster, lines(run / "local/obs/texts.jsonl"))
    book = {r["game_id"]:r["book_names"] for r in roster if r["book_names"]}
    dump(dest / "official_roster.jsonl", roster)
    gaps = [x for x in roster if x["name_key"] not in {"literal","exact"} or x["skill"] != "success"
            or len(x["book_names"]) != 1 or not x["profile_slots"] or not x["voice_slots"]]
    dump(dest / "roster_gaps.jsonl", gaps)
    result = dict(auto_publish=False, scope="source comparison", paths=len(assets),
                  input_sha256={p.name:hashlib.sha256(p.read_bytes()).hexdigest()
                                for p in ([device] if device and device.is_file() else []) +
                                ([reports / x for x in (*PROBES,"a90_cache_audit.json","a90_capture_urls.json")
                                  if (reports / x).is_file()] if reports else [])},
                  no_payload_history=sum("no_payload" in x["evidence"] for x in assets),
                  no_payload=sum("no_payload" in x["evidence"] and not x["previous_sha256"] for x in assets),
                  status=dict(Counter(x["state"] for x in assets)), ui_review=len(priority),
                  device_paths=sum(bool(x["sha256"]) for x in cached), device_variants=len(conflicts),
                  device_same_pixels=sum(bool(x["binding_same_pixels"]) for x in cached),
                  device_recheck=sum(x["verify_content"] for x in cached), recovery_review=len(recovery),
                  official_names=dict(Counter(x["name_key"] for x in roster)), roster_gaps=len(gaps),
                  book_ids=len(book), profile_ids=sum(bool(x["profile_slots"]) for x in roster),
                  voice_ids=sum(bool(x["voice_slots"]) for x in roster),
                  supplement_only=sum("supplement" in x["evidence"] and "observed" not in x["evidence"]
                                      for x in assets),
                  report_samples=sum(len(x["samples"]) for x in assets),
                  review_only=True, community="not_supplied")
    categories = {}
    for x in assets:
        c = categories.setdefault(x["category"], Counter())
        c["paths"] += 1
        c["with_alternate"] += int(bool(x["observed_alternate"]))
        for sample in x["samples"]:
            c[sample["state"]] += 1
    result["categories"] = categories
    if inventory:
        if not inventory.is_file():
            raise ValueError("missing image handoff inventory")
        decisions = list(check_decisions(inventory, assets, cdn))
        dump(dest / "image_decisions.jsonl", decisions)
        result["image_decisions"] = dict(Counter(x["state"] for x in decisions))
    if positions:
        if not positions.is_file():
            raise ValueError("missing recalculated positions")
        changed = [{k: x.get(k) for k in ("script","position","source_sha256","line_hash")}
                   for x in lines(positions) if x["status"] == "guard_changed"]
        result["guard_changed"] = len(changed)
        dump(dest / "guard_changed.jsonl", changed)
        partial = positions.parent.parent / "partial.jsonl"
        if partial.is_file():
            rows = list(lines(partial))
            pending = [x for x in rows if x["state"] != "resolved_api"]
            result["partial_display"] = dict(routes=len(rows), pending=len(pending),
                                             texts=len({x["source_sha256"] for x in pending}))
            dump(dest / "partial_routes.jsonl", pending)
    if future:
        try:
            summary, rows = community.compare(future, official, cdn)
        except (OSError, ValueError, KeyError, TypeError, IndexError, AttributeError) as exc:
            # Reference schema drift must not discard a valid official collection.
            result["community"] = dict(status="invalid_reference", error=type(exc).__name__)
            future = None
    if future:
        for row in rows:
            names = book.get(row["game_id"], [])
            row["book_names"] = names
            row["book_match"] = (None if not names else
                                 {community.norm(x) for x in names} == {community.norm(row["name_jp"])})
        summary["book_match"] = dict(Counter("unobserved" if x["book_match"] is None else
                                              "match" if x["book_match"] else "conflict" for x in rows))
        gear = summary.pop("equipment")
        summary["equipment_rows"] = len(gear)
        result["community"] = summary
        dump(dest / "characters.jsonl", rows)
        dump(dest / "character_review.jsonl", (x for x in rows if
             x["relation"] != "same_label" or x["name_key"] == "review" or
             x["provisional"] or x["book_match"] is not True or x["official_skill"] != "success"))
        dump(dest / "equipment_reference.jsonl", gear)
    result["changes"] = compare_previous(previous, dest, roster, assets, cached) if previous else None
    (dest / "summary.json").write_text(json.dumps(result, ensure_ascii=False, indent=2), encoding="utf8")
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("run","cdn","dest","future","device","reports","positions","previous","inventory"):
        parser.add_argument("--"+name, type=Path, required=name in {"run","cdn","dest"})
    parser.add_argument("--prior", type=Path, action="append", default=[])
    parser.add_argument("--device-png", type=Path, action="append", default=[])
    parser.add_argument("--app-images", type=Path, nargs=2, metavar=("ORIGINAL_IMG","MOD_IMG"))
    args = parser.parse_args()
    roots = args.app_images
    del args.app_images
    if roots:
        if args.device or roots[0].resolve() == roots[1].resolve():
            parser.error("use two distinct img roots without --device")
        args.device = args.dest.with_name(args.dest.name + "-device.txt")
        index_device(roots, args.device)
        args.device_png.extend(roots)
    summary = reconcile(**vars(args))
    print("paths", summary["paths"], "variants", summary["device_variants"], "UI review", summary["ui_review"])
