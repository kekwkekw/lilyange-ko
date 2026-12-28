"""Project game content by typed references. No requests or account-state replay."""
import csv
import json
from collections import Counter, defaultdict
from pathlib import Path

if __package__:
    from . import capture_receipts as cr, source_inventory as inv
else:
    import capture_receipts as cr, source_inventory as inv

SCREENS = (*cr.QUEST_LISTS, "tower_quest_lobby_index", "quest_detail",
           "quest_preparation", "total_war_detail")
KEYS = ("quest_id", "difficulty_id", "stage_id")


def objects(items):
    if isinstance(items, dict):
        items = list(items.values())
    return [i for i in items if isinstance(i, dict)] if isinstance(items, list) else []


def num(x):
    return x if type(x) is int and x >= 0 else None


def word(x):
    return x if isinstance(x, str) else ""


def item_labels(items):
    # Item type is part of the ID. Quantities, drop rates and account flags are not text.
    return sorted({(i["item_type"], i["item_id"], word(i.get("name")), word(i.get("description")))
                   for i in objects(items) if num(i.get("item_type")) and num(i.get("item_id"))})


def enemy_labels(items):
    result = []
    for e in objects(items):
        if not num(e.get("id")):
            continue
        skills = []
        for kind in ("skill", "ultimate"):
            s = e.get(kind)
            if not isinstance(s, dict) or not num(s.get("id")):
                continue
            effects = []
            for slot in ("ability_set1", "ability_set2", "ability_set3"):
                v = s.get(slot)
                if isinstance(v, dict):
                    effects.append([slot, num(v.get("id")), word(v.get("name")), word(v.get("description"))])
            skills.append([kind, s["id"], num(s.get("ability_level")), word(s.get("ability_name")), effects])
        result.append([e["id"], word(e.get("name")), skills])
    return sorted(result, key=lambda e:e[0])


def stage(d, role):
    ids = [num(d.get(k)) for k in KEYS]
    if not all(ids):
        return None
    stars = [num(d.get("starmission_id"+str(i))) for i in range(1, 4)]
    record = dict(key=ids, role=role, title=word(d.get("stage_name")),
                  star_ids=stars, enemy_set=num(d.get("enemy_set")),
                  first_reward=num(d.get("first_reward")), drop_reward=num(d.get("drop_reward")))
    if role == "list":
        opened = d.get("release_flg")
        record.update(opened=opened if type(opened) is bool else None, story=num(d.get("story_id")),
                      requires=num(d.get("conditions_id")), requires_label=word(d.get("conditions_name")),
                      prizes=item_labels(d.get("prize_list")))
    elif role in ("detail","war"):
        record.update(stars=[[v["id"],v["description"]] for v in objects(d.get("star_mission"))
                             if num(v.get("id")) and v["id"] in stars and word(v.get("description"))],
                      prizes=item_labels(d.get("prize_set")), drops=item_labels(d.get("drop_set")),
                      enemies=enemy_labels(d.get("enemy_list")))
    return record


def project(screen, doc):
    if screen in cr.QUEST_LISTS:
        canvas = doc.get(cr.QUEST_LISTS[screen])
        if not isinstance(canvas,dict):
            return
        for chapter in objects(canvas.get("chapter_list", [canvas.get("chapter",canvas)])):
            for d in objects(chapter.get("quest_list")):
                if d.get("quest_type")==1 or num(d.get("story_id")):
                    yield stage(d, "list")
    elif screen=="tower_quest_lobby_index":
        canvas = doc.get("tower_quest_lobby_canvas") or {}
        for x in objects(canvas.get("chapter_list")):
            if num(x.get("quest_id")):
                opened=x.get("release_flg")
                yield dict(role="lobby", tower=x["quest_id"], title=word(x.get("chapter_name")),
                           opened=opened if type(opened) is bool else None)
    elif screen in ("quest_detail","total_war_detail"):
        normal = screen=="quest_detail"
        data = ((doc.get("quest_detail_canvas") or {}).get("quest_detail") if normal
                else doc.get("total_war_detail"))
        if isinstance(data,dict) and not data.get("story_id"):
            yield stage(data, "detail" if normal else "war")
    elif screen=="quest_preparation":
        canvas=doc.get("quest_preparation_canvas") or {}
        waves=objects(canvas.get("enemy_group_set"))
        for x in objects(canvas.get("chapter_quest")):
            record=stage(x, "preparation")
            if not record or not record["enemy_set"]:
                continue
            enemies = []
            for wave in waves:
                if num(wave.get("set_id"))!=record["enemy_set"]:
                    continue
                for cell in objects(wave.get("enemy_group")):
                    e=cell.get("enemy")
                    if (isinstance(e,dict) and num(cell.get("enemy_id"))
                            and e.get("id")==cell["enemy_id"]):
                        enemies.append(e)
            if enemies:
                yield dict(record,enemies=enemy_labels(enemies))


