"""Compare Japanese game-client strings to the offline runtime, never to a live account."""
from collections import Counter, defaultdict
from hashlib import sha256
import json
from pathlib import Path
import re
import subprocess

if __package__:
    from . import ui_consumers
    from .ui_match import complete_ui
    from . import static_unity as unity, source_inventory as inv, quest_links as quest, catalog_links
else:
    import ui_consumers
    from ui_match import complete_ui
    import static_unity as unity, source_inventory as inv, quest_links as quest, catalog_links


def web_sources(run, status):
    root=run/"support"
    support=root/"runs/support-01"
    stages=inv.read(support/"manifest.json",{}).get("stages",{})
    def get(stage,name,path):
        matches=[a for a in stages.get(stage,{}).get("artifacts",[]) if Path(a["destination"]).name==name]
        status[name]="not_supplied"
        if len(matches)!=1 or not path or not path.is_file():
            return
        data=path.read_bytes()
        if sha256(data).hexdigest()!=matches[0]["sha256"]:
            status[name]="unverified"
            return
        status[name]="verified"
        return data

    raw=get("webgl","global-metadata.dat",support/"webgl/unpacked/files/Il2CppData/Metadata/global-metadata.dat")
    if raw:
        try:
            doc=unity.code_literals(raw)
            status["web_literals"]=doc["entries"]
            for x in doc["rows"]:
                yield dict(x,origin="web_code",source_file=doc["sha256"])
        except ValueError:
            status["global-metadata.dat"]="unsupported"
    # Moved snapshots reference the former absolute root. Read only the pinned relative artifact.
    paths=[Path(a["destination"])for a in stages.get("extract-builtins",{}).get("artifacts",[])
           if Path(a["destination"]).name=="strings.jsonl"]
    file=None
    if len(paths)==1 and "extracted" in paths[0].parts:
        parts=paths[0].parts
        p=root.joinpath(*parts[parts.index("extracted"):])
        if p.resolve().is_relative_to(root.resolve()):
            file=p
    if get("extract-builtins","strings.jsonl",file):
        for x in inv.lines(file):
            text=x.get("text")
            if not unity.japanese(text):
                continue
            field=x.get("field_path") or ""
            if x["classification"]=="ui_candidate":
                kind="label"
            elif x["classification"]=="textasset_candidate":
                kind="text_asset"
            elif field.endswith(".note") or ".Path" in field:
                kind="editor_field"
            elif re.search(r"messages\[\d+\]|m_Text$|defaultValue$|Label|readyDesc|tapGuide|Format|FrontText",field):
                kind="label_field"
            else:
                kind="field"
            yield dict(origin="web_builtin",kind=kind,source_jp=text,field=field,
                       object_id=x.get("object_key"),script=x.get("class_name"),
                       source_file=x["bundle_raw_sha256"])


def inputs(run, local, supplement, status):
    for x in inv.read(local/"apk/texts.json",[]):
        if x.get("kind")=="TextAsset" and ('"skeleton"' in x["source_jp"][:1024]
                or re.search(r"\.png\s*\nsize:",x["source_jp"][:150])):
            status["spine_ignored"]+=1
            continue
        if unity.japanese(x.get("source_jp")):
            kind={"MonoBehaviour":"untyped","GameObject":"object_name"}.get(x["kind"],"text_asset")
            yield dict(x,kind=kind,origin="apk_builtin")
    meta=inv.read(supplement/"apk_ja.json",{})
    status["apk_literals"]=meta.get("entries")
    for row in meta.get("rows",[]):
        yield dict(row,origin="apk_code",source_file=meta["sha256"])
    yield from web_sources(run,status)
    support=run/"support/runs/support-01"
    streaming=inv.read(support/"manifest.json",{}).get("stages",{}).get("streaming",{})
    expected={Path(x["destination"]).name:x["sha256"] for x in streaming.get("artifacts",[])}
    for path in sorted((support/"streaming/files/raw").glob("*.bundle")):
        data=path.read_bytes()
        if expected.get(path.name)!=sha256(data).hexdigest():
            status["streaming_unverified"]+=1
            continue
        try:
            doc=unity.inspect_bytes(data)
        except Exception:
            status["streaming_failed"]+=1
            continue
        status["streaming_scanned"]+=1
        for x in doc["rows"]:
            yield dict(x,origin="web_streaming",source_file=expected[path.name])


def remote(live, dest, previous, coverage):
    for platform in ("Android","WebGL"):
        name="remote_"+platform+".jsonl"
        index=dest/name
        coverage[platform]=unity.scan_platform(live,platform,index,previous/name if previous else None)
        for record in inv.lines(index):
            for x in record.get("rows",[]):
                yield dict(x,origin=platform+"_remote",source_file=record["sha256"],
                           asset=record["asset"])


