"""Report new field evidence separately from the text disposition. No binding writes."""
from collections import Counter, defaultdict
import csv
import hashlib
import json

def sheet(file, header, data):
    with file.open("w", encoding="utf-8-sig", newline="") as fp:
        out = csv.writer(fp)
        out.writerow(header)
        for row in data:
            out.writerow(["'"+s if s.lstrip().startswith(("=", "+", "-", "@")) else s for s in map(str,row)])

def project_fields(dest, rows, isolated):
    fields, sources = defaultdict(list), defaultdict(list)
    for row in rows:
        fields[row["endpoint"],row["path"]].append(row)
        sources[row["source_sha256"]].append(row)
    def result(items):
        return ", ".join(sorted({x["text_status"] for x in items}))
    sheet(dest/"field_summary.csv",
          ("endpoint","path","rows","unique_sources","text_status","route_status"),
          ((ep,path,len(v),len({r["source_sha256"] for r in v}),result(v),"unapproved")
           for (ep,path),v in sorted(fields.items())))
    sheet(dest/"field_sources.csv",
          ("source_sha256","source_jp","text_status","route_status","paths"),
          ((h,next((x["source_jp"] for x in items if "source_jp" in x),""),result(items),"unapproved",
            " | ".join(sorted({x["endpoint"]+" "+x["path"] for x in items})))
           for h,items in sorted(sources.items())))
    stats = dict(fields=len(fields), rows=len(rows), unique_sources=len(sources),
                 sources_requiring_translation=sum(any(r["text_status"]=="translation" for r in v)
                                                   for v in sources.values()),
                 by_text_status=Counter(x["text_status"] for x in rows),
                 by_endpoint=Counter(ep for ep,_ in fields), isolated=dict(isolated))
    (dest/"field_summary.json").write_text(json.dumps(stats,ensure_ascii=False,indent=2),encoding="utf8")
    return stats

def verify_split(rows, units, excluded):
    index={v["unit_id"]:v for v in units}
    for row in rows:
        h=row["source_sha256"]
        if row["route_status"]!="unapproved" or row["auto_publish"] is not False or h in excluded:
            raise ValueError("unauthorized field release or excluded source")
        if row["text_status"]=="source_type_review":
            if "source_jp" in row:raise ValueError("unclassified value disclosed")
            continue
        if hashlib.sha256(row["source_jp"].encode()).hexdigest()!=h:
            raise ValueError("field source identity changed")
        if row["text_status"]=="translation":
            unit=index[row["unit_id"]]
            if (unit.get("auto_publish") is not False or not unit.get("requires_route_review")
                    or unit["source_sha256"]!=h or not any(
                        c.get("endpoint")==row["endpoint"] and c.get("path_pattern")==row["path"]
                        and c.get("route_review")=="unapproved" and c.get("auto_publish") is False
                        for c in unit["contexts"])):
                raise ValueError("missing translation context for unapproved route")
