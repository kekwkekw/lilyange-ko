"""Optional UnityPy layout restoration using signatures from the SAME build.

Dependencies: UnityPy==1.25.4, TypeTreeGeneratorAPI==0.0.10.
Only field layouts are used: dummy assemblies' game methods are never executed.
Tested with LilyAnge WebGL Unity 2021.3.43f1 / IL2CPP metadata31.
The caller must preserve a raw fallback on any full-size or identity failure.
"""
from __future__ import annotations
import json
from pathlib import Path
from typing import Any


def configure_generator(environment: Any, dummy_dll_directory: str | Path | None = None,
                        native_il2cpp: dict[str, str] | None = None, *, backend: str = "AssetsTools") -> Any:
    from UnityPy.helpers.TypeTreeGenerator import TypeTreeGenerator
    from UnityPy.helpers.TypeTreeNode import TypeTreeNode

    objects = iter(environment.objects)
    first = next(objects, None)
    if first is None:
        raise ValueError("Cannot configure field layouts for an empty Unity environment")
    unity_version = first.assets_file.unity_version
    if bool(dummy_dll_directory) == bool(native_il2cpp):
        raise ValueError("Supply exactly one same-build DLL set or IL2CPP code/metadata pair")
    dll_directory = Path(dummy_dll_directory) if dummy_dll_directory else None
    if dll_directory and (not dll_directory.is_dir() or not any(dll_directory.glob("*.dll"))):
        raise ValueError("Expected same-build restored managed assemblies in a directory")

    class RestoredLayouts(TypeTreeGenerator):
        def get_nodes_up(self, assembly: str, fullname: str) -> Any:
            loaded = set(self.get_loaded_dll_names())
            matches = [name for name in loaded if name.removesuffix(".dll") == assembly.removesuffix(".dll")]
            if len(matches) != 1:
                raise ValueError(f"No unique assembly for {assembly}")
            assembly = matches[0]
            donated = getattr(self, "script_layouts", {}).get((assembly.removesuffix(".dll"), fullname))
            if donated is not None:
                return donated
            key = (assembly, fullname)
            if key in self.cache:
                return self.cache[key]
            try:
                nodes = json.loads(self.get_nodes_as_json(assembly, fullname))
            except AssertionError:
                if not getattr(self, "fallback_enabled", False):
                    raise
                # AssetsTools cannot generate some closed generic base classes
                # from native metadata. AssetStudio supports those signatures.
                # This supplies a layout only; strict target-byte validation is
                # still mandatory, and a missing class remains a failure.
                if not hasattr(self, "fallback_generator"):
                    fallback = RestoredLayouts(unity_version, generator="AssetStudio")
                    fallback.fallback_enabled = False
                    if native_il2cpp:
                        fallback.load_il2cpp(Path(native_il2cpp["code"]).read_bytes(),
                                             Path(native_il2cpp["metadata"]).read_bytes())
                    else:
                        fallback.load_local_dll_folder(str(dll_directory))
                    self.fallback_generator = fallback
                node = self.fallback_generator.get_nodes_up(assembly, fullname)
                self.cache[key] = node
                self.fallback_layouts[f"{assembly}::{fullname}"] = "AssetStudio"
                return node
            if not nodes:
                raise ValueError(f"No restored layout for {fullname}")
            # Generator0.0.10 omits the alignment after the native MonoBehaviour
            # enabled byte. A Player file stores three padding bytes before the
            # script PPtr. Fix the JSON BEFORE construction: native TypeTreeNode
            # caches its reader layout, so later field mutation is ineffective.
            top = [n for n in nodes if n["m_Level"] == 1]
            expected = ["m_GameObject", "m_Enabled", "m_Script", "m_Name"]
            if [n["m_Name"] for n in top[:4]] != expected:
                raise ValueError(f"Unknown base layout for {fullname}; refusing an implicit guess")
            if top[1]["m_Type"] not in ("UInt8", "bool"):
                raise ValueError(f"Unknown enabled-byte layout for {fullname}")
            top[1]["m_MetaFlag"] = int(top[1].get("m_MetaFlag", 0)) | 0x4000
            # The generator emits List<string> with parent type "string" and
            # an Array whose element type is also string. UnityPy interprets
            # that parent as a scalar string before checking for Array children.
            # Preserve scalar strings (Array/data char); mark primitive arrays
            # as vectors only when the explicit child structure proves an array.
            primitive_types = {"string", "bool", "char", "int", "unsigned int", "float", "double",
                               "SInt8", "UInt8", "SInt16", "UInt16", "SInt32", "UInt32", "SInt64", "UInt64"}
            for i, n in enumerate(nodes[:-3]):
                child, size, data = nodes[i+1:i+4]
                if (n["m_Type"] in primitive_types and child["m_Type"] == "Array"
                    and child["m_Level"] == n["m_Level"] + 1
                    and size["m_Name"] == "size" and size["m_Level"] == n["m_Level"] + 2
                    and data["m_Name"] == "data" and data["m_Level"] == n["m_Level"] + 2
                    and data["m_Type"] == n["m_Type"]):
                    n["m_Type"] = "vector"
            node = TypeTreeNode.from_list(nodes)
            self.cache[key] = node
            return node

    generator = RestoredLayouts(unity_version, generator=backend)
    generator.fallback_enabled = backend == "AssetsTools"
    generator.fallback_layouts = {}
    if native_il2cpp:
        generator.load_il2cpp(Path(native_il2cpp["code"]).read_bytes(),
                             Path(native_il2cpp["metadata"]).read_bytes())
    else:
        generator.load_local_dll_folder(str(dll_directory))
    environment.typetree_generator = generator
    return generator


def read_validated_monobehaviour(obj: Any) -> dict:
    """Read all bytes and verify base identities against UnityPy's builtin layout.

    The extra checks catch plausible-looking strings recovered from a shifted
    layout. Errors must remain errors, not be relabeled as an empty object.
    """
    head = obj.parse_monobehaviour_head()
    if head.m_Script.m_PathID == 0:
        # Null-script objects can contain only the native MonoBehaviour header.
        # Exact-length validation rejects any unknown trailing custom payload.
        from UnityPy.enums import ClassIDType
        from UnityPy.helpers.Tpk import get_typetree_node
        node = get_typetree_node(ClassIDType.MonoBehaviour, obj.version)
        tree = obj.read_typetree(nodes=node, check_read=True)
    else:
        tree = obj.read_typetree(check_read=True)
    for name, pointer in (("m_Script", head.m_Script), ("m_GameObject", head.m_GameObject)):
        expected = {"m_FileID": pointer.m_FileID, "m_PathID": pointer.m_PathID}
        if tree.get(name) != expected:
            raise ValueError(f"Restored base identity mismatch: {name}")
    return tree
