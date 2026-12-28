"""Tie a current game-screen observation to reused capture bytes without re-dating them."""
import json
import re
from collections import defaultdict
from pathlib import Path

# Only endpoints with a translation role may be exported to the local work area.
SCREENS = re.compile(r'(?:home_index|gacha_(?:index|rate|detail|charainfo)|logbo_index|loginpass_index|shop_(?:index|detail|goods_index)|event_quest_[a-z_]+|mission_index|quest_(?:index|detail|list|stage|preparation)|daily_quest_index|exchange_index|event_index|character_(?:book_index|index|ability_info)|item_index|equipment_book_index)')
SCREENS = re.compile(SCREENS.pattern+r'|(?:bgm_index|character_(?:skin|story_index)|story_index|total_war_(?:index|detail)|tower_quest_(?:lobby_index|main_index)|apollo_base_index|plant_index|meltpod_index|random_box_content|snowroll_info|guide_index|release_index)')
LOG = re.compile(r'\[(\d\d:\d\d:\d\d)\].*?\[LILY-CAPTURE\] Saved (broad|strict) /([a-z_]+) \(([0-9a-f]{12}),')
NAME = re.compile(r'([a-z_]+)__[0-9a-f]{64}__([0-9a-f]{64})\.sanitized\.json')


def match(log, files, before):
    """Input is the current app process log. Do not guess between colliding selectors."""
    by_digest = defaultdict(set)
    for name in files:
        m = NAME.fullmatch(name)
        if m and SCREENS.fullmatch(m[1]):
            by_digest[m[1],m[2][:12]].add(name)
    for line in log.splitlines():
        m = LOG.search(line)
        if not m or not SCREENS.fullmatch(m[3]):
            continue
        hits = by_digest[m[3],m[4]]
        key = next(iter(hits)) if len(hits)==1 else None
        yield dict(time_local=m[1],mode=m[2],endpoint="/"+m[3],digest_prefix=m[4],
                   disposition=("ambiguous" if hits else "missing") if not key else
                               ("reobserved" if key in before else "new"), file=key)


def verify(name, data):
    key = NAME.fullmatch(name)
    if not key or not SCREENS.fullmatch(key[1]):
        raise ValueError("unexpected screen")
    doc = json.loads(data)
    if (doc.get("endpoint") != "/"+key[1] or doc.get("sanitized_sha256") != key[2]
            or not isinstance(doc.get("payload"),(dict,list))):
        raise ValueError("capture metadata mismatch")
    return doc["captured_at_utc"]


def summarize(receipts, directory):
    """Keep the original capture time distinct from the observed process time."""
    output = []
    for rec in receipts:
        name = rec["file"]
        if name:
            if Path(name).name != name or not NAME.fullmatch(name):
                raise ValueError("unexpected name")
            rec["original_utc"] = verify(name,(directory/name).read_bytes())
        output.append({k:v for k,v in rec.items() if k!="file"})
    return output


def merged(folders):
    """Project matching receipts across several local windows, retaining capture time."""
    from hashlib import sha256
    for index,folder in enumerate(folders):
        log=folder/"receipts.json"
        if not log.is_file():
            continue
        selected=folder/"latest_input.json"
        pin=json.loads(selected.read_bytes())["sha256"] if selected.exists() else None
        matches=defaultdict(set)
        for p in folder.glob("*.sanitized.json"):
            m=NAME.fullmatch(p.name)
            if m and SCREENS.fullmatch(m[1]) and (pin is None or p.name in pin):
                matches["/"+m[1],m[2][:12]].add(p)
        for r in json.loads(log.read_bytes()):
            if not isinstance(r,dict) or r.get("mode") not in ("broad","strict"):
                continue
            ep=r.get("endpoint","")
            stamp=r.get("time_local","")
            key=r.get("digest_prefix","")
            if not ep.startswith("/") or not SCREENS.fullmatch(ep[1:]) or not re.fullmatch(
                    r"[0-9a-f]{12}",key) or not re.fullmatch(r"\d\d:\d\d:\d\d",stamp):
                continue
            rec=dict(window=index+1,time_local=stamp,endpoint=ep,mode=r["mode"],digest_prefix=key)
            hits=matches[ep,key]
            if len(hits)!=1 or r.get("disposition") not in ("new","reobserved"):
                yield dict(rec,disposition="ambiguous" if hits else "missing")
                continue
            path=next(iter(hits))
            if path.is_symlink() or path.resolve().parent!=folder.resolve():
                raise ValueError("unexpected receipt path")
            data=path.read_bytes()
            digest=sha256(data).hexdigest()
            if pin is not None and digest!=pin[path.name]:
                raise ValueError("receipt does not match pinned input")
            yield dict(rec,disposition=r["disposition"],input_sha256=digest,
                       original_utc=verify(path.name,data))


