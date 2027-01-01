"""Offline, presentation-only event audit for the translation handoff.

Keep the capture time rather than the copy time. A game event, its art and
the associated announcement have separate identities and release cycles.
"""
from collections import Counter
from datetime import datetime, timedelta, timezone
from pathlib import Path
if __package__:
    from . import screen_review
else:
    import screen_review
import argparse
import json
import re

GAME = timezone(timedelta(hours=9))
LOBBY = "/event_quest_lobby_index"
MAIN = "/event_quest_main_index"
WAR = "/total_war_index"
CARNIVAL = "/carnival_index"
DETAIL = "/total_war_detail"
SPECIAL = "/event_quest_special"
MISSIONS = "/mission_index"
EXCHANGE = "/exchange_index"
QUEST_DETAIL = "/quest_detail"
GACHA, RATE = "/gacha_index", "/gacha_rate"
ROUTES = {LOBBY, MAIN, WAR, CARNIVAL, DETAIL, QUEST_DETAIL, SPECIAL, MISSIONS, EXCHANGE, GACHA, RATE}
STATIC = "https://lilyange.webaccel.saikyo.biz/img/"


def read(file):
    return json.loads(Path(file).read_bytes())


def store(file, data):
    file.parent.mkdir(parents=True, exist_ok=True)
    file.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")


def stamp(value, default=GAME):
    """Canonical, lexicographically sortable game-local time. Inputs need a date and time."""
    if not value:
        return ""
    try:
        if re.fullmatch(r"\d{8}T\d{12}Z", value):
            moment = datetime.strptime(value, "%Y%m%dT%H%M%S%fZ").replace(tzinfo=timezone.utc)
        elif re.fullmatch(r"\d{2}/\d{2}/\d{2} \d\d:\d\d", value):
            moment = datetime.strptime(value, "%y/%m/%d %H:%M")
        else:
            moment = datetime.fromisoformat(value.replace("Z", "+00:00"))
    except (ValueError, TypeError, OverflowError):
        return ""
    return (moment if moment.tzinfo else moment.replace(tzinfo=default)).astimezone(GAME).isoformat(timespec="microseconds")


def num(x):
    return int(x) if re.fullmatch(r"[0-9]{1,12}", str(x)) else 0


def records(x):
    if isinstance(x, dict):
        x = list(x.values())
    return [v for v in x if isinstance(v, dict)] if isinstance(x, list) else []


def image_url(value):
    if not isinstance(value, str):
        return ""
    base = value.partition("?")[0]
    if base.startswith(("img/", "/img/")):
        base = STATIC + base.lstrip("/")[4:]
    if base.startswith(STATIC) and ".." not in base and re.fullmatch(
        r"(?:chapter|help)/[A-Za-z0-9_.+/-]+", base[len(STATIC):]
    ):
        return base
    return ""


