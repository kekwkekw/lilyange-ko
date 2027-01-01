"""Build a local-only, offline character/field index. No new translations or runtime claims."""
from pathlib import Path
import csv
from collections import Counter, defaultdict
from hashlib import sha256
import json
import re

if __package__:
    from . import source_inventory as inv
else:
    import source_inventory as inv


def digest(value):
    return sha256(value.encode("utf8")).hexdigest()


def diff(before, now):
    for k in sorted(before.keys() | now.keys()):
        a,b=before.get(k),now.get(k)
        if a==b:
            continue
        state=("added" if a is None else "not_observed" if b is None else
               "source_changed" if [x[0] for x in a]!=[x[0] for x in b] else "cdn_changed")
        yield {"slot":k,"change":state,"before":a,"after":b}


def name_source(row):
    if row.get("base_selected"):
        return "기본"
    if not row.get("variants"):
        return "라벨 없음"
    if row.get("selected"):
        return "특효"
    if row.get("book_names"):
        return "도감"
    return "후보"


def index_fields(dest, slots, previous):
    """Compare by slot and grouped source+translation hashes, not list length."""
    current={key:[list(v) for v in sorted(values,key=lambda v:(v[0],v[1] or ""))]
             for key,values in slots.items()}
    old=previous/"field_hashes.jsonl" if previous else None
    inv.dump(dest/"field_hashes.jsonl",
             ({"slot":k,"values":current[k]} for k in sorted(current)))
    changes=[]
    if old and old.is_file():
        prior={x["slot"]:x["values"] for x in inv.lines(old)}
        changes.extend(diff(prior,current))
    inv.dump(dest/"field_changes.jsonl",changes)
    return {"compared":bool(old and old.is_file()),"slots":len(current),
            "changes":dict(Counter((d["slot"].split("/")[0]+" "+d["change"]) for d in changes))}


STAGE_KEYS = ("quest_id", "difficulty_id", "stage_id")


def stage_key(row):
    return tuple(row[f] for f in STAGE_KEYS)


def quest_board(rows, previous=()):
    # Keep a history of observed stage IDs, never promote it to a fresh hit.
    old={stage_key(r) for r in previous if r.get("detail_observed") or r.get("past_detail")}
    found=defaultdict(list)
    for r in rows:
        found[stage_key(r)].append(r)
    for ids,group in sorted(found.items()):
        summaries=sorted({d["endpoint"] for d in group if d["endpoint"]!="/quest_detail"})
        details=[d for d in group if d["endpoint"]=="/quest_detail"]
        refs=defaultdict(set)
        for d in group:
            if d["endpoint"]!="/quest_detail":
                for k,v in d.get("content_refs",{}).items():
                    refs[k].add(v)
        yield dict(zip(STAGE_KEYS,ids),
            labels=sorted({d["stage_name"] for d in group}), indexes=summaries,
            content_refs={k:sorted(refs[k]) for k in sorted(refs)},
            detail_observed=bool(details), past_detail=ids in old,
            enemy_list=any(d["enemies"] for d in details),
            drop_set=any(d["drops"] for d in details),
            star_ids=sorted({i for d in group for i in d.get("star_ids",[])}),
            evidence=sorted({d["input_sha256"] for d in details}),auto_open=False)