ALBUM = ("word","cv","illust","description","from","birthday","height","weight")


def album_rows(payload):
    """The album has no ID. Preserve evidence of the pairing, never auto-bind it."""
    people, albums = payload.get("chara_list"), payload.get("album_list")
    if not isinstance(people,list) or not isinstance(albums,list):
        return
    for i,album in enumerate(albums):
        if not isinstance(album,dict):
            continue
        person = people[i] if len(people)==len(albums) else None
        cid = str(person.get("id","")) if isinstance(person,dict) else ""
        for field in ALBUM:
            jp = album.get(field)
            if isinstance(jp,str) and jp.strip():
                yield dict(game_id=cid if re.fullmatch(r"[1-9]\d{2,7}",cid) else None,
                           position=i,paired_by="parallel_index" if person else "unresolved",
                           field=field,path="album_list[*]."+field,source_jp=jp,auto_bind=False)


def _observed(folders, screen):
    if __package__:
        from .auth_assets.contract import read_capture
    else:
        from auth_assets.contract import read_capture
    if screen not in {"character_index","gacha_charainfo","quest_detail","mission_index",
                      "tower_quest_lobby_index","quest_preparation","total_war_detail",*QUEST_LISTS}:
        raise ValueError("not a projection")
    seen = set()
    for folder in folders:
        pin = folder/"latest_input.json"
        allowed = json.loads(pin.read_bytes())["sha256"] if pin.exists() else None
        for p in sorted(folder.glob(screen+"__*.sanitized.json")):
            if not NAME.fullmatch(p.name) or (allowed is not None and p.name not in allowed):
                continue
            if p.is_symlink() or p.resolve().parent!=folder.resolve():
                raise ValueError("unexpected capture path")
            doc = read_capture(p)
            sha = doc["input_sha256"]
            if allowed is not None and allowed[p.name]!=sha:
                raise ValueError("selection mismatch")
            if sha in seen or doc["endpoint"]!="/"+screen:
                continue
            seen.add(sha)
            if isinstance(doc["payload"],dict):
                yield sha,doc["payload"]


def mission_logos(folders):
    """Keep the actual mission ID to logo relation, not a URL guessed from the ID."""
    if __package__:
        from .source_inventory import relative
    else:
        from source_inventory import relative
    for sha,payload in _observed(folders,"mission_index"):
        groups=payload.get("mission_categories_infolist")
        if not isinstance(groups,list):
            continue
        for row in groups:
            if not isinstance(row,dict) or type(row.get("id"))!=int or row["id"]<=0:
                continue
            path=relative(row.get("logo_url"))
            if path:
                yield dict(mission_id=row["id"],path=path,input_sha256=sha,auto_bind=False)


def albums(folders):
    for sha,payload in _observed(folders,"gacha_charainfo"):
        for row in album_rows(payload):
            yield dict(row, input_sha256=sha)


def item_groups(payload):
    """Only UI component labels. The game's sorting and filtering are not inferred."""
    canvas=payload.get("character_index_canvas")
    items=canvas.get("user_accounting_item_list") if isinstance(canvas,dict) else None
    if not isinstance(items,list):
        return
    for obj in items:
        if not isinstance(obj,dict):
            continue
        for field in ("get_from","use_for"):
            rows=obj.get(field)
            if not isinstance(rows,list) or not rows:
                continue
            words=tuple(v.get("type") if isinstance(v,dict) else None for v in rows)
            if all(isinstance(s,str) and re.fullmatch(r"[一-鿿ぁ-んァ-ヺーA-Za-z0-9・ 々]{1,64}",s)
                   and re.search(r"[一-鿿ぁ-んァ-ヺ]",s) for s in words):
                yield field, words


def items(folders):
    seen=set()
    for _,payload in _observed(folders,"character_index"):
        seen.update(item_groups(payload))
    for field, words in sorted(seen):
        yield dict(field=field, components=list(words), auto_bind=False,
                   path="character_index_canvas.user_accounting_item_list[*]."+field+"[*].type")


