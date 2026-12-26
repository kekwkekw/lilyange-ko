#!/usr/bin/env python3
"""Pull locally redacted in-app captures from Android LilyMod (v0.5.4+) via ADB.

Usage examples:
  python pull_auth_capture.py --serial DEVICE --enable
  python pull_auth_capture.py --serial DEVICE --pull --out-dir D:/crawler_work/auth_capture
  python pull_auth_capture.py --serial DEVICE --disable
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

DEFAULT_ADB_CANDIDATES = (
    os.environ.get("ADB_PATH"),
    shutil.which("adb"),
    r"C:\Android\platform-tools\adb.exe",
)
DEFAULT_PACKAGE = "jp.co.fanzagames.lilyange.mod"
DEFAULT_OUT_DIR = Path(os.environ.get("LILY_CAPTURE_DIR") or (Path.home() / "lilyange_auth_capture"))

FORBIDDEN_KEYS = {
    "user_id",
    "viewer_id",
    "dmm_id",
    "player_id",
    "account_id",
    "member_id",
    "session_id",
    "session_key",
    "access_token",
    "refresh_token",
    "auth_token",
    "device_id",
    "friend_code",
    "transfer_code",
    "password",
    "cookie",
}


def resolve_adb(explicit: str | None) -> str:
    if explicit:
        if Path(explicit).is_file():
            return explicit
        raise FileNotFoundError(f"Explicit adb not found: {explicit}")
    for cand in DEFAULT_ADB_CANDIDATES:
        if cand and Path(cand).is_file():
            return str(cand)
    raise FileNotFoundError(
        "adb executable not found in PATH or default locations; pass --adb"
    )


def run_adb(
    adb: str, serial: str | None, args: list[str], *, check: bool = True
) -> subprocess.CompletedProcess:
    cmd = [adb]
    if serial:
        cmd.extend(["-s", serial])
    cmd.extend(args)
    return subprocess.run(
        cmd,
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        check=check,
    )


def list_devices(adb: str) -> list[str]:
    proc = run_adb(adb, None, ["devices"])
    devices = []
    for line in proc.stdout.splitlines()[1:]:
        parts = line.strip().split()
        if len(parts) >= 2 and parts[1] == "device":
            devices.append(parts[0])
    return devices


def remote_root(package: str) -> str:
    return f"/sdcard/Android/data/{package}/files/MelonLoader/UserData/LilyMod"


def capture_settings(data, enabled, mode, minutes=60, now=None):
    from datetime import datetime, timezone, timedelta

    if not 1 <= minutes <= 475:
        raise ValueError("Capture duration must be 1..475 minutes")
    next_config = dict(data)
    if enabled is not None:
        next_config["EnableAuthCapture"] = bool(enabled)
        stamp = (now or datetime.now(timezone.utc)) + timedelta(minutes=minutes)
        if enabled:
            next_config["CaptureUntilUtc"] = stamp.astimezone(timezone.utc).strftime(
                "%Y-%m-%dT%H:%M:%SZ"
            )
        else:
            next_config.pop("CaptureUntilUtc", None)
    if mode:
        next_config["CaptureMode"] = mode
    return next_config


def capture_capacity(adb, serial, package):
    """LilyMod counts regular file bytes. Never remove or rename the user's captures."""
    import re
    if not re.fullmatch(r"[A-Za-z0-9_.]+", package):
        raise ValueError("Invalid package name")
    path = remote_root(package) + "/auth_capture_v2"
    proc = run_adb(adb, serial, ["shell", "ls", "-lan", path], check=False)
    if proc.returncode:
        return {"state": "unknown"}
    sizes = []
    for line in proc.stdout.splitlines():
        if line.startswith("-"):
            cols = line.split()
            if len(cols) < 6 or not cols[4].isdigit():
                return {"state": "unknown"}
            sizes.append(int(cols[4]))
    used = sum(sizes)
    limit = 128 * 1024**2
    return {"state": "full" if used >= limit else "near_limit" if used >= limit-8*1024**2 else "ok",
            "bytes": used, "remaining": max(0, limit-used)}