# These are triage hints, never exclusions or evidence that an interface is visible.
DIAG=re.compile(r"(?:^\[[A-Za-z]+|(?:value|sub|seed:|squares|SingleBuff|SingleAbility|SourceEvent|"
                r"GameObject|Resources/|prefab|RectTransform|LogText|NullReference|onClick|"
                r"effect_limit|CharacterId|inP\.|is_tick|FPS:|\.cs[:(]|を参照|参照上限|の組み立て))",re.I)
SAMPLE=re.compile(r"ダミー|テスト用|仮テキスト|サンプル|ああああ|あいうえお|○○|〇〇|××|ほげ|ここにセリフ|おあい|あめあめあめ")
FORM=re.compile(r"\{[^{}\n]{1,55}\}|%[sdif]|yyyy|HH:mm")
SENTENCE=re.compile(r"ください|下さい|できません|できる|しました|となります|ありません|います[。！]?$|"
                    r"されました|しました|れます|しょう|ます[。！]?$|です[。！]?$|ません|受け取|ませんでした|"
                    r"ゴール|達成[！!]|自己ベスト|ログイン|ランキング|所持している|ボーナス|ミッション|獲得[！!]|"
                    r"キャラクター|ステージ|お知らせ|エラーが発生|バージョン|雪玉|クエスト|ガチャ|購入|報酬|挑戦|更新[！!]|"
                    r"レベルアップ|キャンセル|ダウンロード|解放[！!]")


def review_kind(text, kinds):
    if kinds <= {"object_name","editor_field"} or (
            "editor_field" in kinds and kinds <= {"untyped","editor_field","object_name"}):
        return "authoring"
    if SAMPLE.search(text):
        return "sample"
    if (len(text)>1024 or text.startswith(("<?xml","<manifest")) or DIAG.search(text)
            or re.search(r"^\[|[\x7f]|\\u\{|の kind が|の取得に失敗:|[a-z_]{5,}|"
                         r"ダメージ計算|押されていません|組み立て|行のデータ|テスト課金|画面:\{|"
                         r"その位置で操作|色設定|穴の中心|に該当する背景|章のRect|から起動",re.sub(r"<[^>]+>","",text),re.I)
            and not re.search(r"yyyy|(?i:android)",text)):
        return "technical"
    if FORM.search(text):
        return "format"
    if {"label","label_field"} & kinds:
        return "serialized"
    if SENTENCE.search(text) and not re.fullmatch("[ぁ-ん]+",text):
        return "message"
    if kinds <= {"text_asset","object_name","editor_field"}:
        return "auxiliary"
    return "unclassified"


def lookup_set(cdn):
    try:
        from lily_cdn import ReviewIndex
    except ImportError:
        from ..lily_cdn import ReviewIndex
    index=ReviewIndex(cdn)
    blocked=set(index.withheld)
    reference=set(index.references)
    for x in inv.read(cdn/"review/asset_dispositions.json",{}).get("units",[]):
        if x["disposition"]!="resolved_existing_translation":
            reference.update(x["source_sha256s"])
    return blocked,reference


def cases(entries, hits, cdn, ready, previous):
    blocked,reference=lookup_set(cdn)
    ui=cdn/"translations/ko"
    ignored=set(inv.read(Path(__file__).with_name("review_text_20261212.json"))["non_display"])
    snow=inv.read(ui/"scenario_index.json").get("SnowRoll_00001")
    guarded={x.get("g") for x in inv.read(cdn/snow["path"])["fragments"].values()} if snow else set()
    direct={k for k,v in inv.read(ui/"ui.json").items() if complete_ui(k,v)}
    others={k for k,v in inv.read(ui/"names.json").items() if complete_ui(k,v)}
    for mapping in inv.read(ui/"api_dict.json").values():
        for paths in mapping.values():
            others.update(k for k,v in paths.items() if complete_ui(k,v))
    draft={x["source_jp"] for p in (ready/"Text/01_translate").glob("*.jsonl")for x in inv.lines(p)}
    baseline={x["source_sha256"] for x in inv.lines(previous/"client_text.jsonl")} if previous else set()
    for text,refs in sorted(entries.items()):
        h=sha256(text.encode()).hexdigest()
        reason=review_kind(text,{x["kind"] for x in refs})
        bucket=("withheld" if h in blocked else "reference" if h in reference else
                "non_display" if h in ignored and not ({"label","label_field"} & {x["kind"] for x in refs}) else
                "story_guard" if h in guarded else
                "ui_hit" if complete_ui(text,hits.get(text)) else
                "already_queued" if text in draft else "review")
        samples=[dict(example=s,hit=complete_ui(s,hits.get(s))) for s in examples(text)] if reason=="format" else []
        yield dict(source_jp=text,source_sha256=h,status=bucket,review=reason,ui_exact=text in direct,
                   other_dictionary=text in others,prior_snapshot=h in baseline if baseline else None,
                   format_samples=samples,
                   origins=sorted({x["origin"]for x in refs}),references=refs,auto_publish=False)


