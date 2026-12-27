"""Reverify sanitized local files, combine repeated observations, isolate private/unreviewed paths."""

import json, sys, re, argparse
from collections import Counter
from pathlib import Path
from auth_assets import contract as c, pipeline as pipe

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from crawler.field_policy import private_path
from crawler.event_coverage import stamp


def private(ep, path):
    # An endpoint can mix public rewards with player rows.
    if ep.lower()=="/snowroll_ranking" and not path:
        return False
    return private_path(ep,path)


def add(table, key, create, ts, source):
    if key not in table:
        table[key] = dict(
            **create, first_seen=ts, last_seen=ts, observations=0, input_sha256=source
        )
    row = table[key]
    row["observations"] += 1
    if ts < row["first_seen"]:
        row["first_seen"] = ts
    if ts > row["last_seen"]:
        row.update(last_seen=ts, input_sha256=source)


def run(dirs, out):
    out.mkdir(exist_ok=True, parents=True)
    texts = {}
    occurrences = set()
    urls = {}
    stats = Counter()
    ep = Counter()
    latest = {}
    schema = {}
    dates = Counter()
    seen = set()
    rejected = []
    for folder in dirs:
        selection = folder / "latest_input.json"
        snapshot = json.loads(selection.read_bytes()) if selection.exists() else None
        allowed = snapshot["sha256"] if snapshot is not None else None
        files = sorted(folder.glob("*.sanitized.json"))
        if allowed is not None:
            if not isinstance(allowed, dict):
                raise ValueError("bad capture selection")
            stats["pull_rejected"] += snapshot.get("rejected", 0)
            for name in sorted(set(allowed) - {f.name for f in files}):
                rejected.append([name, "missing_on_disk"])
        for file in files:
            if allowed is not None and file.name not in allowed:
                stats["outside_latest_pull"] += 1
                continue
            stats["files"] += 1
            if stats["files"] % 300 == 0:
                print(dict(stats), flush=True)
            try:
                cap = c.read_capture(file)
            except (ValueError, KeyError, TypeError, UnicodeDecodeError) as err:
                rejected.append([file.name, type(err).__name__])
                continue
            sha = cap["input_sha256"]
            if allowed is not None and allowed[file.name] != sha:
                rejected.append([file.name, "changed_since_pull"])
                continue
            if sha in seen:
                stats["duplicate_inputs"] += 1
                continue
            seen.add(sha)
            endpoint = cap["endpoint"]
            ep[endpoint] += 1
            ts = cap["captured_at_utc"] or ""
            dates[ts[:10]] += 1
            if private(endpoint, ""):
                stats["private_endpoints"] += 1
                continue
            if endpoint in {"/home_index", "/gacha_index", "/gacha_rate", "/loginpass_index",
                            "/logbo_index", "/shop_index", "/event_quest_lobby_index"}:
                if when := stamp(ts):
                    latest[endpoint] = max(when, latest.get(endpoint, ""))
            records, assets = pipe.normalize_capture(cap, schema_acc=schema)
            for a in assets:
                path = re.sub(r"\[\d+\]", "[*]", a["json_path"]).removeprefix("$.")
                if private(endpoint, path):
                    continue
                url = a["url"]
                if url.startswith(("img/", "/img/")):
                    url = "https://lilyange.webaccel.saikyo.biz/" + url.lstrip("/")
                if (
                    not re.fullmatch(
                        r"https://lilyange\.webaccel\.saikyo\.biz/img/[A-Za-z0-9_./%+-]+",
                        url,
                    )
                    or ".." in url
                ):
                    stats["other_urls"] += 1
                    continue
                add(
                    urls,
                    (url, endpoint, path),
                    dict(url=url, endpoint=endpoint, path=path),
                    ts,
                    sha,
                )
            for a in records:
                path = a["path_pattern"].removeprefix("$.")
                if private(endpoint, path):
                    stats["private_rows"] += 1
                    continue
                stats["raw_rows"] += 1
                obj = {
                    k: a[k]
                    for k in (
                        "category",
                        "endpoint",
                        "json_path",
                        "source_jp",
                        "character_id",
                        "equipment_id",
                        "ability_id",
                        "effect_id",
                        "ability_level",
                        "achievement_id",
                        "badge_id",
                        "info_type",
                    )
                    if k in a
                }
                if endpoint in ("/total_war_detail", "/total_war_index", "/event_quest_special"):
                    # Keep stage / wave provenance outside the de-duplicated identity.
                    occurrences.add((endpoint,path,c.digest(a["source_jp"].encode()),a["json_path"],
                                     a.get("quest_stage_id",0),a.get("quest_id",0),a.get("ability_id",0),a.get("effect_id",0)))
                obj["path_pattern"] = path
                key = tuple(sorted((k, v) for k, v in obj.items() if k != "json_path"))
                add(texts, key, obj, ts, sha)
    keys=("endpoint","path","source_sha256","json_path","quest_stage_id","quest_id","ability_id","effect_id")
    with (out / "occurrences.jsonl").open("w",encoding="utf-8") as f:
        for item in sorted(occurrences):
            f.write(json.dumps(dict(zip(keys,item)))+"\n")
    stats.update(
        unique_rows=len(texts),
        unique_urls=len({x[0] for x in urls}),
        unique_files=len(seen),
        rejected=len(rejected),
    )
    for name, items in (("texts", texts), ("urls", urls)):
        with (out / (name + ".jsonl")).open("w", encoding="utf-8") as fp:
            for val in items.values():
                fp.write(json.dumps(val, ensure_ascii=False) + "\n")
    (out / "inventory.json").write_text(
        json.dumps(
            dict(stats=stats, dates=dates, endpoints=ep, latest_public_routes=latest, rejected=rejected), indent=2
        ),
        encoding="utf-8",
    )
    (out / "schema.json").write_text(
        json.dumps(schema, default=sorted, indent=2), encoding="utf-8"
    )
    print(dict(stats), flush=True)


if __name__ == "__main__":
    p = argparse.ArgumentParser()
    p.add_argument("out", type=Path)
    p.add_argument("dirs", type=Path, nargs="+")
    a = p.parse_args()
    run(a.dirs, a.out)
