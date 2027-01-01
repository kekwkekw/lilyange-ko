"""Boundaries for sanitized observations. Text review never grants a runtime route."""
import re
from .auth_assets.contract import is_forbidden_pii_key, is_blocked_auth_endpoint

PERSONAL = re.compile(
    r"^(?:(?:user|owner|player|account|friend|guild|member|sender|recipient|ranking|ranker|chat|social)"
    r"s?(?:_?(?:data|profiles?|list|entries|logs?|messages?|details?|info|histories|history|records?))?|"
    r"nickname|nick_name|screen_name|"
    r"chat|guild|friend|sender|recipient|profile|personal|social|ranking|ranker|"
    r"(?:pf|user|owner|player|member|guild|friend|sender|recipient|display_user|login)_?"
    r"(?:id|uid|name|nickname|comment|profile|message|text|memo)|"
    r"(?:chat|profile|private|personal|direct)_?(?:comment|text|message|bio)|"
    r"message_from_user|comment_user|custom_name|free_text|real_name|dmm_name)$", re.I)
SENSITIVE = re.compile(r"(?i)(?:https?://|[\w.+-]+@[\w.-]+\.[a-z]{2,}|"
                       r"(?:password|bearer|cookie|access_token|session_id)\s*[=: ]|"
                       r"(?<!\d)0\d{1,3}-\d{2,4}-\d{4}(?!\d))")
GAME_LEAF = re.compile(
    r"(?:^|_)(?:name|description|title|subtitle|detail|summary|text|txt|label|caption|"
    r"explanation|effect|condition|hint|word|msg|message|notice|help|tutorial|dialogue|"
    r"scenario|story|flavor|reward|banner|body|phrase|info|guide|content|desc|speech)$", re.I)

def private_path(ep, path):
    ep = ep or ""
    path = path or ""
    if ep and (is_blocked_auth_endpoint(ep) or ep.lower().startswith(
        ("/chat", "/friend", "/userdata", "/user_", "/guild", "/ranking", "/account",
         "/profile", "/member", "/mail", "/message", "/social", "/pvp_ranking"))):
        return True
    if ep.lower()!="/snowroll_ranking" and re.search(
            r"(?:^|[_/])(?:chat|ranking|friends?|guild|accounts?|profile|messages?)(?:_|/|$)",ep,re.I):
        return True
    if ep.lower() == "/snowroll_ranking":
        # Only official achievement labels, never names or personal ranking entries.
        return not re.fullmatch(r"(?:\$\.)?(?:snowroll_ranking\.ranking_list\[(?:\*|\d*)\]\.name_card\.)?"
                                r"achievement_secondHalf\.(?:text|description)", path)
    for key in re.split(r"[./\[\]]+", path):
        atom = re.sub(r"(?<=[a-z0-9])(?=[A-Z])", "_", key).lower()
        if PERSONAL.fullmatch(atom) or is_forbidden_pii_key(atom):
            return True
    return False

def quarantine(ep, path, text):
    if private_path(ep, path) or SENSITIVE.search(text):
        return "private"
    if not re.fullmatch(r"/[A-Za-z0-9_/-]+",ep) or not re.fullmatch(r"[a-zA-Z0-9_.\[\]*-]+",path):
        return "invalid_path"
    if (len(text)>8192 or re.search(r"(?i)^(?:\[?Assets/|<\?xml|[{\[]\s*[\"']|[a-z]:[\\/])|"
                                    r"\.(?:prefab|asset|png|jpg|json)\b",text)):
        return "internal"
    return None

def classify(ep, path, fallback):
    if ep in ("/total_war_detail","/total_war_index"):
        if re.search(r"\.(skill|ultimate)\.", path):
            return "skills"
        if path.endswith(("enemy_list[*].name","now_wave_boss[*].name")):
            return "boss_name"
        if re.search(r"\.(prize_set|prize_list|drop_set)\[",path):
            return "items"
    if re.search(r"(?:^|\.)(?:next_)?(?:ult_group|passive_group|skill|ultimate)\.",path):
        return "skills"
    return fallback

def needs_source_check(path, ep=None):
    if ep == "/carnival_index" and path in ("carnival_canvas.nameA", "carnival_canvas.nameB"):
        return False  # Team labels in the static projection, never player names.
    # Unknown data shapes may contain free input. Keep only their fingerprint
    # in the handoff; the private operator can inspect the original observation.
    leaf = re.sub(r"\[.*?\]", "",path.split(".")[-1])
    return not GAME_LEAF.search(re.sub(r"(?<=[a-z0-9])(?=[A-Z])","_",leaf))
