"""Compare Addressables declaration, download and text coverage offline by logical key."""
from collections import Counter, defaultdict
from hashlib import sha256
import json
from pathlib import Path
import zipfile

if __package__:
    from . import catalog_parser as cp, source_inventory as inv
else:
    import catalog_parser as cp, source_inventory as inv


def projection(cat):
    remote={x["entry"]:x["internal_id"] for x in cat["remote_bundles"]}
    local={x["entry"] for x in cat["local_bundles"] if "defaultlocalgroup" in x["internal_id"].casefold()}
    deps=[]
    local_keys=set()
    for r in cat["locations"]:
        if local.intersection(r["dependencies"]) and r["primary_key"]:
            local_keys.add((r["primary_key"],r["type"]))
        selected=[remote[key] for key in r["dependencies"] if key in remote]
        if selected and r["primary_key"]:
            deps.append(dict(key=r["primary_key"],type=r["type"],bundles=sorted(selected)))
    return dict(remote=sorted(set(remote.values())), links=deps,local_keys=sorted(local_keys),
                legacy=sorted({x["internal_id"] for x in cat["legacy_resources"]}),
                local=sorted({x["internal_id"].rsplit("/",1)[-1] for x in cat["local_bundles"]}),
                scenes=sorted({x["internal_id"] for x in cat["builtin_scenes"]}),
                unresolved=len(cat["unresolved_locations"]), other=len(cat["other_remote_locations"]))


def installed(apk):
    with zipfile.ZipFile(apk) as z:
        name="assets/aa/catalog.json"
        if name not in z.namelist() or z.getinfo(name).file_size>64<<20:
            return {"state":"no_supported_catalog"}
        raw=z.read(name)
        cat=projection(cp.parse_catalog_bytes(raw,cp.DEFAULT_CDN_BASE,"Android"))
        cat.update(state="indexed",sha256=sha256(raw).hexdigest(),
                   present=[k for k in cat["local"] if "assets/aa/Android/"+k in z.namelist()])
        return cat


def compare(installed, current, acquired, inspected):
    """A key in another bundle is evidence of a route, not a byte-equivalence assertion."""
    index=defaultdict(set)
    for obj in current["links"]:
        index[obj["key"],obj["type"]].add(tuple(obj["bundles"]))
    for obj in installed.get("links",[]):
        sets=index[obj["key"],obj["type"]]
        deps=set().union(*sets)
        state=("unknown_key" if not sets else "ambiguous" if len(sets)>1 else
               "missing_content" if deps-acquired else
               "text_not_checked" if deps-inspected else "current_bundle_scanned")
        yield dict(obj,state=state,current=sorted(deps),same_bundle=sorted(deps)==obj["bundles"],
                   byte_equivalence=False)


def web_bootstrap(support):
    """An older WebGL bootstrap may name bundles absent from the live catalog."""
    folder=support/"streaming"
    inventory=inv.read(folder/"streaming_inventory.json",{})
    pins={x["sha256"] for x in inventory.get("source_files",[]) if x.get("status")=="DOWNLOADED"
          and x.get("url","").split("?")[0].endswith("/catalog.json") and x.get("sha256")}
    found={}
    for path in folder.glob("catalogs/*/raw/*.json"):
        if not path.resolve().is_relative_to(folder.resolve()) or path.stat().st_size>64<<20:
            continue
        raw=path.read_bytes()
        h=sha256(raw).hexdigest()
        if h in pins:
            found[h]=raw
    if len(pins)!=1 or found.keys()!=pins:
        return dict(state="not_supplied" if not pins else "unverified_or_multiple")
    digest,raw=next(iter(found.items()))
    try:
        c=projection(cp.parse_catalog_bytes(raw,cp.DEFAULT_CDN_BASE,"WebGL"))
    except (ValueError,KeyError,IndexError,TypeError) as e:
        return dict(state="unsupported",error=type(e).__name__)
    return dict(c,state="indexed",sha256=digest)


