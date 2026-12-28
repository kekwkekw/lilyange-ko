"""Report public-image and WebGL UI evidence without changing the translation queue."""
from collections import defaultdict, Counter
from hashlib import sha256
from pathlib import Path
if __package__:
    from .ui_match import complete_ui
    from . import source_inventory as inv
else:
    from ui_match import complete_ui
    import source_inventory as inv


def pixel_key(item):
    size=item.get("size") or [item.get("width"),item.get("height")]
    if len(size)==2 and all(size) and item.get("rgba"):
        return (*size,item["rgba"])


def image_comparison(run,dest,previous):
    root=run/"local/images"
    history=defaultdict(set)
    known=set()
    pixels=set()
    for row in inv.lines(root/"history.jsonl"):
        history[row["path"]].add(row["sha256"])
        known.add(row["sha256"])
        if key:=pixel_key(row):
            pixels.add(key)
    plan={r["path"]:r for r in inv.lines(root/"resolved.jsonl")}
    out=[]
    variants=defaultdict(set)
    for x in inv.read(root/"index.json",[]):
        p=inv.relative(x.get("url"))
        h=x.get("original_sha256")
        if not p or not h or not x.get("file"):
            continue
        key=pixel_key(x)
        if key:
            variants[p].add(key)
        how=x.get("mode")
        state=("historical" if how=="archive" else "no_comparator" if not known else
               "same" if h in history[p] else "same_file_new_path" if h in known else
               "same_pixels" if key and key in pixels else "check" if not key else "new_pixels")
        out.append(dict(path=p,sha256=h,mode=how,comparison=state,
                        changed_at_path=bool(history[p] and h not in history[p]),
                        pixels=key,origin_archive=x.get("origin_archive"),auto_bind=False))
    inv.dump(dest/"image_delta.jsonl",out)
    if plan:
        inv.dump(dest/"receipt_by_path.jsonl",plan.values())
    latest={x["path"]:x for x in inv.lines(dest/"images.jsonl")}
    earlier={x["path"]:x for x in inv.lines(previous/"images.jsonl")} if previous else {}
    review=[]
    if previous:
        for ref in inv.lines(previous/"recovery_review.jsonl"):
            if ref["state"]!="observed_unavailable":
                continue
            p=ref["path"]
            alt=ref.get("observed_alternate")
            a,b=variants.get(p,set()),variants.get(alt,set())
            review.append(dict(path=p,alternate=alt,result=("same_pixels" if a==b else "different_pixels")
                               if a and b else "only_alternate" if b else "only_primary" if a else "unavailable",
                               auto_bind=False))
    inv.dump(dest/"alternate_checks.jsonl",review)
    def covered(p):
        return bool(latest.get(p,{}).get("previous_sha256"))
    groups={}
    for name,paths in [
        ("reported",[p for p,x in earlier.items() if x["state"] in ("reported_only","reported_available")]),
        ("previous_ui",[r["path"] for r in inv.lines(previous/"image_review.jsonl")] if previous else []),
        ("missing_payload",[p for p,x in earlier.items() if "no_payload" in x["evidence"] and not x["previous_sha256"]])
    ]:
        groups[name]=dict(paths=len(paths),exact_local=sum(map(covered,paths)),
                          open=[p for p in paths if not covered(p)])
    live=[x for x in out if x["mode"]=="live"]
    return dict(history_files=len(known),history_pixels=len(pixels),groups=groups,
                alternates=dict(Counter(r["result"] for r in review)),
                live_paths=len(live),live_hashes=len({x["sha256"] for x in live}),
                live_pixels=len({x["pixels"] for x in live if x["pixels"]}),
                new_pixels=len({x["pixels"] for x in live if x["comparison"]=="new_pixels"}),
                changed_paths=sum(x["changed_at_path"] for x in live),
                states=dict(Counter(x["comparison"] for x in out)))


def builtin(run,ready,cdn):
    root=run/"support"
    stage=inv.read(root/"runs/support-01/manifest.json",{}).get("stages",{}).get("extract-builtins",{})
    artifact=next((a for a in stage.get("artifacts",[]) if Path(a["destination"]).name=="strings.jsonl"),None)
    if not artifact:
        return {"state":"not_supplied"}
    f=Path(artifact["destination"])
    if not f.resolve().is_relative_to(root.resolve()):
        if "extracted" not in f.parts:
            return {"state":"missing"}
        f=root.joinpath(*f.parts[f.parts.index("extracted"):])
    if not f.is_file() or not f.resolve().is_relative_to(root.resolve()) or sha256(f.read_bytes()).hexdigest()!=artifact["sha256"]:
        return {"state":"unverified"}
    apk={x["source_jp"] for x in inv.read(run/"local/apk/texts.json",[])}
    ui=inv.read(cdn/"translations/ko/ui.json",{})
    hits=inv.read(ready.parent/"work/inputs/ui-matches.json",{})
    groups=defaultdict(list)
    for x in inv.lines(f):
        if x.get("classification")=="ui_candidate" and x.get("has_japanese") and x.get("text"):
            groups[x["text"]].append([x["object_key"],x.get("game_object_name")])
    rows=[dict(source_jp=k,refs=v,apk=k in apk,ui_key=complete_ui(k,ui.get(k)),probe_hit=complete_ui(k,hits.get(k)),
               auto_publish=False) for k,v in sorted(groups.items())]
    inv.dump(ready/"Sources/webgl_ui.jsonl",rows)
    return dict(state=stage["status"],japanese_rows=sum(len(v) for v in groups.values()),unique=len(rows),
                outside_apk=sum(not x["apk"] for x in rows),
                outside_apk_and_ui=sum(not (x["apk"] or x["ui_key"] or x["probe_hit"]) for x in rows))


