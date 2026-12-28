"""Read declared fan-wiki data as JSON, never as executable JS or official translations."""
import argparse
import hashlib
import json
import re
import unicodedata
from collections import Counter
from pathlib import Path
from urllib.request import HTTPRedirectHandler, build_opener

SITE = "https://lilyange.future.moe/"
DATA = ("characters", "skills", "profiles", "taglines", "equipment", "character-stats")
LIMIT = 12_000_000


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, *args):
        return None


def download(dest):
    """Opt-in, bounded, linked static resources only. No cookies, redirects or JS."""
    opener = build_opener(NoRedirect)
    opener.addheaders = [("User-Agent", "LilyAnge-KO/1.0 (public roster comparison; +https://github.com/kekwkekw/lilyange-ko)")]
    dest.mkdir(parents=True, exist_ok=False)
    meta = {}

    def get(path, key):
        with opener.open(SITE + path, timeout=25) as response:
            blob = response.read(LIMIT + 1)
        if not blob or len(blob) > LIMIT:
            raise ValueError("unexpected resource size: " + key)
        meta[key] = {"url": SITE + path, "sha256": hashlib.sha256(blob).hexdigest()}
        (dest / key).write_bytes(blob)
        return blob.decode("utf-8-sig")

    def linked(page, path):
        match = re.search(r"""["'](""" + re.escape(path) + r"""(?:\?v=[\w.-]+)?)["']""", page)
        if not match:
            raise ValueError("missing resource declaration: " + path)
        return get(match[1], Path(path).name)

    home = get("", "index.html")
    app = linked(home, "res/js/app.js")
    for name in DATA:
        linked(home if name == "characters" else app, "res/data/" + name + ".js")
    (dest / "snapshot.json").write_text(json.dumps(meta, indent=2), encoding="utf8")


def read(path):
    return json.loads(path.read_bytes())


def assignment(text, name):
    head, sep, body = text.partition("=")
    if not sep or head.strip() != "window.__" + name + "__":
        raise ValueError("unsupported data declaration: " + name)
    return json.loads(body.strip().removesuffix(";"))


def array(text, declaration):
    m = re.search(re.escape("const " + declaration) + r"\s*=\s*(\[[\s\S]*?\n\s*\]);", text)
    if not m:
        raise ValueError("unsupported table: " + declaration)
    return json.loads(re.sub(r",\s*\]$", "]", m[1]))


def unique(rows, key):
    result = {}
    for row in rows:
        value = str(row[key])
        if row[key] is None or not value.strip() or value in result:
            raise ValueError("missing or duplicate " + str(key))
        result[value] = row
    return result


def norm(text):
    return "".join(unicodedata.normalize("NFKC", text).split())


def load(folder):
    meta = read(folder / "snapshot.json") if (folder / "snapshot.json").exists() else {}
    hashes = {}

    def data(name):
        key = name + ".js"
        blob = (folder / key).read_bytes()
        hashes[key] = hashlib.sha256(blob).hexdigest()
        if len(blob) > LIMIT or (meta and meta[key]["sha256"] != hashes[key]):
            raise ValueError("community snapshot changed: " + key)
        return blob.decode("utf-8-sig")

    cards = unique(assignment(data("characters"), "CHAR_DB")["characters"], "no")
    skills = unique(assignment(data("skills"), "UR_SKILLS"), "no")
    profiles = unique(assignment(data("profiles"), "UR_PROFILES"), "id")
    tags = assignment(data("taglines"), "UR_TAGLINES")
    stats = unique(array(data("character-stats"), "rows"), 0)
    gear = unique(array(data("equipment"), "urEquipment"), 0)
    if not cards:
        raise ValueError("empty character list")
    rows = []
    for no, card in cards.items():
        s = skills.get(no, {})
        p = profiles.get(s.get("id"), {})
        game_id = str(s.get("game_id", ""))
        consistent = (bool(re.fullmatch(r"[1-9][0-9]{3}", game_id)) and
                      norm(s.get("Jname", "")) == norm(card["Jname"]))
        rows.append(dict(no=no, name_jp=card["Jname"], game_id=game_id if consistent else None,
                         claimed_id=game_id, has_profile=bool(p), has_stats=no in stats,
                         has_tagline=no in tags, source_levels=s.get("source_levels"),
                         provisional=bool(p.get("copyPending")), reported_date=p.get("release_date_zh"),
                         profile_ref=s.get("id"), provider=s.get("translation_provider")))
    counts = Counter(i["game_id"] for i in rows)
    for row in rows:
        if counts[row["game_id"]] > 1:
            row["game_id"] = None
    return dict(files=hashes, cards=rows, profiles=len(profiles), skills=len(skills),
                unmatched_skills=sorted(set(skills)-set(cards)),
                unmatched_profiles=len(profiles.keys()-{s.get("id") for s in skills.values()}),
                equipment=[dict(site_id=i, reported_date=g[2]) for i, g in gear.items()])