def projections(folders):
    for screen in SCREENS:
        for h, doc in cr._observed(folders,screen):
            for record in project(screen,doc):
                if record:
                    yield dict(record, endpoint="/"+screen, input_sha256=h)


def canonical(value):
    return json.dumps(value,ensure_ascii=False,separators=(",",":"),sort_keys=True)


def evidence(records, field, value):
    # A signature must have one meaning. Neither recency nor voting resolves collisions.
    table=defaultdict(lambda:defaultdict(list))
    for past,r in records:
        key=field(r)
        payload=value(r)
        if key and payload:
            table[key][canonical(payload)].append((past,r))
    return table


def resolve(table, key):
    values=table.get(key,{})
    if not key:
        return dict(state="no_ref")
    if not values:
        return dict(state="unknown")
    if len(values)>1:
        return dict(state="conflict",variants=len(values))
    v,refs=next(iter(values.items()))
    return dict(state="history_id" if all(t[0] for t in refs) else "current_id",
                payload=json.loads(v), stages=sorted({tuple(r["key"]) for _,r in refs}))


def chain(row, by_id):
    route=[]
    seen={row["key"][2]}
    while row.get("opened") is False:
        i=row.get("requires")
        if not i or i in seen:
            return "cycle" if i and i in seen else "unknown",route
        candidates=by_id.get(i,[])
        if len(candidates)!=1:
            return "ambiguous" if candidates else "unknown",route
        target=candidates[0]
        if row.get("requires_label") and row["requires_label"]!=target.get("title"):
            return "label_changed",route
        route.append(i)
        seen.add(i)
        row=target
    return "open_frontier" if row.get("opened") is True else "unknown",route


def proof_id(r):
    return tuple(r["key"]) if "key" in r else (r["tower"],)


def compact(rows):
    """Discard exact duplicates, retaining provenance and conflicting signatures."""
    found={}
    for r in rows:
        x={k:v for k,v in r.items() if k!="input_sha256"}
        k=canonical(x)
        if k not in found or r["input_sha256"] < found[k]["input_sha256"]:
            found[k]=r
    return list(found.values())