def compare_local(web,apk):
    web_set,apk_set=({tuple(i)for i in catalog["local_keys"]}for catalog in (web,apk))
    return dict(web=len(web_set),apk=len(apk_set),matching_keys=len(web_set & apk_set),
                web_only=sorted(web_set-apk_set),apk_only=sorted(apk_set-web_set),byte_equivalence=False)


def build(run,live,supplement,dest):
    apk=inv.read(supplement/"apk_ja.json",{}).get("catalog",{})
    sp=run/"support/runs/support-01"
    web=web_bootstrap(sp)
    report=dict(complete_game=False,platforms={})
    for role,cat in (("apk",apk),("web_bootstrap",web)):
        report[role]={k:v for k,v in cat.items() if k not in ("legacy","links","local_keys")}
        if "legacy" in cat:
            report[role]["legacy_count"]=len(cat["legacy"])
    if "local_keys" in apk and "local_keys" in web:
        report["local_key_comparison"]=compare_local(web,apk)
    resources=sp/"builtin-resources/resource_index.json"
    known=inv.read(sp/"manifest.json",{}).get("stages",{}).get("builtin-resources",{})
    paths=None
    if resources.is_file() and any(Path(i["destination"]).name==resources.name and
                  i["sha256"]==sha256(resources.read_bytes()).hexdigest() for i in known.get("artifacts",[])):
        paths={i["resource_path_casefold"] for i in inv.read(resources)["items"]
               if i["state"]=="resolved_current_object"}
        report["web_resources"]=len(paths)
        if apk.get("legacy"):
            report["apk"]["web_resource_name_matches"]=sum(k.casefold() in paths for k in apk["legacy"])
    for tag in ("Android","WebGL"):
        index=inv.read(live/(tag+".json"),{})
        expected=index.get("catalog_sha256","")
        path=live/"snapshots"/tag/expected[:12]/"catalog_0.0.1.json"
        entry=report["platforms"][tag]={}
        if not path.is_file():
            entry["state"]="not_supplied"
            continue
        raw=path.read_bytes()
        if sha256(raw).hexdigest()!=expected:
            entry["state"]="wrong_snapshot"
            continue
        parsed=cp.parse_catalog_bytes(raw,cp.DEFAULT_CDN_BASE,tag)
        cat=projection(parsed)
        expected_ids=set(cat["remote"])
        got={x["internal_id"]:x["raw_sha256"] for x in index["verified"]}
        checked={i["asset"] for i in inv.lines(dest/("remote_"+tag+".jsonl"))
                 if i["state"]=="scanned" and i["platform"]==tag and got.get(i["asset"])==i["sha256"]}
        entry.update(state="compared",catalog=expected,remote=len(expected_ids),
                     types=dict(Counter(x["type"] for x in parsed["locations"])),
                     legacy=len(cat["legacy"]),scenes=cat["scenes"],local=cat["local"],
                     unresolved=cat["unresolved"],other=cat["other"],
                     acquired=len(expected_ids & got.keys()),scanned=len(expected_ids & checked),
                     missing=sorted(expected_ids-got.keys()),outside_catalog=sorted(got.keys()-expected_ids),
                     acquired_unscanned=len(expected_ids & got.keys()-checked))
        if paths is not None:
            entry["unmatched_web_resource_names"]=[v for v in cat["legacy"] if v.casefold() not in paths]
        role,embedded=("apk",apk) if tag=="Android" else ("web_bootstrap",web)
        if embedded.get("state")=="indexed":
            rows=list(compare(embedded,cat,set(got),checked))
            inv.dump(dest/(role+"_bundle_keys.jsonl"),rows)
            r=report[role]
            r["only_in_embedded_catalog"]=sorted(set(embedded["remote"])-expected_ids)
            r["routes"]=dict(Counter(x["state"] for x in rows))
            r["game_objects"]=dict(Counter(x["state"]for x in rows if x["type"]=="UnityEngine.GameObject"))
            r["distinct_keys"]=len({x["key"]for x in rows})
    (dest/"catalog_links.json").write_text(json.dumps(report,ensure_ascii=False,indent=2),encoding="utf8")
    return report