def name_evidence(official):
    base = unique(read(official / "character_names.json")["items"], "character_id")
    path = official / "event-special/character_names.json"
    extra = unique(read(path)["items"], "character_id") if path.is_file() else {}
    # Don't let an empty second pass erase an earlier selection.
    return base, {**base, **{cid:r for cid,r in extra.items() if r.get("selected_name")}}, extra


def official_roster(official, cdn):
    """Cover even IDs with no public name, no skill data or no community card."""
    ids = unique(read(official / "character_ids.json")["items"], "character_id")
    labels = unique(read(official / "catalog_names.json")["items"], "character_id")
    base, selected, extra = name_evidence(official)
    coverage = unique(read(official / "skills/snapshots/known-ids/coverage.json")["items"], "character_id")
    names = read(cdn / "translations/ko/names.json")
    keys = {norm(k) for k in names}
    for cid in sorted(ids.keys() | labels.keys() | base.keys() | extra.keys() | coverage.keys()):
        catalog = labels.get(cid, {})
        row = selected.get(cid, {})
        picked = row.get("selected_name")
        name = picked or catalog.get("single_variant_label")
        state = ("unknown" if not name else "exact" if name in names else
                 "normalized_only" if norm(name) in keys else
                 "literal" if name.isascii() else "review")
        yield dict(game_id=cid, candidate=name, selected=picked, catalog_id=cid in ids,
                   base_selected=base.get(cid,{}).get("selected_name"),
                   portrait_labels=catalog.get("base_portrait_labels",[]),
                   event_names=sorted({x["name"] for x in extra.get(cid,{}).get("event_observations",[]) if x.get("name")}),
                   event_quests=sorted({str(x["quest_id"]) for x in extra.get(cid,{}).get("event_observations",[]) if x.get("quest_id")}),
                   source=row.get("selection_kind") if picked else
                   ("catalog_only" if name else "unresolved"),
                   variants=catalog.get("variant_event_labels", []), name_key=state,
                   skill=coverage.get(cid, {}).get("state", "unobserved"), auto_publish=False)


def compare(folder, official, cdn):
    site = load(folder)
    ids = set(unique(read(official / "character_ids.json")["items"], "character_id"))
    labels = unique(read(official / "catalog_names.json")["items"], "character_id")
    _, selected, _ = name_evidence(official)
    coverage = unique(read(official / "skills/snapshots/known-ids/coverage.json")["items"], "character_id")
    names = {norm(s):t for s,t in read(cdn / "translations/ko/names.json").items()}
    cards = site.pop("cards")
    for item in cards:
        cid = item["game_id"]
        name = norm(item["name_jp"])
        variants = labels.get(cid, {}).get("variant_event_labels", [])
        match = name in {norm(v) for v in variants}
        selected_name = selected.get(cid, {}).get("selected_name")
        relation = ("identity_conflict" if not cid else "community_only" if cid not in ids else
                    "no_catalog_label" if not variants else "same_label" if match else "label_conflict")
        item.update(relation=relation, catalog_labels=variants, official_selected=selected_name,
                    official_skill=coverage.get(cid, {}).get("state", "unobserved"),
                    name_key=("present" if name in names else
                              "literal" if name.isascii() else "review"),
                    auto_publish=False)
    seen = {i["game_id"] for i in cards if i["game_id"]}
    site.update(official_ids=len(ids), official_only=sorted(ids-seen), cards=len(cards),
                relation=dict(Counter(i["relation"] for i in cards)),
                names=dict(Counter(i["name_key"] for i in cards)),
                profiles_linked=sum(i["has_profile"] for i in cards),
                stats_linked=sum(i["has_stats"] for i in cards),
                provisional=sum(i["provisional"] for i in cards),
                skill_gaps=[i["game_id"] for i in cards if i["official_skill"] != "success"])
    return site, cards


if __name__ == "__main__":
    cli = argparse.ArgumentParser(description=__doc__)
    cli.add_argument("--download", type=Path, required=True, help="new private snapshot directory")
    args = cli.parse_args()
    download(args.download)
    print("community cards", len(load(args.download)["cards"]))
