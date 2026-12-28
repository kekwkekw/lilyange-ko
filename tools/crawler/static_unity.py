"""Local Japanese string discovery for Unity player files and verified Addressables.

Only game content supplied by the caller is read. No app execution, URL expansion,
networking, credentials, downloads or writes to the source game. Structured
Naninovel scripts have their own position-based consumer, not the UI dictionary.
"""
import argparse
from collections import Counter
import gc
from hashlib import sha256
import json
from pathlib import Path
import re
import struct
import zipfile

if __package__:
    from . import source_inventory as inv
else:
    import source_inventory as inv

JP = re.compile(r"[\u3041-\u3096\u30a1-\u30fa\u3400-\u4dbf\u4e00-\u9fff\uff66-\uff9d々〆]")
BAD = re.compile(r"[\x00-\x08\x0b\x0c\x0e-\x1f\ud800-\udfff]")
FIELDS = {"m_text", "text", "label", "caption", "message", "title", "description", "tooltip"}
METADATA = "assets/bin/Data/Managed/Metadata/global-metadata.dat"
MAX_META = 128 << 20
VERSION = 1


def japanese(text):
    return isinstance(text, str) and JP.search(text) and not BAD.search(text)


def code_literals(raw):
    """Read Unity v31 string table, never scan arbitrary memory or execute code."""
    if not 24 <= len(raw) <= MAX_META:
        raise ValueError("metadata size")
    magic, version, start, length, data, size = struct.unpack_from("<6I", raw)
    if magic != 0xFAB11BAF or version != 31:
        raise ValueError("unsupported metadata version")
    if start < 24 or length % 8 or data < start + length or data + size > len(raw):
        raise ValueError("metadata ranges")
    rows = []
    for index in range(length // 8):
        n, offset = struct.unpack_from("<II", raw, start + 8 * index)
        if offset + n > size:
            raise ValueError("metadata literal bounds")
        text = raw[data + offset:data + offset + n].decode("utf8")
        if japanese(text):
            rows.append(dict(source_jp=text, kind="literal", index=index))
    return dict(version=version, entries=length // 8, sha256=sha256(raw).hexdigest(), rows=rows)


def apk_literals(path):
    with zipfile.ZipFile(path) as apk:
        if apk.getinfo(METADATA).file_size > MAX_META:
            raise ValueError("metadata size")
        return code_literals(apk.read(METADATA))


def values(node, path=""):
    if isinstance(node, str):
        if japanese(node):
            yield path, node
    elif isinstance(node, dict):
        for key, child in node.items():
            if isinstance(child, (dict, list, str)):
                yield from values(child, f"{path}.{key}" if path else key)
    elif isinstance(node, list):
        for i, child in enumerate(node):
            if isinstance(child, (dict, list, str)):
                yield from values(child, f"{path}[{i}]")


def aligned(raw):
    """Fallback for stripped serialized fields. Byte offsets do not prove display."""
    for m in re.finditer(rb"(?=..\x00\x00[\x09-\x0d\x20-\x7e\xc2-\xf4])", raw, re.S):
        i = m.start()
        if i % 4:
            continue
        n = int.from_bytes(raw[i:i+2], "little")
        if n < 3 or i + n + 4 > len(raw):
            continue
        try:
            text = raw[i+4:i+4+n].decode("utf8")
        except UnicodeError:
            continue
        if japanese(text):
            yield i, text


def inspect_bytes(data, scenario=False):
    import UnityPy
    env = UnityPy.load(data)
    if not env.objects:
        raise ValueError("no serialized objects")
    counts, rows = Counter(), []
    for obj in env.objects:
        cls = obj.type.name
        if cls not in ("MonoBehaviour", "TextAsset", "GameObject"):
            continue
        counts[cls] += 1
        loc = dict(file=str(obj.assets_file.name), path_id=str(obj.path_id))
        if cls == "TextAsset":
            content = obj.read()
            name = content.m_Name or ""
            text = content.m_Script
            if isinstance(text, bytes):
                text = text.decode("utf8", errors="replace")
            if name.lower().endswith(".atlas") or ('"skeleton"' in text[:1024] and '"bones"' in text[:65536]):
                counts["spine"] += 1
                continue
            if japanese(text):
                try:
                    leaves = list(values(json.loads(text)))
                except ValueError:
                    leaves = [("", text)]
                for field, value in leaves:
                    rows.append(dict(**loc, source_jp=value, kind="text_asset", field=field))
            continue
        raw = obj.get_raw_data()
        if not re.search(rb"[\xe3-\xe9\xef][\x80-\xbf]{2}", raw):
            continue
        if cls == "GameObject":
            name = obj.peek_name()
            if japanese(name):
                rows.append(dict(**loc, source_jp=name, kind="object_name"))
            continue
        if obj.serialized_type and obj.serialized_type.node:
            try:
                tree = obj.read_typetree()
            except Exception:
                counts["tree_fallback"] += 1
            else:
                if scenario and "lines" in tree and "references" in tree:
                    counts["script_objects"] += 1
                    # The dedicated extractor separately verifies each script and its commands.
                    tree = {k:v for k,v in tree.items() if k not in ("lines", "references")}
                for field, text in values(tree):
                    last = re.sub(r"\[\d+\]", "", field.rsplit(".", 1)[-1]).lower()
                    kind = "label" if last in FIELDS else "object_name" if last == "m_name" else "field"
                    rows.append(dict(**loc, source_jp=text, kind=kind, field=field))
                continue
        counts["fallback"] += 1
        for off, text in aligned(raw):
            rows.append(dict(**loc, source_jp=text, kind="untyped", offset=off))
    return dict(counts=dict(counts), rows=rows)


def scan_platform(live, tag, output, previous=None):
    """Verify content hashes. Only reuse a prior successful scan of the identical bytes and role."""
    catalog = inv.read(live / (tag + ".json"), {})
    old = {}
    if previous and previous.is_file():
        old = {(x["sha256"], x["scenario"]):x for x in inv.lines(previous)
               if x.get("version")==VERSION and x.get("state")=="scanned"}
    stats = Counter()
    output.parent.mkdir(parents=True, exist_ok=True)

    def scan():
        for i, item in enumerate(catalog.get("verified", [])):
            if i % 48 == 0:
                gc.collect()
            h = item["raw_sha256"]
            script = item["group_guess"] == "naninovelseparate_scripts"
            info = dict(version=VERSION, platform=tag, sha256=h, scenario=script,
                        asset=item["internal_id"], group=item["group_guess"])
            try:
                path = Path(item["raw_path"])
                if not path.is_file() or path.stat().st_size != item["actual_bytes"]:
                    raise ValueError("size")
                data = path.read_bytes()
                if sha256(data).hexdigest()!=h:
                    raise ValueError("digest")
                cached = old.get((h, script))
                if cached:
                    result = {k:cached[k] for k in ("counts","rows")}
                    stats["reused"] += 1
                else:
                    result = inspect_bytes(data, script)
                stats["scanned"] += 1
                stats.update(result["counts"])
                stats["occurrences"] += len(result["rows"])
                yield dict(**info, state="scanned", **result)
            except Exception as exc:
                stats["failed"] += 1
                yield dict(**info, state="failed", error=type(exc).__name__)
    inv.dump(output, scan())
    return dict(stats, catalog=catalog.get("catalog_sha256"), not_acquired=len(catalog.get("missing", [])))


if __name__=="__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("live", type=Path)
    parser.add_argument("platform", choices=("Android","WebGL"))
    parser.add_argument("dest", type=Path)
    args = parser.parse_args()
    if args.dest.exists():
        parser.error("choose a new output file")
    print(json.dumps(scan_platform(args.live, args.platform, args.dest)))
