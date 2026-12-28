"""Apply the runtime probe's completion criterion to old and current snapshots."""
import re


JAPANESE = re.compile(r"[ぁ-ゖァ-ヺ一-鿿々ｦ-ﾝ]")


def complete_ui(source, value):
    return (isinstance(value, str) and bool(value.strip()) and value != source
            and not JAPANESE.search(value))


def complete_template(source, rule):
    """Only count self-contained numeric/label substitutions as coverage."""
    fmt = rule.get("ko_format")
    if not fmt or rule.get("translate_captures") or "$" in fmt:
        return False
    match = re.fullmatch(rule["source_regex"], source)
    if not match:
        return False
    values = match.groups("")
    def render(token):
        i = int(token[1])
        return values[i] if i < len(values) else token[0]
    result = re.sub(r"\{([0-9]+)\}", render, fmt)
    return not re.search(r"\{[0-9]+\}", result) and complete_ui(source, result)