def examples(text):
    """Only numeric and date specimens. These are never archived as observations."""
    def generate(n):
        def sub(m):
            value=n+int(m[1])
            return format(value,",d") if m[2]=="N0" else str(value)+(".0" if m[2]=="0.0" else "")
        s=re.sub(r"\{(\d{1,2})(?::([A-Za-z0-9.]+))?\}",sub,text)
        if "yyyy" in s:
            for key,value in (("yyyy","2026"),("MM","12"),("dd","28"),("M","3"),("d","8"),
                              ("HH","16"),("H","8"),("mm","12")):
                s=s.replace(key,value)
        return s
    return sorted({s for s in (generate(1),generate(27)) if text!=s and not FORM.search(s)})


def pattern_result(row):
    flags=[s["hit"] for s in row["format_samples"]]
    if flags:
        return "예시 모두 일치" if all(flags) else "예시 일부 일치" if any(flags) else "예시 불일치"
    return "예시 없음" if row["review"]=="format" else ""


def short_signal(row):
    # Secondary view of unclassified entries, not a new disposition. Includes
    # strings split across variables that have no complete sentence or format.
    if row["review"]!="unclassified" or not {"apk_code","web_code"}.intersection(row["origins"]):
        return False
    if row.get("consumer_class") in ("button","row","error","setting","loading","wording"):
        return True
    return bool(re.search(r"\d+(?:分|秒|日|時間|回)(?:未満|以上|以下)|(?:不足|設定する|選択中|の勝利！|体力切れ！|難易度)$|"
                          r"応援(?:し|を|数)|(?:イージー|ノーマル|ハード)：|解放しますか|"
                          r"画面をドラッグ|距離：\d|クリック・タップした高さ",row["source_jp"]))


def build(run, live, local, supplement, ready, cdn, previous, dotnet, probe, full=False, consumers=None):
    dest=ready/"Sources"
    report=Counter(spine_ignored=0,streaming_scanned=0,streaming_failed=0,streaming_unverified=0)
    entries=defaultdict(list)
    origins=Counter()
    def ingest(items):
        for x in items:
            origins[x["origin"]]+=1
            entries[x.pop("source_jp")].append(x)
    ingest(inputs(run,local,supplement,report))
    platforms={}
    if full or (previous and any((previous/("remote_"+tag+".jsonl")).is_file() for tag in ("WebGL","Android"))):
        ingest(remote(live,dest,previous,platforms))
    # Keep the production queue and the original Ui/slot checks unchanged. This probe uses no API state.
    cache=ready.parent/"work"
    inp,out=cache/"client-in.json",cache/"client-hits.json"
    samples={s for text in entries if FORM.search(text) for s in examples(text)}
    inp.write_text(json.dumps(sorted(set(entries)|samples),ensure_ascii=False),encoding="utf8")
    subprocess.run([str(dotnet),str(probe),str(cdn),str(inp),str(out)],check=True)
    hits=inv.read(out)
    data=list(cases(entries,hits,cdn,ready,previous))
    consumers_report=ui_consumers.report(data,consumers,dest)
    inv.dump(dest/"client_text.jsonl",data)
    todo=[x for x in data if x["status"]=="review"]
    shown={"message","format","serialized"}
    short=[r for r in todo if short_signal(r)]
    for name,group in [("client_review", [r for r in todo if r["review"] in shown]),
                       ("client_short",short),
                       ("client_other",[r for r in todo if r["review"] not in shown])]:
        quest.sheet(dest/(name+".csv"),["분류","원문","출처","사전 키","다른 사전 원문","위치 수","신규 관측","서식 예시 조회(실기 아님)","원문 SHA256","예시 판정","Android 근거"],
            ([x["review"],x["source_jp"],", ".join(x["origins"]),x["ui_exact"],x["other_dictionary"],
              len(x["references"]),x["prior_snapshot"] is False if x["prior_snapshot"] is not None else None,
              " | ".join(f"{s['example']} ({s['hit']})"for s in x["format_samples"]),x["source_sha256"],
              pattern_result(x),any(o.startswith(("apk_","Android_"))for o in x["origins"])]
             for x in sorted(group,key=lambda x:(x["review"],x["source_jp"]))))
    totals=dict(unique=len(entries),consumers=consumers_report,status=dict(Counter(i["status"] for i in data)),occurrences=dict(origins),
                unique_by_origin={k:sum(k in i["origins"]for i in data)for k in origins},
                review=dict(Counter(x["review"]for x in todo)),short_subset=len(short),
                format_tests=dict(Counter(pattern_result(x)for x in todo if x["review"]=="format")),
                sources=dict(report),remote=platforms,
                remote_state=("not_measured" if not platforms else
                    "incomplete" if any(not x.get("scanned") or x.get("failed") or x.get("not_acquired")
                                        for x in platforms.values()) else "scanned"),
                auto_publish=False)
    catalogs=catalog_links.build(run,live,supplement,dest)
    totals["catalog_routes"]=catalogs["apk"].get("routes")
    (dest/"client_summary.json").write_text(json.dumps(totals,indent=2,ensure_ascii=False),encoding="utf8")
    return totals
