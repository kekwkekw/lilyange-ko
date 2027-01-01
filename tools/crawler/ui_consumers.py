"""Review-only classification of short client literals, never translation input by itself."""
from collections import Counter
import json
import re

if __package__:
    from .quest_links import sheet
else:
    from quest_links import sheet

HEX = re.compile(r"[0-9a-f]{64}")
# Keep candidate discovery working even when no local reference table is available.
SIGNAL = re.compile(r"^(?:.{0,26}(?:設定可能|配置|エラー|できません|完了しました)|"
                    r".{0,9}(?:わす|わさない|らない|割る|撃つ|撃たない|読み込み中…|名前なし）))$")
CALLERS = (
    ("button", r"\$\$(?:PlayGachaButtonProc|PlayButtonProc|SetButtons?|SetButtonText|SetButtonLabel)$"),
    ("row", r"\$\$(?:AddExtendedRows|SetRowText|FillRankingRow)$"),
    ("error", r"^(?:NetworkManager|.+story_end_coroutine)|\$\$(?:DefaultErrorHandler|ShowError)"),
    ("setting", r"^FormationSetting\$\$"),
    ("loading", r"^SnowRollGame\$\$(?:OpenMissions|UpdateSdLoading)$"),
    ("compose", r"^(?:ShopConfirmWindowContent\$\$init|ArenaEnemyChangePopupWindowContent\$\$SetDiaValue|SnowRollGame\.<ShowResultCoroutine>|StoryMainChapterScrollNode\$\$onShow|VoteScrollNode\$\$onShow|MemoryGameRewardScrollNode\$\$onShow)"),
    ("context", r"^(?:GlobalMenuManager\$\$\.cctor|SuikaBoxCanvasManager\$\$\.ctor|ShopDetailWindowContent.*<PaidCoroutine)"),
    ("compose", r"\$\$(?:HelpText|SetArenaInfoData|SetGachaView|SetEventList|SetStageList|SetContent|UpdateState)$"),
    ("context", r"^(?:InfoManager\$\$(?:ResistanceSubType|ActionDisermSubType)|SortPopupWindowContent|ArenaCanvasManager\$\$\.cctor|LoginBonus.*Icon\$\$\.ctor)"),
)
NON_UI = re.compile(r"^(?:HomeProfileChangeWindow\$\$\.cctor|System\.|Dmm\.|Tutorial\d*\.|ClientPerfMonitor)|"
                    r"\$\$(?:test|Duu?mmy|Duumy|Debug|Log|Dummy)|\$\$ButtonPaging$")


def load(path):
    if path is None:
        return {}
    index = {}
    with path.open(encoding="utf-8-sig") as stream:
        for n, line in enumerate(stream, 1):
            if not line.strip():
                continue
            row = json.loads(line)
            file, literal, digest = (row.get(k) for k in ("source_file","index","source_sha256"))
            methods = row.get("methods")
            if not (all(isinstance(v,str) and HEX.fullmatch(v) for v in (file,digest))
                    and type(literal) is int and literal >= 0 and isinstance(methods,list)
                    and all(isinstance(m,str) and 0 < len(m) <= 512 and not re.search(r"[\x00-\x1f]",m)
                            for m in methods)):
                raise ValueError(f"Invalid UI consumer evidence at line {n}")
            key = file,literal,digest
            if key in index and index[key] != sorted(set(methods)):
                raise ValueError(f"Conflicting UI consumer evidence at line {n}")
            index[key] = sorted(set(methods))
    return index


def classify(text, kind, methods):
    if kind in ("technical","authoring","sample","auxiliary"):
        return "other"
    if methods and all(NON_UI.search(m) for m in methods):
        return "internal"
    if len(text) > 90 or not text.strip():
        return "other"
    if text.strip()=="まで" and methods:
        return "compose"
    for category, pattern in CALLERS:
        if any(re.search(pattern,m) for m in methods):
            if category == "error" and not re.search("エラー|失敗|通信",text):
                continue
            if category == "setting" and "配置" not in text:
                continue
            return category
    return "wording" if SIGNAL.fullmatch(text) else "other"


def report(data, path, dest):
    index = load(path)
    hits = set()
    review = []
    count = Counter()
    for row in data:
        methods = set()
        for ref in row["references"]:
            if ref["origin"] != "apk_code":
                continue
            key = ref.get("source_file"),ref.get("index"),row["source_sha256"]
            if key in index:
                methods.update(index[key])
                hits.add(key)
        # Never reopen withheld, reference, non-display, guard or already queued rows.
        if row["status"] != "review" or row["review"] not in ("unclassified","technical","authoring","sample","auxiliary"):
            continue
        label = classify(row["source_jp"],row["review"],methods)
        count[label] += 1
        row["consumer_class"] = label
        if label not in ("internal","other"):
            review.append([label,row["source_jp"]," | ".join(sorted(methods)),row["source_sha256"],
                           "apk_code" in row["origins"],False])
    sheet(dest/"client_consumers.csv",["검토 유형","원문","참조 함수 (표시 미확정)","원문 SHA256","Android 코드","자동 반영"],
          sorted(review))
    return dict(supplied=path is not None, matched=len(hits), unmatched=len(index)-len(hits),
                counts=dict(count), candidates=len(review), auto_publish=False)
