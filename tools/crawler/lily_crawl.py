#!/usr/bin/env python3
"""Unified CLI for the Lilianze (LilyAnge) Full-Asset Addressables & Naninovel Crawler.

Subcommands:
  catalog         Fetch & parse official Addressables catalog (WebGL or Android) and save snapshot/inventory.
  crawl           Download & extract remote bundles (--mode full|scenarios|ui|samples|pattern).
  extract-apk     Extract built-in Unity assets from an Android base.apk (non-remote UI/config supply channel).
  extract-builtin Preserve and extract a downloaded Unity file, such as WebGL data.unity3d.
  coverage        Compare extracted Naninovel/UI/structured assets against lilyange-ko CDN dictionaries.
  verify-samples  Verify exact reproduction of the 2026-11-26 handoff sample bundles.

All raw bundles, state, extractions, and reports stay under --work-dir (outside Git repos)
to preserve the lilyange-ko Zero Game Assets policy.
"""
from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path
from typing import Any

HERE = Path(__file__).resolve().parent
if str(HERE) not in sys.path:
    sys.path.insert(0, str(HERE))

import catalog_parser as cp
import coverage as cov
import downloader as dl
import extractor as ext
import acquisition_quality as aq


PROJECT_DIR = HERE.parents[1]
# A standalone checkout uses its own dictionaries and a sibling work directory.
# The split PC workspace keeps the historic cache outside both source trees.
DEFAULT_LILYTRANS_DIR = PROJECT_DIR
if PROJECT_DIR.name == "legacy_lilytrans" and (PROJECT_DIR.parent / "repo/translations/ko").is_dir():
    DEFAULT_LILYTRANS_DIR = PROJECT_DIR.parent / "repo"
DEFAULT_WORK_DIR = PROJECT_DIR.parent / "research/crawler/work"
if not (DEFAULT_WORK_DIR / "snapshots").is_dir():
    DEFAULT_WORK_DIR = PROJECT_DIR.parent / "crawler_work"


def _find_latest_snapshot_dir(work_dir: Path, platform: str) -> Path:
    base = work_dir / "snapshots" / platform
    if not base.exists():
        raise FileNotFoundError(f"No snapshots found under {base}. Run 'catalog' first.")
    candidates = [p for p in base.iterdir() if p.is_dir() and (p / "all_remote_bundles.json").exists()]
    if not candidates:
        raise FileNotFoundError(f"No parsed snapshot with all_remote_bundles.json under {base}.")
    candidates.sort(key=lambda p: p.stat().st_mtime, reverse=True)
    return candidates[0]


def _load_bundles_from_snapshot(snap_dir: Path) -> tuple[list[dict[str, Any]], dict[str, Any]]:
    raw_bundles = json.loads((snap_dir / "all_remote_bundles.json").read_text(encoding="utf-8"))
    bundles = raw_bundles["bundles"] if isinstance(raw_bundles, dict) and "bundles" in raw_bundles else raw_bundles
    summary = json.loads((snap_dir / "catalog_graph_summary.json").read_text(encoding="utf-8"))
    return bundles, summary


def _select_bundles(bundles: list[dict[str, Any]], mode: str, patterns: list[str] | None) -> list[dict[str, Any]]:
    if mode == "full":
        selected = list(bundles)
    elif mode == "scenarios":
        selected = [b for b in bundles if b.get("group_guess") == "naninovelseparate_scripts"]
    elif mode == "ui":
        selected = [b for b in bundles if "naninovelui" in str(b.get("internal_id", "")).lower()]
    elif mode == "samples":
        selected = [
            b for b in bundles
            if any(
                tok in str(b.get("internal_id", ""))
                for tok in (
                    "/scripts/10101_",
                    "/scripts/chara1601_101_",
                    "/scripts/adv_init_",
                    "naninovel_assets_naninovelui_",
                    "10050.asset_",
                    "ギャグ_",
                    "systemvoice1013_",
                )
            )
        ]
    elif mode == "pattern":
        selected = list(bundles)
    else:
        raise ValueError(f"Unknown mode: {mode}")

    if patterns:
        low_pats = [p.lower() for p in patterns]
        selected = [
            b for b in selected
            if any(p in str(b.get("internal_id", "")).lower() or p in str(b.get("group_guess", "")).lower() for p in low_pats)
        ]
    return selected