def _project(cap):
    ep, p = cap["endpoint"], cap["payload"]
    sel = cap["selectors"]
    r = dict(endpoint=ep, at=stamp(cap.get("captured_at_utc"), timezone.utc))
    if ep == LOBBY:
        source = p["event_quest_lobby_canvas"]["chapter_list"]
        if not isinstance(source, (list, dict)):
            raise ValueError("Missing chapter list")
        r["events"] = [
            dict(quest=num(x["quest_id"]), kind=num(x.get("chapter_sub_type")),
                 art_id=num(x.get("image_name")), start=stamp(x.get("start_date")),
                 end=stamp(x.get("end_date")), banner=image_url(x.get("banner_image_url")),
                 image=image_url(x.get("image_url")))
            for x in records(source)
        ]
        if len(source) != len(r["events"]) or any(not x["quest"] for x in r["events"]):
            raise ValueError("Malformed event record")
    elif ep in (MAIN, WAR, CARNIVAL):
        x = p["total_war_canvas" if ep == WAR else "event_quest_canvas"]
        stages = records(x.get("quest_list"))
        event_ids = {num(y.get("quest_id")) for y in stages if num(y.get("quest_id"))}
        q = num(sel.get("quest_id")) or (next(iter(event_ids)) if len(event_ids) == 1 else 0)
        if not q or event_ids - {q}:
            raise ValueError("Unbound event index")
        help_list = p.get("help") or []
        if isinstance(help_list, str):
            help_list = [help_list]
        if not isinstance(help_list, list):
            raise ValueError("Unknown help schema")
        r.update(quest=q, start=stamp(x.get("start_date")), end=stamp(x.get("end_date")),
                 image=image_url(x.get("mainvisual_image_url")), logo=image_url(x.get("logo_image_url")),
                 help=[image_url(url) for url in help_list], exchange=bool(x.get("exchange_open_flg")),
                 special=bool(x.get("bonus_character_flg")),
                 categories={key: num(x.get(key)) for key in ("mission_category_daily", "mission_category")})
        if ep == WAR:
            r["stages"] = [dict(stage=num(y.get("stage_id")), difficulty=num(y.get("difficulty_id")),
                                waves=num(y.get("battle_max_wave"))) for y in stages]
        else:
            # A story-only node opens a script, not a battle detail window.
            # Require explicit zeroes. Missing or ambiguous fields stay in the audit.
            def story_only(y):
                return (num(y.get("story_id")) > 0 and num(y.get("stage_id")) == num(y["story_id"])
                        and str(y.get("quest_type")) == "0" and str(y.get("battle_max_wave")) == "0")
            r["story_ids"] = [num(y["story_id"]) for y in stages if story_only(y)]
            r["stages"] = [dict(stage=num(y.get("stage_id")), difficulty=num(y.get("difficulty_id")),
                                banner=image_url(y.get("banner_image_url"))) for y in stages if not story_only(y)]
    elif ep == QUEST_DETAIL:
        x = p["quest_detail_canvas"]["quest_detail"]
        q, stage = num(x.get("quest_id")), num(x.get("stage_id"))
        if not q or not stage or num(sel.get("quest_stage_id")) not in (0, stage):
            raise ValueError("Unbound quest detail")
        stars = records(x.get("star_mission"))
        r.update(quest=q, stage=stage, stars=len(stars),
                 descriptions=sum(bool(str(m.get("description") or "").strip()) for m in stars),
                 enemies=len(records(x.get("enemy_list"))))
    elif ep == DETAIL:
        x = p["total_war_detail"]
        bosses = records(x.get("now_wave_boss"))
        waves = []
        for boss in bosses:
            # Verify the descriptive fields, not only the presence of an enemy list.
            skills = {}
            for name in ("skill", "ultimate"):
                skill = boss.get(name) or {}
                effects = [v for k, v in skill.items() if re.fullmatch(r"ability_set\d+", k) and isinstance(v, dict)]
                skills[name] = dict(id=num(skill.get("id")), title=bool(skill.get("ability_name")),
                                    effects=len(effects), descriptions=sum(bool(e.get("description")) for e in effects),
                                    phases=sorted({num((e.get("ability1") or {}).get("start_phase")) for e in effects}))
            waves.append(dict(name=bool(boss.get("name")), skills=skills))
        r.update(quest=num(x["quest_id"]), stage=num(x["stage_id"]), waves=waves,
                 enemy_count=len(records(x.get("enemy_list"))), graphic=image_url(x.get("boss_image_url")))
        if num(sel.get("quest_stage_id")) not in (0, r["stage"]):
            raise ValueError("Stage mismatch")
    elif ep == GACHA:
        items = p["gacha_canvas"]["gacha_list"]
        r["offers"] = [dict(id=num(x["id"]), start=stamp(x.get("start_date")))
                       for x in records(items)]
        if (not isinstance(items, (dict, list)) or len(items) != len(r["offers"])
                or not all(x["id"] for x in r["offers"])):
            raise ValueError("Invalid gacha index")
    elif ep == RATE:
        item = p["m_gacha"]
        ident = num(item["id"])
        if not ident or ("gacha_id" in sel and num(sel["gacha_id"]) != ident):
            raise ValueError("Gacha detail does not match selector")
        banner = str(item.get("banner_url") or "").partition("?")[0]
        valid = re.fullmatch(re.escape(STATIC) + r"mgacha/[0-9]+/banner_logo(?:\.png)?", banner)
        r.update(id=ident, start=stamp(item.get("start_date")), banner=banner if valid else "",
                 rate_body=bool(records(p.get("gacha_rate"))))
    elif ep == MISSIONS:
        categories = p.get("mission_category_list") or {}
        if categories and not isinstance(categories, dict):
            raise ValueError("Unknown category schema")
        r["categories"] = {str(num(k)): sum(bool(x.get("name")) for x in records(v))
                           for k, v in categories.items() if num(k)}
    elif ep == SPECIAL:
        bonuses = records(p["SpecialCharacterList"])
        r.update(quest=num(p.get("quest_id") or sel.get("quest_id")), characters=len(bonuses))
        if num(sel.get("quest_id")) not in (0, r["quest"]):
            raise ValueError("Quest mismatch")
        r["bonuses"] = [dict(bonus_type=num(v.get("bonus_type")), value=v["value"]) for v in bonuses
                        if num(v.get("bonus_type")) and re.fullmatch(r"\d{1,5}(?:\.\d{1,6})?", str(v.get("value")))]
    elif ep == EXCHANGE:
        r["events"] = {str(num(x["event_id"])): len(records(x.get("exchange_item")))
                       for x in records(p["exchange_canvas"]["exchange_list"]) if num(x.get("event_id"))}
    return r


