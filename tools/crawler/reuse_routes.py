"""Track exact API paths still requiring a connection, without publishing suggestions."""
from .ui_match import complete_template, complete_ui


def normalized(path):
    return path.removeprefix("$.").replace("[]", "[*]")


def pending(rows):
    seen = set()
    for row in rows:
        if row["ui_runtime_hit"] is True:
            continue
        ctx = row["context"]
        key = (ctx.get("endpoint", ""), normalized(ctx.get("path_pattern", "")), row["source_jp"])
        if key not in seen:
            seen.add(key)
            yield dict(endpoint=key[0], path=key[1], source_jp=key[2], auto_publish=False)


def missing(routes, api, patterns):
    """Only direct or scoped numeric rules count. A match in another screen is insufficient."""
    index = {}
    for rule in patterns:
        if rule.get("method") == "UI":
            continue
        for path in rule["paths"]:
            index.setdefault((rule["endpoint"], normalized(path)), []).append(rule)
    for row in routes:
        ep, path, jp = row["endpoint"], normalized(row["path"]), row["source_jp"]
        if not ep or not path or not jp:
            yield row
            continue
        for owner in (ep, "*"):
            value = api.get(owner, {}).get(path, {}).get(jp)
            if complete_ui(jp, value):
                break
            if any(complete_template(jp, r) for r in index.get((owner, path), ())):
                break
        else:
            yield row


def require(routes, api, patterns):
    gaps = list(missing(routes, api, patterns))
    if gaps:
        paths = sorted({(r["endpoint"], r["path"]) for r in gaps})
        raise ValueError(f"Incomplete text routes ({len(gaps)}): {paths[:8]}")