def _load_current_states(
    work_dir: Path, platform: str, selected: list[dict[str, Any]], integrity: bool = False,
) -> tuple[list[dict[str, Any]], list[dict[str, Any]]]:
    """Match cached bytes to this snapshot's URL and Unity content hash."""
    wanted = {str(b.get("internal_id") or ""): dl._normalize_bundle_entry(b) for b in selected}
    matched: dict[str, dict[str, Any]] = {}
    state_dir = work_dir / "state" / platform / "assets"
    if state_dir.exists():
        for path in state_dir.rglob("*.json"):
            if "history" in path.relative_to(state_dir).parts:
                continue
            try:
                state = json.loads(path.read_text(encoding="utf-8"))
                internal_id = str(state.get("internal_id") or "")
                target = wanted.get(internal_id)
                if target is None:
                    continue
                reusable, raw_path = dl._can_reuse_existing(
                    work_dir, state, target["unity_hash"], target["url"], integrity,
                )
                if reusable and raw_path is not None:
                    matched[internal_id] = {**state, "raw_path": str(raw_path)}
            except (ValueError, OSError, TypeError, KeyError):
                continue
    missing = [{"internal_id": key, "reason": "no_current_verified_raw_input"} for key in wanted if key not in matched]
    return [matched[key] for key in wanted if key in matched], missing


def cmd_catalog(args: argparse.Namespace) -> int:
    work_dir = Path(args.work_dir)
    snap = cp.fetch_snapshot(
        work_dir,
        args.platform,
        offline_catalog=args.catalog_file,
        cdn_base=args.cdn_base,
    )
    snap_dir = Path(snap["snapshot_dir"])
    raw_path = Path(snap["catalog_path"])
    parsed = cp.parse_catalog_bytes(raw_path.read_bytes(), snap["cdn_base"], args.platform)
    cp.write_inventory_outputs(snap_dir, parsed, snap)

    result: dict[str, Any] = {
        "snapshot_dir": str(snap_dir),
        "platform": args.platform,
        "observed_at_utc": snap.get("observed_at_utc"),
        "catalog_hash_token": snap.get("catalog_hash_token"),
        "summary": parsed["summary"],
    }
    if args.reference_summary and Path(args.reference_summary).exists():
        result["reference_diff"] = cp.compare_with_reference(parsed["summary"], Path(args.reference_summary))
    print(json.dumps(result, ensure_ascii=False, indent=2))
    return 0 if parsed["summary"].get("catalog_graph_valid", False) else 2