def device_ads(ready,cdn):
    """An exact cached source helps with triage. It cannot clear a live refetch."""
    dest=ready/"Sources"
    phone=defaultdict(list)
    for row in inv.lines(dest/"device.jsonl"):
        h=row["sha256"].get("mod")
        if not h:
            continue
        for path in set(row["possible_paths"]+[row["path"]]):
            phone[path].append((row["path"],h))
    known={r["id"]:r.get("source_png_sha256") for r in
           inv.read(cdn/"authoring/ko/images/catalog.json",{}).get("images",[])}
    pixels={(x.get("existing"),x["original_sha256"]) for x in
            inv.lines(ready/"Images/inventory.jsonl")
            if x.get("state")=="pixel_reuse" and x.get("existing") and x.get("original_sha256")}
    results=[]
    for row in inv.read(ready/"Images/home_ads.json",{}).get("rows",[]):
        key=inv.relative(row["url"])
        if not key:
            continue
        candidates=phone[key]
        original=known.get(row.get("binding"))
        same=sorted(p for p,h in candidates if h==original)
        equivalent=sorted(p for p,h in candidates if h!=original and (row.get("binding"),h) in pixels)
        state=("excluded" if row["state"]=="excluded" else
               "no_mod_cache" if not candidates else "no_registry_source" if not original else
               "exact" if len(same)==len(candidates) else
               "same_pixels" if len(same)+len(equivalent)==len(candidates) else
               "multiple" if same or equivalent else "compare_pixels")
        results.append(dict(path=key,cache=state,hits=same,rgba_hits=equivalent,source_state=row["state"],
                            binding=row.get("binding"),screen="not_inferred",auto_bind=False))
    inv.dump(dest/"home_device.jsonl",results)
    return dict(Counter(r["cache"] for r in results))


def current_logos(run,ready):
    """Do not let a blank OCR result hide a small logo. A URL is not a visual check."""
    obs=run/"local/obs"
    dest=ready/"Sources"
    inputs=next((f for f in (run/"now/urls.jsonl",obs/"current_urls.jsonl")
                 if f.is_file()),None)
    missions=defaultdict(set)
    refs=defaultdict(set)
    for r in inv.lines(obs/"mission_logos.jsonl"):
        missions[r["path"]].add(r["mission_id"])
        refs[r["path"]].add(("/mission_index","mission_categories_infolist[*].logo_url"))
    if inputs:
        for r in inv.lines(inputs):
            p=inv.relative(r.get("url"))
            field=r.get("path") or ""
            if p and ("logo" in field.lower() or "minilogo" in p.lower()):
                refs[p].add((r.get("endpoint") or "",field))
    routes={x["path"]:x for x in inv.lines(dest/"images.jsonl") if x["path"] in refs}
    lookup=defaultdict(list)
    for x in inv.lines(ready/"Images/inventory.jsonl"):
        if x.get("original_sha256"):
            lookup[x["original_sha256"]].append(dict(asset_id=x["asset_id"],lane=x["lane"],
                ocr_japanese=x.get("jchars"),original_png=x.get("original_png")))
    rows=[]
    for key in sorted(refs):
        entry=routes.get(key,{})
        files=[p for h in sorted(entry.get("previous_sha256",[])) for p in lookup[h]]
        bindings=entry.get("bindings",[])
        rows.append(dict(path=key,mission_ids=sorted(missions[key]),references=sorted(refs[key]),
                         matches=files,bindings=bindings,source_state=entry.get("state"),
                         triage="bound" if bindings else "inspect" if files else "check_source",
                         display="not_inferred",auto_bind=False))
    inv.dump(dest/"logo_review.jsonl",rows)
    return dict(Counter(r["triage"] for r in rows))


def coverage(run,ready,cdn,previous=None):
    return dict(assets=image_comparison(run,ready/"Sources",previous),webgl=builtin(run,ready,cdn),
                home_device=device_ads(ready,cdn),logos=current_logos(run,ready))
