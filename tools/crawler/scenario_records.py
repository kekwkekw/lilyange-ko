"""Match only script + spot + runtime source guard. Output replayable ordered dialogue, choices and unknown commands."""

import json, sys, hashlib, re
from pathlib import Path
from collections import Counter

sha = lambda text: hashlib.sha256(text.encode()).hexdigest()


def read(p):
    return json.loads(p.read_bytes())


def pinned(live, old, sub):
    # An offline capture may have moved. Never follow the original absolute path.
    parts = Path(old).parts
    if sub not in parts or ".." in parts:
        raise ValueError("unexpected archive path")
    path = live.joinpath(*parts[parts.index(sub):])
    if not path.resolve().is_relative_to(live.resolve() / sub):
        raise ValueError("archive escape")
    return path


def run(live, root, out, platform="WebGL"):
    out.mkdir(exist_ok=True, parents=True)
    idx = read(root / "translations/ko/scenario_index.json")
    src = read(live / (platform + "-scripts.json"))
    meta = read(live / (platform + ".json"))
    folder = pinned(live, meta["catalog_dir"], "snapshots")
    if hashlib.sha256((folder / "catalog_0.0.1.json").read_bytes()).hexdigest() != meta["catalog_sha256"]:
        raise ValueError("catalog changed")
    declared = read(folder / "scenario_bundle_index.json")
    scripts = {
        i["internal_id"]: x["script_id"]
        for x in declared
        for i in x["bundle_dependencies"]
        if "/scripts/" in i["internal_id"].lower()
    }
    stats = Counter()
    groups = Counter()
    unresolved = []
    commands = Counter()
    index = {}
    available = set()
    with (out / "positions.jsonl").open("w", encoding="utf8") as fp:
        for key, meta in src.items():
            sn = scripts.get(key)
            if sn is None:
                raise ValueError("orphan script")
            available.add(sn)
            frags = read(root / idx[sn]["path"])["fragments"] if sn in idx else {}
            found = set()
            summary = Counter()
            data = pinned(live, meta["path"], "extracted")
            if data.stat().st_size != meta["bytes"]:
                raise ValueError("extracted script size changed")
            for row in map(json.loads, data.read_bytes().splitlines()):
                if row["bundle_raw_sha256"] != data.parent.parent.name:
                    raise ValueError("bundle identity changed")
                cmd = row["command_class"]
                commands[cmd] += 1
                if not row["is_known_text_command"]:
                    if row.get("extracted_fields") and re.search(
                        "[ぁ-ヿ一-鿿]", str(row["extracted_fields"])
                    ):
                        unresolved.append(
                            [sn, cmd, row.get("line_index"), row["extracted_fields"]]
                        )
                    continue
                spot = row["playback_spot"]
                p = f"{spot['lineIndex']}:{spot['inlineIndex']}"
                if str(spot["scriptName"]) != sn or sn != row["script_m_name"]:
                    raise ValueError("identity " + sn)
                info = row.get("text") or row.get("choice_summary") or {}
                text = info.get("value") or info.get("dynamicValue_ValueText") or ""
                if not text.strip():
                    stats["empty"] += 1
                    continue
                frag = frags.get(p)
                guard_ok = False
                if frag and frag.get("t") and frag.get("m") in (0, 1):
                    expected = frag.get("g")
                    guard = row.get(
                        "source_guard_sha256_player_template"
                        if frag["m"]
                        else "source_guard_sha256_exact"
                    )
                    guard_ok = bool(expected and guard and expected == guard)
                state = (
                    "covered" if guard_ok else ("guard_changed" if frag else "missing")
                )
                if p in found:
                    state = "duplicate_spot"
                found.add(p)
                stats[state] += 1
                summary[state] += 1
                groups[cmd] += 1
                obj = dict(
                    category="choices" if "Choice" in cmd else "scenarios",
                    command=cmd,
                    script=sn,
                    position=p,
                    spot=spot,
                    line_hash=row["line_hash"],
                    speaker=(row.get("author_id") or {}).get("value") or "",
                    source_jp=text,
                    status=state,
                    source_sha256=sha(text),
                    guard=row.get("source_guard_sha256_exact"),
                    player_guard=row.get("source_guard_sha256_player_template"),
                    origin=row["bundle_raw_sha256"],
                )
                if guard_ok:
                    obj["translation_ko"] = frag["t"]
                fp.write(json.dumps(obj, ensure_ascii=False) + "\n")
            index[sn] = dict(summary)
            index[sn]["obsolete"] = sorted(frags.keys() - found)
            stats["stale_positions"] += len(frags.keys() - found)
    d = dict(
        stats=stats,
        groups=groups,
        commands=commands,
        missing_scripts=sorted(set(scripts.values()) - available),
        cdn_only=sorted(idx.keys() - available),
        unknown=unresolved,
        index=index,
    )
    (out / "audit.json").write_text(
        json.dumps(d, ensure_ascii=False, indent=2), encoding="utf8"
    )
    print(stats, groups, len(available), len(unresolved))


if __name__ == "__main__":
    run(*map(Path, sys.argv[1:4]))