def cmd_crawl(args: argparse.Namespace) -> int:
    work_dir = Path(args.work_dir)
    if args.refresh_catalog:
        snap = cp.fetch_snapshot(work_dir, args.platform, cdn_base=args.cdn_base)
        snap_dir = Path(snap["snapshot_dir"])
        parsed = cp.parse_catalog_bytes(Path(snap["catalog_path"]).read_bytes(), snap["cdn_base"], args.platform)
        cp.write_inventory_outputs(snap_dir, parsed, snap)
    else:
        snap_dir = _find_latest_snapshot_dir(work_dir, args.platform)

    bundles, summary = _load_bundles_from_snapshot(snap_dir)
    selected = _select_bundles(bundles, args.mode, args.pattern)
    if args.max_items > 0:
        selected = selected[:args.max_items]
    declared_total = sum(int((b.get("metadata") or {}).get("m_BundleSize") or 0) for b in selected)

    print(
        json.dumps(
            {
                "phase": "selection",
                "platform": args.platform,
                "mode": args.mode,
                "snapshot_dir": str(snap_dir),
                "total_catalog_bundles": len(bundles),
                "selected_bundles": len(selected),
                "selected_declared_bytes": declared_total,
                "full_catalog_scope": (args.mode == "full" and not args.pattern and args.max_items == 0),
                "full_game_coverage_proven": False,
                "scope": "remote bundle locations in this catalog snapshot",
                "catalog_unresolved_count": summary.get("unresolved_count", 0),
            },
            ensure_ascii=False,
        ),
        flush=True,
    )

    if not args.acquire and not args.extract_only:
        return 0

    dl_report: dict[str, Any] | None = None
    state_items: list[dict[str, Any]] = []

    if args.extract_only:
        state_items, missing_inputs = _load_current_states(work_dir, args.platform, selected, args.integrity)
    else:
        dl_report = dl.download_inventory(
            work_dir=work_dir,
            platform=args.platform,
            bundles=selected,
            snapshot_meta={"catalog_sha256": summary.get("catalog_sha256"), "platform": args.platform},
            workers=args.workers,
            max_retries=args.max_retries,
            timeout=args.timeout,
            cancel_file=args.cancel_file,
            integrity=args.integrity,
            max_items=args.max_items,
        )
        print(
            json.dumps(
                {
                    "phase": "download",
                    "status": dl_report.get("status"),
                    "elapsed_seconds": dl_report.get("elapsed_seconds"),
                    "summary": dl_report.get("summary"),
                    "size_mismatches": len(dl_report.get("size_mismatches") or []),
                },
                ensure_ascii=False,
            ),
            flush=True,
        )
        state_items, missing_inputs = _load_current_states(work_dir, args.platform, selected, args.integrity)

    quality_issues = aq.bundle_issues(state_items, selected)
    acquisition_complete = bool(selected) and not missing_inputs and not quality_issues and not summary.get("unresolved_count", 0)
    if dl_report is not None and dl_report.get("status") != "COMPLETED":
        acquisition_complete = False

    if args.no_extract:
        print(json.dumps({"phase": "completion", "acquisition_complete": acquisition_complete, "missing_inputs": missing_inputs, "quality_issues": quality_issues, "full_game_coverage_proven": False}, ensure_ascii=False))
        return 0 if acquisition_complete else 2

    ext_report = ext.extract_all(
        work_dir=work_dir,
        platform=args.platform,
        state_items=state_items,
        workers=args.extract_workers,
        force=args.force_extract,
        retry_failures=args.retry_extraction_failures,
        cancel_file=args.cancel_file,
        dummy_dll_dir=args.dummy_dll_dir,
        unity_version=args.unity_version,
        reference_script_bundles=args.reference_script_bundle,
    )
    print(
        json.dumps(
            {
                "phase": "extract",
                "selected_acquired": len(state_items),
                "missing_inputs": missing_inputs,
                "quality_issues": quality_issues,
                "selected_scope_complete": acquisition_complete and ext_report.get("complete", False),
                "report": {k: v for k, v in ext_report.items() if k != "items"},
            },
            ensure_ascii=False,
            indent=2,
        ),
        flush=True,
    )
    return 0 if acquisition_complete and ext_report.get("complete", False) else 2


def cmd_extract_apk(args: argparse.Namespace) -> int:
    rep = ext.extract_apk_builtin(args.apk, args.work_dir, args.dummy_dll_dir, args.unity_version,
                                 reference_script_bundles=args.reference_script_bundle)
    print(json.dumps(rep, ensure_ascii=False, indent=2))
    return 0 if rep.get("status") == "EXTRACTED" else 2


def cmd_extract_builtin(args: argparse.Namespace) -> int:
    rep = ext.extract_builtin_file(
        args.input, args.work_dir, args.dummy_dll_dir, args.unity_version,
        force=args.force_extract, platform=args.platform,
        reference_script_bundles=args.reference_script_bundle,
    )
    print(json.dumps(rep, ensure_ascii=False, indent=2))
    return 0 if rep.get("status") == "EXTRACTED" else 2


def cmd_coverage(args: argparse.Namespace) -> int:
    profile = args.extractor_version or ext.extraction_configuration(
        args.dummy_dll_dir, args.unity_version, args.reference_script_bundle
    )["profile"]
    rep = cov.run_coverage_diff(
        work_dir=args.work_dir,
        platform=args.platform,
        lilytrans_dir=args.lilytrans_dir,
        registry_zip=args.registry_zip,
        extractor_version=profile,
        snapshot_dir=args.snapshot_dir,
        builtin_extraction_dirs=args.builtin_extraction_dir,
    )
    print(json.dumps(rep, ensure_ascii=False, indent=2))
    return 0