def quest_plan(dest, quests, previous, comparable):
    """Carry prior detail evidence over skipped runs, never as a current hit.

    A list signature cannot establish that the underlying enemies or drops stayed
    put. Compare to the last *detail* visit, not a later unvisited list version.
    """
    known={stage_key(r):r for r in previous}
    tasks=[]
    for row in quests:
        key=stage_key(row)
        old=known.get(key,{})
        def signature(d):
            return dict(labels=d["labels"],star_ids=d["star_ids"],content_refs=d.get("content_refs",{}))
        sig=signature(row)
        last=old.get("last_detail")
        if last is None and old.get("detail_observed"):
            last=signature(old)
        proof=old.get("last_evidence",old.get("evidence",[]))
        if row["detail_observed"]:
            reason="observed"
            last=sig
            proof=row["evidence"]
        elif comparable and not old:
            reason="first_in_index"
        elif last and last!=sig:
            reason="changed_since_detail"
        elif not last and old and signature(old)!=sig:
            reason="index_changed"
        elif last:
            reason="past_only"
        else:
            reason="need_detail"
        row["followup"]=reason
        known[key]={**dict(zip(STAGE_KEYS,key)),**sig,"past_detail":row["detail_observed"]
                    or row["past_detail"],"last_detail":last,"last_evidence":proof}
        if reason!="observed":
            tasks.append(row)
    inv.dump(dest/"quest_history.jsonl",(known[k] for k in sorted(known)))
    actions={"first_in_index":"목록에서 처음 확인","changed_since_detail":"상세 확인 후 이름·조건·참조 차이",
             "index_changed":"목록 이름·조건·참조 차이","need_detail":"상세 미확보",
             "past_only":"과거 상세 있음 · 변경 표본 점검"}
    groups={"/event_quest_main_index":"이벤트","/quest_index":"메인",
            "/daily_quest_index":"일일","/tower_quest_main_index":"타워"}
    access={tuple(r["key"]): (r["state"],r.get("prerequisite_ids",[]))
            for r in inv.lines(dest/"quest_links.jsonl") if not r.get("history_only")}
    def priority(d):
        state,route=access.get(stage_key(d),("",[]))
        return (state=="locked",len(route),list(actions).index(d["followup"]),min(
            (list(groups).index(k) for k in d["indexes"] if k in groups),default=len(groups)),stage_key(d))
    with (dest/"quest_followup.csv").open("w",encoding="utf-8-sig",newline="") as f:
        out=csv.writer(f)
        out.writerow(["확인 사유","화면","장 ID","난이도 ID","스테이지 ID","목록 표기","별 조건 ID","목록 개방 판정","앞에서부터 선행 ID"])
        for d in sorted(tasks,key=priority):
            name=" | ".join(d["labels"])
            state,route=access.get(stage_key(d),("",[]))
            out.writerow([actions[d["followup"]]," · ".join(groups.get(i,"기타") for i in d["indexes"]),
                *stage_key(d),"'"+name if name.lstrip().startswith(("=","+","-","@")) else name,
                " ".join(map(str,d["star_ids"])),state," → ".join(map(str,reversed(route)))])
    return dict(Counter(r["followup"] for r in quests))


def highlights(rows, previous, changes):
    """Non-exclusive local review filters. Book visibility is not a release date."""
    known={r["id"] for r in previous}
    changed=set()
    for x in changes:
        if x["change"]!="source_changed":
            continue
        m=re.match(r"(?:story/chara|(?:skill|name|voice|profile|album)/)(\d+)(?:_|/|$)",x["slot"])
        if m:
            changed.add(m[1])
    for r in rows:
        s=Counter(r["slots"])
        flags=[]
        if known and r["id"] not in known:
            flags.append("added")
        if (not r["book"] and s["skills"]>0 and s["commands"]>0 and
                s["skills"]==s["exact"] and s["covered"]==s["commands"]):
            flags.append("ahead")
        if any(t.startswith("/character_book_index ") for t in r["current"]):
            flags.append("book_seen")
        if r["id"] in changed:
            flags.append("changed")
        if ((r["jp"] and not r["ko"]) or s["commands"]>s["covered"] or s["ui_only"] or
                s["check"] or s["album_reuse"] or s["book_review"] or
                any("일본어" in n for n in r["screens"])):
            flags.append("review")
        if not r["book"] or not s["skills"] or not s["commands"]:
            flags.append("missing")
        r["flags"]=flags
    return dict(compared_ids=bool(known), counts=dict(Counter(f for r in rows for f in r["flags"])))


def display_checks(folder):
    layers=folder/"gacha_layers.json"
    ads=folder/"home_ads.json"
    g=inv.read(layers)["summary"] if layers.is_file() else {}
    h=inv.read(ads)["summary"] if ads.is_file() else {}
    return dict(gacha=g.get("pending") if g.get("slots") else None,
                popup=h.get("popup_checks") if h.get("observed") else None,
                home_issues=h.get("input_issues",[]))


