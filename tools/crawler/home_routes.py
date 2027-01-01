"""Book identities and the two home speech lists. No player/ownership data."""
from collections import defaultdict
import re

import lily_cdn as c
from crawler.ui_match import complete_ui, JAPANESE

BOOK = "/character_book_index"
NAME = "characters_book[*].chara_name"
VOICE = "characters_book[*].character_info[*].text"
HOME = "/home_index"
LISTS = ("home_chara", "random_candidate_list")
ROSTER = "catalog/home_roster.json"


def paths(code):
    tail = "name" if code == 0 else "text[*]" if code is None else f"text.{code}"
    return [f"home_canvas.{key}[*].{tail}" for key in LISTS]


def codes_for(root):
    policy = root/"policy/display_routes.json"
    if not policy.is_file():
        return set()
    for r in c.read(policy)["routes"]:
        if r["id"] == "home_voice_by_info_type":
            return set(r["source"]["info_types"])
    return set()


def identity(row):
    cid = row.get("character_id")
    if type(cid) is int and cid > 0:
        return cid
    if isinstance(cid, str) and re.fullmatch("[1-9][0-9]{0,8}", cid):
        return int(cid)


def book_slot(row):
    cid = identity(row)
    if not cid or row.get("endpoint") != BOOK:
        return
    path = c.norm(row.get("path_pattern", ""))
    cat = row.get("category")
    if path == NAME and cat in ("character_names", "characters"):
        return cid, 0
    if path == VOICE and cat in ("character_info", "character_voice_lines", f"character_voice_lines_{cid}"):
        n = row.get("info_type")
        if n is None or type(n) is int and n > 0:
            return cid, n


def official_names(items, observations):
    """An asset label can seed review, never override an observed display name."""
    book = defaultdict(set)
    for r in observations:
        slot = book_slot(r)
        if slot and slot[1] == 0:
            book[slot[0]].add(r["source_jp"])
    labels = defaultdict(set)
    for row in items:
        cid = identity(row)
        if not cid:
            continue
        for name in [*row.get("variant_event_labels", []), row.get("single_variant_label")]:
            if isinstance(name, str) and name.strip():
                labels[cid].add(name)
    for cid, variants in sorted(labels.items()):
        if not variants:
            continue
        conflict = len(variants) != 1 or bool(book[cid] and variants != book[cid])
        yield dict(character_id=cid, variants=sorted(variants), book=sorted(book[cid]),
                   state="conflict" if conflict else "confirmed" if book[cid] else "candidate")


def variant_record(cid, jp):
    """Identity of a review candidate, never a substitute for a book record."""
    sid = c.digest(jp.encode())
    return dict(record_id=c.digest(["official_variant",cid,sid]), source_sha256=sid,
                category="character_names", character_id=cid, source_jp=jp,
                source_tier="official_variant", field="single_variant_label",
                entity_id=f"character:{cid}", auto_publish=False)


def roster(records, codes, previous=()):
    """Merge a partial crawl by slot. Keep historical links for unchanged slots."""
    slots = {(x["character_id"], x["code"]): x for x in previous}
    seen = {}
    for row in records:
        slot = book_slot(row)
        if not slot or slot[1] not in codes | {0}:
            continue
        jp = row["source_jp"]
        if not jp.strip():
            continue
        sid = c.digest(jp.encode())
        if row.get("source_sha256", sid) != sid:
            raise ValueError("Book source hash mismatch")
        if seen.setdefault(slot, sid) != sid:
            raise ValueError(f"Conflicting book observations for {slot}")
        if slots.get(slot, {}).get("source_sha256") != sid:
            slots[slot] = dict(character_id=slot[0], code=slot[1], source_sha256=sid,
                               record_id=row["record_id"])
    return [slots[k] for k in sorted(slots)]