QUEST_LISTS={"quest_index":"quest_canvas","daily_quest_index":"daily_quest_canvas",
             "event_quest_main_index":"event_quest_canvas",
             "tower_quest_main_index":"tower_quest_canvas"}


def stages(screen, payload):
    """A stage name collides across events. An index is not a detail receipt."""
    if screen=="quest_detail":
        detail=payload.get("quest_detail_canvas")
        if not isinstance(detail,dict):
            return
        sets=[[detail.get("quest_detail")]]
    else:
        canvas=payload.get(QUEST_LISTS[screen])
        if not isinstance(canvas,dict):
            return
        chapters=canvas.get("chapter_list")
        if isinstance(chapters,dict):
            chapters=chapters.values()
        elif not isinstance(chapters,list):
            chapters=[canvas.get("chapter",canvas)]
        sets=[c.get("quest_list") for c in chapters if isinstance(c,dict)]
    for records in sets:
        if not isinstance(records,list):
            continue
        for d in records:
            if not isinstance(d,dict) or d.get("story_id") or d.get("quest_type")!=1:
                continue
            ids=[d.get(f) for f in ("quest_id","difficulty_id","stage_id")]
            if any(type(v)!=int or v<=0 for v in ids):
                continue
            if not isinstance(d.get("stage_name"),str):
                continue
            refs=[d.get("starmission_id"+str(i)) for i in (1,2,3)]
            refs=[n for n in refs if type(n)==int and n>0]
            missions=d.get("star_mission")
            labels=[]
            if screen=="quest_detail" and isinstance(missions,list):
                labels=[dict(id=m["id"],jp=m["description"]) for m in missions
                        if isinstance(m,dict) and type(m.get("id"))==int and m["id"] in refs
                        and isinstance(m.get("description"),str) and m["description"].strip()]
            # Keep stable references in the index. Progress, quantity and player state
            # are not content signals. Numeric references don't prove a detail hit.
            refs_by_slot={k:d[k] for k in ("enemy_set","drop_reward","first_reward",
                                          "battle_max_wave","round_limit")
                          if type(d.get(k))==int and d[k]>=0}
            yield dict(zip(("quest_id","difficulty_id","stage_id"),ids),
                       stage_name=d["stage_name"],endpoint="/"+screen,
                       star_ids=refs,star_text=labels,content_refs=refs_by_slot,
                       enemies=isinstance(d.get("enemy_list"),list),
                       drops=isinstance(d.get("drop_set"),list))


def quest_rows(folders):
    for screen in [*QUEST_LISTS,"quest_detail"]:
        for sha,payload in _observed(folders,screen):
            for row in stages(screen,payload):
                yield dict(row,input_sha256=sha)


def pin(log, before, source, out):
    """Create a new local selection from a single session, including unchanged payloads."""
    from auth_assets.contract import read_capture
    import shutil
    if out.exists() or out.resolve().is_relative_to(source.resolve()):
        raise ValueError("choose a separate new output directory")
    receipts = list(match(log,(p.name for p in source.glob("*.sanitized.json")),set(before)))
    observed = summarize(receipts,source)
    chosen = {r["file"] for r in receipts if r["file"]}
    out.mkdir(parents=True)
    hashes = {}
    for name in sorted(chosen):
        src = source/name
        if src.is_symlink() or src.resolve().parent!=source.resolve():
            raise ValueError("unexpected file")
        hashes[name] = read_capture(src)["input_sha256"]
        shutil.copyfile(src,out/name)
    (out/"latest_input.json").write_text(json.dumps(dict(sha256=hashes)),encoding="utf8")
    (out/"receipts.json").write_text(json.dumps(observed),encoding="utf8")
    return len(observed),len(chosen)


if __name__ == "__main__":
    import argparse
    ap = argparse.ArgumentParser(description="Select previously sanitized A90 game-screen files only")
    ap.add_argument("log", type=Path, help="current process log")
    ap.add_argument("before", type=Path, help="one pre-run capture basename per line")
    ap.add_argument("source", type=Path)
    ap.add_argument("out", type=Path)
    args = ap.parse_args()
    print(pin(args.log.read_text("utf-8-sig"),args.before.read_text("utf-8-sig").splitlines(),
              args.source,args.out))