def project_events(dirs):
    """Whitelist evidence for replay. Never export account keys, user state, or raw payloads."""
    if __package__:
        from .auth_assets.contract import read_capture
    else:
        from auth_assets.contract import read_capture
    snapshots, issues = {}, Counter()
    for directory in map(Path, dirs):
        selection = directory / "latest_input.json"
        allowed = read(selection)["sha256"] if selection.is_file() else None
        for f in directory.glob("*.sanitized.json"):
            if "/" + f.name.split("__")[0] not in ROUTES or (allowed is not None and f.name not in allowed):
                continue
            try:
                cap = read_capture(f)
                key = cap["input_sha256"]
                if allowed is not None and allowed[f.name] != key:
                    raise ValueError("Stale capture")
                if cap["endpoint"] not in ROUTES:
                    continue
                projected = _project(cap)
                if projected["at"]:
                    snapshots[key] = projected
                else:
                    issues["missing_timestamp"] += 1
            except (ValueError, KeyError, AttributeError, TypeError):
                issues["rejected_capture"] += 1
    return dict(schema=1, issues=dict(issues),
                snapshots=[snapshots[h] for h in sorted(snapshots, key=lambda h: (snapshots[h]["at"], h))])


def _notices(files):
    items, latest = {}, ""
    for f in sorted(files):
        doc = read(f)
        seen = stamp(doc.get("observed_at_utc"), timezone.utc)
        latest = max(latest, seen)
        for x in doc.get("details", []):
            article = x.get("content") or {}
            ident = num(article.get("id"))
            if num(article.get("type")) == 2 and ident:
                items[ident] = stamp(article.get("start_date"))
        for entry in doc.get("declared_details", []):
            ident = num(str(entry.get("url")).split("/")[-1])
            for obs in entry.get("menu_observations", []):
                if ident and re.search(r"イベント.+(?:開催|追加)", obs.get("title") or ""):
                    items.setdefault(ident, stamp(obs.get("published_at_text")))
    return latest, items


def route_times(obs):
    path = obs / "inventory.json"
    return {ep: stamp(t) for ep,t in read(path).get("latest_public_routes", {}).items()} if path.is_file() else {}


