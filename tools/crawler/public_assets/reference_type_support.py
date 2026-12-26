"""Attach named SerializeReference layouts from explicit, preserved Unity bundles.

This is an optional supplement for a player file whose reference-type metadata
was stripped. It never downloads anything or treats a zero type hash as an
identity. A caller must still enforce a full-size read and base pointer checks,
and include donor byte hashes in its extraction/cache profile.
"""
from __future__ import annotations

import hashlib
import json
from pathlib import Path
from typing import Any, Iterable


def _layout(node: Any) -> dict:
    return {
        "name": node.m_Name,
        "type": node.m_Type,
        "level": node.m_Level,
        "size": node.m_ByteSize,
        "flags": node.m_MetaFlag,
        "version": node.m_Version,
        "children": [_layout(child) for child in node.m_Children],
    }


def install_reference_types(
    environment: Any,
    bundle_paths: Iterable[str | Path],
    *,
    expected_sha256: dict[str, str] | None = None,
) -> dict:
    """Supply missing named schemas, rejecting conflicting donor definitions.

    Unity's managed-reference records contain (assembly, namespace, class).
    UnityPy resolves those exact names against SerializedFile.ref_types; an
    ordinal position in that list is not used. Existing native schemas win.
    The result is a serializable provenance manifest, not a completeness claim.
    """
    import UnityPy

    donors: dict[tuple[str, str, str], Any] = {}
    fingerprints: dict[tuple[str, str, str], str] = {}
    sources: dict[tuple[str, str, str], list[dict]] = {}
    manifests = []
    for supplied in dict.fromkeys(str(Path(path).resolve()) for path in bundle_paths):
        path = Path(supplied)
        raw = path.read_bytes()
        sha256 = hashlib.sha256(raw).hexdigest()
        if expected_sha256 is not None and expected_sha256.get(supplied) != sha256:
            raise ValueError(f"Reference bundle changed after fingerprinting: {path.name}")
        donor_environment = UnityPy.load(raw)
        row = {"path": str(path), "bytes": len(raw), "sha256": sha256,
               "unity_versions": [], "reference_types": 0}
        for asset in donor_environment.assets:
            version = str(asset.unity_version)
            if version not in row["unity_versions"]:
                row["unity_versions"].append(version)
            for schema in asset.ref_types or []:
                key = (schema.m_AssemblyName, schema.m_NameSpace, schema.m_ClassName)
                if schema.node is None or not key[0] or key[1] is None or not key[2]:
                    continue
                layout_hash = hashlib.sha256(
                    json.dumps(_layout(schema.node), sort_keys=True).encode("utf-8")
                ).hexdigest()
                if key in fingerprints and fingerprints[key] != layout_hash:
                    raise ValueError(f"Conflicting reference schemas for {key}")
                donors.setdefault(key, schema)
                fingerprints[key] = layout_hash
                sources.setdefault(key, []).append({"bundle_sha256": sha256,
                                                    "serialized_file": asset.name})
                row["reference_types"] += 1
        if row["reference_types"] == 0:
            raise ValueError(f"No named reference schemas in {path}")
        manifests.append(row)
    if not donors:
        raise ValueError("At least one explicit reference bundle is required")

    attached = []
    for asset in environment.assets:
        existing = list(asset.ref_types or [])
        # Stripped records have None for their three names and no node. The
        # accelerated reader attempts to compare those None values to strings;
        # they cannot resolve any named reference and must not enter that lookup.
        usable = [schema for schema in existing
                  if schema.node is not None and schema.m_AssemblyName
                  and schema.m_NameSpace is not None and schema.m_ClassName]
        native_keys = {(schema.m_AssemblyName, schema.m_NameSpace, schema.m_ClassName)
                       for schema in usable}
        added = [schema for key, schema in donors.items() if key not in native_keys]
        if added:
            asset.ref_types = usable + added
        attached.append({"file": asset.name, "native_reference_types": len(existing),
                         "unusable_stripped_records": len(existing) - len(usable),
                         "added_reference_types": len(added)})
    return {
        "resolution": "Exact assembly/namespace/class; native schemas take precedence",
        "cross_build_compatibility_proven_by_attachment_alone": False,
        "validation_required": "Full-size parse, base pointer identity and plausible fields",
        "donor_files": manifests,
        "schemas": [{"assembly": key[0], "namespace": key[1], "class": key[2],
                     "layout_sha256": fingerprints[key], "sources": sources[key]}
                    for key in sorted(donors)],
        "attached_files": attached,
    }


def install_script_layouts(environment: Any, bundle_paths: Iterable[str | Path]) -> list[dict]:
    """Provide the exact named Naninovel.Script root layout, with conflict checks.

    Managed-reference schemas alone cannot fix a generator's missing root fields.
    Targets still require full-byte reads and native pointer validation.
    """
    import UnityPy
    layouts = {}
    evidence = {}
    for supplied in bundle_paths:
        path = Path(supplied)
        raw = path.read_bytes()
        donor = UnityPy.load(raw)
        for obj in donor.objects:
            if obj.type.name != "MonoBehaviour" or obj.serialized_type.node is None:
                continue
            script = obj.parse_monobehaviour_head().m_Script.read()
            if (script.m_Namespace, script.m_ClassName) != ("Naninovel", "Script"):
                continue
            key = (script.m_AssemblyName.removesuffix(".dll"), "Naninovel.Script")
            digest = hashlib.sha256(json.dumps(_layout(obj.serialized_type.node), sort_keys=True).encode()).hexdigest()
            if key in evidence and evidence[key]["layout_sha256"] != digest:
                raise ValueError(f"Conflicting script root layouts for {key}")
            layouts[key] = obj.serialized_type.node
            evidence[key] = {"assembly": key[0], "class": key[1], "layout_sha256": digest,
                             "donor_sha256": hashlib.sha256(raw).hexdigest(), "serialized_file": obj.assets_file.name}
    environment.typetree_generator.script_layouts = layouts
    return list(evidence.values())
