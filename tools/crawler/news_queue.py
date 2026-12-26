"""Offline public news review. Preserve article and exact chunk identity independently of UI text."""
from collections import Counter
from hashlib import sha256
from html.parser import HTMLParser
from pathlib import Path
import argparse
import json
import re
import sys

if __package__:
    from .event_coverage import stamp
else:
    from event_coverage import stamp

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from lily_cdn import ReviewIndex

JP = re.compile("[ぁ-んァ-ヺ一-龥々]")
DETAIL = re.compile(r"https://lilyange\.saikyo\.biz/gadget_news_detail/([0-9]+)")
ART = re.compile(r"https://lilyange\.webaccel\.saikyo\.biz/img/[A-Za-z0-9_./%+-]+")


def read(path):
    return json.loads(path.read_bytes())


class Nodes(HTMLParser):
    """Keep the existing display/news.json tag and text ordering; title is position zero."""
    def __init__(self):
        super().__init__()
        self.sequence = []
        self.labels = {}

    def handle_data(self, text):
        if text.strip():
            self.sequence.append(text.strip())
            self.labels[len(self.sequence)] = text.strip()

    def handle_starttag(self, tag, attrs):
        self.sequence.append("<" + tag + ">" + ((dict(attrs).get("src") or "") if tag == "img" else ""))


def _article(manifest, row, key):
    h = row.get("raw_sha256")
    if not isinstance(h, str) or not re.fullmatch("[0-9a-f]{64}", h):
        raise ValueError("invalid_hash")
    raw = (manifest.parent.parent / "raw" / (h + ".bin")).read_bytes()
    if sha256(raw).hexdigest() != h:
        raise ValueError("hash_mismatch")
    d = json.loads(raw)
    if str(d.get("id")) != key or str((row.get("content") or {}).get("id", key)) != key:
        raise ValueError("article_id_mismatch")
    parser = Nodes()
    parser.labels[0] = d["title"].strip()
    parser.feed(d["message"])
    parser.close()
    return {"title": parser.labels[0], "sequence": parser.sequence, "raw": h}, parser.labels


def _id(row):
    match = DETAIL.fullmatch(str(row.get("url", "")))
    return match[1] if match else None


def _excluded_images(folders):
    """Evidence for the image audit only. A historical exclusion never authorizes a new pixel revision."""
    path = Path(__file__).with_name("image_exclusions.json")
    decisions = read(path) if path.exists() else {}
    exclusions = {}
    for root in folders:
        if root.parent.name != "runs" or root.parent.parent.name != "official":
            continue
        assets = root.parents[2] / "local/extra"
        if not (assets / "index.json").is_file():
            continue
        for rec in read(assets / "index.json"):
            digest = rec.get("original_sha256")
            filename = rec.get("file") or ""
            if digest not in decisions or not re.fullmatch(r"[a-f0-9]+\.png", filename):
                continue
            raw = assets / "png" / filename
            if raw.is_file() and sha256(raw.read_bytes()).hexdigest() == digest:
                exclusions[rec.get("url")] = dict(sha256=digest, decision=decisions[digest])
    return exclusions