def campaign_check(obs, files, as_of):
    # Article dates are rescan hints, never evidence of a particular asset.
    times = route_times(obs)
    bonus_art = ""
    paths = obs / "urls.jsonl"
    if paths.is_file():
        with paths.open("rb") as stream:
            for line in stream:
                item = json.loads(line)
                if item.get("endpoint") == "/logbo_index" and "/mloginbonus/" in item.get("url", ""):
                    bonus_art = max(bonus_art, stamp(item.get("last_seen")))
    latest = {}
    for path in files:
        for detail in read(path).get("details", []):
            a = detail.get("content") or {}
            title = a.get("title") or ""
            start, ident = stamp(a.get("start_date")), num(a.get("id"))
            if not start or not ident or start > as_of:
                continue
            routes = set()
            if "ログインボーナス" in title:
                routes.add("/logbo_index")
            if "日課パス" in title:
                routes.add("/loginpass_index")
            if "ガチャ" in title:
                routes.update(("/gacha_index", "/gacha_rate"))
            if num(a.get("type")) == 2:
                routes.add(LOBBY)
            if "パック" in title or "ショップ" in title:
                routes.add("/shop_index")
            if routes - {"/logbo_index"}:
                routes.add("/home_index")
            for ep in routes:
                latest[ep] = max(latest.get(ep, ("", 0)), (start, ident))
    checks = []
    for ep, (start, ident) in sorted(latest.items()):
        observed = times.get(ep, "")
        state = "unobserved" if not observed else "predates_notice" if observed < start else "observed_after_notice"
        if ep == "/logbo_index" and observed >= start and bonus_art < start:
            state = "no_bonus_art_observed"
        checks.append(dict(endpoint=ep, article=ident, published=start, last_seen=observed, state=state))
    return checks


def _archives(obs, prior):
    found, missing = set(), set()
    for file in [obs.parent / "images/index.json", *(f for path in map(Path, prior)
                 for f in ([path] if path.is_file() else [path / "all.json", path / "index.json"]))]:
        if not file.is_file():
            continue
        for item in read(file):
            if item.get("source") == "archive" and item.get("file"):
                found.add(item.get("url"))
            if item.get("mode") == "missing":
                missing.add(item.get("url"))
    return found, missing


def _fallback(obs):
    # Older runs kept the authorized URL paths and timestamps but not scalar IDs.
    observations = []
    for f in ("urls.jsonl", "texts.jsonl"):
        file = obs / f
        if not file.is_file():
            continue
        with file.open("rb") as stream:
            for line in stream:
                row = json.loads(line)
                if row.get("endpoint") in ROUTES:
                    observations.append((row["endpoint"], stamp(row.get("last_seen"), timezone.utc),
                                         image_url(row.get("url"))))
    return {"observed_endpoints": sorted({r[0] for r in observations}),
            "last_seen": max((r[1] for r in observations), default=""),
            "assets": sorted({r[2] for r in observations if r[2]})}


def _issues_for_stage(stage, detail):
    if not detail:
        return ["detail_unobserved"]
    errors = []
    if not detail["enemy_count"]:
        errors.append("enemy_list_unobserved")
    if not stage["waves"] or len(detail["waves"]) != stage["waves"]:
        errors.append("wave_count_unverified")
    for boss in detail["waves"]:
        if not boss["name"]:
            errors.append("boss_name_missing")
        for skill in boss["skills"].values():
            if not skill["title"] or not skill["effects"] or skill["descriptions"] != skill["effects"]:
                errors.append("skill_text_incomplete")
    return sorted(set(errors))


