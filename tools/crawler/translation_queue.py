"""Build reviewable text sources, separate translations from routing and from ambiguous/untrusted observations."""

import json, hashlib, re, sys, csv
from pathlib import Path
from collections import Counter, defaultdict

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
import lily_cdn as cdn
import ko_terms
from crawler.field_policy import classify, quarantine, needs_source_check
from crawler.field_review import project_fields, verify_split
from crawler.ui_match import complete_ui, complete_template
from crawler import home_routes as home
from crawler import screen_review
from crawler.reuse_routes import pending as pending_reuse


def read(p):
    return json.loads(p.read_bytes())


def iterrows(p):
    with p.open("rb") as f:
        for line in f:
            if line.strip():
                yield json.loads(line)


def emit(p, items):
    with p.open("w", encoding="utf-8", newline="\n") as fp:
        for row in items:
            fp.write(json.dumps(row, ensure_ascii=False, separators=(",", ":")) + "\n")


def sha(txt):
    return hashlib.sha256(txt.encode()).hexdigest()


def sheet(p, items, fields):
    with p.open("w", encoding="utf-8-sig", newline="") as f:
        w = csv.writer(f)
        w.writerow(fields)
        for item in items:

            def safe(x):
                x = str(x)
                return "'" + x if x.lstrip().startswith(("=", "@", "+", "-")) else x

            w.writerow([safe(item.get(k, "")) for k in fields])


jp = re.compile("[ぁ-ゖァ-ヺー一-鿿㐀-䶿ｦ-ﾟ]")


def mask(text):
    return re.findall(
        r"__N\d+__|\{[^{}\r\n]+\}|<[^<>]+>|%[sdif]|(?:[0-9０-９]+(?:[.,][0-9０-９]+)*)|\r\n|\n|\\n",
        text,
    )


def normalize(tag):
    return tag.removeprefix("$.").replace("[]", "[*]")

def notice_match(src, news, excluded):
    # Only a structural variation of the same numbered objective. No fuzzy match.
    bare = re.sub(r'^「([^「」\n]+)」(?=を[0-9０-９]+回)', r'\1', src)
    for key in dict.fromkeys((src, bare)):
        if news.get(key) and sha(key) not in excluded:
            return dict(notice_reference_ko=news[key], notice_source_jp=key,
                        notice_match="exact" if key == src else "objective_quotes")
    return {}


def pubrow(x, category):
    raw = x.get("source_jp", x.get("text", x.get("source", "")))
    pointer = x["json_pointer"]
    pattern = ""
    for seg in pointer.split("/"):
        if seg:
            pattern += "[*]" if seg.isdigit() else ("." if pattern else "") + seg
    ep = x.get("endpoint", "event_quest_special")
    if x.get("source_sha256") and sha(raw) != x["source_sha256"]:
        raise ValueError("source hash mismatch")
    return dict(
        category=category,
        endpoint="/" + ep.strip("/"),
        json_path=pointer,
        path_pattern=pattern,
        source_jp=raw,
        input_sha256=x.get("raw_response_sha256", x.get("response_sha256")),
        **{
            k: x[k]
            for k in (
                "quest_id",
                "character_id",
                "ability_id",
                "ability_level",
                "box_item_id",
            )
            if k in x
        },
    )


