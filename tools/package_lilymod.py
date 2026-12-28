"""Prepare or check LilyMod release archives. No keys, feed writes or uploads."""
import argparse
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile
from types import SimpleNamespace
from xml.etree import ElementTree
from zipfile import ZipFile

ROOT = Path(__file__).resolve().parents[1]
MOD = "source/LilyMod/"
FONT = "fonts/NotoSansKR-Regular.ttf"
DLL = "Mods/LilyMod.dll"
TTF = "UserData/LilyMod/cache/" + FONT
NOTICES = "UserData/LilyMod/THIRD_PARTY_LICENSES/NotoSansKR-OFL.txt"
SCOPE = "docs/LICENSING_KO.md"
NOTO = "THIRD_PARTY_LICENSES/NotoSansKR-OFL.txt"
CREDIT = MOD + "fontpack/NOTICE.txt"
ROUNDED = MOD + "fontpack/ResourceHanRounded-OFL.txt"
PUBLIC = "https://github.com/kekwkekw/lilyange-ko"
# Review intentional changes to the legal texts separately from routine releases.
TEXT_HASHES = {
    "LICENSE": "0d96a4ff68ad6d4b6f1f30f713b18d5184912ba8dd389f86aa7710db079abcb0",
    NOTO: "424e023a1a61499e4ceaa86f615e09cbf20fe11e88db56f75324d6b6ff049881",
    CREDIT: "76b9b994a019026911d5a48e4e32dc69eb51082af18465e64d32567bf532a8a3",
    ROUNDED: "92a56a1be1b019cf44b26594fa80158a04e0e38e3e0653e8a08dc5236d07aa7b",
}


def require(ok, message):
    if not ok:
        raise ValueError(message)


def sha(data):
    return hashlib.sha256(data).hexdigest()


def git(*args):
    return subprocess.check_output([os.environ.get("LILY_GIT", "git"), *args], cwd=ROOT)


def version_of(read):
    version = ElementTree.fromstring(read(MOD + "LilyMod.Android.csproj")).findtext(".//Version")
    require(version and re.fullmatch(r"(?:0|[1-9]\d*)(?:\.(?:0|[1-9]\d*)){2}", version),
            "Invalid project version")
    require(tuple(map(int, version.split("."))) > (0, 7, 6), "Do not repack legacy releases")
    runtime = read(MOD + "src/LilyModCoreAndNani.cs").decode()
    require(re.findall(r'\bconst\s+string\s+ModVersion\s*=\s*"([^"]+)"', runtime) == [version],
            "ModVersion differs from project version")
    return version


def notice_file(read, version, commit):
    # The signed legacy profile accepts exactly three paths. Keep the notice slot
    # readable by older installers and keep each original text in the source ZIP.
    texts = {}
    for path, digest in TEXT_HASHES.items():
        data = read(path).replace(b"\r\n", b"\n")
        require(sha(data) == digest, "Missing or changed license text: " + path)
        texts[path] = data.decode("utf-8")
    scope = read(SCOPE).decode("utf-8").replace("\r\n", "\n")
    require("SPDX-License-Identifier: AGPL-3.0-only" in scope and
            all(p in scope for p in (NOTO, CREDIT, ROUNDED)), "Incomplete license scope")
    sections = [
        ("LilyMod " + version + " | AGPL-3.0-only | Fonts: SIL OFL 1.1",
         f"Source: {PUBLIC}/releases/download/LilyMod-Android-ko-v{version}/LilyMod-{version}-source.zip\n"
         f"Commit: {PUBLIC}/tree/{commit}\nLicense scope: {PUBLIC}/blob/{commit}/{SCOPE}\n"),
        ("Noto Sans KR Regular | SIL OFL 1.1", texts[NOTO]),
        ("Resource Han Rounded KR | NOTICE.txt", texts[CREDIT]),
        ("Resource Han Rounded KR | ResourceHanRounded-OFL.txt", texts[ROUNDED]),
        ("LilyMod | " + SCOPE, scope),
        ("LilyMod | AGPL-3.0-only | LICENSE", texts["LICENSE"]),
    ]
    return "\n".join(f"===== {title} =====\n\n{text}" for title, text in sections).encode("utf-8")


def payload(read, version, commit, dll):
    notices = notice_file(read, version, commit)
    font = read(FONT)
    info = json.loads(read("manifest.json"))["font"]
    require(info["path"] == FONT and sha(font) == info["sha256"], "Noto font differs from manifest")
    # The standard SDK includes the revision in the product version.
    require((version + "+" + commit).encode() in dll, "Rebuild LilyMod.dll at the release commit")
    for name in (CREDIT, ROUNDED):
        require(read(name) in dll, "Missing embedded font notice: " + name)
    return {DLL: dll, TTF: font, NOTICES: notices}


