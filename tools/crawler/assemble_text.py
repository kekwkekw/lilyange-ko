"""Package only translation inputs and safe review context. Never export device envelopes or account fields."""

import json, sys, re, shutil
from pathlib import Path
from translation_queue import cdn, read, iterrows, emit, mask, sheet, Counter, defaultdict
import ko_terms


def write(p, v):
    p.write_text(json.dumps(v, ensure_ascii=False, indent=2), encoding="utf-8")


def family(s):
    return re.sub(r"([0-9０-９]+(?:[.,][0-9０-９]+)*)", "{N}", s)


def run(root, loc, official, draft, out):
    out.mkdir(exist_ok=True, parents=True)
    work = out / "01_translate"
    review = out / "02_review"
    memory = out / "03_reference"
    for d in work, review, memory:
        d.mkdir(exist_ok=True)
    core = root / "translations/ko"
    api = read(core / "api_dict.json")
    policy = ko_terms.Terms(root)
    policy.export(memory)
    trusted = ko_terms.approved_pairs(root)
    registry = cdn.ReviewIndex(root)
    held = registry.excluded
    names = {jp:ko for jp,ko in read(core / "names.json").items()
             if cdn.digest(jp.encode()) not in held and policy.names.get(jp,trusted.get(jp))==ko}
    boost = defaultdict(set)
    for ep,maps in api.items():
        if ep == "/mission_index":
            continue
        for field, table in maps.items():
            if re.search(r"(?:ability_name|\.name|chara_name)$", field):
                for jp, ko in table.items():
                    if (
                        len(jp) <= 35 and trusted.get(jp)==ko
                        and isinstance(ko, str)
                        and not re.search("[\r\n]", jp)
                    ):
                        boost[jp].add(ko)
    q = list(iterrows(draft / "translation.jsonl"))
    reuse = list(iterrows(draft / "story_reuse.jsonl"))
    groups = defaultdict(list)
    families = defaultdict(list)
    dupes = defaultdict(set)
    allunits = []
    sources = {}
    # A stale reuse proposal must still reach translation when the policy changes.
    invalid = [v for v in reuse if policy.issues(v["source_jp"], v.get("suggestion_ko"))]
    q.extend(invalid)
    reuse = [v for v in reuse if v not in invalid]
    for v in q + reuse:
        key = v["unit_id"]
        first = v["contexts"][0]
        cat = v["category"]
        sn = first.get("script")
        src = v["source_jp"]
        v['term_hints']=policy.hints(src,first.get('speaker',''))
        if policy.issues(src,v.get("suggestion_ko")):
            v["suggestion_ko"]=""
        if sn:
            group = "story_" + sn
            v.update(script=sn, position=first["position"], speaker=first["speaker"])
        else:
            group = cat
        if cat == "character_mission":
            sym = re.search(r"【([^】]+)】|「([^」]+)推し」|^([^【]+)推し$", src)
            if sym:
                name = next(k for k in sym.groups() if k)
                v["term_jp"] = name
                v["term_ko"] = names.get(name, "")
                pattern = src.replace(name, "{NAME}", 1)
                sample = api.get("/mission_index", {}).get(
                    first.get("path_pattern", ""), {}
                )
                if not sample:
                    sample = api.get("/mission_index", {}).get("chara_list[*].name", {})
                alternatives = set()
                for original, ko in sample.items():
                    match = re.fullmatch(
                        re.escape(pattern).replace(re.escape("{NAME}"), "(.+?)"),
                        original,
                    )
                    if (
                        match and original!=src and trusted.get(original)==ko
                        and names.get(match.group(1))
                        and names[match.group(1)] in ko
                    ):
                        alternatives.add(ko.replace(names[match.group(1)], "{NAME}", 1))
                if len(alternatives) == 1 and v["term_ko"]:
                    cand = next(iter(alternatives)).replace("{NAME}", v["term_ko"])
                    if mask(cand) == mask(src) and not policy.issues(src,cand):
                        v["suggestion_ko"] = cand
                v["family"] = family(pattern)
        if cat == "skills":
            v["family"] = family(src)
        if v.get("family"):
            families[cat, v["family"]].append(key)
        if first.get("script"):
            sources[(sn, v["position"])] = v
        if not sn:
            dupes[src].add(key)
        if v in reuse:
            continue
        groups[group].append(v)
        allunits.append(v)
    output = []
    bykey = {}
    for key, items in sorted(groups.items()):
        if items[0].get("script"):
            items.sort(key=lambda x: tuple(map(int, x["position"].split(":"))))
        elif key == "skills":
            items.sort(
                key=lambda x: (
                    x.get("family", ""),
                    int(x["contexts"][0].get("ability_level") or 0),
                )
            )
        elif key == "character_mission":
            items.sort(
                key=lambda x: (
                    x.get("family", ""),
                    x.get("term_jp", ""),
                    x["source_jp"],
                )
            )
        if not re.fullmatch(r"[-A-Za-z0-9_]+", key):
            raise ValueError("unsafe group")
        emit(work / (key + ".jsonl"), items)
        for item in items:
            bykey[item["unit_id"]] = key
            first = item["contexts"][0]
            output.append(
                dict(
                    item,
                    group=key,
                    endpoint=first.get("endpoint", ""),
                    field=first.get("path_pattern", ""),
                )
            )
    ids = [v["unit_id"] for v in allunits]
    if len(ids) != len(set(ids)) or set(ids) & {v["unit_id"] for v in reuse}:
        raise ValueError("overlap")
    sheet(
        out / "TEXT.csv",
        output,
        [
            "unit_id",
            "group",
            "script",
            "position",
            "speaker",
            "source_jp",
            "translation_ko",
            "suggestion_ko",
            "term_jp",
            "term_ko",
            "requires_route_review",
            "notice_match",
            "notice_reference_ko",
            "endpoint",
            "field",
        ],
    )
    emit(review / "story_reuse.jsonl", reuse)
    emit(
        review / "numeric_and_name_groups.jsonl",
        [
            dict(category=c, pattern=p, unit_ids=ids)
            for (c, p), ids in families.items()
            if len(ids) > 1
        ],
    )
    emit(
        review / "duplicate_sources.jsonl",
        [dict(source_jp=x, ids=sorted(y)) for x, y in dupes.items() if len(y) > 1],
    )
    routes = list(iterrows(draft / "reuse_path.jsonl"))
    for row in routes:
        if row.get("context",{}).get("route_review")=="unapproved":
            row.update(requires_route_review=True,auto_publish=False)
        jp=row["source_jp"]
        ko=row.get("translation_ko_suggestion")
        if ko and (policy.issues(jp,ko) or trusted.get(jp)!=ko):
            row["review_only"]=True
            row["translation_ko_suggestion"]=""
            if not policy.issues(jp,ko):
                row["display_reference_ko"]=ko
    emit(review / "path_reuse.jsonl", routes)
    for name in ["field_review.jsonl", "review.jsonl", "report.json"]:
        shutil.copy2(draft / name, review / name)
    if (draft/"composed_news.jsonl").is_file():
        shutil.copy2(draft/"composed_news.jsonl", review/"composed_news.jsonl")
    if (draft / "reference_only.jsonl").exists():
        shutil.copy2(draft / "reference_only.jsonl", memory / "reference_only.jsonl")
    for f in ["prior_speakers.jsonl","field_summary.csv","field_sources.csv","field_summary.json"]:
        if (draft/f).is_file():
            shutil.copy2(draft/f,review/f)
    field_stats=read(draft/"field_summary.json") if (draft/"field_summary.json").exists() else {}
    ordered = defaultdict(list)
    scene_ids = {sn for sn, _ in sources}
    for x in iterrows(loc / "scenarios/positions.jsonl"):
        if x["script"] not in scene_ids:
            continue
        unit = sources.get((x["script"], x["position"]))
        if unit:
            ordered[x["script"]].append(
                dict(
                    unit_id=unit["unit_id"],
                    position=x["position"],
                    speaker=x["speaker"],
                    source_jp=x["source_jp"],
                    suggestion_ko=unit["suggestion_ko"],
                )
            )
    for rows in ordered.values():
        rows.sort(key=lambda x: tuple(map(int, x["position"].split(":"))))
    write(memory / "ordered_scene_context.json", ordered)
    write(memory / "names_approved_cdn.json", names)
    corpus = "\n".join(x["source_jp"] for x in allunits)
    terms = {
        a: next(iter(b))
        for a, b in boost.items()
        if len(b) == 1 and len(a) > 1 and a in corpus
    }
    terms.update(policy.hints(corpus))
    write(memory / "matching_terms.json", terms)
    examples = {}
    for ep, maps in api.items():
        for path, mp in maps.items():
            if ep not in (
                "/character_ability_info",
                "/mission_index",
                "/gacha_rate",
                "/event_quest_special",
                "/character_book_index",
                "/quest_detail",
            ):
                continue
            if not mp:
                continue
            examples[ep + " | " + path] = [
                dict(source_jp=v, translation_ko=ko) for v,ko in mp.items() if trusted.get(v)==ko
            ][:4]
    write(memory / "approved_style_samples.json", examples)
    shutil.copy2(
        root / "policy/HOLD_POLICY_FROZEN.md", memory / "HOLD_POLICY_FROZEN.md"
    )
    news = []
    for item in sorted((official / "news/raw").glob("*.bin")):
        if not item.read_bytes().lstrip().startswith(b"{"):
            continue
        doc = read(item)
        if isinstance(doc, dict) and doc.get("id") and doc.get("title"):
            news.append(
                {k: doc.get(k) for k in ("id", "start_date", "title", "message")}
            )
    emit(memory / "official_news_reference.jsonl", sorted(news, key=lambda a: a["id"]))
    report = dict(
        review=registry.counts,
        field_review=field_stats,
        screen_review=read(draft/"report.json").get("screen_review", {}),
        units=len(ids),
        unique_sources=len(set(x["source_jp"] for x in allunits)),
        groups={k: len(v) for k, v in sorted(groups.items())},
        categories=Counter(x["category"] for x in allunits),
        contexts=sum(len(x["contexts"]) for x in allunits),
        reuse=len(reuse),
        paths=len(routes),
        path_sources=len(set(v["source_jp"] for v in routes)),
        runtime_ui_hit=sum(bool(x.get("ui_runtime_hit")) for x in routes),
        numeric_family_count=sum(len(x) > 1 for x in families.values()),
        named_suggestions=sum(bool(v.get("suggestion_ko")) for v in allunits),
        terms=len(terms),
        news_reference=len(news),
    )
    write(out / "SUMMARY.json", report)
    print(report["categories"], len(ids), len(reuse))


if __name__ == "__main__":
    run(*map(Path, sys.argv[1:6]))
