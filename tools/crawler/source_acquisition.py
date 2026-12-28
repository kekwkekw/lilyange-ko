"""Acquire declared public PNG references before OCR. Keep evidence separate from bindings."""
from collections import defaultdict, Counter
from concurrent.futures import ThreadPoolExecutor
import hashlib
import io
import json
import shutil
from pathlib import Path
import time
from urllib.request import Request, build_opener
from urllib.error import HTTPError
from PIL import Image

if __package__:
    from . import source_inventory as inv
    from .community_roster import NoRedirect
else:
    import source_inventory as inv
    from community_roster import NoRedirect

LIMIT = 24 * 1024 * 1024
PNG = b"\x89PNG\r\n\x1a\n"


def sha(data):
    return hashlib.sha256(data).hexdigest()


def write(file, data):
    tmp = file.with_suffix(".part")
    tmp.write_text(json.dumps(data, ensure_ascii=False, indent=2), encoding="utf8")
    tmp.replace(file)


def info(data):
    if len(data) > LIMIT or not data.startswith(PNG):
        raise ValueError("not a PNG in scope")
    with Image.open(io.BytesIO(data)) as im:
        if im.format != "PNG" or im.width*im.height > 24000000 or getattr(im, "n_frames", 1) != 1:
            raise ValueError("unexpected PNG")
        im.verify()
    with Image.open(io.BytesIO(data)) as im:
        return dict(width=im.width, height=im.height, rgba=sha(im.convert("RGBA").tobytes()),
                    original_sha256=sha(data))


def references(run, reports, previous=None):
    """No guessed URL, host substitution or implicit ID expansion."""
    found = defaultdict(set)
    past = {}
    for row in inv.lines(previous/"images.jsonl") if previous else ():
        if inv.valid(row["path"]):
            past[row["path"]] = row["state"]
            found[row["path"]].add("prior")
    _, urls, samples = inv.evidence(reports)
    for url in urls:
        if path := inv.relative(url):
            found[path].add("supplement")
    for path, sample in samples:
        found[path].add("report_"+sample["state"])
    for file in ("urls.jsonl","shop_urls.jsonl","current_urls.jsonl"):
        for item in inv.lines(run/"local/obs"/file):
            if path := inv.relative(item.get("url")):
                found[path].add("observed")
                if file in ("current_urls.jsonl","shop_urls.jsonl"):
                    found[path].add("current")
    for item in inv.lines(run/"now/urls.jsonl"):
        if path := inv.relative(item.get("url")):
            found[path].add("current")
    for file in sorted((run/"official/runs/refresh-01").glob("*/**/discovered_urls.json")):
        def scan(value):
            if isinstance(value, dict):
                for k, v in value.items():
                    yield from scan(k)
                    yield from scan(v)
            elif isinstance(value,list):
                for v in value:
                    yield from scan(v)
            elif path := inv.relative(value):
                yield path
        for path in scan(inv.read(file)):
            found[path].add("declared")
    return found, past


def candidates(run, reports, previous=None, mode="update"):
    found, past = references(run,reports,previous)
    for path in sorted(found, key=lambda p: ("report_png" not in found[p],
                                             p.split("/")[1] not in inv.FEATURED,p)):
        src = found[path]
        state = past.get(path)
        visible = src.intersection({"observed","current","declared","supplement","report_png"})
        reason = "fetch"
        if not path.lower().endswith(".png") or ".." in path or "=" in path:
            reason = "local_reference"
        elif "report_png" not in src and ("report_unavailable" in src or state in ("fetch_failed","observed_unavailable")):
            reason = "previous_failure"
        elif mode=="update" and not visible and state not in ("missing_local","reported_available","reported_only"):
            reason = "history"
        elif mode == "update" and state in ("bound","bound_same_pixels","local_review") and not (
                "current" in src or path.split("/")[1] in inv.FEATURED and "declared" in src):
            reason = "history"
        yield dict(path=path, sources=sorted(src), previous=state, plan=reason)


def public_png(url):
    if not (path := inv.relative(url)) or not path.lower().endswith(".png") or ".." in path or "=" in path or url!=inv.ORIGIN+path:
        raise ValueError("outside scope")
    req = Request(url,headers={"Cache-Control":"no-cache"})
    with build_opener(NoRedirect).open(req,timeout=16) as resp:
        if resp.status != 200 or resp.geturl() != url:
            raise ValueError("unexpected response")
        return resp.read(LIMIT+1)