def check_source(archive, commit, tree):
    require(archive.comment == commit.encode(), "Source archive revision differs")
    names = [i.filename for i in archive.infolist() if not i.is_dir()]
    require(len(names) == len(set(names)) and set(names) == tree.keys(), "Unexpected source paths")
    for name in names:
        data = archive.read(name)
        # Match the Git blob ID, independent of working-tree EOL conversion.
        blob = b"blob %d\0" % len(data) + data
        require(hashlib.sha1(blob, usedforsecurity=False).hexdigest() == tree[name],
                "Source differs from Git: " + name)


def check_install(path, expected):
    with ZipFile(path) as z:
        require(sorted(z.namelist()) == sorted(expected), "Unexpected install ZIP entries")
        for name, data in expected.items():
            require(z.read(name) == data, "Wrong installation content: " + name)


def load_publisher(root):
    spec = importlib.util.spec_from_file_location("kopatcher_publish", root / "tools/publish.py")
    publisher = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(publisher)
    games = json.loads((publisher.ASSETS / "catalog.json").read_bytes())["games"]
    game = next(g for g in games if g["id"] == "lilyange-r18")
    require(game["artifact"] == "LilyMod-Android-ko" and game["dllPath"] == DLL and
            sorted(game["allowedFiles"]) == sorted([DLL, TTF, NOTICES]), "Review KoPatcher catalog")
    return publisher, game


def package(folder, publisher, game, commit, version, tree, dll_path):
    name = game["artifact"] + "-v" + version + ".zip"
    source = folder / f"LilyMod-{version}-source.zip"
    install = folder / name
    if dll_path:
        # Windows users may have core.autocrlf=true. Export committed bytes,
        # independent of the signing machine's checkout policy.
        git("-c", "core.autocrlf=false", "-c", "core.eol=lf", "archive",
            "--format=zip", "--output=" + str(source), commit)
    with ZipFile(source) as z:
        check_source(z, commit, tree)
        if dll_path:
            dll = dll_path.read_bytes()
        else:
            with ZipFile(install) as built:
                dll = built.read(DLL)
        expected = payload(z.read, version, commit, dll)
    if dll_path:
        with tempfile.TemporaryDirectory(dir=folder) as temp:
            for rel, data in expected.items():
                dest = Path(temp) / rel
                dest.parent.mkdir(parents=True, exist_ok=True)
                dest.write_bytes(data)
            args = SimpleNamespace(input=Path(temp), strict_catalog_files=True)
            body, _, _ = publisher.package(args, game, name)
            install.write_bytes(body)
    check_install(install, expected)
    args = SimpleNamespace(from_zip=install, strict_catalog_files=True)
    body, hashes, dll = publisher.package(args, game, name)
    with source.open("rb") as stream:
        source_sha = hashlib.file_digest(stream, "sha256").hexdigest()
    record = dict(version=version, name=name, sha256=sha(body), bytes=len(body),
                  mvid=publisher.extract_pe_mvid(dll), payload=hashes, sourceBase=commit,
                  sourceFile=source.name, sourceSha256=source_sha, license="AGPL-3.0-only")
    report = folder / "package.json"
    if dll_path:
        report.write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8")
    else:
        require(record == json.loads(report.read_bytes()), "Mismatch with prepared package.json")
    return record


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=("prepare", "verify"))
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--kopatcher", type=Path, required=True)
    args = parser.parse_args()
    out = args.out.resolve()
    kp = args.kopatcher.resolve()
    require(not out.is_relative_to(ROOT) and not out.is_relative_to(kp), "Use an external folder")
    require(not git("status", "--porcelain"), "Commit the release sources first")
    commit = git("rev-parse", "HEAD").decode().strip()
    version = version_of(lambda p: git("show", commit + ":" + p))
    publisher, game = load_publisher(kp)
    tree = {}
    for row in git("ls-tree", "-rz", commit).split(b"\0"):
        if row:
            header, path = row.split(b"\t", 1)
            mode, kind, oid = header.split()
            require(kind == b"blob" and mode in (b"100644", b"100755"), "Unexpected Git entry")
            tree[path.decode()] = oid.decode()
    if args.action == "prepare":
        require(not out.exists(), "Use a new output folder")
        out.parent.mkdir(parents=True, exist_ok=True)
        dll = ROOT / MOD / "bin/Release/net10.0/LilyMod.dll"
        with tempfile.TemporaryDirectory(dir=out.parent) as temp:
            stage = Path(temp) / "candidate"
            stage.mkdir()
            record = package(stage, publisher, game, commit, version, tree, dll)
            stage.rename(out)
    else:
        record = package(out, publisher, game, commit, version, tree, None)
    print(json.dumps(record, indent=2))


if __name__ == "__main__":
    main()
