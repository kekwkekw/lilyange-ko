"""Combine explicit game event IDs with catalog seeds. No network or range expansion."""
from pathlib import Path
import hashlib
import json
import re

BANNER = re.compile(
    r"(?:/sdcard|/storage/emulated/0)/Android/data/jp\.co\.fanzagames\.lilyange(?:\.mod)?"
    r"/files/assets/res/img/chapter/eventchapter(2[0-9]{3})_banner(?:_[0-9]{10})?(?:\.png)?"
)

def evidence(captures=(), device_index=None):
    if __package__:
        from .event_coverage import project_events, LOBBY, SPECIAL, MAIN, WAR, CARNIVAL
    else:
        from event_coverage import project_events, LOBBY, SPECIAL, MAIN, WAR, CARNIVAL
    projection = project_events(captures)
    ids = {}
    def add(q, source):
        if type(q) is int and 2000 <= q <= 2999:
            ids.setdefault(q,set()).add(source)
    for row in projection["snapshots"]:
        if row["endpoint"] == LOBBY:
            for entry in row["events"]:
                add(entry["quest"], "lobby")
        elif row["endpoint"] in (SPECIAL, MAIN, WAR, CARNIVAL):
            add(row["quest"], row["endpoint"][1:])
    if device_index:
        for line in Path(device_index).read_text(encoding="utf-8-sig").splitlines():
            parts = line.split(None, 1)
            if len(parts)==2 and re.fullmatch(r"[0-9a-f]{64}",parts[0]):
                match = BANNER.fullmatch(parts[1])
                if match:
                    add(int(match[1]), "device_banner")
    return dict(schema=1, issues=projection["issues"],
                events=[dict(id=q, sources=sorted(s)) for q,s in sorted(ids.items())])

def extend(catalog, proof):
    """Hash the saved minimal projection, never the user's private folder names."""
    data = Path(proof).read_bytes()
    ev = json.loads(data)
    if ev.get("schema") != 1:
        raise ValueError("event evidence format")
    items = list(catalog["items"])
    existing = {x["quest_id"] for x in items}
    added = []
    digest = hashlib.sha256(data).hexdigest()
    for i, row in enumerate(ev["events"]):
        q = row["id"]
        if type(q) is not int or not 2000 <= q <= 2999 or not row["sources"]:
            raise ValueError("invalid event evidence")
        if q in existing:
            continue
        items.append(dict(quest_id=q,type=1,discovery="own_authenticated_app",
                          source_sha256=digest,json_pointer=f"/events/{i}/id"))
        existing.add(q)
        added.append(q)
    return dict(catalog,items=items,observed_additions=added,evidence_sha256=digest,
                evidence_issues=ev["issues"])