def remember(root, fresh):
    """Only called on the writable authoring candidate after catalog intake."""
    dest = root/ROSTER
    codes = codes_for(root)
    if not codes or not any(book_slot(r) for r in fresh):
        return
    history = root/"catalog/observations.jsonl"
    prior = c.read(dest)["slots"] if dest.exists() else roster(c.rows(history) if history.exists() else [], codes)
    c.write(dest, dict(schema=1, slots=roster(fresh, codes, prior)))


def sources(records, slots, codes):
    refs = {s["record_id"]: s for s in slots}
    result = {}
    for r in records:
        s = refs.get(r.get("record_id"))
        if not s:
            continue
        key = s["character_id"], s["code"]
        if (book_slot(r) != key or key[1] not in codes | {0}
                or c.digest(r["source_jp"].encode()) != s["source_sha256"]):
            raise ValueError(f"Invalid home evidence {key}")
        result[key] = r
    if len(result) != len(slots):
        raise ValueError("Missing or duplicate home evidence")
    return result


def audit_crawl(records, names, api, excluded, codes):
    """Report actual cold routes even if another screen already knows the phrase."""
    result = []
    seen = set()
    for r in records:
        slot = book_slot(r)
        if not slot or slot[1] not in codes | {0}:
            continue
        cid, code = slot
        seen.add(slot)
        jp = r["source_jp"]
        sid = c.digest(jp.encode())
        if sid in excluded or not JAPANESE.search(jp):
            continue
        book = api.get(BOOK, {}).get(VOICE if code else NAME, {}).get(jp)
        missing = []
        for p in paths(code):
            table = api.get(HOME, {})
            value = table.get(p, {}).get(jp)
            if code:
                value = value or table.get(p.rsplit(".",1)[0]+"[*]", {}).get(jp)
            if not complete_ui(jp, value) or book and value != book:
                missing.append(p)
        if not code and not complete_ui(jp, names.get(jp)):
            missing.append("names")
        if not complete_ui(jp, book):
            missing.append("book")
        if missing:
            result.append(dict(character_id=cid, code=code, source_sha256=sid, missing=missing,
                               reason="route" if book or not code and names.get(jp) else "check_translation"))
    for cid in sorted({i for i, _ in seen}):
        for n in sorted(codes | {0}):
            if (cid, n) not in seen:
                result.append(dict(character_id=cid, code=n, reason="missing_observation"))
    return result


def fallback_evidence(records, selected, codes):
    """A missing code needs matching ID and literal, plus evidence from home itself."""
    possible = defaultdict(set)
    witnessed = defaultdict(set)
    for r in records:
        cid, jp = identity(r), r.get("source_jp")
        if not cid or not jp:
            continue
        slot = book_slot(r)
        if slot and slot[1] is not None:
            possible[cid, jp].add(slot[1])
        if r.get("endpoint") == HOME and c.norm(r.get("path_pattern", "")) in paths(None):
            witnessed[cid, jp].add(r.get("info_type"))
    for r in records:
        slot = book_slot(r)
        if not slot:
            continue
        cid, jp = slot[0], r["source_jp"]
        observed = witnessed.get((cid, jp))
        if not observed:
            continue
        options = possible[cid, jp]
        if not options and slot[1] is None:
            yield r
        elif (slot[1] in codes and options == {slot[1]} and
              selected.get(slot, {}).get("source_jp") == jp and
              any(type(n) is int and n > 0 and n not in codes for n in observed)):
            # Actual new home number, verified against the same actor and text.
            yield r


