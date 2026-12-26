from __future__ import annotations

import concurrent.futures
import hashlib
import importlib.metadata
import json
import os
import re
import shutil
import tempfile
import traceback
import zipfile
from collections import Counter
from datetime import datetime, timezone
from pathlib import Path, PurePosixPath
from typing import Any

import UnityPy
from UnityPy.classes.PPtr import PPtr

EXTRACTOR_VERSION = "lily-extractor-v2"
_LAYOUT_GENERATORS: dict[tuple[str, str], Any] = {}

UI_TEXT_CLASSES = frozenset(
    {
        "Text",
        "TextMeshProUGUI",
        "NaninovelTMProText",
        "RevealableTMProText",
        "RevealableUIText",
        "TMP_Text",
    }
)

MEDIA_VISUAL_TYPES = frozenset({"Texture2D", "Sprite"})
ENGINE_ASSET_TYPES = frozenset({"Material", "Shader", "Font"})

EXCLUDED_STRUCTURED_KEYS = frozenset(
    {
        "m_Name",
        "m_Script",
        "m_Shader",
        "m_FileID",
        "m_PathID",
        "m_AssetGUID",
        "m_ClassName",
        "m_Namespace",
        "m_AssemblyName",
    }
)

JP_CHAR_RE = re.compile(
    r"[\u3040-\u309F\u30A0-\u30FF\u4E00-\u9FFF\u3400-\u4DBF\uFF66-\uFF9F]"
)
ASSET_PATH_RE = re.compile(
    r"^(Assets/|Packages/|Resources/|Shaders/|Hidden/|UI/|Sprites/|Fonts/|Audio/|Prefabs/|Scenes/)"
    r"|(\.(png|jpg|jpeg|tga|psd|bmp|gif|webp|wav|ogg|mp3|acb|awb|mat|shader|prefab|asset|unity|fbx|anim|controller|ttf|otf|bytes|skel|atlas|json|txt|cs|dll)$)",
    re.IGNORECASE,
)

def _utc_now_iso() -> str:
    return datetime.now(timezone.utc).isoformat()