def toggle_capture(
    adb: str,
    serial: str | None,
    package: str,
    enabled: bool | None,
    capture_mode: str | None = None,
    minutes: int = 60,
    gpu_only: bool = False,
) -> dict:
    import re

    if not re.fullmatch(r"[A-Za-z0-9_.]+", package):
        raise ValueError("Invalid package name")
    remote_cfg = f"{remote_root(package)}/config.json"
    with tempfile.TemporaryDirectory() as tmp:
        local_cfg = Path(tmp) / "config.json"
        pull = run_adb(adb, serial, ["pull", remote_cfg, str(local_cfg)], check=False)
        if pull.returncode != 0 or not local_cfg.is_file():
            raise RuntimeError(
                f"Could not pull {remote_cfg}: {pull.stderr.strip() or pull.stdout.strip()}"
            )
        data = json.loads(local_cfg.read_text(encoding="utf-8-sig"))
        if gpu_only:
            if enabled:
                data["GachaCaptureUntilUtc"] = capture_settings({},True,None,minutes)["CaptureUntilUtc"]
            else:
                data.pop("GachaCaptureUntilUtc", None)
        else:
            data = capture_settings(data, enabled, capture_mode, minutes)
            if enabled is False:
                data.pop("GachaCaptureUntilUtc", None)
        local_cfg.write_text(
            json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8"
        )
        push = run_adb(adb, serial, ["push", str(local_cfg), remote_cfg], check=False)
        if push.returncode != 0:
            raise RuntimeError(
                f"Could not push {remote_cfg}: {push.stderr.strip() or push.stdout.strip()}"
            )
    return {
        "config": remote_cfg,
        "EnableAuthCapture": data.get("EnableAuthCapture", False),
        "CaptureMode": data.get("CaptureMode", "broad"),
        "CaptureUntilUtc": data.get("CaptureUntilUtc"),
        "GachaCaptureUntilUtc": data.get("GachaCaptureUntilUtc"),
        "hot_reload_note": "LilyMod reloads config.json automatically within ~2 seconds.",
    }


def audit_sanitized_json(path: Path) -> dict:
    from auth_assets.contract import read_capture

    doc = read_capture(path)
    raw = path.read_bytes()
    return {
        "file": path.name,
        "endpoint": doc["endpoint"],
        "broad": bool(doc.get("broad", False)),
        "bytes": len(raw),
        "sha256": hashlib.sha256(raw).hexdigest(),
        "policy_validated": not bool(doc.get("broad", False)),
        "pii_checked": True,
        "pii_check_scope": "forbidden_structured_keys_only",
        "publication_ready": False,
    }