def cmd_verify_samples(args: argparse.Namespace) -> int:
    work_dir = Path(args.work_dir)
    snap_dir = _find_latest_snapshot_dir(work_dir, args.platform)
    bundles, summary = _load_bundles_from_snapshot(snap_dir)
    selected = _select_bundles(bundles, "samples", None)
    dl_rep = dl.download_inventory(
        work_dir=work_dir,
        platform=args.platform,
        bundles=selected,
        snapshot_meta={"catalog_sha256": summary.get("catalog_sha256")},
        workers=4,
        integrity=True,
    )
    state_items, missing_inputs = _load_current_states(work_dir, args.platform, selected, integrity=True)
    quality_issues = aq.bundle_issues(state_items, selected)

    ext_rep = ext.extract_all(
        work_dir=work_dir,
        platform=args.platform,
        state_items=state_items,
        workers=2,
        force=args.force_extract,
        dummy_dll_dir=args.dummy_dll_dir,
        unity_version=args.unity_version,
        reference_script_bundles=args.reference_script_bundle,
    )
    details = []
    for st in sorted(state_items, key=lambda x: x["internal_id"]):
        sha = st["raw_sha256"]
        edir = work_dir / "extracted" / sha[:2] / sha / ext_rep["extractor_version"]
        meta = json.loads((edir / "meta.json").read_text(encoding="utf-8")) if (edir / "meta.json").exists() else {}
        nani_lines = (
            [json.loads(line) for line in (edir / "naninovel.jsonl").read_text(encoding="utf-8").splitlines() if line.strip()]
            if (edir / "naninovel.jsonl").exists()
            else []
        )
        str_lines = (
            [json.loads(line) for line in (edir / "strings.jsonl").read_text(encoding="utf-8").splitlines() if line.strip()]
            if (edir / "strings.jsonl").exists()
            else []
        )
        obj_lines = (
            [json.loads(line) for line in (edir / "objects.jsonl").read_text(encoding="utf-8").splitlines() if line.strip()]
            if (edir / "objects.jsonl").exists()
            else []
        )
        cls_counts: dict[str, int] = {}
        for o in obj_lines:
            c = o.get("classification") or "unknown"
            cls_counts[c] = cls_counts.get(c, 0) + 1
        print_cmds = [n for n in nani_lines if "PrintText" in str(n.get("command_class", ""))]
        choice_cmds = [n for n in nani_lines if "AddChoice" in str(n.get("command_class", ""))]
        details.append(
            {
                "internal_id": st["internal_id"],
                "actual_bytes": st["actual_bytes"],
                "raw_sha256": sha,
                "extract_status": meta.get("status"),
                "object_classifications": cls_counts,
                "naninovel_total": len(nani_lines),
                "print_text_total": len(print_cmds),
                "print_text_dynamic": sum(
                    1 for n in print_cmds
                    if bool((n.get("text") or {}).get("dynamicValue_ValueText"))
                ),
                "add_choice_total": len(choice_cmds),
                "strings_total": len(str_lines),
                "ui_candidates": sum(1 for s in str_lines if s.get("classification") == "ui_candidate" and not s.get("is_empty", False)),
                "ui_candidates_jp": sum(1 for s in str_lines if s.get("classification") == "ui_candidate" and s.get("has_japanese")),
                "failures": (meta.get("counts") or {}).get("failures", 0),
            }
        )
    complete = (
        bool(selected)
        and not missing_inputs
        and not quality_issues
        and not summary.get("unresolved_count", 0)
        and dl_rep.get("status") == "COMPLETED"
        and ext_rep.get("complete", False)
    )
    print(json.dumps({"download": dl_rep["summary"], "samples": details, "missing_inputs": missing_inputs, "quality_issues": quality_issues, "selected_scope_complete": complete}, ensure_ascii=False, indent=2))
    return 0 if complete else 2