def catalog(current, archive):
    now=compact(current)
    # Historical flags are observations of a different account state. Never use them to plan unlocks.
    prior=compact(archive)
    records=[(False,x) for x in now]+[(True,x) for x in prior]
    index=defaultdict(list)
    lobby=defaultdict(list)
    historical=defaultdict(list)
    details=defaultdict(list)
    past_details=defaultdict(list)
    for old,r in records:
        k=proof_id(r)
        if r["role"]=="lobby" and not old:
            lobby[k[0]].append(r)
        if r["role"]=="list":
            (historical if old else index)[k].append(r)
        if r["role"]=="detail":
            (past_details if old else details)[k].append(r)
    # Total war lives in a separate namespace and has no normal enemy_set mapping.
    direct=[(old,r) for old,r in records if r["role"]=="detail"]
    stars=evidence(((old,dict(r,pair=p)) for old,r in direct for p in r["stars"]),
                   lambda r:r["pair"][0],lambda r:r["pair"][1])
    prizes=evidence(direct,lambda r:r["first_reward"],lambda r:r["prizes"])
    def drop_key(r):
        return (r["key"][1],r["drop_reward"]) if r["drop_reward"] else None
    drops=evidence(direct,drop_key,lambda r:r["drops"])
    enemies=evidence(direct,lambda r:r["enemy_set"],lambda r:r["enemies"])
    preparations=evidence(((old,r)for old,r in records if r["role"]=="preparation"),
                          lambda r:r["enemy_set"],lambda r:r["enemies"])
    by_id=defaultdict(list)
    for key,group in index.items():
        by_id[key[2]].extend(group)
    extra={k:v for k,v in historical.items() if k not in index and k[0] in lobby
           and not any(i[0]==k[0] for i in index)}
    links=[]
    for k,group in sorted({**index,**extra}.items()):
        archived=k in extra
        is_current=bool(details.get(k))
        if len(group)>1:
            links.append(dict(key=list(k), state="conflict", inputs=sorted(r["input_sha256"]for r in group),
                              history_only=archived, detail_observed=is_current,auto_open=False))
            continue
        r=group[0]
        state=("history_list" if archived else "locked" if r["opened"] is False else
               "open" if r["opened"] is True else "unknown")
        reason,route=chain(r,by_id) if state=="locked" else ("not_applicable",[])
        def compatible(a):
            return (a["title"]==r["title"] and all(a.get(f)==r.get(f)for f in
                    ("star_ids","enemy_set","drop_reward","first_reward")))
        fresh=[a for a in details.get(k,[]) if compatible(a)]
        past=[a for a in past_details.get(k,[]) if compatible(a)]
        link=dict(key=list(k), title=r["title"], endpoint=r["endpoint"], input_sha256=r["input_sha256"],
                  state=state, history_only=archived, story=r["story"], prerequisite_state=reason,
                  prerequisite_ids=route,detail_observed=is_current,matched_current=bool(fresh),
                  matched_history=bool(past), auto_open=False,auto_bind=False)
        if not r["story"]:
            link.update(stars=[dict(id=i,**resolve(stars,i)) for i in r["star_ids"]],
                        first_reward=r["first_reward"],prize_list=r["prizes"],
                        prize_by_id=resolve(prizes,r["first_reward"]),drop_reward=r["drop_reward"],
                        drops=resolve(drops,drop_key(r)),enemy_set=r["enemy_set"],
                        enemies=resolve(enemies,r["enemy_set"]),
                        preparation=resolve(preparations,r["enemy_set"]))
        links.append(link)
    towers=[]
    for tid,group in sorted(lobby.items()):
        towers.append(dict(tower=tid,name=group[0]["title"] if len(group)==1 else "",
                           open=group[0]["opened"] if len(group)==1 else None,
                           current_list=sum(key[0]==tid for key in index),
                           history_list=sum(key[0]==tid for key in historical),
                           detail=sum(key[0]==tid for key in details),
                           history_detail=sum(key[0]==tid for key in past_details)))
    return links,towers,compact([*now,*prior])


def schedules(official):
    """Join by exact guide subsection label, not by weekday, lobby order or icon."""
    import re
    path = official/"guide/snapshots/guide/strings.jsonl"
    guide = {x["json_pointer"]:x["source_jp"].strip() for x in inv.lines(path)}
    result=defaultdict(set)
    for key,jp in guide.items():
        prefix=re.fullmatch(r"(.+/data/)(\d+)/text",key)
        label=re.fullmatch(r"・(.+)タワー",jp)
        if not prefix or not label:
            continue
        for i in range(1,5):
            text=guide.get(f"{prefix[1]}{int(prefix[2])+i}/text","")
            if not text or text.startswith("・"):
                break
            days=re.match(r"([日月火水木金土]+)曜日",text)
            if days:
                result[label[1]].add(days[1].translate(str.maketrans("日月火水木金土","일월화수목금토")))
                break
    return {label:next(iter(days)) for label,days in result.items() if len(days)==1}


def attach_scenarios(links, positions, cdn):
    index=inv.read(cdn/"translations/ko/scenario_index.json",{})
    asked={str(x["story"]) for x in links if x.get("story")}
    stats=defaultdict(Counter)
    for x in inv.lines(positions):
        if str(x.get("script")) in asked:
            stats[str(x["script"])][x["status"]]+=1
    for x in links:
        if x.get("story"):
            i=str(x["story"])
            x["script"]=dict(id=i, positions=sum(stats[i].values()), statuses=dict(stats[i]),
                             indexed=i in index)


def safe(cell):
    return "'"+cell if isinstance(cell,str) and cell.lstrip().startswith(("=","@","+","-")) else cell


def sheet(path,header,rows):
    with path.open("w",encoding="utf-8-sig",newline="") as f:
        out=csv.writer(f)
        out.writerow(header)
        for row in rows:
            out.writerow([safe(i) for i in row])