def build(run,cdn,ready,previous=None):
    dest=ready/"Sources"
    official=run/"official/runs/refresh-01"
    obs=run/"local/obs"
    root=cdn/"translations/ko"
    api=inv.read(root/"api_dict.json",{})
    ui=inv.read(root/"ui.json",{})
    names=inv.read(root/"names.json",{})
    slots=defaultdict(set)
    def add(key,jp,ko):
        slots[key].add((digest(jp),digest(ko) if ko else None))
    def lookup(endpoint,path,jp):
        return api.get(endpoint,{}).get(path,{}).get(jp)
    roster={str(d["game_id"]):d for d in inv.lines(dest/"official_roster.jsonl")}
    aliases=defaultdict(set)
    wiki=Counter(x["profile"].get("name") for x in inv.read(
        official/"community-profiles/profiles.json",{}).get("items",[]) if x.get("profile"))
    future=defaultdict(set)
    for d in inv.lines(dest/"characters.jsonl"):
        if d.get("game_id"):
            future[str(d["game_id"])].add(d["name_jp"])
    stats=defaultdict(Counter)
    jp_skills=defaultdict(set)
    scripts=defaultdict(set)
    story_totals=Counter()
    for d in inv.lines(ready.parent/"work/inputs/scenarios/positions.jsonl"):
        script=d["script"]
        add("story/"+script+"/"+d["position"],d["source_jp"],d.get("translation_ko"))
        story_totals[d["status"]]+=1
        match=re.match(r"chara(\d+)_",script)
        if match:
            cid=match[1]
            scripts[cid].add(script)
            stats[cid]["commands"]+=1
            stats[cid]["covered"]+=int(d["status"]=="covered")
    for d in inv.lines(official/"skills/snapshots/known-ids/strings.jsonl"):
        cid=str(d["character_id"])
        jp=d["source_jp"]
        path=re.sub(r"/[0-9]+(?=/|$)","[*]",d["json_pointer"]).strip("/").replace("/",".")
        ko=lookup("/character_ability_info",path,jp)
        add("/".join(map(str,["skill",cid,path,d.get("ability_id"),d.get("ability_level"),
                             d["json_pointer"]])),jp,ko)
        stats[cid]["skills"]+=1
        jp_skills[cid].add(jp)
        stats[cid]["exact" if ko else "non_jp" if not d["has_japanese"] else
                   "ui_only" if ui.get(jp) else "check"]+=1
    current=defaultdict(set)
    # Historic inputs also contain current_* snapshots. Require an observation receipt.
    receipt=inv.read(obs/"receipts.json",[])
    recent={r["endpoint"] for r in receipt if r["disposition"] in ("new","reobserved")}
    digests={r["input_sha256"] for r in receipt if r.get("input_sha256")}
    for d in inv.lines(obs/"current_texts.jsonl"):
        if d["endpoint"] not in recent or (digests and d.get("input_sha256") not in digests):
            continue
        if d["category"]=="character_names" and d.get("character_id"):
            current[str(d["character_id"])].add(d["endpoint"]+"  "+d["source_jp"])
    book={}
    for d in inv.lines(obs/"texts.jsonl"):
        if not d.get("character_id"):
            continue
        cid=str(d["character_id"])
        if d["category"]=="character_names":
            if d["endpoint"] in {"/gacha_charainfo","/character_book_index","/character_index"}:
                aliases[cid].add(d["source_jp"])
            continue
        if d["endpoint"]!="/character_book_index" or d["category"] not in (
                "character_profiles","character_voice_lines") or d.get("info_type") is None:
            continue
        key=(cid,d["info_type"])
        if key not in book or book[key]["last_seen"]<d["last_seen"]:
            book[key]=d
    book_map=defaultdict(set)
    for (cid,info),d in book.items():
        jp=d["source_jp"]
        ko=lookup(d["endpoint"],d["path_pattern"],jp)
        group="profile" if d["category"]=="character_profiles" else "voice"
        book_map[cid,jp].add(info)
        stats[cid][group]+=1
        stats[cid][group+"_exact"]+=int(bool(ko))
        add(f"{group}/{cid}/{info}",jp,ko)
    images=defaultdict(set)
    for d in inv.lines(dest/"images.jsonl"):
        m=re.search(r"/chara(\d{4})(?:_|\.)",d["path"])
        if not m:
            continue
        cid=m[1]
        if cid not in roster and cid not in stats:
            continue
        images[cid].add(d["path"])
        stats[cid]["image_paths"]+=1
        stats[cid]["file_paths"]+=int(bool(d.get("previous_sha256")))
        stats[cid]["bound_paths"]+=int(bool(d.get("bindings")))
    # Visual checks are annotated by hand on this run only. No status inferred from a hash.
    visuals=defaultdict(list)
    for d in inv.lines(obs/"screen_checks.jsonl"):
        visuals[str(d["game_id"])].append(d["note"])
    routes=[]
    for row in inv.lines(obs/"album_rows.jsonl"):
        cid=row["game_id"]
        jp=row["source_jp"]
        ko=lookup("/gacha_charainfo",row["path"],jp)
        book_ko=lookup("/character_book_index","characters_book[*].character_info[*].text",jp)
        routes.append(dict(row,book_types=sorted(book_map[cid,jp]),exact_ko=ko,book_ko=book_ko))
        if cid:
            stats[cid]["album"]+=1
            stats[cid]["album_exact"]+=int(bool(ko))
            stats[cid]["album_reuse"]+=int(bool(book_map[cid,jp] and book_ko and not ko))
            add("album/"+cid+"/"+row["path"],jp,ko)
    inv.dump(dest/"album_routes.jsonl",routes)
    # Never convert a book row to a gacha hit. Only create a reuse lead for a
    # mapping actually seen with this type, and keep the exact path separate.
    mapping={("from",2001),("birthday",2002),("cv",2005),("illust",2006),
             ("description",2007),("word",10012)}
    witnessed={(d["field"],t) for d in routes for t in d["book_types"]} & mapping
    by_type={n:f for f,n in witnessed}
    seen_album={(r["game_id"],r["field"],r["source_jp"]) for r in routes}
    leads=[]
    for (cid,i),d in sorted(book.items()):
        if i not in by_type:
            continue
        field=by_type[i]
        jp=d["source_jp"]
        path="album_list[*]."+field
        leads.append(dict(game_id=cid,info_type=i,field=field,path=path,source_jp=jp,
                       gacha_observed=(cid,field,jp) in seen_album,
                       book_ko=lookup(d["endpoint"],d["path_pattern"],jp),
                       exact_ko=lookup("/gacha_charainfo",path,jp),auto_bind=False))
    inv.dump(dest/"album_reuse_candidates.jsonl",leads)
    # An album key can exist when the book key is missing. Preserve disagreements
    # and UI fallbacks rather than promoting a different path to an exact hit.
    reverse=[]
    for (cid,kind),row in sorted(book.items()):
        jp=row["source_jp"]
        if not re.search(r"[ぁ-ゟァ-ヿ㐀-鿿々]",jp):
            continue
        if lookup("/character_book_index",row["path_pattern"],jp):
            continue
        path="album_list[*]."+by_type[kind] if kind in by_type else None
        album=lookup("/gacha_charainfo",path,jp) if path else None
        candidates={v for v in (album,ui.get(jp)) if v}
        reverse.append(dict(game_id=cid,info_type=kind,source_jp=jp,book_path=row["path_pattern"],
                        album_path=path,album_ko=album,ui_ko=ui.get(jp),conflict=len(candidates)>1,
                        display="not_inferred",auto_bind=False))
        stats[cid]["book_review"]+=1
    inv.dump(dest/"book_reuse_candidates.jsonl",reverse)
    groups=[]
    for row in inv.lines(obs/"item_rows.jsonl"):
        # Do not create a joined JP string. Several real screens reorder or drop labels.
        ko=[lookup("/character_index",row["path"],s) for s in row["components"]]
        groups.append(dict(row,component_ko=ko,screen_text=None))
    inv.dump(dest/"item_components.jsonl",groups)
    observed=list(inv.lines(obs/"quest_rows.jsonl"))
    old_file=previous/"quest_history.jsonl" if previous else None
    if previous and not old_file.is_file():
        old_file=previous/"quest_coverage.jsonl"
    old_quests=list(inv.lines(old_file)) if old_file else []
    quests=list(quest_board(observed,old_quests))
    followup=quest_plan(dest,quests,old_quests,bool(old_quests))
    inv.dump(dest/"quest_coverage.jsonl",quests)
    # Only confirmed text per mission ID. An index reference is exposure, not proof of UI.
    star=defaultdict(set)
    for d in observed:
        for item in d.get("star_text",[]):
            star[item["id"]].add((item["jp"],d["stage_id"]))
    info=[]
    for mid in sorted({i for q in quests for i in q["star_ids"]}):
        values=sorted({v for v,_ in star[mid]})
        path="quest_detail_canvas.quest_detail.star_mission[*].description"
        info.append(dict(id=mid,paths=dict(Counter(k for q in quests if mid in q["star_ids"]
                                              for k in q["indexes"])),
                         observed_stages=sorted({sid for _,sid in star[mid]}),
                         sources=[dict(jp=s,exact=lookup("/quest_detail",path,s),ui=ui.get(s))
                                  for s in values],
                         ambiguous=len(values)>1,auto_bind=False))
    inv.dump(dest/"quest_missions.jsonl",info)
    rows=[]
    for cid in sorted(roster.keys()|stats.keys()|aliases.keys()):
        base=roster.get(cid,{})
        jp=base.get("display_name") or ""
        ko=names.get(jp) or ""
        values=(aliases[cid]|set(base.get("variants",[]))|set(base.get("portrait_labels",[]))
                |set(base.get("event_names",[]))|set(base.get("book_names",[])))
        for n in sorted(values):
            if n:
                add("name/"+cid,n,names.get(n))
        labels=sorted(v for v in values if v)
        search=" ".join(labels+[names.get(n,"") for n in labels]+sorted(future[cid]))
        rows.append(dict(id=cid, jp=jp, ko=ko, source=name_source(base), search=search,
            catalog=bool(base.get("catalog_id")),base=base.get("base_selected"), events=base.get("event_names",[]),
            book=base.get("book_names",[]), book_file=base.get("book_file_time"),
            labels=labels,slots=dict(stats[cid]), current=sorted(current[cid]),
            skills_source=base.get("skill"), skill_unique=len(jp_skills[cid]), scripts=sorted(scripts[cid]),
            images=sorted(images[cid]),future=sorted(future[cid]),wiki=[n for n in labels if wiki[n]],
            screens=visuals[cid],auto_publish=False))
    fields_diff=index_fields(dest,slots,previous)
    summary=highlights(rows,inv.lines(previous/"characters_status.jsonl") if previous else (),
                       inv.lines(dest/"field_changes.jsonl"))
    inv.dump(dest/"characters_status.jsonl",rows)
    with (dest/"roster.csv").open("w",encoding="utf-8-sig",newline="") as stream:
        writer=csv.writer(stream)
        fields="id jp ko source skill_unique scripts book current screens flags".split()
        counts=sorted({k for x in rows for k in x["slots"]})
        writer.writerow(fields+counts)
        for d in rows:
            def cell(v):
                v=" | ".join(v) if isinstance(v,list) else str(v)
                return "'"+v if v.startswith(("=","+","-","@")) else v
            writer.writerow([cell(d[k]) for k in fields]+[d["slots"].get(k,0) for k in counts])
    totals=Counter()
    for d in rows:
        totals.update(d["slots"])
    meta=dict(manifest=sha256((cdn/"manifest.json").read_bytes()).hexdigest(),
              characters=len(rows),names=dict(Counter(x["source"] for x in rows)),
              totals=dict(totals),story=dict(story_totals),fields=fields_diff,highlights=summary,
              session_receipts=len(inv.read(obs/"receipts.json",[])),
              item_groups=dict(Counter(x["field"] for x in groups)),quest_followup=followup,
              book_review=len(reverse),
              quests={k:dict(indexed=sum(k in r["indexes"] for r in quests),
                             detail=sum(k in r["indexes"] and r["detail_observed"] for r in quests))
                      for k in sorted({v for r in quests for v in r["indexes"]})})
    if __package__:
        from .source_delta import coverage
    else:
        from source_delta import coverage
    meta.update(coverage(run,ready,cdn,previous))
    meta["display_checks"]=display_checks(ready/"Images")
    meta["relations"]=inv.read(dest/"quest_relations.json")
    meta["client"]=inv.read(dest/"client_summary.json")
    intake=ready/"Text/INTAKE.json"
    if intake.is_file() and (ready/"Text/02_review/route_replay.csv").is_file():
        meta["route_replay"]=inv.read(intake).get("unbound_replay")
    (dest/"board.json").write_text(json.dumps(meta,ensure_ascii=False,indent=2),encoding="utf8")
    html=PAGE.replace("/*DATA*/",json.dumps([meta,rows],ensure_ascii=False).replace("<",r"\u003c"))
    (ready/"INDEX_KO.html").write_text(html,encoding="utf8")
    return meta