def build_parser() -> argparse.ArgumentParser:
    p = argparse.ArgumentParser(description="Lilianze (LilyAnge) Full-Asset Crawler")
    p.add_argument("--work-dir", default=str(DEFAULT_WORK_DIR), help="Local non-Git workspace for raw/state/extracted/reports")
    sub = p.add_subparsers(dest="cmd", required=True)

    pc = sub.add_parser("catalog", help="Fetch and parse official Addressables catalog")
    pc.add_argument("--platform", choices=["WebGL", "Android"], default="WebGL")
    pc.add_argument("--catalog-file", default=None, help="Offline catalog JSON path for replay")
    pc.add_argument("--cdn-base", default="https://dok6uc0hyhl8f.cloudfront.net")
    pc.add_argument("--reference-summary", default=None, help="Optional local reference catalog summary JSON")
    pc.set_defaults(func=cmd_catalog)

    pcr = sub.add_parser("crawl", help="Download and extract remote bundles")
    pcr.add_argument("--platform", choices=["WebGL", "Android"], default="WebGL")
    pcr.add_argument("--mode", choices=["full", "scenarios", "ui", "samples", "pattern"], default="full")
    pcr.add_argument("--pattern", action="append", default=[], help="Substring filter on internal_id/group")
    pcr.add_argument("--acquire", action="store_true", help="Actually download raw bundles (omit for dry-run selection)")
    pcr.add_argument("--extract-only", action="store_true", help="Skip network download; extract already acquired raw bundles")
    pcr.add_argument("--no-extract", action="store_true", help="Download raw only without running UnityPy extraction")
    pcr.add_argument("--refresh-catalog", action="store_true", help="Fetch fresh catalog before crawling")
    pcr.add_argument("--cdn-base", default="https://dok6uc0hyhl8f.cloudfront.net")
    pcr.add_argument("--workers", type=int, default=4, help="Download workers")
    pcr.add_argument("--extract-workers", type=int, default=2, help="Extraction workers")
    pcr.add_argument("--max-retries", type=int, default=3)
    pcr.add_argument("--timeout", type=int, default=60)
    pcr.add_argument("--max-items", type=int, default=0, help="0 = unlimited")
    pcr.add_argument("--cancel-file", default=None)
    pcr.add_argument("--integrity", action="store_true")
    pcr.add_argument("--force-extract", action="store_true")
    pcr.add_argument("--retry-extraction-failures", action="store_true")
    pcr.set_defaults(func=cmd_crawl)

    pa = sub.add_parser("extract-apk", help="Extract built-in Unity assets from an Android base.apk")
    pa.add_argument("--apk", required=True)
    pa.set_defaults(func=cmd_extract_apk)

    pb = sub.add_parser("extract-builtin", help="Preserve and extract a Unity builtin file, including WebGL data.unity3d")
    pb.add_argument("--input", required=True)
    pb.add_argument("--platform", choices=["WebGL", "Android"], default="WebGL")
    pb.add_argument("--force-extract", action="store_true")
    pb.set_defaults(func=cmd_extract_builtin)

    pv = sub.add_parser("coverage", help="Compare extracted assets against lilyange-ko CDN")
    pv.add_argument("--platform", choices=["WebGL", "Android"], default="WebGL")
    pv.add_argument("--lilytrans-dir", default=str(DEFAULT_LILYTRANS_DIR))
    pv.add_argument("--registry-zip", default=None)
    pv.add_argument("--snapshot-dir", default=None, help="Exact parsed catalog snapshot; default is latest for the platform")
    pv.add_argument("--extractor-version", default=None, help="Read only this exact extraction profile; default is derived from layout options")
    pv.add_argument("--builtin-extraction-dir", action="append", default=[], help="Explicit APK/WebGL extraction directory containing meta.json; may repeat")
    pv.set_defaults(func=cmd_coverage)

    ps = sub.add_parser("verify-samples", help="Verify exact reproduction of handoff samples")
    ps.add_argument("--platform", choices=["WebGL", "Android"], default="WebGL")
    ps.add_argument("--force-extract", action="store_true")
    ps.set_defaults(func=cmd_verify_samples)

    for command in (pcr, pa, pb, pv, ps):
        command.add_argument("--dummy-dll-dir", default=None, help="Optional restored managed assemblies from the same game build; changes extraction cache profile")
        command.add_argument("--unity-version", default=None, help="Assert the observed Unity version (never override it), e.g. 2021.3.43f1")
        command.add_argument("--reference-script-bundle", action="append", default=[],
                             help="Optional local donor of named managed-reference layouts; requires same-build DLLs, fingerprints donor bytes, and may repeat")

    return p


def main() -> int:
    parser = build_parser()
    args = parser.parse_args()
    return args.func(args)


if __name__ == "__main__":
    raise SystemExit(main())
