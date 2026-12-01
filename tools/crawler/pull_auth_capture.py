#!/usr/bin/env python3
"""Pull locally redacted in-app captures from Android LilyMod (v0.5.4+) via ADB.

Usage examples:
  python pull_auth_capture.py --serial RFCM9096XGA --enable
  python pull_auth_capture.py --serial RFCM9096XGA --pull --out-dir D:/lily_workspace/crawler_work/auth_capture
  python pull_auth_capture.py --serial RFCM9096XGA --disable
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
    shutil.which("adb"),
    r"C:\Users\user\Desktop\lily\platform-tools\adb.exe",
    r"C:\Android\platform-tools\adb.exe",
)
DEFAULT_PACKAGE = "jp.co.fanzagames.lilyange.mod"
DEFAULT_OUT_DIR = Path(r"D:\lily_workspace\crawler_work\auth_capture")

FORBIDDEN_KEYS = {
    "user_id", "viewer_id", "dmm_id", "player_id", "account_id", "member_id",
    "session_id", "session_key", "access_token", "refresh_token", "auth_token",
    "device_id", "friend_code", "transfer_code", "password", "cookie",
}


def resolve_adb(explicit: str | None) -> str:
    if explicit:
        if Path(explicit).is_file():
            return explicit
        raise FileNotFoundError(f"Explicit adb not found: {explicit}")
    for cand in DEFAULT_ADB_CANDIDATES:
        if cand and Path(cand).is_file():
            return str(cand)
    raise FileNotFoundError("adb executable not found in PATH or default locations; pass --adb")


def run_adb(adb: str, serial: str | None, args: list[str], *, check: bool = True) -> subprocess.CompletedProcess:
    cmd = [adb]
    if serial:
        cmd.extend(["-s", serial])
    cmd.extend(args)
    return subprocess.run(cmd, capture_output=True, text=True, encoding="utf-8", errors="replace", check=check)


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


def toggle_capture(adb: str, serial: str | None, package: str, enabled: bool | None, capture_mode: str | None = None) -> dict:
    import re
    if not re.fullmatch(r"[A-Za-z0-9_.]+", package): raise ValueError("Invalid package name")
    remote_cfg = f"{remote_root(package)}/config.json"
    with tempfile.TemporaryDirectory() as tmp:
        local_cfg = Path(tmp) / "config.json"
        pull = run_adb(adb, serial, ["pull", remote_cfg, str(local_cfg)], check=False)
        if pull.returncode != 0 or not local_cfg.is_file():
            raise RuntimeError(f"Could not pull {remote_cfg}: {pull.stderr.strip() or pull.stdout.strip()}")
        data = json.loads(local_cfg.read_text(encoding="utf-8-sig"))
        if enabled is not None:
            data["EnableAuthCapture"] = bool(enabled)
        if capture_mode:
            data["CaptureMode"] = capture_mode
        local_cfg.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
        push = run_adb(adb, serial, ["push", str(local_cfg), remote_cfg], check=False)
        if push.returncode != 0:
            raise RuntimeError(f"Could not push {remote_cfg}: {push.stderr.strip() or push.stdout.strip()}")
    return {
        "config": remote_cfg,
        "EnableAuthCapture": data.get("EnableAuthCapture", False),
        "CaptureMode": data.get("CaptureMode", "broad"),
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
    files = sorted(line.strip() for line in proc.stdout.splitlines() if line.strip().endswith(".sanitized.json"))
    if not files:
        raise ValueError("No captures found; open game views with EnableAuthCapture enabled")
    if any(not re.fullmatch(r"[A-Za-z0-9_-]+\.sanitized\.json", name) for name in files):
        raise ValueError("Invalid capture filename")
    audited = [];rejected=[];pending=[];reused=0
    with tempfile.TemporaryDirectory() as tmp:
        for name in files:
            dst=out_dir/name
            if dst.is_file():
                try:
                    audited.append(audit_sanitized_json(dst));reused+=1;continue
                except (ValueError,KeyError,TypeError,UnicodeDecodeError):pass
            path = Path(tmp) / name
            run_adb(adb, serial, ["pull", remote_dir + "/" + name, str(path)])
            try:audited.append(audit_sanitized_json(path))
            except (ValueError,KeyError,TypeError,UnicodeDecodeError) as ex:
                rejected.append({"file":name,"reason":str(ex)});continue
            pending.append(name)
        # A rejected file must not prevent unrelated valid observations from landing.
        for name in pending:
            dst = out_dir / name
            if dst.exists() and dst.read_bytes() != (Path(tmp) / name).read_bytes():
                raise ValueError("Immutable capture filename has different bytes")
        out_dir.mkdir(parents=True, exist_ok=True)
        for name in pending:
            if not (out_dir / name).exists():
                shutil.copyfile(Path(tmp) / name, out_dir / name)
    return {"status": "PARTIAL" if rejected else "OK", "remote_dir": remote_dir, "out_dir": str(out_dir),
            "audited_sanitized_files": len(audited), "reused_local_files":reused,
            "rejected_files":rejected,"items": audited}


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--adb", help="Path to adb executable")
    parser.add_argument("--serial", help="ADB device serial (required when multiple devices are connected)")
    parser.add_argument("--package", default=DEFAULT_PACKAGE, help="Android package name")
    parser.add_argument("--out-dir", type=Path, default=DEFAULT_OUT_DIR, help="Local destination outside Git repo")
    parser.add_argument("--enable", action="store_true", help="Enable EnableAuthCapture in LilyMod config.json")
    parser.add_argument("--disable", action="store_true", help="Disable EnableAuthCapture in LilyMod config.json")
    parser.add_argument("--capture-mode", choices=["broad", "strict"], help="Set CaptureMode in LilyMod config.json")
    parser.add_argument("--pull", action="store_true", help="Pull and PII-audit auth_capture_v2/*.json from device")
    args = parser.parse_args(argv)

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
            parser.error(f"Multiple ADB devices connected ({devices}); specify --serial")
        else:
            parser.error("No ADB device connected")

    output: dict = {"serial": serial, "package": args.package}
    if args.enable:
        output["toggle"] = toggle_capture(adb, serial, args.package, True, args.capture_mode or "broad")
    if args.disable:
        output["toggle"] = toggle_capture(adb, serial, args.package, False, args.capture_mode)
    if args.capture_mode and not (args.enable or args.disable):
        output["toggle"] = toggle_capture(adb, serial, args.package, None, args.capture_mode)
    if args.pull:
        output["pull"] = pull_captures(adb, serial, args.package, args.out_dir)

    print(json.dumps(output, ensure_ascii=False, indent=2))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