PAGE="""<!doctype html><html lang="ko"><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>리리안제 · 캐릭터별 수집 현황</title>
<style>
body{background:#f5f6fb;color:#192442;font:15px/1.55 system-ui;margin:0 auto;max-width:1240px;padding:22px}
h1{letter-spacing:-1px;margin:.5em 0}a{color:#45489c}nav{display:flex;gap:1em;flex-wrap:wrap}
header{background:#eef0ff;border-radius:16px;padding:14px 24px;margin:1em 0}input,select,button{font:inherit;border:1px solid #bbc4da;border-radius:8px;padding:8px 13px;background:white}
button{cursor:pointer;color:#3645a4}#rows{overflow:auto}summary,.cols{display:grid;grid-template-columns:70px minmax(200px,1.4fr) 110px 142px 100px 110px 115px 120px;min-width:985px;gap:8px;padding:12px 14px;align-items:center}
details{background:white;margin:4px 0;border-radius:9px}summary{cursor:pointer}summary:hover,details[open]{background:#e8f3ff}
small{display:block;color:#56617a}article{padding:12px 28px;white-space:pre-wrap;overflow-wrap:anywhere}.cols{font-weight:bold}
#bar,#tags{display:flex;gap:9px;align-items:center;flex-wrap:wrap}.warn{color:#ae423d}p{margin:.6em 0}strong{color:#285998}
#tags{margin:12px 0}#tags [aria-pressed=true]{background:#384789;color:white}button:disabled{opacity:.6}
</style><nav><a href="Images/GALLERY.html">이미지 비교</a><a href="Sources/roster.csv">전체 CSV</a><a href="Sources/album_routes.jsonl">가챠 경로</a><a href="Sources/album_reuse_candidates.jsonl">도감 재사용 후보</a><a href="Sources/item_components.jsonl">아이템 구성 문구</a><a href="Sources/quest_coverage.jsonl">스테이지별 상세</a><a href="Sources/quest_missions.jsonl">별 획득 조건</a><a href="Sources/field_changes.jsonl">변경 필드</a><a href="Sources/stage_coverage.json">수집 단계</a></nav>
<h1>리리안제 · 캐릭터별 수집 현황</h1><header id="intro"></header>
<p id="checks"></p>
<div id="tags"></div>
<small>표시한 범주는 서로 겹칩니다. 선제 번역은 도감 미관측 중 스킬·개인 스토리가 모두 일치한 ID입니다. 도감 관측은 이번 응답에 있는 이름이며 출시일이나 보유 여부를 뜻하지 않습니다. 원문 변경은 직전 수집과 비교하고 기존 시나리오의 원문 불일치는 경로 검토에 남깁니다. 미확보는 도감·스킬·개인 스토리 중 하나 이상이 없는 경우입니다.</small>
<div id="bar"><input id="q" placeholder="게임 ID · 한국어 · 일본어 · 스크립트"><select id="filter"><option>전체</option><option>도감 미관측</option><option>스킬 미확보</option><option>이름 재확인</option><option>시나리오 확인</option><option>실기 기록</option></select>
<button id="quick">1613 · 1615 · 1616 · 1617</button><button id="all">초기화</button><b id="count"></b></div>
<div id="rows"><div class="cols"><span>ID</span><span>이름과 근거</span><span>스킬</span><span>개인 시나리오</span><span>프로필</span><span>도감 대사</span><span>그림 경로</span><span>실기</span></div><section id="list"></section></div>
<script>
const [m,data]=/*DATA*/, $=id=>document.getElementById(id);
for(const [kind,title,file] of [['gacha','가챠 기본·교대','gacha_label_tasks.json'],['popup','홈 팝업','popup_followup.json']]){
 const n=m.display_checks[kind], link=document.createElement('a');
 link.textContent=title+' '+(n==null?'관측 자료 확인 필요':'확인 대기 '+n+'건');
 if(n!=null)link.href='Images/'+file;
 if(n!==0)link.style.color='#a43614';
 $('checks').append(link,'  ');
}
if(m.display_checks.home_issues.length)$('checks').append('홈 자료의 수집 시각과 범위를 확인하세요.');
$('intro').textContent=m.characters+' ID  ·  스킬 '+m.totals.skills+'행  ·  도감과 가챠는 개별 경로로 확인합니다. 스킬·프로필·대사는 사전 경로 일치/수집, 시나리오는 위치·원문 일치/명령, 그림은 ID가 명시된 경로의 파일 근거/관측 수입니다. 이름 옆 기본·특효·도감은 이름 선택을 보완한 출처입니다. 행을 눌러 실제 근거를 확인하세요. 비교 manifest '+m.manifest.slice(0,12);
const groups={'/quest_index':'메인','/event_quest_main_index':'이벤트','/daily_quest_index':'일일','/tower_quest_main_index':'타워'};
if(m.book_review){
 const bookLink=document.createElement('a');
 bookLink.href='Sources/book_reuse_candidates.jsonl';
 bookLink.textContent='도감 사전의 일본어 원문 재확인 '+m.book_review+'건 · 가챠 및 UI 사전 후보';
 $('intro').append(document.createElement('br'),bookLink);
}
if(Object.keys(m.logos).length){
 let a=document.createElement('a');
 a.href='Sources/logo_review.jsonl';
 a.textContent='현재 로고 · 원본 확인 '+(m.logos.check_source||0)+' · 육안 확인 '+(m.logos.inspect||0)+' · 경로 있음 '+(m.logos.bound||0);
 $('intro').append(document.createElement('br'),a);
}
if(Object.keys(m.quests).length){
 let p=document.createElement('p');
 p.textContent='스테이지 상세 수신 / 목록 관측    '+Object.entries(m.quests).map(([key,v])=>(groups[key]||key)+' '+v.detail+' / '+v.indexed).join(' · ');
 $('intro').append(p);
 let a=document.createElement('a');
 a.href='Sources/quest_followup.csv';a.textContent='상세 재방문 후보 CSV · 잠긴 항목은 뒤에 별도 표시';
 $('intro').append(a);
}
if(m.route_replay){
 const r=m.route_replay,a=document.createElement('a');
 a.href='Text/02_review/route_replay.csv';
 a.textContent='API 표시 모의 검토 '+r.review_pairs+'쌍 / '+r.total+'쌍 · 실제 노출 미확정';
 $('intro').append(document.createElement('br'),a);
}
if(m.relations || m.client) {
 const p=document.createElement('p');
 if(m.relations) {
  const r=m.relations;
  p.textContent=r.source==='projected'?('현재 상세 '+r.direct+' · 과거 상세만 '+r.past_only+
   ' · 진행 잠금 '+r.locked.rows+' · 과거 타워 목록 '+r.history_list.rows+' (현재 목록과 별도) '):'이번 회차의 ID 연결 입력 미제공 ';
 }
 for(const [file,label] of [['quest_access.csv','스테이지·별·드롭·선행 ID'],['quest_towers.jsonl','타워 요일 근거'],
  ['quest_frontier.csv','진도별 조사 범위'],['client_review.csv','정적 UI 문구·서식 확인'],['client_short.csv','짧은 표현 추가 확인'],
  ['client_consumers.csv','짧은 문구와 표시 함수'],['client_other.csv','기타 문자열 확인'],['client_summary.json','클라이언트 조사 범위'],['catalog_links.json','카탈로그·번들 대조']]){
  if(file.startsWith('quest')?!m.relations:!m.client)continue;
  const a=document.createElement('a');a.href='Sources/'+file;a.textContent=label;p.append(' · ',a);
 }
 $('intro').append(p);
}
const captions={added:'신규 ID',ahead:'선제 번역',book_seen:'이번 도감 관측',changed:'원문 변경',review:'번역·경로 검토',missing:'자료 미확보'};
let selection='';
for(const [key,label] of Object.entries(captions)){
 const b=document.createElement('button'),na=key==='added'&&!m.highlights.compared_ids||key==='changed'&&!m.fields.compared;
 b.dataset.key=key;b.textContent=label+'  '+(na?'비교 전':m.highlights.counts[key]||0);b.disabled=na;
 b.onclick=()=>{selection=selection===key?'':key;$('filter').selectedIndex=0;render()};
 $('tags').append(b)
}
function render(){
 for(const b of $('tags').children)b.setAttribute('aria-pressed',String(selection===b.dataset.key));
 const q=$('q').value.trim().toLowerCase().split(/\\s+/), f=$('filter').selectedIndex;
 const list=$('list');list.replaceChildren();
 for(const r of data){
 if(selection&&!r.flags.includes(selection))continue;
 let s=r.slots, search=[r.id,r.jp,r.ko,r.search,...r.scripts].join(' ').toLowerCase();
 if(!q.some(x=>search.includes(x))||![true,!r.book.length,!s.skills,!r.ko||!r.jp,s.commands>s.covered,r.screens.length][f])continue;
 let el=document.createElement('details'), t=document.createElement('summary');el.append(t);
 function cell(v,small='',warn=false){let b=document.createElement('span');b.textContent=v;if(warn)b.className='warn';if(small){let e=document.createElement('small');e.textContent=small;b.append(e)}t.append(b)}
 function pair(a,b){return s[b]?(s[a]||0)+' / '+s[b]:'—'}
 cell(r.id);cell(r.ko||r.jp||'표기 미확인',r.source+' · '+r.jp,!r.ko);
 cell(pair('exact','skills'),s.ui_only?'UI 후보 '+s.ui_only:'',!s.skills||s.ui_only||s.check);
 cell(pair('covered','commands'),r.scripts.length+'편',s.commands>s.covered);
 cell(pair('profile_exact','profile'));cell(pair('voice_exact','voice'));cell(pair('file_paths','image_paths'));
 cell(r.screens.length?'기록 열기':'미확인','',r.screens.join().includes('일본어'));
 let a=document.createElement('article');el.append(a);
 const show=arr=>arr.join(' · ')||'—';
 a.textContent=['확인 범위  '+show(r.flags.map(k=>captions[k])),'표기 후보  '+show(r.labels),'기본 선택  '+(r.base||'—')+'     특효  '+show(r.events)+'     도감  '+show(r.book),
 '도감 파일 시각 UTC  '+(r.book_file||'—'),'이번 입력  '+show(r.current),'스킬  '+(r.skills_source||'—')+' / 고유 원문 '+r.skill_unique+' / 비일본어 '+(s.non_jp||0),
 '스크립트  '+show(r.scripts),'가챠 프로필 경로  '+pair('album_exact','album')+' (배열 순서 기반 후보)',
 '도감 정확 경로 없는 일본어  '+(s.book_review||0)+'     가챠에 도감 번역 재사용 후보  '+(s.album_reuse||0),
 '실기 관찰  '+show(r.screens),'참고 도감  '+show(r.future)+'     일본 Wiki 표기 일치  '+show(r.wiki),
 '이미지 사전 연결 근거  '+(s.bound_paths||0)+'경로','그림 후보  '+show(r.images)].join('\\n');
 list.append(el)}
 $('count').textContent=list.children.length+'건'
}
$('q').oninput=render;$('filter').onchange=render;
function setQuery(x){selection='';$('q').value=x;$('filter').selectedIndex=0;render()}
$('all').onclick=()=>setQuery('');$('quick').onclick=()=>setQuery('1613 1615 1616 1617');render();
</script></html>"""