def run(root, local, official, dest, catalog=None):
    dest.mkdir(exist_ok=True, parents=True)
    core = root / "translations/ko"
    ui = read(core / "ui.json")
    names = read(core / "names.json")
    api = read(core / "api_dict.json")
    memory = defaultdict(set)
    displayed = defaultdict(set)
    story = defaultdict(set)
    registry = cdn.ReviewIndex(root)
    trusted = ko_terms.approved_pairs(root)
    terms = ko_terms.Terms(root)
    hold = {
        s: x["disposition"]
        for x in read(root / "review/asset_dispositions.json")["units"]
        for s in x["source_sha256s"]
    }
    for mapping in [ui, names] + [m for paths in api.values() for m in paths.values()]:
        for src, ko in mapping.items():
            if complete_ui(src, ko):
                displayed[src].add(ko)
                if trusted.get(src)==ko:
                    memory[src].add(ko)
    rules = defaultdict(list)
    for rule in read(core / "api_templates.json"):
        for path in rule["paths"]:
            rules[rule["endpoint"], normalize(path)].append(rule)
    matches = (
        read(local / "ui-matches.json") if (local / "ui-matches.json").exists() else {}
    )
    matches = {k:v for k,v in matches.items() if complete_ui(k,v)}
    positions = local / "scenarios/positions.jsonl"
    pending = []
    speaker_locations = defaultdict(list)
    current_speakers = set()
    stats = Counter()
    fields = Counter()
    for row in iterrows(positions):
        speaker = (row.get("speaker") or "").strip()
        sn = row["script"]
        if (speaker and jp.search(speaker) and sn != "999999" and "test" not in sn.lower()
                and not (complete_ui(speaker,names.get(speaker)) or complete_ui(speaker,ui.get(speaker)))):
            speaker_locations[speaker].append(dict(scene_id=sn, position=row["position"],
                source="scenario_speaker", line_sha256=row.get("source_sha256"), status=row["status"]))
            if row["status"] == "missing":
                current_speakers.add(speaker)
        if row["status"] == "covered":
            if not terms.issues("",row["translation_ko"]):
                story[row["source_jp"]].add(row["translation_ko"])
            stats["position_and_guard"] += 1
        else:
            pending.append(row)
    queue = defaultdict(dict)
    routing = []
    review = []
    references = []
    unseen = []
    evidence = defaultdict(list)
    extra = local / "obs/occurrences.jsonl"
    if extra.exists():
        for hit in iterrows(extra):
            evidence[hit["endpoint"],hit["path"],hit["source_sha256"]].append({
                key:hit[key] for key in ("json_path","quest_stage_id","quest_id","ability_id","effect_id") if hit.get(key)})
    news_memory = core / "display/news.json"
    news = read(news_memory).get("translations",{}) if news_memory.exists() else {}
    isolated = Counter()
    sourceaudit = []
    allowed = {
        (x["endpoint"], normalize(x["path"]))
        for x in read(root / "policy/observed_text_fields.json")["fields"]
    }
    allowed.update(
        (ep, normalize(path)) for ep, path, _ in read(root / "policy/field_roles.json")
    )
    overrides = read(Path(__file__).with_name("review_text_20261212.json"))
    additional = set(map(tuple, overrides["observed_display"]))
    snow = (
        {
            v["g"]: v
            for v in read(
                root / read(core / "scenario_index.json")["SnowRoll_00001"]["path"]
            )["fragments"].values()
        }
        if "SnowRoll_00001" in read(core / "scenario_index.json")
        else {}
    )

    def process(row, origin):
        src = row["source_jp"]
        cat = row["category"]
        ep = row.get("endpoint", "")
        path = normalize(row.get("path_pattern", ""))
        h = sha(src)
        is_story = origin == "public_catalog" and "script" in row
        if origin == "capture" and h in registry.references:
            references.append(dict(source_sha256=h, category=cat, origin_type=origin,
                                   reason=hold.get(h, "reference_only")))
            stats["reference_only"] += 1
            return
        if origin=="capture":
            reason=quarantine(ep,path,src)
            if reason:
                isolated[reason]+=1
                return
            # Only allow public identity and source evidence into an exported context.
            row={k:row[k] for k in ("category","endpoint","source_jp","path_pattern","character_id",
                "equipment_id","ability_id","effect_id","ability_level","info_type","json_path",
                "achievement_id","badge_id","first_seen","last_seen","input_sha256","observations") if k in row}
            row["path_pattern"]=path
        if not src.strip():
            return

        route = None
        def record(status):
            if route is not None:
                route["text_status"]=status
                if status in ("translation","story_reuse"):
                    route["unit_id"]=uid
                    queue[status][uid].update(requires_route_review=True,auto_publish=False)
            stats[status] += 1
            sourceaudit.append([origin, cat, ep, path, h, status])

        if h in registry.references:
            # The handoff needs the identity and reason, not the capture payload.
            references.append(dict(source_sha256=h, category=cat, origin_type=origin,
                                   reason=hold.get(h, "reference_only")))
            return record("reference_only")
        if h in registry.withheld or (h in hold and hold[h] != "resolved_existing_translation"):
            review.append(dict(row, origin_type=origin, reason=hold.get(h, "withheld")))
            return record("held")
        if is_story:
            if "test" in row["script"].lower() or row["script"] == "999999":
                review.append(dict(row, reason="test_script"))
                return record("test_script")
            if row["status"] != "missing":
                review.append(dict(row, reason=row["status"]))
                return record("guard_review")
        else:
            if not jp.search(src):
                return record("no_japanese")
            if ep == "/snowroll_ranking" and not path.endswith(
                ("achievement_secondHalf.text", "achievement_secondHalf.description")
            ):
                return record("ranking_excluded")
            if path == "SpecialCharacterList[*].name":
                cat = "character_names"
            if path.startswith("story_canvas.") and path.endswith(
                ("story_name", "chapter_name")
            ):
                cat = "story_title"
            if (
                ep == "/mission_index"
                and path.startswith(("chara_list", "mission_category_list"))
                or path == "mission_alert[*].name"
            ):
                cat = "character_mission"
            if ep == "/gacha_rate":
                cat = "gacha_rules"
            if cat == "static_ui" and h in overrides["non_display"]:
                return record("internal_or_example")
            if cat == "static_ui" and h in snow:
                return record("builtin_dialogue_guard_only")
            if origin == "capture" and (ep, path) in additional:
                if ep == "/gacha_rate":
                    cat = "gacha_rules"
                elif path.endswith((".equipment.name", ".equipment.description")):
                    cat = "equipment"
                elif "skill." in path:
                    cat = "skills"
                elif path.startswith("story_canvas."):
                    cat = "story_title"
                else:
                    cat = "live_ui"
                row["route_review"] = "previously_observed"
            if origin == "capture":
                cat = classify(ep, path, cat)
            if (
                origin == "capture"
                and ep == "/gacha_play"
                and path == "next_gacha_info.banner_date"
                and re.fullmatch("あと[0-9０-９]+日", src)
            ):
                routing.append(
                    dict(
                        unit_id=sha(ep + path + src),
                        source_jp=src,
                        category=cat,
                        translation_ko_suggestion=matches.get(src, ""),
                        context=dict(endpoint=ep, path_pattern=path, source=origin),
                        ui_runtime_hit=bool(matches.get(src)),
                    )
                )
                return record("runtime_pattern_check_route")
            if (
                origin == "capture"
                and ep in ("/mission_receive", "/present_receive")
                and path == "result"
                and src.startswith("受け取り結果")
            ):
                return record("variable_receipt_components")
            if ep:
                for e in (ep, "*"):
                    if complete_ui(src, api.get(e, {}).get(path, {}).get(src)):
                        return record("direct_api")
                    for rule in rules[e, path]:
                        if complete_template(src,rule):
                            return record("template_pattern")
            elif origin != "official_variant" and (src in matches or complete_ui(src, ui.get(src)) or complete_ui(src, names.get(src))):
                return record("ui_or_runtime")
        uid = sha(
            ("scenario:" + row["script"] + ":" + row["position"] if is_story else cat)
            + "\n"
            + src
        )
        loc = {
            k: v
            for k, v in row.items()
            if k not in ("source_jp", "category", "source_sha256")
        }
        loc["source"] = origin
        if (
            not is_story
            and ep
            and (ep, path) not in allowed
            and (ep, path) not in additional
            and not api.get(ep, {}).get(path)
            and origin == "capture"
        ):
            # Routing and translation are independent. This is not an allowlist.
            fields[ep,path] += 1
            route = dict(endpoint=ep,path=path,source_sha256=h,category=cat,
                         in_memory=src in memory,ui_runtime_hit=bool(matches.get(src)),
                         route_status="unapproved",auto_publish=False)
            unseen.append(route)
            if needs_source_check(path, ep):
                return record("source_type_review")
            route["source_jp"]=src
            loc["route_review"]="unapproved"
            loc["auto_publish"]=False
        if origin == "capture" and evidence.get((ep,path,h)):
            hits = evidence[ep,path,h]
            if row.get("ability_id"):
                hits = [x for x in hits if x.get("ability_id")==row["ability_id"]]
            if row.get("effect_id"):
                hits = [x for x in hits if x.get("effect_id")==row["effect_id"]]
            loc["occurrences"]=hits
            if route is not None:
                route["occurrences"]=hits
        if (
            not is_story
            and cat == "static_ui"
            and (
                len(src) > 1200
                or re.search(
                    r'(^\[?Assets/|\.asset\b|\.png\b|^</?xml|^https?://|^[{\[].*["\x27]:|(?:^|/)Canvas/|\.prefab\b)',
                    src,
                )
            )
        ):
            return record("non_label")
        if not is_story and (src in displayed or matches.get(src)):
            values = displayed.get(src) or {matches[src]}
            if len(values)>1 or any(terms.issues(src,v) for v in values):
                review.append(dict(source_jp=src, category=cat, reason="context_or_term_review",
                                   alternatives=sorted(values),context=loc))
                return record("context_or_term_review")
            if src in displayed and src not in memory:
                # Keep visible text for route triage only. Do not promote it into the glossary.
                routing.append(dict(unit_id=uid,source_jp=src,category=cat,context=loc,
                                    translation_ko_suggestion="",display_reference_ko=next(iter(values)),
                                    review_only=True,ui_runtime_hit=bool(matches.get(src))))
                return record("display_reference_only")
        if not is_story and matches.get(src) and src not in memory:
            routing.append(
                dict(
                    unit_id=uid,
                    source_jp=src,
                    category=cat,
                    translation_ko_suggestion=matches[src],
                    context=loc,
                    ui_runtime_hit=True,
                )
            )
            return record("runtime_pattern_check_route")
        if not is_story and (src in memory or matches.get(src)):
            values = sorted(memory.get(src) or [matches[src]])
            if len(values) == 1:
                routing.append(
                    dict(
                        unit_id=uid,
                        source_jp=src,
                        category=cat,
                        translation_ko_suggestion=values[0],
                        context=loc,
                        ui_runtime_hit=bool(matches.get(src)),
                    )
                )
                return record("reuse_check_path")
            review.append(
                dict(
                    source_jp=src,
                    category=cat,
                    reason="conflicting_translations",
                    alternatives=values,
                    context=loc,
                )
            )
            return record("conflict")
        if path == "mission_alert[*].name":
            cat = "character_mission"
            uid = sha(cat + "\n" + src)
        if not is_story and src in known_event_names and path.endswith(".name"):
            cat = "character_names"
            uid = sha(cat + "\n" + src)
        if (
            not is_story
            and cat == "static_ui"
            and (
                src.startswith(("旧 ", "step", "ChapterSelectTest/"))
                or "_Atlas" in src
                or "DmmGamesSdk." in src
            )
        ):
            return record("internal_or_example")
        if is_story and len(story.get(src, ())) == 1:
            suggestion = next(iter(story[src]))
            lane = "story_reuse"
        elif not is_story and len(story.get(src, ())) == 1:
            suggestion = next(iter(story[src]))
            lane = "translation"
        else:
            suggestion = ""
            lane = "translation"
        if (
            not is_story
            and cat == "static_ui"
            and (
                re.search(
                    r"(?:ダミー|テスト|仮テキスト|サンプル|あああ|○○|〇〇|××|XXXX|ほげ|ここに|ここは|テキストが入)",
                    src,
                    re.I,
                )
                or src.count("あ") > 7
                or len(set(src)) < 3
                and len(src) > 6
            )
        ):
            review.append(
                dict(
                    source_jp=src,
                    category=cat,
                    reason="sample_or_placeholder",
                    context=loc,
                )
            )
            return record("placeholder")
        if uid not in queue[lane]:
            queue[lane][uid] = dict(
                unit_id=uid,
                category=cat,
                source_jp=src,
                source_sha256=h,
                translation_ko="",
                suggestion_ko=suggestion,
                protected=mask(src),
                contexts=[],
            )
        if not is_story and h not in registry.excluded:
            # Notices are context, never authorization to publish a game translation.
            queue[lane][uid].update(notice_match(src,news,registry.excluded))
        queue[lane][uid]["contexts"].append(loc)
        record(lane)

    known_event_names = {
        x["source"]
        for x in read(official / "event-special/strings.json")
        if x["json_pointer"].endswith("/name")
    }
    for row in pending:
        process(row, "public_catalog")
    # Names use a separate lookup. Never suggest dialogue translations for speakers.
    previous_speakers = []
    for src, contexts in sorted(speaker_locations.items()):
        h = sha(src)
        if h in registry.references:
            references.append(dict(source_sha256=h,category="speaker",origin_type="scenario_speaker",reason="reference_only"))
            stats["reference_only"] += 1
            continue
        if h in registry.withheld or (h in hold and hold[h] != "resolved_existing_translation"):
            review.append(dict(source_jp=src, category="speaker", reason=hold.get(h,"withheld"), contexts=contexts))
            stats["held"] += 1
            continue
        uid = sha("speaker|" + src)
        if src not in current_speakers:
            previous_speakers.append(dict(source_jp=src, source_sha256=h, contexts=contexts))
            continue
        queue["translation"][uid] = dict(unit_id=uid, category="speaker", source_jp=src,
            source_sha256=h, translation_ko="", suggestion_ko="", protected=mask(src), contexts=contexts)
        stats["translation"] += len(contexts)
        sourceaudit.extend(["scenario_speaker","speaker",v["scene_id"],v["position"],h,"translation"] for v in contexts)
    emit(dest / "prior_speakers.jsonl", previous_speakers)
    for cat, sub in [
        ("skills", "skills/snapshots/known-ids"),
        ("items", "boxes/snapshots/known-boxes"),
        ("guide", "guide/snapshots/guide"),
    ]:
        for x in iterrows(official / sub / "strings.jsonl"):
            process(pubrow(x, cat), "public_api")
    for x in read(official / "event-special/strings.json"):
        process(pubrow(x, "character_names"), "public_event")
    book_rows = []
    for x in iterrows(local / "obs/texts.jsonl"):
        if home.book_slot(x):
            book_rows.append(x)
        process(x, "capture")
    catalog = catalog or official / "catalog_names.json"
    labels = read(catalog)["items"] if catalog.is_file() else []
    # Retain book evidence even on an official-only run with no current login.
    known_book = list(book_rows)
    latest_ids = {home.identity(r) for r in book_rows if r.get("path_pattern") == home.NAME}
    history = root / "catalog/observations.jsonl"
    if labels and history.exists():
        known_book.extend(r for r in iterrows(history) if r.get("path_pattern") == home.NAME
                          and home.identity(r) not in latest_ids)
    proposals = [p for p in home.official_names(labels, known_book)
                 if not any(sha(s) in registry.excluded for s in p["variants"]+p["book"])]
    emit(dest / "character_name_evidence.jsonl", proposals)
    for item in proposals:
        if item["state"] == "candidate":
            src = item["variants"][0]
            if not complete_ui(src, names.get(src)):
                process(home.variant_record(item["character_id"], src), "official_variant")
    gaps = home.audit_crawl(book_rows, names, api, registry.excluded, home.codes_for(root))
    emit(dest / "home_gaps.jsonl", gaps)
    for x in read(local / "apk/texts.json"):
        if x["kind"] == "MonoBehaviour":
            process(dict(x, category="static_ui"), "installed_apk")
    for lane in ("translation", "story_reuse"):
        units = list(queue[lane].values())
        emit(dest / (lane + ".jsonl"), units)
        sheet(
            dest / (lane + ".csv"),
            [
                dict(
                    x,
                    script=x["contexts"][0].get("script", ""),
                    position=x["contexts"][0].get("position", ""),
                    speaker=x["contexts"][0].get("speaker", ""),
                )
                for x in units
            ],
            [
                "unit_id",
                "category",
                "script",
                "position",
                "speaker",
                "source_jp",
                "translation_ko",
                "suggestion_ko",
            ],
        )
    emit(dest / "review.jsonl", review)
    emit(dest / "reference_only.jsonl", references)
    emit(dest / "reuse_path.jsonl", routing)
    gaps_to_check = list(pending_reuse(routing))
    emit(dest / "reuse_gaps.jsonl", gaps_to_check)
    field_stats=project_fields(dest,unseen,isolated)
    verify_split(unseen,queue["translation"].values(),registry.excluded)
    emit(dest / "field_review.jsonl", unseen)
    emit(dest / "coverage.jsonl", sourceaudit)
    screens = screen_review.audit(local/'obs', root, dest, text_only=True, excluded=registry.excluded)
    report = dict(
        screen_review=screens,
        reuse_gaps=len(gaps_to_check),
        review=registry.counts,
        home_gaps=len(gaps), catalog_available=catalog.is_file(),
        official_names=Counter(x["state"] for x in proposals),
        counts=stats,
        field_review=field_stats,
        new_fields=[[*k, v] for k, v in fields.most_common()],
        queue={k: Counter(x["category"] for x in v.values()) for k, v in queue.items()},
        sources=sum(stats.values()),
    )
    (dest / "report.json").write_text(
        json.dumps(report, ensure_ascii=False, indent=2), encoding="utf8"
    )
    print(report["queue"], stats)


if __name__ == "__main__":
    import argparse
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("root", "local", "official", "dest"):
        parser.add_argument(arg, type=Path)
    parser.add_argument("--catalog", type=Path, help="Official catalog_names.json if stored separately")
    args = parser.parse_args()
    if args.catalog and not args.catalog.is_file():
        parser.error("Missing official name catalog")
    run(**vars(args))
