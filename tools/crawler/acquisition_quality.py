"""Distinguish preserved HTTP bytes from verified catalog bundle acquisition."""
from pathlib import Path
if __package__:
    from . import downloader as dl
else:
    import downloader as dl


def bundle_issues(states: list[dict], bundles: list[dict]) -> list[dict]:
    expected = {str(row.get("internal_id") or ""): dl._normalize_bundle_entry(row) for row in bundles}
    issues = []
    for row in states:
        identity = str(row.get("internal_id") or "")
        target = expected.get(identity)
        if target is None:
            issues.append({"internal_id": identity, "reason": "outside_selected_catalog"})
            continue
        try:
            path = Path(row["raw_path"])
            actual = path.stat().st_size
            with path.open("rb") as stream:
                head = stream.read(16)
            declared = target.get("declared_bytes")
            if declared and actual != declared:
                issues.append({"internal_id": identity, "reason": "declared_size_mismatch",
                               "declared_bytes": declared, "actual_bytes": actual})
            if not head.startswith((b"UnityFS\0", b"UnityWeb\0", b"UnityRaw\0")):
                issues.append({"internal_id": identity, "reason": "unrecognized_bundle_header"})
        except (OSError, KeyError, TypeError) as error:
            issues.append({"internal_id": identity, "reason": f"unreadable_raw_input: {error}"})
    return issues


def current_states(work: Path, platform: str, bundles: list[dict], *, integrity: bool = True):
    states, missing = [], []
    for entry in bundles:
        target = dl._normalize_bundle_entry(entry)
        key = dl._sha256_str(target["internal_id"] or target["url"])
        state = dl._load_json_safe(dl._asset_state_path(work, platform, key)) or {}
        reusable, raw = dl._can_reuse_existing(work, state, target["unity_hash"], target["url"], integrity)
        if reusable and raw is not None:
            states.append({**state, "raw_path": str(raw)})
        else:
            missing.append({"internal_id": target["internal_id"], "reason": "no_current_verified_raw_input"})
    return states, missing, bundle_issues(states, bundles)