def _sha256_bytes(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def _sha256_str(text: str) -> str:
    return hashlib.sha256(text.encode("utf-8")).hexdigest()


def _sha256_file(path: Path) -> str:
    h = hashlib.sha256()
    with path.open("rb") as f:
        for chunk in iter(lambda: f.read(1024 * 1024), b""):
            h.update(chunk)
    return h.hexdigest()


def extraction_configuration(
    dummy_dll_dir: str | Path | None = None,
    unity_version: str | None = None,
    reference_script_bundles: list[str | Path] | None = None,
    native_il2cpp: dict[str, str] | None = None,
) -> dict[str, Any]:
    """Fingerprint optional layouts, tool versions, and parser implementation.

    A different DLL set or layout adapter gets a different output/cache profile.
    Passing --unity-version asserts the observed version; it never coerces it.
    """
    if dummy_dll_dir and native_il2cpp:
        raise ValueError("Choose a DLL set or native IL2CPP inputs, not both")
    if reference_script_bundles and not (dummy_dll_dir or native_il2cpp):
        raise ValueError("--reference-script-bundle requires --dummy-dll-dir from the builtin build")
    if not dummy_dll_dir and not native_il2cpp and not unity_version:
        return {"profile": EXTRACTOR_VERSION, "mode": "builtin_typetrees"}
    identity: dict[str, Any] = {
        "base_extractor_version": EXTRACTOR_VERSION,
        "extractor_implementation_sha256": _sha256_file(Path(__file__)),
        "expected_unity_version": unity_version,
        "mode": "restored_typetrees" if dummy_dll_dir or native_il2cpp else "builtin_typetrees",
        "unitypy_version": importlib.metadata.version("UnityPy"),
    }
    result: dict[str, Any] = {}
    if native_il2cpp:
        if set(native_il2cpp) != {"code", "metadata"}:
            raise ValueError("Native IL2CPP requires exactly code and metadata paths")
        result["native_il2cpp_paths"] = {kind: str(Path(path).resolve()) for kind, path in native_il2cpp.items()}
        identity["native_il2cpp"] = {kind: {"sha256": _sha256_file(Path(path)), "bytes": Path(path).stat().st_size}
                                     for kind, path in native_il2cpp.items()}
        identity["typetree_generator_version"] = importlib.metadata.version("TypeTreeGeneratorAPI")
        identity["layout_adapter_sha256"] = _sha256_file(Path(__file__).with_name("typetree_support.py"))
    if dummy_dll_dir:
        directory = Path(dummy_dll_dir).resolve()
        files = sorted(directory.glob("*.dll"))
        if not directory.is_dir() or not files:
            raise ValueError("--dummy-dll-dir must contain same-build restored .dll files")
        identity["dummy_assemblies"] = [{"name": path.name, "bytes": path.stat().st_size, "sha256": _sha256_file(path)} for path in files]
        identity["typetree_generator_version"] = importlib.metadata.version("TypeTreeGeneratorAPI")
        identity["layout_adapter_sha256"] = _sha256_file(Path(__file__).with_name("typetree_support.py"))
        result["dummy_dll_directory"] = str(directory)
    if reference_script_bundles:
        # Paths are runtime locations, while immutable donor bytes define the
        # cache identity. A supplied donor never changes an old partial profile.
        by_hash = {}
        for supplied in reference_script_bundles:
            path = Path(supplied).resolve()
            digest = _sha256_file(path)
            by_hash.setdefault(digest, {"path": str(path), "sha256": digest,
                                        "bytes": path.stat().st_size})
        donors = [by_hash[digest] for digest in sorted(by_hash)]
        identity["reference_script_bundles"] = [
            {key: row[key] for key in ("sha256", "bytes")} for row in donors
        ]
        identity["reference_type_adapter_sha256"] = _sha256_file(
            Path(__file__).parent / "public_assets" / "reference_type_support.py"
        )
        result["reference_script_bundle_paths"] = [row["path"] for row in donors]
    fingerprint = hashlib.sha256(json.dumps(identity, sort_keys=True, separators=(",", ":")).encode()).hexdigest()
    return {**result, **identity, "fingerprint": fingerprint, "profile": f"{EXTRACTOR_VERSION}-{fingerprint[:16]}"}


def _configure_type_support(env: Any, config: dict[str, Any]) -> dict[str, Any] | None:
    expected = config.get("expected_unity_version")
    if not expected and config.get("mode") != "restored_typetrees":
        return
    versions = {str(obj.assets_file.unity_version) for obj in env.objects}
    if expected and versions != {expected}:
        raise ValueError(f"Unity version mismatch: expected {expected}, observed {sorted(versions)}")
    if config.get("mode") != "restored_typetrees":
        return
    if len(versions) != 1:
        raise ValueError(f"Restored layouts require one observed Unity version, got {sorted(versions)}")
    version = next(iter(versions))
    key = (str(config["fingerprint"]), version)
    native = config.get("native_il2cpp_paths")
    if native:
        for kind, path in native.items():
            if _sha256_file(Path(path)) != config["native_il2cpp"][kind]["sha256"]:
                raise ValueError(f"Native IL2CPP input changed after fingerprinting: {kind}")
    if key in _LAYOUT_GENERATORS:
        env.typetree_generator = _LAYOUT_GENERATORS[key]
    else:
        from typetree_support import configure_generator
        if native:
            generator = configure_generator(env, native_il2cpp=native)
        else:
            directory = Path(config["dummy_dll_directory"])
            actual_files = sorted(path.name for path in directory.glob("*.dll"))
            if actual_files != [item["name"] for item in config["dummy_assemblies"]]:
                raise ValueError("Restored DLL set changed after configuration was fingerprinted")
            for item in config["dummy_assemblies"]:
                if _sha256_file(directory / item["name"]) != item["sha256"]:
                    raise ValueError(f"Restored DLL changed after fingerprinting: {item['name']}")
            generator = configure_generator(env, directory)
        _LAYOUT_GENERATORS[key] = generator
    paths = config.get("reference_script_bundle_paths", [])
    if paths:
        # Reference schemas belong to each freshly loaded SerializedFile; a
        # cached DLL generator does not attach them to a new environment.
        from public_assets.reference_type_support import install_reference_types, install_script_layouts
        expected = config["reference_script_bundles"]
        if len(paths) != len(expected):
            raise ValueError("Reference bundle profile/path count mismatch")
        report = install_reference_types(
            env, paths,
            expected_sha256={str(Path(path).resolve()): row["sha256"]
                             for path, row in zip(paths, expected)},
        )
        report["script_root_layouts"] = install_script_layouts(env, paths)
        report["fallback_layouts"] = getattr(env.typetree_generator, "fallback_layouts", {})
        return report
    return None


def _has_japanese(text: str) -> bool:
    return bool(JP_CHAR_RE.search(text))


def _atomic_write_json(path: Path, payload: Any) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = path.with_name(f"{path.name}.tmp.{os.getpid()}")
    try:
        with tmp_path.open("w", encoding="utf-8") as f:
            json.dump(payload, f, ensure_ascii=False, indent=2)
            f.write("\n")
        os.replace(tmp_path, path)
    finally:
        if tmp_path.exists():
            try:
                tmp_path.unlink()
            except OSError:
                pass


def _atomic_write_jsonl(path: Path, records: list[dict[str, Any]]) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = path.with_name(f"{path.name}.tmp.{os.getpid()}")
    try:
        with tmp_path.open("w", encoding="utf-8") as f:
            for rec in records:
                f.write(json.dumps(rec, ensure_ascii=False) + "\n")
        os.replace(tmp_path, path)
    finally:
        if tmp_path.exists():
            try:
                tmp_path.unlink()
            except OSError:
                pass


def _atomic_write_bytes(path: Path, data: bytes) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    tmp_path = path.with_name(f"{path.name}.tmp.{os.getpid()}")
    try:
        with tmp_path.open("wb") as f:
            f.write(data)
        os.replace(tmp_path, path)
    finally:
        if tmp_path.exists():
            try:
                tmp_path.unlink()
            except OSError:
                pass


def _validated_cached_extraction(
    out_dir: Path, profile: str, raw_sha256: str,
) -> dict[str, Any] | None:
    """A success marker cannot stand in for missing or truncated outputs."""
    try:
        meta = json.loads((out_dir / "meta.json").read_text(encoding="utf-8"))
        if not isinstance(meta, dict) or meta.get("extractor_version") != profile:
            return None
        if (meta.get("bundle_provenance") or {}).get("raw_sha256") != raw_sha256:
            return None
        counts = meta.get("counts")
        if not isinstance(counts, dict):
            return None
        fields = {"objects.jsonl": "objects", "naninovel.jsonl": "naninovel_records", "strings.jsonl": "string_records", "failures.jsonl": "failures"}
        payload_hashes: dict[Path, str] = {}
        for filename, field in fields.items():
            expected = counts.get(field)
            if not isinstance(expected, int) or expected < 0:
                return None
            count = 0
            with (out_dir / filename).open("r", encoding="utf-8") as source:
                for line in source:
                    if line.strip():
                        record = json.loads(line)
                        if not isinstance(record, dict):
                            return None
                        for path_field, hash_field in (("text_payload_dump", "text_payload_sha256"), ("raw_dump", "payload_sha256")):
                            relative = record.get(path_field)
                            if relative is None:
                                continue
                            expected_hash = record.get(hash_field)
                            if not isinstance(relative, str) or not re.fullmatch(r"[0-9a-f]{64}", str(expected_hash)):
                                return None
                            payload_path = (out_dir / relative).resolve()
                            if not payload_path.is_relative_to(out_dir.resolve()) or not payload_path.is_file():
                                return None
                            if payload_path not in payload_hashes:
                                payload_hashes[payload_path] = _sha256_file(payload_path)
                            if payload_hashes[payload_path] != expected_hash:
                                return None
                        count += 1
            if count != expected:
                return None
        if meta.get("status") == "EXTRACTED" and (counts["objects"] == 0 or counts["failures"] != 0):
            return None
        return meta
    except (OSError, ValueError, TypeError, AttributeError):
        return None


def _safe_raw_bytes(obj: Any) -> bytes:
    try:
        raw = obj.get_raw_data()
        if isinstance(raw, (bytes, bytearray, memoryview)):
            return bytes(raw)
    except Exception:
        pass
    return b""


def _extract_textasset_raw_bytes(obj: Any) -> tuple[bytes, str]:
    name = ""
    try:
        tree = obj.read_typetree()
        if isinstance(tree, dict):
            name = str(tree.get("m_Name") or "")
            m_script = tree.get("m_Script")
            if isinstance(m_script, (bytes, bytearray, memoryview)):
                return bytes(m_script), name
            if isinstance(m_script, str):
                return m_script.encode("utf-8", errors="surrogateescape"), name
    except Exception:
        pass

    try:
        parsed = obj.read()
        name = str(getattr(parsed, "m_Name", "") or getattr(parsed, "name", "") or name)
        script_attr = getattr(parsed, "script", None)
        if isinstance(script_attr, (bytes, bytearray, memoryview)):
            return bytes(script_attr), name
        m_script = getattr(parsed, "m_Script", None)
        if isinstance(m_script, (bytes, bytearray, memoryview)):
            return bytes(m_script), name
        if isinstance(m_script, str):
            return m_script.encode("utf-8", errors="surrogateescape"), name
    except Exception:
        pass

    return _safe_raw_bytes(obj), name


def _detect_spine_textasset(name: str, raw_bytes: bytes) -> tuple[bool, str | None]:
    lower_name = name.lower()
    if lower_name.endswith(".atlas") or lower_name.endswith(".atlas.txt"):
        return True, "filename_suffix:.atlas"
    if lower_name.endswith(".skel") or lower_name.endswith(".skel.bytes"):
        return True, "filename_suffix:.skel"
    stripped = raw_bytes.lstrip()
    if stripped.startswith(b"{"):
        try:
            text = raw_bytes.decode("utf-8")
            parsed = json.loads(text)
            if (
                isinstance(parsed, dict)
                and "skeleton" in parsed
                and ("bones" in parsed or "slots" in parsed)
            ):
                return True, "json_keys:skeleton+(bones|slots)"
        except Exception:
            pass
    return False, None


def _build_ref_map(references: Any) -> dict[Any, dict[str, Any]]:
    ref_map: dict[Any, dict[str, Any]] = {}
    if not isinstance(references, dict):
        return ref_map
    ref_ids = references.get("RefIds")
    if isinstance(ref_ids, list):
        for entry in ref_ids:
            if isinstance(entry, dict) and "rid" in entry:
                ref_map[entry["rid"]] = entry
                ref_map[str(entry["rid"])] = entry
    elif isinstance(ref_ids, dict):
        for k, entry in ref_ids.items():
            if isinstance(entry, dict):
                rid = entry.get("rid", k)
                ref_map[rid] = entry
                ref_map[str(rid)] = entry
                ref_map[k] = entry
                ref_map[str(k)] = entry
    return ref_map


def _lookup_ref(ref_map: dict[Any, dict[str, Any]], rid: Any) -> dict[str, Any] | None:
    if rid is None:
        return None
    entry = ref_map.get(rid)
    if entry is not None:
        return entry
    return ref_map.get(str(rid))


def _ref_class_info(ref_entry: dict[str, Any]) -> tuple[str, str]:
    type_info = ref_entry.get("type")
    if isinstance(type_info, dict):
        cls = str(type_info.get("class") or "")
        ns = str(type_info.get("ns") or "")
        return cls, ns
    return "", ""


def _extract_param_info(param: Any) -> dict[str, Any] | None:
    if not isinstance(param, dict):
        return None
    has_value = bool(param.get("hasValue", False))
    value = param.get("value")
    dyn = param.get("dynamicValue")
    dyn_value_text: str | None = None
    dyn_expressions: list[Any] | None = None
    if isinstance(dyn, dict):
        vt = dyn.get("ValueText")
        if vt is None:
            vt = dyn.get("valueText")
        if vt is not None:
            dyn_value_text = str(vt)
        exprs = dyn.get("Expressions")
        if exprs is None:
            exprs = dyn.get("expressions")
        if isinstance(exprs, list):
            dyn_expressions = exprs
    return {
        "hasValue": has_value,
        "value": value,
        "dynamicValue_ValueText": dyn_value_text,
        "dynamicValue_Expressions": dyn_expressions,
    }


def _compute_player_template_hash(dyn_value_text: str | None) -> str | None:
    if not dyn_value_text or "{G_PlayerName}" not in dyn_value_text:
        return None
    normalized = dyn_value_text.replace("{G_PlayerName}", "{PLAYER_NAME}")
    return _sha256_str(normalized)


def _find_unknown_command_strings(
    data: Any, prefix: str = ""
) -> list[dict[str, Any]]:
    found: list[dict[str, Any]] = []
    if isinstance(data, dict):
        if "hasValue" in data and ("value" in data or "dynamicValue" in data):
            info = _extract_param_info(data)
            if info:
                val = info["value"]
                dvt = info["dynamicValue_ValueText"]
                if (isinstance(val, str) and val != "") or (
                    isinstance(dvt, str) and dvt != ""
                ):
                    found.append({"field": prefix or "root", "param": info})
            return found
        for k, v in data.items():
            if k in ("playbackSpot", "PlaybackSpot", "ConditionalExpression"):
                continue
            sub_prefix = f"{prefix}.{k}" if prefix else str(k)
            found.extend(_find_unknown_command_strings(v, sub_prefix))
    elif isinstance(data, list):
        for idx, item in enumerate(data):
            sub_prefix = f"{prefix}[{idx}]"
            found.extend(_find_unknown_command_strings(item, sub_prefix))
    elif isinstance(data, str) and data != "":
        found.append({"field": prefix or "root", "raw_string": data})
    return found


def _extract_naninovel_script(
    tree: dict[str, Any],
    base_provenance: dict[str, Any],
) -> tuple[list[dict[str, Any]], dict[str, int]]:
    records: list[dict[str, Any]] = []
    line_stats: dict[str, int] = Counter()

    script_m_name = str(tree.get("m_Name") or "")
    ref_map = _build_ref_map(tree.get("references"))
    lines = tree.get("lines")
    if not isinstance(lines, list):
        return records, dict(line_stats)

    def _process_command_ref(
        cmd_rid: Any,
        parent_line_type: str,
        parent_line_index: Any,
        parent_line_hash: Any,
        fallback_inline_index: int,
    ) -> None:
        cmd_ref = _lookup_ref(ref_map, cmd_rid)
        if not cmd_ref:
            return
        cmd_class, cmd_ns = _ref_class_info(cmd_ref)
        cmd_data = cmd_ref.get("data")
        if not isinstance(cmd_data, dict):
            return

        spot = cmd_data.get("playbackSpot")
        if not isinstance(spot, dict):
            spot = cmd_data.get("PlaybackSpot")
        spot_script_name = (
            str(spot.get("scriptName"))
            if isinstance(spot, dict) and spot.get("scriptName") is not None
            else None
        )
        spot_line_index = (
            spot.get("lineIndex") if isinstance(spot, dict) else None
        )
        spot_inline_index = (
            spot.get("inlineIndex")
            if isinstance(spot, dict) and spot.get("inlineIndex") is not None
            else fallback_inline_index
        )

        consistency = {
            "line_index_matches": (
                spot_line_index == parent_line_index
                if spot_line_index is not None and parent_line_index is not None
                else None
            ),
            "script_name_matches": (
                spot_script_name == script_m_name
                if spot_script_name is not None and script_m_name != ""
                else None
            ),
        }

        common = {
            **base_provenance,
            "script_m_name": script_m_name,
            "parent_line_type": parent_line_type,
            "line_index": parent_line_index,
            "line_hash": (
                str(parent_line_hash) if parent_line_hash is not None else None
            ),
            "command_class": cmd_class,
            "command_namespace": cmd_ns,
            "playback_spot": {
                "scriptName": spot_script_name,
                "lineIndex": spot_line_index,
                "inlineIndex": spot_inline_index,
            },
            "consistency": consistency,
        }

        if cmd_class == "PrintText":
            text_param = _extract_param_info(cmd_data.get("Text"))
            author_param = _extract_param_info(cmd_data.get("AuthorId"))
            static_val = (
                text_param["value"]
                if text_param and isinstance(text_param["value"], str)
                else None
            )
            dyn_text = (
                text_param["dynamicValue_ValueText"] if text_param else None
            )
            records.append(
                {
                    **common,
                    "is_known_text_command": True,
                    "text": text_param,
                    "author_id": author_param,
                    "source_guard_sha256_exact": (
                        _sha256_str(static_val)
                        if static_val is not None
                        and (text_param and text_param.get("hasValue"))
                        else None
                    ),
                    "source_guard_sha256_player_template": _compute_player_template_hash(
                        dyn_text
                    ),
                }
            )
        elif cmd_class == "AddChoice":
            summary_param = _extract_param_info(cmd_data.get("ChoiceSummary"))
            goto_param = _extract_param_info(cmd_data.get("GotoPath"))
            set_expr_param = _extract_param_info(cmd_data.get("SetExpression"))
            static_val = (
                summary_param["value"]
                if summary_param and isinstance(summary_param["value"], str)
                else None
            )
            dyn_text = (
                summary_param["dynamicValue_ValueText"]
                if summary_param
                else None
            )
            records.append(
                {
                    **common,
                    "is_known_text_command": True,
                    "choice_summary": summary_param,
                    "goto_path": goto_param,
                    "set_expression": set_expr_param,
                    "source_guard_sha256_exact": (
                        _sha256_str(static_val)
                        if static_val is not None
                        and (summary_param and summary_param.get("hasValue"))
                        else None
                    ),
                    "source_guard_sha256_player_template": _compute_player_template_hash(
                        dyn_text
                    ),
                }
            )
        else:
            extra_strings = _find_unknown_command_strings(cmd_data)
            if extra_strings:
                records.append(
                    {
                        **common,
                        "is_known_text_command": False,
                        "extracted_fields": extra_strings,
                    }
                )

    for line_ref_holder in lines:
        line_rid = (
            line_ref_holder.get("rid")
            if isinstance(line_ref_holder, dict)
            else line_ref_holder
        )
        line_ref = _lookup_ref(ref_map, line_rid)
        if not line_ref:
            line_stats["UnresolvedLineRef"] += 1
            continue
        line_class, _ = _ref_class_info(line_ref)
        line_stats[line_class or "UnknownLine"] += 1
        line_data = line_ref.get("data")
        if not isinstance(line_data, dict):
            continue

        line_index = line_data.get("lineIndex")
        line_hash = line_data.get("lineHash")

        if line_class == "GenericTextScriptLine":
            inlined = line_data.get("inlinedCommands")
            if isinstance(inlined, list):
                for idx, cmd_holder in enumerate(inlined):
                    cmd_rid = (
                        cmd_holder.get("rid")
                        if isinstance(cmd_holder, dict)
                        else cmd_holder
                    )
                    _process_command_ref(
                        cmd_rid=cmd_rid,
                        parent_line_type=line_class,
                        parent_line_index=line_index,
                        parent_line_hash=line_hash,
                        fallback_inline_index=idx,
                    )
        elif line_class == "CommandScriptLine":
            cmd_holder = line_data.get("command")
            cmd_rid = (
                cmd_holder.get("rid")
                if isinstance(cmd_holder, dict)
                else cmd_holder
            )
            _process_command_ref(
                cmd_rid=cmd_rid,
                parent_line_type=line_class,
                parent_line_index=line_index,
                parent_line_hash=line_hash,
                fallback_inline_index=0,
            )

    return records, dict(line_stats)


def _scan_structured_strings(
    node: Any,
    path: str = "",
) -> list[dict[str, Any]]:
    results: list[dict[str, Any]] = []
    if isinstance(node, dict):
        for k, v in node.items():
            key_str = str(k)
            if key_str in EXCLUDED_STRUCTURED_KEYS:
                continue
            sub_path = f"{path}.{key_str}" if path else key_str
            results.extend(_scan_structured_strings(v, sub_path))
    elif isinstance(node, list):
        for idx, item in enumerate(node):
            sub_path = f"{path}[{idx}]"
            results.extend(_scan_structured_strings(item, sub_path))
    elif isinstance(node, str):
        if node == "":
            return results
        if ASSET_PATH_RE.search(node):
            return results
        raw_utf8 = node.encode("utf-8", errors="replace")
        results.append(
            {
                "field_path": path,
                "text": node,
                "truncated": False,
                "original_byte_len": len(raw_utf8),
                "text_sha256": _sha256_bytes(raw_utf8),
                "has_japanese": _has_japanese(node),
            }
        )
    return results


def _object_key(obj: Any) -> tuple[int, str]:
    # A PathID is only unique inside its SerializedFile, never across an APK.
    return id(obj.assets_file), str(obj.path_id)


def _reference_key(obj: Any, ref: dict[str, Any]) -> tuple[int, str] | None:
    try:
        file_id = int(ref.get("m_FileID", 0))
        path_id = int(ref.get("m_PathID", 0))
        if path_id == 0:
            return None
        if file_id == 0:
            return id(obj.assets_file), str(path_id)
        if file_id < 0 or file_id > len(obj.assets_file.externals):
            return None
        if hasattr(PPtr, "deref"):
            target = PPtr(m_FileID=file_id, m_PathID=path_id, assetsfile=obj.assets_file).deref()
        else:
            # Older UnityPy exposes only a reader-based PPtr constructor.
            # Resolve an exact, unique external in the already loaded container.
            external = obj.assets_file.externals[file_id - 1]
            name = PurePosixPath(external.path.replace("\\", "/")).name.casefold()
            matches = [f for k, f in obj.assets_file.parent.files.items() if k.casefold() == name]
            if not name or len(matches) != 1 or matches[0] is obj.assets_file:
                return None
            target = matches[0].objects[path_id]
        return _object_key(target)
    except Exception:
        # Do not accidentally resolve an external reference to a local PathID.
        return None


def _build_asset_maps(
    env: Any,
) -> tuple[dict[tuple[int, str], dict[str, str]], dict[tuple[int, str], str]]:
    monoscript_map: dict[tuple[int, str], dict[str, str]] = {}
    gameobject_map: dict[tuple[int, str], str] = {}

    for obj in env.objects:
        tname = obj.type.name
        pid_str = _object_key(obj)
        if tname == "MonoScript":
            try:
                parsed = obj.read()
                cls = str(getattr(parsed, "m_ClassName", "") or "")
                ns = str(getattr(parsed, "m_Namespace", "") or "")
                asm = str(getattr(parsed, "m_AssemblyName", "") or "")
                full = f"{ns}.{cls}" if ns else cls
                monoscript_map[pid_str] = {
                    "class_name": cls,
                    "namespace": ns,
                    "assembly": asm,
                    "full_name": full,
                }
            except Exception:
                try:
                    tree = obj.read_typetree()
                    if isinstance(tree, dict):
                        cls = str(tree.get("m_ClassName") or "")
                        ns = str(tree.get("m_Namespace") or "")
                        asm = str(tree.get("m_AssemblyName") or "")
                        full = f"{ns}.{cls}" if ns else cls
                        monoscript_map[pid_str] = {
                            "class_name": cls,
                            "namespace": ns,
                            "assembly": asm,
                            "full_name": full,
                        }
                except Exception:
                    pass
        elif tname == "GameObject":
            try:
                parsed = obj.read()
                go_name = str(
                    getattr(parsed, "m_Name", "")
                    or getattr(parsed, "name", "")
                    or ""
                )
                gameobject_map[pid_str] = go_name
            except Exception:
                try:
                    tree = obj.read_typetree()
                    if isinstance(tree, dict):
                        gameobject_map[pid_str] = str(tree.get("m_Name") or "")
                except Exception:
                    pass

    return monoscript_map, gameobject_map


def _resolve_monobehaviour_class(
    obj: Any,
    tree: dict[str, Any] | None,
    monoscript_map: dict[tuple[int, str], dict[str, str]],
) -> tuple[str, str, str]:
    if isinstance(tree, dict):
        m_script = tree.get("m_Script")
        if isinstance(m_script, dict):
            script_key = _reference_key(obj, m_script)
            if script_key is not None:
                info = monoscript_map.get(script_key)
                if info:
                    return (
                        info["class_name"],
                        info["namespace"],
                        info["full_name"],
                    )
    try:
        parsed = obj.parse_monobehaviour_head() if hasattr(obj, "parse_monobehaviour_head") else obj.read()
        m_script_pptr = getattr(parsed, "m_Script", None)
        if m_script_pptr is not None:
            script_key = _reference_key(obj, {
                "m_FileID": getattr(m_script_pptr, "file_id", 0),
                "m_PathID": getattr(m_script_pptr, "path_id", 0),
            })
            if script_key is not None and script_key in monoscript_map:
                info = monoscript_map[script_key]
                return info["class_name"], info["namespace"], info["full_name"]
            if hasattr(m_script_pptr, "read"):
                ms = m_script_pptr.read()
                cls = str(getattr(ms, "m_ClassName", "") or "")
                ns = str(getattr(ms, "m_Namespace", "") or "")
                full = f"{ns}.{cls}" if ns else cls
                return cls, ns, full
    except Exception:
        pass
    return "", "", ""


def _resolve_gameobject_name(
    obj: Any,
    tree: dict[str, Any] | None,
    gameobject_map: dict[tuple[int, str], str],
) -> str:
    if isinstance(tree, dict):
        m_go = tree.get("m_GameObject")
        if isinstance(m_go, dict):
            go_key = _reference_key(obj, m_go)
            if go_key is not None:
                return gameobject_map.get(go_key, "")
    return ""


def _extract_unity_env(
    env: Any,
    out_dir: Path,
    bundle_provenance: dict[str, Any],
) -> dict[str, Any]:
    objects_records: list[dict[str, Any]] = []
    naninovel_records: list[dict[str, Any]] = []
    strings_records: list[dict[str, Any]] = []
    failure_records: list[dict[str, Any]] = []

    type_counts: Counter[str] = Counter()
    classification_counts: Counter[str] = Counter()
    naninovel_line_stats: Counter[str] = Counter()

    monoscript_map, gameobject_map = _build_asset_maps(env)
    unsupported_raw_dir = out_dir / "unsupported_raw"
    file_keys: dict[int, str] = {}
    serialized_files: list[dict[str, str]] = []

    for obj in env.objects:
        path_id_str = str(obj.path_id)
        file_identity = id(obj.assets_file)
        if file_identity not in file_keys:
            file_key = f"file_{len(file_keys):05d}"
            file_keys[file_identity] = file_key
            serialized_files.append({
                "file_key": file_key,
                "name": str(getattr(obj.assets_file, "name", "")),
                "unity_version": str(getattr(obj.assets_file, "unity_version", "")),
            })
        file_key = file_keys[file_identity]
        object_key = f"{file_key}:{path_id_str}"
        obj_type = obj.type.name
        container = obj.container
        type_counts[obj_type] += 1

        raw_bytes = _safe_raw_bytes(obj)
        serialized_len = len(raw_bytes) if raw_bytes else int(getattr(obj, "byte_size", 0) or 0)
        payload_sha256 = _sha256_bytes(raw_bytes) if raw_bytes else None

        class_name = obj_type
        obj_name = ""
        classification = "engine_asset"
        error_msg: str | None = None
        parse_details: dict[str, Any] = {}

        base_prov = {
            "source_channel": bundle_provenance.get("source_channel", "addressables_bundle"),
            "bundle_raw_sha256": bundle_provenance.get("raw_sha256"),
            "bundle_internal_id": bundle_provenance.get("internal_id"),
            "container": container,
            "path_id": path_id_str,
            "serialized_file": str(getattr(obj.assets_file, "name", "")),
            "file_key": file_key,
            "object_key": object_key,
        }

        try:
            if obj_type == "AudioClip":
                classification = "media_audio"
                try:
                    parsed = obj.read()
                    obj_name = str(getattr(parsed, "m_Name", "") or getattr(parsed, "name", "") or "")
                except Exception:
                    pass

            elif obj_type in MEDIA_VISUAL_TYPES:
                classification = "media_visual"
                try:
                    parsed = obj.read()
                    obj_name = str(getattr(parsed, "m_Name", "") or getattr(parsed, "name", "") or "")
                except Exception:
                    pass

            elif obj_type in ENGINE_ASSET_TYPES:
                classification = "engine_asset"
                try:
                    parsed = obj.read()
                    obj_name = str(getattr(parsed, "m_Name", "") or getattr(parsed, "name", "") or "")
                except Exception:
                    pass

            elif obj_type == "TextAsset":
                ta_bytes, obj_name = _extract_textasset_raw_bytes(obj)
                ta_sha256 = _sha256_bytes(ta_bytes)
                payload_path = out_dir / "textasset_payloads" / file_key / f"{path_id_str}.bin"
                _atomic_write_bytes(payload_path, ta_bytes)
                base_prov["text_payload_dump"] = str(payload_path.relative_to(out_dir))
                base_prov["text_payload_sha256"] = ta_sha256
                if ta_bytes.startswith(b"@UTF"):
                    classification = "media_audio_cri_acb"
                elif ta_bytes.startswith(b"AFS2"):
                    classification = "media_audio_cri_awb"
                else:
                    is_spine, spine_evidence = _detect_spine_textasset(obj_name, ta_bytes)
                    if is_spine:
                        classification = "media_spine"
                        strings_records.append(
                            {
                                **base_prov,
                                "classification": "media_spine",
                                "object_type": obj_type,
                                "name": obj_name,
                                "is_translatable": False,
                                "evidence": spine_evidence,
                                "byte_len": len(ta_bytes),
                                "payload_sha256": ta_sha256,
                            }
                        )
                    else:
                        try:
                            decoded_text = ta_bytes.decode("utf-8")
                            classification = "textasset_candidate"
                            strings_records.append(
                                {
                                    **base_prov,
                                    "classification": "textasset_candidate",
                                    "object_type": obj_type,
                                    "name": obj_name,
                                    "text": decoded_text,
                                    "truncated": False,
                                    "original_byte_len": len(ta_bytes),
                                    "text_sha256": ta_sha256,
                                    "has_japanese": _has_japanese(decoded_text),
                                    "is_empty": decoded_text == "",
                                }
                            )
                        except UnicodeDecodeError as dec_err:
                            classification = "binary_textasset"
                            raw_save_path = unsupported_raw_dir / file_key / f"{path_id_str}.bin"
                            _atomic_write_bytes(raw_save_path, ta_bytes)
                            failure_records.append(
                                {
                                    **base_prov,
                                    "object_type": obj_type,
                                    "class_name": class_name,
                                    "name": obj_name,
                                    "reason": "binary_textasset_utf8_decode_failed",
                                    "error": str(dec_err),
                                    "raw_dump": str(raw_save_path.relative_to(out_dir)),
                                    "byte_len": len(ta_bytes),
                                    "payload_sha256": ta_sha256,
                                }
                            )

            elif obj_type == "MonoBehaviour":
                tree: dict[str, Any] | None = None
                tree_err: Exception | None = None
                try:
                    if (bundle_provenance.get("extraction_configuration") or {}).get("mode") == "restored_typetrees":
                        from typetree_support import read_validated_monobehaviour
                        t = read_validated_monobehaviour(obj)
                    else:
                        t = obj.read_typetree()
                    if isinstance(t, dict):
                        tree = t
                except Exception as exc:
                    tree_err = exc

                cls, ns, full_cls = _resolve_monobehaviour_class(
                    obj, tree, monoscript_map
                )
                class_name = full_cls or cls or "MonoBehaviour"
                if isinstance(tree, dict):
                    obj_name = str(tree.get("m_Name") or "")
                elif hasattr(obj, "parse_monobehaviour_head"):
                    try:
                        obj_name = str(obj.parse_monobehaviour_head().m_Name or "")
                    except Exception:
                        pass

                if tree is None:
                    classification = "unsupported_monobehaviour"
                    error_msg = f"read_typetree_failed: {tree_err}"
                    raw_save_path = unsupported_raw_dir / file_key / f"{path_id_str}.bin"
                    if raw_bytes:
                        _atomic_write_bytes(raw_save_path, raw_bytes)
                    failure_records.append(
                        {
                            **base_prov,
                            "object_type": obj_type,
                            "class_name": class_name,
                            "name": obj_name,
                            "reason": "monobehaviour_typetree_unavailable",
                            "error": error_msg,
                            "raw_dump": (
                                str(raw_save_path.relative_to(out_dir))
                                if raw_bytes
                                else None
                            ),
                            "byte_len": serialized_len,
                            "payload_sha256": payload_sha256,
                        }
                    )
                elif full_cls == "Naninovel.Script" or (
                    cls == "Script" and "Naninovel" in ns
                ):
                    classification = "naninovel_script"
                    nani_recs, lstats = _extract_naninovel_script(tree, base_prov)
                    naninovel_records.extend(nani_recs)
                    naninovel_line_stats.update(lstats)
                    parse_details["naninovel_structure"] = {
                        "script_line_count": len(tree.get("lines", [])),
                        "managed_reference_count": len(tree.get("references", {}).get("RefIds", [])),
                        "unresolved_line_references": lstats.get("UnresolvedLineRef", 0),
                    }
                    if (bundle_provenance.get("extraction_configuration") or {}).get("mode") == "restored_typetrees":
                        parse_details["parse_validation"] = {
                            "full_size_read": True, "base_pointer_identity_valid": True,
                        }
                elif cls in UI_TEXT_CLASSES or full_cls.split(".")[-1] in UI_TEXT_CLASSES:
                    classification = "ui_candidate"
                    go_name = _resolve_gameobject_name(obj, tree, gameobject_map)
                    ui_text = tree.get("m_Text")
                    if ui_text is None:
                        ui_text = tree.get("m_text")
                    text_str = str(ui_text) if ui_text is not None else ""
                    strings_records.append(
                        {
                            **base_prov,
                            "classification": "ui_candidate",
                            "object_type": obj_type,
                            "class_name": class_name,
                            "name": obj_name,
                            "game_object_name": go_name,
                            "text": text_str,
                            "text_sha256": _sha256_str(text_str),
                            "has_japanese": _has_japanese(text_str),
                            "is_empty": text_str == "",
                        }
                    )
                else:
                    go_name = _resolve_gameobject_name(obj, tree, gameobject_map)
                    scanned = _scan_structured_strings(tree)
                    if scanned:
                        classification = "structured_data_candidate"
                        for item in scanned:
                            strings_records.append(
                                {
                                    **base_prov,
                                    "classification": "structured_data_candidate",
                                    "object_type": obj_type,
                                    "class_name": class_name,
                                    "name": obj_name,
                                    "game_object_name": go_name,
                                    **item,
                                }
                            )
                    else:
                        classification = "monobehaviour_no_text"

            else:
                classification = "engine_asset"
                try:
                    parsed = obj.read()
                    obj_name = str(
                        getattr(parsed, "m_Name", "")
                        or getattr(parsed, "name", "")
                        or ""
                    )
                except Exception:
                    pass

        except Exception as exc:
            classification = "extraction_error"
            error_msg = f"{type(exc).__name__}: {exc}"
            raw_save_path = unsupported_raw_dir / file_key / f"{path_id_str}.bin"
            if raw_bytes:
                _atomic_write_bytes(raw_save_path, raw_bytes)
            failure_records.append(
                {
                    **base_prov,
                    "object_type": obj_type,
                    "class_name": class_name,
                    "name": obj_name,
                    "reason": "object_extraction_exception",
                    "error": error_msg,
                    "traceback": traceback.format_exc(),
                    "raw_dump": (
                        str(raw_save_path.relative_to(out_dir))
                        if raw_bytes
                        else None
                    ),
                    "byte_len": serialized_len,
                    "payload_sha256": payload_sha256,
                }
            )

        classification_counts[classification] += 1
        objects_records.append(
            {
                **base_prov,
                "path_id": path_id_str,
                "type": obj_type,
                "class_name": class_name,
                "container": container,
                "name": obj_name,
                "classification": classification,
                "serialized_bytes_len": serialized_len,
                "payload_sha256": payload_sha256,
                "error": error_msg,
                **parse_details,
            }
        )

    total_objects = len(objects_records)
    total_failures = len(failure_records)
    if total_objects == 0:
        status = "FAILED"
        failure_records.append({"reason": "no_unity_objects_decoded"})
        total_failures = len(failure_records)
    elif total_failures == 0:
        status = "EXTRACTED"
    elif total_failures < total_objects:
        status = "PARTIAL"
    else:
        status = "UNSUPPORTED"

    meta = {
        "extractor_version": bundle_provenance.get("extraction_profile", EXTRACTOR_VERSION),
        "base_extractor_version": EXTRACTOR_VERSION,
        "extracted_at_utc": _utc_now_iso(),
        "status": status,
        "bundle_provenance": bundle_provenance,
        "scope": "serialized_unity_objects_in_supplied_input",
        "full_game_coverage_proven": False,
        "serialized_files": serialized_files,
        "object_type_counts": dict(type_counts),
        "classification_counts": dict(classification_counts),
        "naninovel_line_stats": dict(naninovel_line_stats),
        "counts": {
            "objects": total_objects,
            "naninovel_records": len(naninovel_records),
            "string_records": len(strings_records),
            "failures": total_failures,
        },
    }

    _atomic_write_jsonl(out_dir / "objects.jsonl", objects_records)
    _atomic_write_jsonl(out_dir / "naninovel.jsonl", naninovel_records)
    _atomic_write_jsonl(out_dir / "strings.jsonl", strings_records)
    _atomic_write_jsonl(out_dir / "failures.jsonl", failure_records)
    _atomic_write_json(out_dir / "meta.json", meta)
    return meta


def extract_bundle(
    bundle_path: str | Path,
    bundle_meta: dict[str, Any],
    work_dir: str | Path,
    force: bool = False,
    dummy_dll_dir: str | Path | None = None,
    unity_version: str | None = None,
    extraction_config: dict[str, Any] | None = None,
    reference_script_bundles: list[str | Path] | None = None,
) -> dict[str, Any]:
    bpath = Path(bundle_path)
    wdir = Path(work_dir)
    config = extraction_config or extraction_configuration(dummy_dll_dir, unity_version, reference_script_bundles)
    profile = config["profile"]
    raw_sha256 = str(bundle_meta.get("raw_sha256") or "")
    if not raw_sha256:
        raw_sha256 = _sha256_file(bpath)

    out_dir = wdir / "extracted" / raw_sha256[:2] / raw_sha256 / profile
    meta_path = out_dir / "meta.json"

    if not force and meta_path.exists():
        existing = _validated_cached_extraction(out_dir, profile, raw_sha256)
        if existing and existing.get("status") in ("EXTRACTED", "PARTIAL"):
            return existing

    out_dir.mkdir(parents=True, exist_ok=True)
    provenance = {
        **bundle_meta,
        "raw_sha256": raw_sha256,
        "bundle_path": str(bpath),
        "source_channel": bundle_meta.get("source_channel", "addressables_bundle"),
        "extraction_profile": profile,
        "extraction_configuration": config,
        "extraction_output_directory": str(out_dir),
    }

    try:
        env = UnityPy.load(str(bpath))
        reference_support = _configure_type_support(env, config)
        if reference_support:
            provenance["reference_type_support"] = reference_support
        return _extract_unity_env(env, out_dir, provenance)
    except Exception as exc:
        meta = {
            "extractor_version": profile,
            "extracted_at_utc": _utc_now_iso(),
            "status": "FAILED",
            "bundle_provenance": provenance,
            "object_type_counts": {},
            "classification_counts": {},
            "naninovel_line_stats": {},
            "counts": {
                "objects": 0,
                "naninovel_records": 0,
                "string_records": 0,
                "failures": 1,
            },
            "error": f"{type(exc).__name__}: {exc}",
        }
        _atomic_write_jsonl(out_dir / "objects.jsonl", [])
        _atomic_write_jsonl(out_dir / "naninovel.jsonl", [])
        _atomic_write_jsonl(out_dir / "strings.jsonl", [])
        _atomic_write_jsonl(
            out_dir / "failures.jsonl",
            [
                {
                    "source_channel": provenance["source_channel"],
                    "bundle_raw_sha256": raw_sha256,
                    "bundle_internal_id": provenance.get("internal_id"),
                    "reason": "unitypy_load_failed",
                    "error": f"{type(exc).__name__}: {exc}",
                    "traceback": traceback.format_exc(),
                }
            ],
        )
        _atomic_write_json(meta_path, meta)
        return meta


def extract_apk_builtin(
    apk_path: str | Path, work_dir: str | Path,
    dummy_dll_dir: str | Path | None = None, unity_version: str | None = None,
    reference_script_bundles: list[str | Path] | None = None,
) -> dict[str, Any]:
    apk = Path(apk_path)
    wdir = Path(work_dir)
    apk_sha256 = _sha256_file(apk)
    config = extraction_configuration(dummy_dll_dir, unity_version, reference_script_bundles)
    profile = config["profile"]

    out_dir = wdir / "extracted" / "apk_builtin" / apk_sha256 / profile
    out_dir.mkdir(parents=True, exist_ok=True)
    raw_apk_path = wdir / "raw" / "apk" / f"{apk_sha256}.apk"
    raw_apk_path.parent.mkdir(parents=True, exist_ok=True)
    if not raw_apk_path.exists() or _sha256_file(raw_apk_path) != apk_sha256:
        tmp_apk = raw_apk_path.with_suffix(f".tmp.{os.getpid()}")
        try:
            shutil.copyfile(apk, tmp_apk)
            if _sha256_file(tmp_apk) != apk_sha256:
                raise ValueError("APK changed while preserving its source bytes")
            os.replace(tmp_apk, raw_apk_path)
        finally:
            tmp_apk.unlink(missing_ok=True)

    extracted_files: list[str] = []
    archive_records: list[dict[str, Any]] = []
    with tempfile.TemporaryDirectory(prefix="lily_apk_builtin_", ignore_cleanup_errors=True) as tmp:
        tmp_path = Path(tmp)
        with zipfile.ZipFile(apk, "r") as zf:
            for member in zf.infolist():
                if member.is_dir():
                    continue
                name = member.filename
                member_path = PurePosixPath(name)
                if member_path.is_absolute() or ".." in member_path.parts or "\\" in name:
                    raise ValueError(f"Unsafe APK member path: {name!r}")
                is_asset = name.startswith("assets/")
                payload_sha = hashlib.sha256()
                if is_asset:
                    target = tmp_path / name
                    target.parent.mkdir(parents=True, exist_ok=True)
                    with zf.open(member, "r") as src, target.open("wb") as dst:
                        for chunk in iter(lambda: src.read(1024 * 1024), b""):
                            payload_sha.update(chunk)
                            dst.write(chunk)
                    extracted_files.append(name)
                else:
                    with zf.open(member, "r") as src:
                        for chunk in iter(lambda: src.read(1024 * 1024), b""):
                            payload_sha.update(chunk)
                archive_records.append({
                    "path": name,
                    "uncompressed_bytes": member.file_size,
                    "compressed_bytes": member.compress_size,
                    "crc32": f"{member.CRC:08x}",
                    "sha256": payload_sha.hexdigest(),
                    "submitted_to_unity_parser": is_asset,
                    "preserved_in": str(raw_apk_path),
                })
        _atomic_write_jsonl(out_dir / "apk_files.jsonl", archive_records)

        provenance = {
            "source_channel": "android_apk_builtin",
            "raw_sha256": apk_sha256,
            "apk_path": str(apk),
            "raw_apk_path": str(raw_apk_path),
            "internal_id": apk.name,
            "builtin_file_count": len(extracted_files),
            "archive_file_count": len(archive_records),
            "all_archive_members_preserved": True,
            "asset_scan_scope": "all assets/ members; original complete APK retained",
            "non_unity_files_semantically_decoded": False,
            "extraction_profile": profile,
            "extraction_configuration": config,
        }

        try:
            env = UnityPy.load(str(tmp_path))
            reference_support = _configure_type_support(env, config)
            if reference_support:
                provenance["reference_type_support"] = reference_support
            return _extract_unity_env(env, out_dir, provenance)
        except Exception as exc:
            meta = {
                "extractor_version": profile,
                "extracted_at_utc": _utc_now_iso(),
                "status": "FAILED",
                "bundle_provenance": provenance,
                "object_type_counts": {},
                "classification_counts": {},
                "naninovel_line_stats": {},
                "counts": {
                    "objects": 0,
                    "naninovel_records": 0,
                    "string_records": 0,
                    "failures": 1,
                },
                "error": f"{type(exc).__name__}: {exc}",
            }
            _atomic_write_json(out_dir / "meta.json", meta)
            return meta


def extract_builtin_file(
    input_path: str | Path, work_dir: str | Path,
    dummy_dll_dir: str | Path | None = None, unity_version: str | None = None,
    force: bool = False, platform: str = "WebGL",
    reference_script_bundles: list[str | Path] | None = None,
    native_il2cpp: dict[str, str] | None = None,
) -> dict[str, Any]:
    """Preserve and extract a Unity builtin file, e.g. WebGL data.unity3d."""
    source = Path(input_path)
    raw_sha = _sha256_file(source)
    destination = Path(work_dir) / "raw" / "builtin" / f"{raw_sha}.unity3d"
    destination.parent.mkdir(parents=True, exist_ok=True)
    if not destination.exists() or _sha256_file(destination) != raw_sha:
        tmp = destination.with_suffix(f".tmp.{os.getpid()}")
        try:
            shutil.copyfile(source, tmp)
            if _sha256_file(tmp) != raw_sha:
                raise ValueError("Builtin input changed while preserving source bytes")
            os.replace(tmp, destination)
        finally:
            tmp.unlink(missing_ok=True)
    return extract_bundle(
        destination,
        {"raw_sha256": raw_sha, "internal_id": source.name, "source_channel": "webgl_builtin" if platform == "WebGL" else "builtin_unity_file", "platform": platform, "original_input": str(source.resolve())},
        work_dir, force=force, dummy_dll_dir=dummy_dll_dir, unity_version=unity_version,
        reference_script_bundles=reference_script_bundles,
        extraction_config=extraction_configuration(dummy_dll_dir, unity_version, reference_script_bundles, native_il2cpp),
    )


def _extract_single_item_worker(
    args: tuple[str, dict[str, Any], str, bool, dict[str, Any]],
) -> tuple[str, dict[str, Any]]:
    bundle_path, bundle_meta, work_dir, force, config = args
    raw_sha256 = str(bundle_meta.get("raw_sha256") or "")
    meta = extract_bundle(bundle_path, bundle_meta, work_dir, force=force, extraction_config=config)
    return raw_sha256, meta


def extract_all(
    work_dir: str | Path,
    platform: str,
    state_items: list[dict[str, Any]],
    workers: int = 2,
    force: bool = False,
    retry_failures: bool = False,
    cancel_file: str | Path | None = None,
    dummy_dll_dir: str | Path | None = None,
    unity_version: str | None = None,
    reference_script_bundles: list[str | Path] | None = None,
) -> dict[str, Any]:
    wdir = Path(work_dir)
    cfile = Path(cancel_file) if cancel_file else None
    config = extraction_configuration(dummy_dll_dir, unity_version, reference_script_bundles)
    profile = config["profile"]

    tasks: list[tuple[str, dict[str, Any], str, bool, dict[str, Any]]] = []
    skipped = 0
    cached_counts: Counter[str] = Counter()
    missing_inputs: list[dict[str, Any]] = []

    for item in state_items:
        raw_sha256 = str(item.get("raw_sha256") or "")
        if not raw_sha256:
            skipped += 1
            missing_inputs.append({"internal_id": item.get("internal_id"), "reason": "missing_raw_sha256"})
            continue

        raw_path_val = item.get("raw_path")
        if raw_path_val:
            bundle_path = Path(raw_path_val)
        else:
            bundle_path = wdir / "raw" / "bundles" / raw_sha256[:2] / f"{raw_sha256}.bundle"

        if not bundle_path.exists():
            skipped += 1
            missing_inputs.append({"internal_id": item.get("internal_id"), "reason": "missing_raw_file", "path": str(bundle_path)})
            continue

        out_meta = (
            wdir / "extracted" / raw_sha256[:2] / raw_sha256 / profile / "meta.json"
        )
        should_force = force
        if not force and out_meta.exists():
            try:
                existing = _validated_cached_extraction(out_meta.parent, profile, raw_sha256)
                if existing is None:
                    raise ValueError("Cached extraction output is missing or invalid")
                st = existing.get("status")
                if st == "EXTRACTED" or (st == "PARTIAL" and not retry_failures):
                    skipped += 1
                    cached_counts[str(st)] += 1
                    continue
                if st in ("FAILED", "UNSUPPORTED") and not retry_failures:
                    skipped += 1
                    cached_counts[str(st)] += 1
                    continue
                if retry_failures:
                    should_force = True
            except Exception:
                should_force = True

        bundle_meta = {
            **item,
            "platform": platform,
            "raw_sha256": raw_sha256,
        }
        tasks.append((str(bundle_path), bundle_meta, str(wdir), should_force, config))

    status_counts: Counter[str] = Counter()
    cancelled = False
    processed = 0

    if workers <= 1:
        for task in tasks:
            if cfile and cfile.exists():
                cancelled = True
                break
            _, meta = _extract_single_item_worker(task)
            status_counts[str(meta.get("status", "UNKNOWN"))] += 1
            processed += 1
    else:
        with concurrent.futures.ProcessPoolExecutor(max_workers=workers) as executor:
            futures: list[concurrent.futures.Future[tuple[str, dict[str, Any]]]] = []
            for task in tasks:
                if cfile and cfile.exists():
                    cancelled = True
                    break
                futures.append(executor.submit(_extract_single_item_worker, task))

            for fut in concurrent.futures.as_completed(futures):
                if cfile and cfile.exists():
                    cancelled = True
                try:
                    _, meta = fut.result()
                    status_counts[str(meta.get("status", "UNKNOWN"))] += 1
                except Exception:
                    status_counts["FAILED"] += 1
                processed += 1

    effective_counts = status_counts + cached_counts
    complete = (
        bool(state_items)
        and not cancelled
        and not missing_inputs
        and processed == len(tasks)
        and effective_counts.get("EXTRACTED", 0) == len(state_items)
    )
    return {
        "extractor_version": profile,
        "extraction_configuration": config,
        "platform": platform,
        "total_items": len(state_items),
        "queued": len(tasks),
        "processed": processed,
        "skipped": skipped,
        "cancelled": cancelled,
        "status_counts": dict(status_counts),
        "cached_status_counts": dict(cached_counts),
        "effective_status_counts": dict(effective_counts),
        "missing_inputs": missing_inputs,
        "complete": complete,
        "status": "CANCELLED" if cancelled else ("COMPLETED" if complete else "INCOMPLETE"),
    }