def _event(event, snapshots, seeds, seen, archived, missing):
    q = event["quest"]
    after = [r for r in snapshots if event["start"] <= r["at"] and (
        not event["end"] or r["at"] <= event["end"])]
    main = next((r for r in reversed(after) if r["endpoint"] in (WAR, MAIN, CARNIVAL) and r["quest"] == q), {})
    special = next((r for r in reversed(after) if r["endpoint"] == SPECIAL and r["quest"] == q), {})
    gaps, requests, stages, categories = [], [], [], []
    labels = []
    if not main:
        gaps.append("event_index_unobserved")
    if event["kind"] == 8 and main.get("endpoint") != WAR:
        gaps.append("total_war_index_unobserved")
    if event["kind"] == 22 and main.get("endpoint") != CARNIVAL:
        gaps.append("carnival_index_unobserved")
    if not event["start"] or not event["end"]:
        gaps.append("missing_event_dates")
    if main and (main.get("start") != event["start"] or main.get("end") != event["end"]):
        gaps.append("event_window_mismatch")
    war = main.get("endpoint") == WAR
    if war and (not main["stages"] or not main["help"]):
        gaps.append("missing_stages_or_help")
    if main and not war and not main.get("stages") and not main.get("story_ids"):
        gaps.append("regular_stages_unobserved")
    if main.get("stages"):
        ids = {x["stage"] for x in main["stages"]}
        if 0 in ids or len(ids) != len(main["stages"]):
            gaps.append("ambiguous_stage_identity")
    if main.get("special") and (not special or not special["characters"]):
        gaps.append("bonus_list_unobserved")
    if war and special:
        types = Counter((x["bonus_type"], x["value"]) for x in special["bonuses"])
        if len(special["bonuses"]) != special["characters"]:
            gaps.append("missing_bonus_fields")
        for (kind, val), count in types.items():
            labels.append(dict(kind="bonus", bonus_type=kind, value=val, characters=count,
                               status="inspect_composed_label"))
    if main.get("exchange"):
        exchange = next((r for r in reversed(after) if r["endpoint"] == EXCHANGE), {})
        if not exchange.get("events", {}).get(str(q)):
            gaps.append("exchange_unobserved")
    for name, ident in main.get("categories", {}).items():
        if not ident:
            if war:
                gaps.append("missing_" + name)
            continue
        raw = next((r["categories"][str(ident)] for r in reversed(after)
                    if r["endpoint"] == MISSIONS and str(ident) in r["categories"]), 0)
        categories.append(dict(field=name, id=ident, count=raw))
        if not raw:
            gaps.append("mission_category_unobserved_" + str(ident))
    for stage in main.get("stages", []):
        detail = next((r for r in reversed(after) if r["endpoint"] == (DETAIL if war else QUEST_DETAIL)
                       and r["quest"] == q and r["stage"] == stage["stage"]), None)
        if war:
            problems = _issues_for_stage(stage, detail)
        elif not detail:
            problems = ["quest_detail_unobserved"]
        elif not detail["stars"] or detail["descriptions"] != detail["stars"]:
            problems = ["star_conditions_unverified"]
        else:
            problems = []
        if problems:
            gaps.append("stage_" + str(stage["stage"]))
        stages.append(dict(**stage, evidence=detail, gaps=problems))
    if war:
        phases = {n for s in stages for b in (s["evidence"] or {}).get("waves", [])
                  for skill in b["skills"].values() for n in skill["phases"]}
        if phases:
            labels.append(dict(kind="activation_timing", phases=sorted(phases), status="inspect_composed_label"))
    for kind, url in [("banner", event["banner"]), ("lobby", event["image"]),
                      ("main", main.get("image")), ("logo", main.get("logo")),
                      *(("stage", s.get("banner")) for s in stages),
                      *(("help", h) for h in main.get("help", []))]:
        if not url:
            if kind == "help":
                gaps.append("invalid_help_url")
            continue
        requests.append(dict(role=kind, url=url, in_archive=url in archived, prior_fetch_missing=url in missing,
                             status="registered" if url in seen else "check_image"))
    return dict(quest=q, lobby_type=event["kind"], art_id=event["art_id"],
                story_ids=main.get("story_ids", []),
                reused_art_id=bool(event["art_id"] and event["art_id"] != q),
                start=event["start"], end=event["end"], public_seed=q in seeds,
                index=main.get("endpoint"), index_at=main.get("at"), stages=stages,
                categories=categories, special_count=special.get("characters"), images=requests,
                route_gaps=sorted(set(gaps)), composed_labels=labels)