def acquire(run, reports, previous=None, mode="update", *, fetch=public_png, retry=False):
    root = run/"local/images"
    png = root/"png"
    png.mkdir(exist_ok=True,parents=True)
    plan = list(candidates(run,reports,previous,mode))
    available = {}
    for item in inv.read(root/"index.json",[]):
        if inv.relative(item.get("url")):
            available[item["url"]] = item
    old = {x["path"]:x for x in inv.lines(root/"acquisition.jsonl")}
    inv.dump(root/"plan.jsonl",plan)
    def get(row):
        path = row["path"]
        url = inv.ORIGIN + path
        prior = available.get(url)
        refresh = prior and prior.get("mode")=="archive" and row["plan"]=="fetch"
        if not refresh and prior and prior.get("file") and Path(prior["file"]).name == prior["file"]:
            file = png/prior["file"]
            if file.is_file() and sha(file.read_bytes()) == prior["original_sha256"]:
                prior_status = old.get(path,{})
                if prior.get("mode")=="archive":
                    return dict(row,status="archive",sha256=prior["original_sha256"]),None
                if prior_status.get("sha256") == prior["original_sha256"]:
                    return dict(row,status=prior_status["status"],sha256=prior["original_sha256"]),None
                return dict(row,status="same_run",sha256=prior["original_sha256"]),None
        if row["plan"] != "fetch":
            return dict(row,status=row["plan"]),None
        if path in old and old[path].get("status") in ("http_404","http_403","http_401","http_429"):
            return dict(row,status=old[path]["status"]),None
        if retry and path in old and old[path].get("status") == "unreadable":
            return old[path],None
        file = png/(sha(url.encode())[:24]+".png")
        try:
            data = fetch(url)
            meta = info(data)
            temp = file.with_suffix(".part")
            temp.write_bytes(data)
            temp.replace(file)
            entry = dict(url=url, source="public", name=path[4:], group=path.split("/")[1],
                         routes=[["public_reference",s] for s in row["sources"]],
                         mode="live", wire_sha256=sha(data),file=file.name, **meta)
            return dict(row,status="downloaded",sha256=sha(data)),entry
        except HTTPError as exc:
            status = "http_"+str(exc.code)
        except (ValueError, SyntaxError, Image.DecompressionBombError):
            status = "unreadable"
        except (TimeoutError, OSError) as exc:
            status = type(exc).__name__
        finally:
            if fetch is public_png:
                time.sleep(.25)
        return dict(row,status=status),None

    results = []
    def checkpoint():
        write(root/"index.json",list(available.values()))
        inv.dump(root/"acquisition.jsonl",results)
    with ThreadPoolExecutor(max_workers=2) as pool:
        for row,entry in pool.map(get,plan):
            if entry:
                available[entry["url"]] = entry
            results.append(row)
            if entry and len(available)%50 == 0:
                checkpoint()
    checkpoint()
    summary = dict(mode=mode, outcomes=dict(Counter(i["status"] for i in results)),
                   reported=dict(Counter(i["status"] for i in results if i["previous"] in
                                         ("reported_only","reported_available"))))
    write(root/"acquisition.json",summary)
    return summary


def restore_archives(run, archives):
    """Use original PNG files for exact paths only. A dated local copy isn't a current server hit."""
    root = run/"local/images"
    targets = {r["path"]:r for r in inv.lines(root/"acquisition.jsonl")}
    index = {r["url"]:r for r in inv.read(root/"index.json",[]) if inv.relative(r.get("url"))}
    history = []
    errors = []
    for order, folder in enumerate(archives):
        base = folder/"images"
        if not (base/"index.json").is_file():
            continue
        for item in inv.read(base/"index.json",[]):
            path = inv.relative(item.get("url"))
            file = item.get("file")
            if not path or not file or Path(file).name != file:
                continue
            p = base/"png"/file
            if not p.is_file() or p.is_symlink() or not p.resolve().is_relative_to(base.resolve()):
                continue
            if p.stat().st_size > LIMIT:
                continue
            data = p.read_bytes()
            if not data.startswith(PNG) or sha(data) != item.get("original_sha256"):
                errors.append(dict(path=path,archive=order))
                continue
            history.append(dict(path=path,archive=order,sha256=item["original_sha256"],
                                size=[item.get("width"),item.get("height")],rgba=item.get("rgba")))
            if path not in targets or index.get(item["url"],{}).get("file"):
                continue
            meta = info(data)
            safe_name = sha(item["url"].encode())[:24]+".png"
            dest = root/"png"/safe_name
            if dest.exists() and sha(dest.read_bytes()) != meta["original_sha256"]:
                raise ValueError("conflicting file for URL")
            if not dest.exists():
                shutil.copyfile(p,dest)
            index[item["url"]] = dict(url=item["url"], source="archive", name=path[4:],
                group=path.split("/")[1], routes=[], mode="archive",origin_archive=order,
                file=safe_name, **meta)
            targets[path].update(archive=order, archive_sha256=meta["original_sha256"])
    for item in index.values():
        if item.get("mode")=="archive" and (path:=inv.relative(item.get("url"))) in targets:
            targets[path].update(archive=item.get("origin_archive"),archive_sha256=item.get("original_sha256"))
    inv.dump(root/"history.jsonl",history)
    inv.dump(root/"history_errors.jsonl",errors)
    inv.dump(root/"resolved.jsonl",targets.values())
    write(root/"index.json",list(index.values()))
    return dict(verified=len(history),errors=len(errors),
                recovered=sum(x.get("source")=="archive" for x in index.values()))


if __name__ == "__main__":
    import argparse
    p = argparse.ArgumentParser()
    p.add_argument("run",type=Path)
    p.add_argument("--reports",type=Path)
    p.add_argument("--previous",type=Path)
    p.add_argument("--scope",choices=["update","full"],default="update")
    p.add_argument("--online",action="store_true",required=True)
    p.add_argument("--retry",action="store_true")
    a = p.parse_args()
    if any((f/".git").exists() for f in [a.run.resolve(), *a.run.resolve().parents]):
        p.error("use a private capture folder")
    print(acquire(a.run,a.reports,a.previous,a.scope,retry=a.retry))
