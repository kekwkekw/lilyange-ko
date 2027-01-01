"""Keep simulated route discrepancies separate from the translation intake."""
from collections import Counter
import json
import re
from .quest_links import sheet

COLUMNS = ("state","endpoint","simulated_endpoint","path","observed","api","generic","owner",
           "scoped","context","source_sha256")
STATES = {"match","owner_required","different","fallback_only","partial","missing","unsupported"}


def export(audit, source, review):
    meta = audit.get("replay")
    if meta is None:  # archived probes have only the count
        return None
    rows = [json.loads(line) for line in source.read_bytes().splitlines() if line.strip()]
    identities = {(r["endpoint"], r["path"], r["source_sha256"]) for r in rows}
    counts = Counter(r["state"] for r in rows)
    observed = sum(r["observed"] is True for r in rows)
    if (not len(identities) == len(rows) == meta["total"] == audit["summary"]["unbound_pairs"]
            or counts != meta["states"] or observed != meta["observed"] or set(counts)-STATES
            or any(set(r)!=set(COLUMNS) or not re.fullmatch("[0-9a-f]{64}",r["source_sha256"])
                   or type(r["observed"]) is not bool for r in rows)):
        raise ValueError("route replay does not match the slot audit")
    by_state = [r for r in rows if r["state"]!="match"]
    target = review/"unbound.jsonl"
    if target.resolve()!=source.resolve():
        target.write_bytes(source.read_bytes())
    sheet(review/"route_replay.csv", COLUMNS,
          ([r[k] for k in COLUMNS] for r in by_state))
    return dict(**meta, review_pairs=len(by_state), review_sources=len({r["source_sha256"] for r in by_state}),
                observed_review_pairs=sum(r["observed"] for r in by_state), auto_publish=False)