def gacha_details(snapshots):
    """Only compare details within the same offer. An index alone never proves the detail banner."""
    index = next((x for x in reversed(snapshots) if x["endpoint"] == GACHA), None)
    if not index:
        return []
    result = []
    for item in index["offers"]:
        detail = next((x for x in reversed(snapshots) if x["endpoint"] == RATE
                       and x["id"] == item["id"] and item["start"] and x["start"] == item["start"]
                       and x["at"] >= item["start"]), {})
        state = ("detail_unobserved" if not detail else "rate_body_unverified" if not detail["rate_body"]
                 else "banner_unverified" if not detail["banner"] else "observed")
        result.append(dict(**item, state=state, banner=detail.get("banner"), at=detail.get("at")))
    return result


def audit_events(obs, official, cdn, out, prior=(), *, projection=None, extra_news=(), as_of=None):
    """Use only observed times during replay. Pass as_of to check an explicit later cutoff."""
    obs, official, cdn, out = map(Path, (obs, official, cdn, out))
    pin = obs / "event_routes.json"
    if projection is None:
        projection = read(pin) if pin.exists() else {"schema": 1, "snapshots": [], "issues": {}}
    if projection.get("schema") != 1:
        raise ValueError("Unsupported event projection")
    snapshots = sorted(projection["snapshots"], key=lambda r: r["at"])
    files = [*(official / "news/manifests").glob("*.json"), *map(Path, extra_news)]
    latest, articles = _notices(files)
    fallback = _fallback(obs) if not snapshots else {}
    observed = max(latest, fallback.get("last_seen", ""), max(route_times(obs).values(), default=""),
                   max((r["at"] for r in snapshots), default=""))
    now = stamp(as_of) if as_of else observed
    if as_of and not now:
        raise ValueError("Invalid as_of time")
    if as_of and observed > now:
        raise ValueError("Use snapshots collected on or before as_of")
    lobby = next((r for r in reversed(snapshots) if r["endpoint"] == LOBBY), {})
    lobby_at = lobby.get("at", "")
    coverage = official / "event-special/coverage.json"
    seeds = {num(x.get("seed", {}).get("quest_id")) for x in read(coverage)["items"]} if coverage.exists() else set()
    archived, missing = _archives(obs, prior)
    path = cdn / "translations/ko/images.json"
    seen = {k[4:] for k in read(path)["images"] if k.startswith("url:")} if path.exists() else set()
    events, upcoming, warnings = [], [], []
    for event in lobby.get("events", []):
        if event["start"] and event["start"] > now:
            upcoming.append({"quest": event["quest"], "at": event["start"]})
        elif not event["end"] or event["end"] >= now:
            events.append(_event(event, snapshots, seeds, seen, archived, missing))
    if not lobby_at:
        warnings.append("lobby_unobserved")
    if not latest:
        warnings.append("news_unobserved")
    for label, value in (("news", latest), ("lobby", lobby_at)):
        if value and value[:10] < now[:10]:
            warnings.append(label + "_earlier_date")
    # The regular noon opening is a rescan hint, never evidence that a quest exists.
    noon = stamp(now[:10] + "T12:00:00") if now else ""
    if latest and latest < noon and latest[:10] == now[:10]:
        warnings.append("recheck_news_at_noon" if now < noon else "news_predates_noon")
    if lobby_at and lobby_at < noon and lobby_at[:10] == now[:10]:
        warnings.append("recheck_lobby_at_noon" if now < noon else "lobby_predates_noon")
    notices = []
    for ident, start in sorted(articles.items()):
        if not start:
            state = "unknown_start"
        elif start > now:
            state = "upcoming"
        elif not lobby_at or lobby_at < start:
            state = "rescan_lobby"
        else:
            state = "lobby_after_publication"
        notices.append(dict(article=ident, published=start, status=state))
    if any(x["status"] == "rescan_lobby" for x in notices):
        warnings.append("notice_after_lobby")
    if projection["issues"]:
        warnings.append("projection_incomplete")
    checks = campaign_check(obs, files, now)
    if any(c["state"] != "observed_after_notice" for c in checks):
        warnings.append("campaign_routes_need_review")
    refs = [x for e in events for x in e["images"]]
    summary = dict(as_of=now, latest_news=latest, latest_lobby=lobby_at, warnings=warnings, campaign_checks=checks,
                   active_events=len(events), upcoming_events=len(upcoming),
                   seed_gaps=[x["quest"] for x in events if not x["public_seed"]],
                   route_gaps=sum(len(x["route_gaps"]) for x in events),
                   images_to_check=len({x["url"] for x in refs if x["status"] == "check_image"}),
                   previously_unavailable=sorted({x["url"] for x in refs if x["prior_fetch_missing"]}),
                   archive_urls_in_use=sorted({x["url"] for x in refs if x["in_archive"]}),
                   composed_candidates=sum(len(x["composed_labels"]) for x in events),
                   all_game_assets_verified=False)
    screens = screen_review.audit(obs, cdn, out)
    summary["screen_review"] = screens
    if screens["image_review"]:
        warnings.append("observed_promotions_need_review")
    if screens["promotion_review"]:
        warnings.append("active_ads_pass_shop_unbound")
    if screens["exchange_review"]:
        warnings.append("exchange_logo_review")
    if screens["badge_review"]:
        warnings.append("mission_badge_review")
    if screens["affinity_review"]:
        warnings.append("affinity_reward_review")
    if not screens["book_observed"] or screens["book_missing"] or screens["book_invalid"]:
        warnings.append("character_book_incomplete")
    if screens["news_review"]:
        warnings.append("composed_news_need_review")
    if screens["reward_review"]:
        warnings.append("composed_rewards_need_review")
    if any(x["endpoint"] == CARNIVAL for x in snapshots) and not screens["news_items"]:
        warnings.append("carnival_item_names_unobserved")
    if not screens["image_input"] or not screens["text_input"]:
        warnings.append("screen_observations_missing")
    offers = gacha_details(snapshots)
    summary["gacha_detail_review"] = [o["id"] for o in offers if o["state"] != "observed"]
    store(out / "event_coverage.json", dict(schema=1, summary=summary, issues=projection["issues"], gacha=offers,
                                           active=events, upcoming=upcoming, notices=notices,
                                           fallback=fallback))
    lines = ["# 이벤트 관측 범위", "", f"자료 기준 시각 {now or '미확인'}",
             "", "개방 시각과 목록을 대조했다. 공지 게시 뒤 로비가 관측돼도 개별 표시까지 증명하지 않는다.",
             "정오 재확인은 오전에 수집한 경우의 점검 신호다. 기기와 서버를 자동 조작하지 않는다.",
             "", f"시각·수집 경고 {', '.join(warnings) or '없음'}",
             f"공개 특효 후보에 없는 이벤트 {summary['seed_gaps']}",
             f"이미지 검토 경로 {summary['images_to_check']}개, 조합 표시 검토 후보 {summary['composed_candidates']}개.",
             "등록된 URL도 실제 파일 변경과 화면 표시는 별도 확인한다.", ""]
    if fallback:
        lines.append("이전 수집본은 경로 요약이 없어 관측된 API와 이미지 주소만 별도 기록했다.")
    lines.extend([f"- [이번 회차 관측 소재](observed_promotions.jsonl) {screens['image_routes']}개 중 연결 확인 필요 {screens['image_review']}개, 번역 제외 {screens['image_excluded']}개",
                  f"- [카니발 NEWS 합성 예문](composed_news.jsonl) {screens['news_items']}종 중 규칙 확인 필요 {screens['news_review']}종", ""])
    lines.extend(f"- 우선 확인 · {path}" for path in screens["promotion_review"])
    lines.append(f"- [교환소 로고](exchange_logos.json) 확인 필요 {len(screens['exchange_review'])}건")
    lines.append(f"- [캐릭터 배지](mission_badges.json) 관측 {screens['badge_observed']}경로, 확인 필요 {len(screens['badge_review'])}건")
    lines.extend(f"- 배지 확인 · {path}" for path in screens["badge_review"])
    lines.append(f"- [카니발 보상 합성 예문](composed_rewards.jsonl) {screens['reward_labels']}종, 확인 필요 {screens['reward_review']}종")
    lines.append(f"- [친밀도 18 보상](affinity_badges.json) 도감 ID 관측 {screens['book_observed']}종, "
                 f"기존 ID 미관측 {screens['book_missing']}종, 식별 불가 {screens['book_invalid']}건, "
                 f"보상 재확인 {len(screens['affinity_review'])}종")
    lines.extend(f"- 친밀도 보상 확인 · ID {ident}" for ident in screens['affinity_review'])
    for item in checks:
        lines.append(f"- 공지 {item['article']} · {item['published']} · {item['endpoint']} · {item['state']} · {item['last_seen'] or '미관측'}")
    for n in notices:
        if n["status"] != "lobby_after_publication":
            lines.append(f"- 공지 {n['article']} · {n['published']} · {n['status']}")
    for n in upcoming:
        lines.append(f"- 예정 이벤트 {n['quest']} · {n['at']}")
    for e in events:
        lines += ["", f"## 이벤트 {e['quest']} · 그림 {e['art_id']}", "",
                  f"관측한 화면 {e['index'] or '미확인'} · 누락 의심 {e['route_gaps'] or '없음'}"]
        lines += [f"- 시나리오 원문 별도 대조 · {sid}" for sid in e["story_ids"]]
        lines += [f"- 미션 {x['id']} · {x['count']}건" for x in e["categories"]]
        for s in e["stages"]:
            scope = f"{s['waves']}웨이브" if "waves" in s else f"별 조건 {(s['evidence'] or {}).get('descriptions', 0)}개 확인"
            lines.append(f"- 난이도 {s['difficulty']} · 스테이지 {s['stage']} · {scope} · {s['gaps'] or '관측됨'}")
        for row in e["composed_labels"]:
            if row["kind"] == "bonus":
                lines.append(f"- 특효 표시 검토 · 유형 {row['bonus_type']} · 값 {row['value']} · {row['characters']}명")
            else:
                lines.append(f"- 스킬 발동 시점 조합 표시 검토 · 단계 값 {row['phases']}")
        lines += [f"- {x['role']} · {x['url']} · {x['status']}" + (" · 과거 자료 재등장" if x["in_archive"] else "")
                  + (" · 과거에 원본 확보 실패" if x["prior_fetch_missing"] else "")
                  for x in e["images"]]
    if offers:
        lines += ["", "## 가챠 목록과 별도 상세 화면", ""]
        lines += [f"- {o['id']} · {o['state']} · {o['banner'] or '상세 배너 미확인'}" for o in offers]
    (out / "event_coverage.md").write_text("\n".join(lines) + "\n", encoding="utf-8")
    return summary


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for key in ("obs", "official", "cdn", "out"):
        parser.add_argument("--" + key, type=Path, required=True)
    for key in ("captures", "prior", "extra-news"):
        parser.add_argument("--" + key, type=Path, action="append", default=[])
    parser.add_argument("--as-of")
    opts = parser.parse_args()
    projection = project_events(opts.captures) if opts.captures else None
    if projection is not None:
        store(opts.out / "event_routes.json", projection)
    print(json.dumps(audit_events(opts.obs, opts.official, opts.cdn, opts.out, opts.prior,
                                  projection=projection, extra_news=opts.extra_news, as_of=opts.as_of)))