def build(dest, inputs, positions, cdn, official, previous=None):
    current=list(inv.lines(inputs/"quest_evidence.jsonl"))
    history=list(inv.lines(inputs/"quest_archive.jsonl"))
    if previous:
        history.extend(inv.lines(previous/"quest_memory.jsonl"))
    links,towers,mem=catalog(current,history)
    attach_scenarios(links,positions,cdn)
    days=schedules(official)
    for tower in towers:
        label=tower["name"].partition("【")[2].partition("】")[0]
        tower["weekdays"]=days.get(label)
    inv.dump(dest/"quest_links.jsonl",links)
    inv.dump(dest/"quest_memory.jsonl",mem)
    inv.dump(dest/"quest_towers.jsonl",towers)
    def joined(ref):
        return ref["state"] in ("history_id","current_id")
    def outline(group):
        return dict(rows=len(group),stars=sum(joined(s)for r in group for s in r["stars"]),
            prize_list=sum(bool(r["prize_list"]) for r in group),
            prizes_confirmed=sum(joined(r["prize_by_id"]) and
                canonical(r["prize_list"])==canonical(r["prize_by_id"]["payload"]) for r in group),
            drop=dict(Counter(r["drops"]["state"] for r in group)),
            enemy=dict(Counter(r["enemies"]["state"] for r in group)),
            preparation=dict(Counter(r["preparation"]["state"] for r in group)))
    locked=[r for r in links if r["state"]=="locked" and not r.get("story")]
    old=[r for r in links if r["state"]=="history_list" and not r.get("story")]
    stories=[r for r in links if r["state"]=="locked" and r.get("story")]
    fights=[r for r in links if not r.get("story") and r["state"] not in ("history_list","conflict")]
    summary=dict(source="projected" if current else "not_supplied",current=len(fights),
                 direct=sum(r["matched_current"] for r in fights),
                 past_only=sum(r["matched_history"] and not r["matched_current"] for r in fights),
                 locked=outline(locked),history_list=outline(old),towers=towers,
                 locked_stories=len(stories),positions=sum(r["script"]["positions"] for r in stories),
                 covered=sum(r["script"]["statuses"].get("covered",0) for r in stories),
                 frontier=dict(Counter(r["prerequisite_ids"][-1] for r in locked
                                       if r["prerequisite_state"]=="open_frontier")),
                 conflicting_lists=sum(r["state"]=="conflict" for r in links),
                 total_war_sections=len({tuple(r["key"]) for r in current if r["role"]=="war"}),
                 auto_open=False,auto_bind=False)
    # One row per last open prerequisite, even when paths split at story nodes.
    starts={r["key"][2]:r["title"] for r in links if r["state"]=="open"}
    def frontiers():
        for first,n in sorted(summary["frontier"].items()):
            def member(r):
                return r["prerequisite_state"]=="open_frontier" and r["prerequisite_ids"][-1]==first
            chain=[r for r in locked+stories if member(r)]
            yield [first,starts[first]," / ".join(str(x["key"][2])for x in chain if len(x["prerequisite_ids"])==1),
                   n,len(chain)-n,sum(bool(x.get("story")) and x["script"]["positions"] for x in chain)]
    sheet(dest/"quest_frontier.csv",["현재 열린 선행 ID","목록 표기","바로 다음 조건부 ID","뒤의 잠금 전투 수",
                                    "뒤의 잠금 스토리 수","해당 대본 위치 수"],frontiers())
    sheet(dest/"quest_access.csv",["구분","장","난이도","스테이지","목록 원문","스토리 ID","대본 위치",
          "현재 상세 동일 참조","과거 상세 동일 참조","선행 판정","앞에서부터 선행 ID","별 조건 ID","조건 원문(번호 대조)",
          "목록 보상(유형·ID·이름)","드롭 ID","드롭 대조","드롭 후보(다른 상세의 유형·ID·이름)","적 편성 ID","적 편성 대조","출격 준비 대조"],
          ([
           r["state"],*r["key"],r.get("title"),r.get("story") or "",r.get("script",{}).get("positions"),
           r.get("matched_current"),r.get("matched_history"),r.get("prerequisite_state"),
           " → ".join(map(str,reversed(r.get("prerequisite_ids",[])))),
           " / ".join(str(s["id"] or "")for s in r.get("stars",[])),
           "\n".join(s.get("payload","") for s in r.get("stars",[])),
           "\n".join(f"{i}/{j} {name}" for i,j,name,_ in r.get("prize_list",[])),
           r.get("drop_reward"),r.get("drops",{}).get("state"),
           "\n".join(f"{i}/{j} {name}" for i,j,name,_ in r.get("drops",{}).get("payload",[])),
           r.get("enemy_set"),r.get("enemies",{}).get("state"),r.get("preparation",{}).get("state")
          ] for r in links))
    (dest/"quest_relations.json").write_text(json.dumps(summary,ensure_ascii=False,indent=2),encoding="utf8")
    return summary