def pull_captures(adb: str, serial: str | None, package: str, out_dir: Path) -> dict:
    import re

    if not re.fullmatch(r"[A-Za-z0-9_.]+", package):
        raise ValueError("Invalid package name")
    out_dir = out_dir.resolve()
    if any((p / ".git").exists() for p in (out_dir, *out_dir.parents)):
        raise ValueError("Capture output must be outside Git checkout")
    remote_dir = f"{remote_root(package)}/auth_capture_v2"
    proc = run_adb(adb, serial, ["shell", "ls", "-1", remote_dir])
    files = sorted(
        line.strip()
        for line in proc.stdout.splitlines()
        if line.strip().endswith(".sanitized.json")
    )
    if not files:
        raise ValueError(
            "No captures found; open game views with EnableAuthCapture enabled"
        )
    if any(
        not re.fullmatch(r"[A-Za-z0-9_-]+\.sanitized\.json", name) for name in files
    ):
        raise ValueError("Invalid capture filename")
    audited = []
    rejected = []
    pending = []
    reused = 0
    inventory = run_adb(
        adb,
        serial,
        ["exec-out", "cat", remote_dir + "/capture_manifest.json"],
        check=False,
    )
    try:
        index = (
            json.loads(inventory.stdout).get("files", {})
            if inventory.returncode == 0
            else {}
        )
    except (ValueError, AttributeError):
        index = {}
    if not isinstance(index, dict):
        index = {}

    def audit_file(path):
        item = audit_sanitized_json(path)
        ref = index.get(path.name)
        if ref is not None and (
            not isinstance(ref, dict)
            or ref.get("sha256") != item["sha256"]
            or ref.get("bytes") != item["bytes"]
            or ref.get("endpoint") != item["endpoint"]
        ):
            raise ValueError("Capture manifest mismatch")
        item["manifest_checked"] = bool(ref)
        return item

    with tempfile.TemporaryDirectory() as tmp:
        for name in files:
            dst = out_dir / name
            if dst.is_file() and name in index:
                try:
                    audited.append(audit_file(dst))
                    reused += 1
                    continue
                except (ValueError, KeyError, TypeError, UnicodeDecodeError):
                    pass
            path = Path(tmp) / name
            try:
                run_adb(adb, serial, ["pull", remote_dir + "/" + name, str(path)])
            except subprocess.CalledProcessError:
                rejected.append({"file": name, "reason": "adb_pull_failed"})
                continue
            try:
                item = audit_file(path)
            except (ValueError, KeyError, TypeError, UnicodeDecodeError) as ex:
                rejected.append({"file": name, "reason": type(ex).__name__})
                continue
            if dst.exists() and (
                not dst.is_file() or dst.read_bytes() != path.read_bytes()
            ):
                rejected.append({"file": name, "reason": "immutable_filename_conflict"})
                continue
            audited.append(item)
            pending.append(name)
        out_dir.mkdir(parents=True, exist_ok=True)
        for name in pending:
            if not (out_dir / name).exists():
                shutil.copyfile(Path(tmp) / name, out_dir / name)
    # Do not let old files, rejected pulls or a truncated manifest re-enter a new run.
    latest = out_dir / "latest_input.json"
    temp = latest.with_suffix(".tmp")
    temp.write_text(
        json.dumps(
            {
                "sha256": {x["file"]: x["sha256"] for x in audited},
                "rejected": len(rejected),
            }
        ),
        encoding="utf8",
    )
    temp.replace(latest)
    return {
        "status": "PARTIAL" if rejected else "OK",
        "remote_dir": remote_dir,
        "out_dir": str(out_dir),
        "audited_sanitized_files": len(audited),
        "reused_local_files": reused,
        "rejected_files": rejected,
        "items": audited,
    }


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--minutes",
        type=int,
        default=60,
        help="Time-limited capture window with --enable (1..475)",
    )
    parser.add_argument("--adb", help="Path to adb executable")
    parser.add_argument(
        "--serial",
        help="ADB device serial (required when multiple devices are connected)",
    )
    parser.add_argument(
        "--package", default=DEFAULT_PACKAGE, help="Android package name"
    )
    parser.add_argument(
        "--out-dir",
        type=Path,
        default=DEFAULT_OUT_DIR,
        help="Local destination outside Git repo",
    )
    parser.add_argument(
        "--enable",
        action="store_true",
        help="Enable EnableAuthCapture in LilyMod config.json",
    )
    parser.add_argument(
        "--disable",
        action="store_true",
        help="Disable EnableAuthCapture in LilyMod config.json",
    )
    parser.add_argument(
        "--capture-mode",
        choices=["broad", "strict"],
        help="Set CaptureMode in LilyMod config.json",
    )
    parser.add_argument(
        "--pull",
        action="store_true",
        help="Pull and PII-audit auth_capture_v2/*.json from device",
    )
    parser.add_argument("--gpu-only",action="store_true",help="Only public gacha image fingerprints, no API exports")
    args = parser.parse_args(argv)
    if args.gpu_only and args.capture_mode:
        parser.error("--gpu-only does not change API capture mode")

    if not (args.enable or args.disable or args.pull or args.capture_mode):
        args.pull = True
    if args.enable and args.disable:
        parser.error("Cannot specify both --enable and --disable")

    adb = resolve_adb(args.adb)
    serial = args.serial
    if not serial:
        devices = list_devices(adb)
        if len(devices) == 1:
            serial = devices[0]
        elif len(devices) > 1:
            parser.error(
                f"Multiple ADB devices connected ({devices}); specify --serial"
            )
        else:
            parser.error("No ADB device connected")

    output: dict = {"serial": serial, "package": args.package}
    if args.gpu_only and (args.enable or args.disable):
        output["toggle"] = toggle_capture(adb,serial,args.package,args.enable,None,args.minutes,True)
    elif args.enable:
        output["capacity"] = capture_capacity(adb, serial, args.package)
        if output["capacity"]["state"] == "full":
            raise RuntimeError("LilyMod capture folder exceeds 128 MiB. Archive the existing folder before enabling. No files changed.")
        if output["capacity"]["state"] == "near_limit":
            print("Warning: 8 MiB or less left for new captures.", file=sys.stderr)
        output["toggle"] = toggle_capture(
            adb, serial, args.package, True, args.capture_mode or "broad", args.minutes
        )
    if args.disable and not args.gpu_only:
        output["toggle"] = toggle_capture(
            adb, serial, args.package, False, args.capture_mode
        )
    if args.capture_mode and not (args.enable or args.disable):
        output["toggle"] = toggle_capture(
            adb, serial, args.package, None, args.capture_mode
        )
    if args.pull and not args.gpu_only:
        output["pull"] = pull_captures(adb, serial, args.package, args.out_dir)
    if args.pull:
        if __package__:
            from .gacha_gpu import pull
        else:
            from gacha_gpu import pull
        output["gpu"] = pull(run_adb,adb,serial,args.package,args.out_dir)

    print(json.dumps(output, ensure_ascii=False, indent=2))
    return 2 if output.get("pull", {}).get("status") == "PARTIAL" or (
        args.gpu_only and args.pull and not output["gpu"]["measured"]) else 0


if __name__ == "__main__":
    raise SystemExit(main())
