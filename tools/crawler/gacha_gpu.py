"""Typed, public-only sidecar for the Android gacha image capture. No API payloads."""
import json
import re
import tempfile
from pathlib import Path

URL = re.compile(r"https://lilyange\.webaccel\.saikyo\.biz/img/mgacha/[0-9]{1,10}/gacha_img(_[0-9]{1,3})?")
HASH = re.compile("[0-9a-f]{64}")
REV = re.compile("[0-9]{8,14}")
FIELDS = {"id","sub","url","revision","sourcePng","probeGpu","visible","state"}
NAME = "gacha_gpu.json"


def identity(row):
    match = URL.fullmatch(str(row.get("url")))
    if (not match or type(row.get("id")) is not int or not 0 < row["id"] <= 2147483647
            or row.get("sub") is not bool(match[1])):
        raise ValueError("Invalid gacha slot")
    return row["id"], row["url"], row["sub"]


def source(row):
    key = identity(row)
    if not REV.fullmatch(str(row.get("revision"))) or not isinstance(row["revision"], str):
        raise ValueError("Invalid image revision")
    if not isinstance(row.get("sourcePng"),str) or not HASH.fullmatch(row["sourcePng"]):
        raise ValueError("Invalid image hash")
    return key + (row["revision"],row["sourcePng"])


def parse(path):
    path = Path(path)
    if path.stat().st_size > 128*1024:
        raise ValueError("Oversized gacha capture")
    data = json.loads(path.read_bytes())
    if (not isinstance(data,dict) or set(data)!={"schema","slots"} or data["schema"]!=1
            or not isinstance(data["slots"],list) or len(data["slots"])>128):
        raise ValueError("Invalid GPU capture")
    seen=set()
    for r in data["slots"]:
        if not isinstance(r,dict) or set(r)!=FIELDS or type(r["visible"]) is not bool:
            raise ValueError("Unexpected GPU fields")
        key=identity(r)
        if key in seen:
            raise ValueError("Ambiguous GPU capture")
        seen.add(key)
        if r["state"]=="measured":
            source(r)
            if not isinstance(r["probeGpu"],str) or not HASH.fullmatch(r["probeGpu"]):
                raise ValueError("Invalid GPU digest")
        elif (r["state"] not in ("missing","pending","ambiguous","error","changed")
              or r["visible"] or r["probeGpu"] is not None or r["sourcePng"] is not None
              or not isinstance(r["revision"],str) or r["revision"] and not REV.fullmatch(r["revision"])):
            raise ValueError("Invalid pending slot")
    return data["slots"]


def store(out,slots):
    out=Path(out)
    out.mkdir(parents=True,exist_ok=True)
    tmp=out/(NAME+".tmp")
    tmp.write_text(json.dumps({"schema":1,"slots":slots},indent=2)+"\n",encoding="utf8")
    parse(tmp)
    tmp.replace(out/NAME)
    return {"measured":sum(s["state"]=="measured" for s in slots),
            "confirmed_on_screen":sum(s["visible"] for s in slots),
            "pending":[s["url"] for s in slots if s["state"]!="measured"]}


def collect(dirs):
    result={}
    for d in dirs:
        path=Path(d)/NAME
        for r in parse(path):
            # Keep distinct image revisions separate, never use the last record to break a tie.
            key=source(r) if r["state"]=="measured" else identity(r)
            prev=result.get(key)
            if prev and r["probeGpu"]!=prev["probeGpu"]:
                raise ValueError("Conflicting GPU measurements for "+r["url"])
            if not prev or r["visible"]:
                result[key]=r
    return result


def handoff(dirs,out):
    """Carry measurements with image work, never auth payloads or a stale last-run file."""
    dirs=[Path(d) for d in dirs if (Path(d)/NAME).is_file()]
    if not dirs:return None
    merged=collect(dirs)
    unique={}
    for r in merged.values():
        k=identity(r)
        if k in unique and unique[k]['state']=='measured':
            if r['state']=='measured':
                raise ValueError("Multiple cached revisions for "+r['url']+"; select the current capture")
            continue
        unique[k]=r
    return store(out,list(unique.values()))


def pull(run,adb,serial,package,out):
    if not re.fullmatch(r"[A-Za-z0-9_.]+",package):
        raise ValueError("Invalid package")
    out=Path(out).resolve()
    if any((p/".git").exists() for p in (out,*out.parents)):
        raise ValueError("Capture output must be outside Git checkout")
    base=f"/sdcard/Android/data/{package}/files"
    remote=base+"/MelonLoader/UserData/LilyMod/"+NAME
    with tempfile.TemporaryDirectory() as d:
        local=Path(d)/NAME
        proc=run(adb,serial,["pull",remote,str(local)],check=False)
        if proc.returncode or not local.exists():
            return dict(store(out,[]),status="NO_DEVICE_CAPTURE")
        slots=parse(local)
    files={base+"/assets/res/img/"+r["url"].split("/img/")[1]+"_"+r["revision"]:r
           for r in slots if r["state"]=="measured"}
    actual={}
    if files:
        result=run(adb,serial,["shell","sha256sum",*sorted(files)],check=False)
        for line in result.stdout.splitlines():
            fields=line.split()
            if len(fields)==2 and fields[1] in files:
                actual[fields[1]]=fields[0]
    for r in slots:
        if r["state"]=="measured":
            path=base+"/assets/res/img/"+r["url"].split("/img/")[1]+"_"+r["revision"]
            if actual.get(path)!=r["sourcePng"]:
                r.update(state="changed",visible=False,sourcePng=None,probeGpu=None)
    report=store(out,slots)
    return dict(report,status="PARTIAL" if report["pending"] else "OK")