def audit_news(official, cdn, ready, prior=()):
    """Use dated manifests only. Missing, stale and blocked inputs never become current drafts."""
    cdn = Path(cdn)
    out = Path(ready) / "Text/02_review"
    out.mkdir(parents=True, exist_ok=True)
    index = ReviewIndex(cdn)
    hidden = set(index.excluded)
    decisions = cdn / "review/asset_dispositions.json"
    if decisions.is_file():
        for unit in read(decisions)["units"]:
            if unit["disposition"] != "resolved_existing_translation":
                hidden.update(unit["source_sha256s"])
    display = cdn / "translations/ko/display/news.json"
    known = read(display) if display.exists() else {}
    translations = known.get("translations", {})
    manifests, issues = [], []
    folders = sorted(set(map(Path, [*prior, official])))
    image_evidence = _excluded_images(folders)
    for folder in folders:
        for f in sorted((folder / "news/manifests").glob("*.json")):
            data = read(f)
            when = stamp(data.get("observed_at_utc"))
            if not when:
                issues.append(dict(reason="undated_manifest"))
                continue
            manifests.append((when, f, data))
    current_root = Path(official).resolve()
    latest = max((t for t, f, _ in manifests if f.parents[2].resolve() == current_root), default=None)
    if not latest:
        issues.append(dict(reason="news_unobserved"))
    elif any(t > latest for t, _, _ in manifests):
        raise ValueError("A prior news snapshot is newer than the selected official collection")
    menu, versions, fresh, previous = set(), {}, set(), set()
    verified = 0
    for when, f, data in sorted(manifests, key=lambda m: (m[0], m[1])):
        if when == latest:
            menu.update(filter(None, (_id(x) for x in data.get("declared_details", []))))
        for r in data.get("details", []):
            key = _id(r)
            if key is None or r.get("outcome") != "parsed":
                issues.append(dict(article=key, at=when, reason="invalid_url" if not key else "unavailable"))
                continue
            try:
                article, labels = _article(f, r, key)
            except (ValueError, TypeError, FileNotFoundError, KeyError, AttributeError) as err:
                msg = str(err)
                reason = msg if msg in {"invalid_hash", "hash_mismatch", "article_id_mismatch"} else "invalid_chunk"
                issues.append(dict(article=key, at=when, reason=reason))
                continue
            verified += 1
            versions[key, article["raw"]] = (when, article, labels)
            (fresh if when == latest else previous).add(key)
    for key in sorted(menu - fresh - previous):
        issues.append(dict(article=key, at=latest, reason="menu_without_body"))
    conflicts = {key for key, n in Counter(k for (k, _), (t, _, _) in versions.items() if t == latest).items() if n > 1}
    for key in sorted(conflicts):
        issues.append(dict(article=key, at=latest, reason="conflicting_latest_versions"))
    pending, history, articles, images = {}, {}, [], []
    excluded = Counter()
    for (key, h), (when, article, labels) in sorted(versions.items()):
        current = when == latest and key not in conflicts
        scope = "latest" if current else "prior"
        if not current and key in menu - fresh:
            scope = "prior_on_latest_menu"
        same = known.get("articles", {}).get(key) == article
        missing = set()
        for pos, jp in labels.items():
            if not JP.search(jp):
                continue
            sid = sha256(jp.encode("utf8")).hexdigest()
            if sid in hidden:
                excluded[index.reason(sid) or "excluded_by_review"] += 1
                continue
            if translations.get(jp) and translations[jp] != jp:
                continue
            missing.add(sid)
            dest = pending if current else history
            row = dest.setdefault(sid, dict(source_sha256=sid, source_jp=jp, category="notice",
                                             contexts=[], automatic_publish=False))
            row["contexts"].append(dict(article=key, raw_sha256=h, position=pos, scope=scope))
        for pos, text in enumerate(article["sequence"], 1):
            if not text.startswith("<img>") or pos in labels:
                continue
            url = text[5:]
            if not ART.fullmatch(url) or ".." in url:
                issues.append(dict(article=key, at=when, reason="unverified_image_path", position=pos))
            elif not known.get("images", {}).get(url):
                images.append(dict(article=key, raw_sha256=h, position=pos, url=url, scope=scope,
                                   reference_only=True, prior_exclusion=image_evidence.get(url)))
        articles.append(dict(article=key, raw_sha256=h, last_seen=when, scope=scope,
                             registered=same, pending_count=len(missing)))
    for sid in pending.keys() & history.keys():
        pending[sid]["contexts"].extend(history.pop(sid)["contexts"])
    summary = dict(manifests=len(manifests), latest=latest, verified_chunks=verified,
                   article_versions=len(versions), latest_fetched=len(fresh), latest_menu=len(menu),
                   latest_menu_prior_only=len((menu - fresh) & previous),
                   latest_registration_needed=[x["article"] for x in articles if x["scope"] == "latest" and not x["registered"]],
                   pending=len(pending), history_only=len(history), image_reference_urls=len({r["url"] for r in images}),
                   previously_excluded_urls=len({r["url"] for r in images if r["prior_exclusion"]}),
                   excluded_occurrences=dict(excluded), issues=len(issues))
    for name, items in (("pending", pending.values()), ("history", history.values()),
                        ("articles", articles), ("images", images), ("issues", issues)):
        path = out / ("notice_" + name + ".jsonl")
        path.write_text("".join(json.dumps(x, ensure_ascii=False) + "\n" for x in items), encoding="utf8")
    (out / "notice_summary.json").write_text(json.dumps(summary, ensure_ascii=False, indent=2) + "\n", encoding="utf8")
    return summary


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for opt in ("official", "cdn", "ready"):
        parser.add_argument("--" + opt, type=Path, required=True)
    parser.add_argument("--prior", type=Path, action="append", default=[])
    args = parser.parse_args()
    print(json.dumps(audit_news(args.official, args.cdn, args.ready, args.prior)))
