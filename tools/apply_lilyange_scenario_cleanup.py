"""Apply the reviewed 2026-11-30 scenario overlay without changing source guards.

Run after the base/Stage B build and before publishing the CDN. Every target is
validated before any file is written; a changed source or translation requires
review instead of an automatic overwrite. Reapplying the overlay is a no-op.
"""
from __future__ import annotations

import argparse
from collections import Counter
from datetime import datetime, timezone
import hashlib
import json
from pathlib import Path
import re
import unicodedata


PATCH_NAME = "scenario_japanese_cleanup_20261130.json"
JP = re.compile(r"[\u3041-\u309f\u30a1-\u30fa\u30fd-\u30ff\u3400-\u9fff]")
VARIABLES = re.compile(r"\{[^{}]*\}|__[A-Z]\d+__|%(?:\d+\$)?[sdif]")
TAGS = re.compile(r"</?[A-Za-z][^>]*>")
NUMBERS = re.compile(r"[0-9０-９]+(?:[.,．][0-9０-９]+)*")


def digest(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def load(path: Path):
    return json.loads(path.read_text(encoding="utf-8-sig"))


def encode(document, *, compact=False) -> bytes:
    options = {"separators": (",", ":")} if compact else {"indent": 2}
    return (json.dumps(document, ensure_ascii=False, **options) + "\n").encode("utf-8")


def inside(root: Path, relative: str) -> Path:
    result = (root / relative).resolve()
    if not result.is_relative_to(root):
        raise ValueError(f"CDN path escapes root: {relative}")
    return result


def validate_text(before: str, after: str):
    if not after.strip() or JP.search(after):
        raise ValueError("Reviewed target is empty or contains Japanese residue")
    for label, pattern in (("variables", VARIABLES), ("tags", TAGS), ("numbers", NUMBERS)):
        if pattern.findall(before) != pattern.findall(after):
            raise ValueError(f"Protected {label} changed")
    if re.findall(r"\r\n|\r|\n", before) != re.findall(r"\r\n|\r|\n", after):
        raise ValueError("Line breaks changed")
    if Counter(c for c in before if c in "♥♡♪") != Counter(c for c in after if c in "♥♡♪"):
        raise ValueError("Expression marks changed")
    if any(c == "\ufffd" or unicodedata.category(c) in ("Cf", "Cs") or
           (unicodedata.category(c) == "Cc" and c not in "\r\n\t") for c in after):
        raise ValueError("Invalid Unicode in reviewed target")


def apply_cleanup(root: Path, patch_path: Path, *, check_only=False) -> dict:
    root = root.resolve()
    patch_bytes = patch_path.read_bytes()
    patch = json.loads(patch_bytes)
    if patch.get("schema") != 1 or patch.get("scope") != "scenarios_only":
        raise ValueError("Unexpected overlay contract")
    entries = patch["entries"]
    manifest_path = root / "manifest.json"
    manifest = load(manifest_path)
    index_path = inside(root, manifest["core"]["scenario_index"]["path"])
    index = load(index_path)
    if digest(index_path.read_bytes()) != manifest["core"]["scenario_index"]["sha256"]:
        raise ValueError("Input scenario_index hash mismatch")
    docs = {}
    changed_scripts = set()
    seen = set()
    already_applied = 0
    changed_fragments = 0
    for entry in entries:
        identity = (entry["script"], entry["key"])
        if identity in seen:
            raise ValueError(f"Duplicate overlay target: {identity}")
        seen.add(identity)
        sc, key = identity
        ref = index[sc]
        if sc not in docs:
            path = inside(root, ref["path"])
            data = path.read_bytes()
            if digest(data) != ref["sha256"] or len(data) != ref["bytes"]:
                raise ValueError(f"Input scenario hash/size mismatch: {sc}")
            docs[sc] = json.loads(data)
            if len(docs[sc]["fragments"]) != ref["count"]:
                raise ValueError(f"Input fragment count mismatch: {sc}")
        fragment = docs[sc]["fragments"][key]
        if (fragment["g"], fragment["m"]) != (entry["source_guard_sha256"], entry["source_guard_mode"]):
            raise ValueError(f"Source guard changed; review required: {sc}/{key}")
        before = fragment["t"]
        after = entry["translation_ko"]
        if before == after:
            already_applied += 1
            continue
        if digest(before.encode("utf-8")) != entry["before_translation_sha256"]:
            raise ValueError(f"Translation changed; review required: {sc}/{key}")
        validate_text(before, after)
        fragment["t"] = after
        changed_scripts.add(sc)
        changed_fragments += 1

    if len(entries) != patch["counts"]["reviewed_fragments"]:
        raise ValueError("Overlay row count mismatch")
    # Keep run-specific counters outside manifest so repeated application is stable.
    metadata = {
        "patch_id": patch["patch_id"],
        "patch_sha256": digest(patch_bytes),
        "reviewed_fragments": len(entries),
        "scripts": patch["counts"]["scripts"],
        "base_manifest_sha256": patch["base_manifest_sha256"],
        "hold_policy_sha256": patch["hold_policy_sha256"],
    }
    writes = {}
    for sc in sorted(changed_scripts):
        data = encode(docs[sc], compact=True)
        writes[inside(root, index[sc]["path"])] = data
        index[sc]["sha256"] = digest(data)
        index[sc]["bytes"] = len(data)
    if changed_scripts:
        data = encode(index, compact=True)
        writes[index_path] = data
        manifest["core"]["scenario_index"]["sha256"] = digest(data)
        manifest["core"]["scenario_index"]["bytes"] = len(data)
    if changed_scripts or manifest.get("scenario_cleanup") != metadata:
        manifest["scenario_cleanup"] = metadata
        manifest["generated_at"] = datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        writes[manifest_path] = encode(manifest)
    if not check_only:
        for path, data in writes.items():
            path.write_bytes(data)
    return {
        "ok": True,
        "check_only": check_only,
        "overlay_entries": len(entries),
        "changed_fragments": changed_fragments,
        "already_applied": already_applied,
        "changed_scripts": len(changed_scripts),
        "files_to_write": [p.relative_to(root).as_posix() for p in writes],
        "patch_sha256": digest(patch_bytes),
    }


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, required=True, help="Built CDN root")
    parser.add_argument("--patch", type=Path, default=Path(__file__).resolve().parent / "translation_patches" / PATCH_NAME)
    parser.add_argument("--check", action="store_true", help="Verify all targets are already applied; never write")
    parser.add_argument("--audit", type=Path, help="Optional report outside the CDN root")
    args = parser.parse_args()
    if args.audit and args.audit.resolve().is_relative_to(args.root.resolve()):
        parser.error("Keep the run audit outside the published CDN root")
    result = apply_cleanup(args.root, args.patch, check_only=args.check)
    if args.audit:
        args.audit.parent.mkdir(parents=True, exist_ok=True)
        args.audit.write_bytes(encode(result))
    print(json.dumps({k:v for k,v in result.items() if k != 'files_to_write'}, ensure_ascii=False, indent=2))
    return 2 if args.check and result["files_to_write"] else 0


if __name__ == "__main__":
    raise SystemExit(main())