def plan(root, entries, bindings, records, slots, excluded, codes):
    """Add exact routes for reviewed sources. Never promote provisional entries."""
    selected = sources(records, slots, codes)
    by_jp = defaultdict(list)
    eligible = c.ko_terms.allowed_ids(entries, excluded)
    for uid in sorted(eligible):
        rel, e = entries[uid]
        by_jp[e["source_jp"]].append((rel, e))
    known = {}
    for b in bindings:
        if b["kind"] not in ("name", "api") or b.get("composition"):
            continue
        if b["kind"] == "api" and b["endpoint"] not in (HOME, BOOK):
            continue
        e = entries[b["entry_id"]][1]
        if e["publication"] != "publish":
            continue
        key = (b.get("endpoint"), c.norm(b.get("path", "")), e["source_jp"])
        known[key] = e["translation_ko"]
    additions, pending = [], []
    def link(r, code, preview=False):
        jp = r["source_jp"]
        sid = c.digest(jp.encode())
        if sid in excluded or not JAPANESE.search(jp):
            return
        name = code == 0
        targets = [(HOME, path) for path in paths(code)]
        if preview:
            targets = [(None, "")]
        elif name:
            targets += [(None, ""), (BOOK, NAME)]
        elif code is not None:
            targets += [(BOOK, VOICE)]
        existing = {known[ep, path, jp] for ep, path in targets if (ep, path, jp) in known}
        if not name:
            existing.update(known[HOME, path, jp] for path in paths(None) if (HOME, path, jp) in known)
        choices = []
        for rel, e in by_jp[jp]:
            role = e["field_role"]
            if preview and r["record_id"] not in e.get("observation_refs", []):
                continue
            if name:
                valid = (rel.startswith("authoring/ko/master/characters/") and role in ("display_text","chara_name","name")
                         or rel.startswith("authoring/ko/names/") and role == "speaker")
            else:
                valid = rel.startswith(("authoring/ko/master/character_info/", "authoring/ko/master/quests/")) and role in ("text","word")
            if valid and complete_ui(jp, e["translation_ko"]):
                choices.append((rel, e))
        values = existing | {e["translation_ko"] for _, e in choices}
        if len(values) > 1:
            raise ValueError(f"Conflicting home translations for {r['record_id']}")
        for ep, path in targets:
            key = ep, path, jp
            if key in known:
                continue
            if not choices:
                pending.append(dict(character_id=identity(r), code=code, source_sha256=sid,
                                    path=path, reason="no_unique_approved_translation"))
                continue
            rel, e = choices[0]
            addition = dict(kind="api" if ep else "name", authoring_file=rel, entry_id=e["entry_id"],
                            route_id="home_character_names" if name else "home_voice_by_info_type",
                            evidence_level="reviewed_display_route", observation_ref=r["record_id"])
            if ep:
                addition.update(endpoint=ep, path=path)
            additions.append(addition)
            known[key] = e["translation_ko"]
    for (_, code), row in sorted(selected.items()):
        link(row, code)
    variants = defaultdict(set)
    for row in records:
        cid = identity(row)
        if (cid and (cid,0) not in selected and row.get("source_tier")=="official_variant"
                and row.get("field")=="single_variant_label" and not row.get("endpoint")
                and row["record_id"]==variant_record(cid,row["source_jp"])["record_id"]):
            variants[cid].add(row["source_jp"])
    for cid, choices in sorted(variants.items()):
        if len(choices)==1:
            link(variant_record(cid, next(iter(choices))), 0, preview=True)
    for row in fallback_evidence(records, selected, codes):
        link(row, None)
    return additions, pending


def validate(selected, codes, names, api, excluded):
    """Cold-start contract. Book-first display fallback is not evidence of a home hit."""
    gaps = []
    for cid in sorted({k[0] for k in selected}):
        for code in sorted(codes | {0}):
            row = selected.get((cid, code))
            if not row:
                gaps.append((cid, code, "missing_observation"))
                continue
            jp = row["source_jp"]
            if not JAPANESE.search(jp) or c.digest(jp.encode()) in excluded:
                continue
            book = api.get(BOOK, {}).get(VOICE if code else NAME, {}).get(jp)
            if not complete_ui(jp, book) or (not code and names.get(jp) != book):
                gaps.append((cid, code, "book_or_name"))
            for path in paths(code):
                exact = api.get(HOME, {}).get(path, {}).get(jp)
                wild = api.get(HOME, {}).get(path.rsplit(".", 1)[0]+"[*]", {}).get(jp) if code else None
                if (exact or wild) != book or (wild and wild != book):
                    gaps.append((cid, code, path))
    return gaps
