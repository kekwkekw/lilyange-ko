import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from zipfile import ZipFile

import package_lilymod as pkg


class ReleaseTests(unittest.TestCase):
    def setUp(self):
        self.v = "0.7.7"
        self.commit = "a" * 40
        self.files = {path: (pkg.ROOT / path).read_bytes()
                      for path in (*pkg.TEXT_HASHES, pkg.SCOPE)}
        self.files[pkg.FONT] = b"test font"
        self.files["manifest.json"] = json.dumps({
            "font": {"path": pkg.FONT, "sha256": pkg.sha(self.files[pkg.FONT])}
        }).encode()
        self.dll = ((self.v + "+" + self.commit).encode()
                    + self.files[pkg.CREDIT] + self.files[pkg.ROUNDED])

    def payload(self):
        return pkg.payload(self.files.__getitem__, self.v, self.commit, self.dll)

    def test_all_texts_in_legacy_layout(self):
        result = self.payload()
        self.assertEqual(set(result), {pkg.DLL, pkg.TTF, pkg.NOTICES})
        self.assertEqual(result[pkg.DLL], self.dll)
        self.assertEqual(result[pkg.TTF], self.files[pkg.FONT])
        for name in [*pkg.TEXT_HASHES, pkg.SCOPE]:
            self.assertIn(self.files[name].replace(b"\r\n", b"\n"), result[pkg.NOTICES])
        self.assertIn(b"LilyMod-Android-ko-v0.7.7/LilyMod-0.7.7-source.zip", result[pkg.NOTICES])

    def test_legal_text_integrity(self):
        for name in [*pkg.TEXT_HASHES, pkg.SCOPE]:
            with self.subTest(name=name):
                original = self.files[name]
                self.files[name] = original[:20]
                with self.assertRaises(ValueError):
                    self.payload()
                self.files[name] = original

    def test_reject_wrong_font(self):
        self.files[pkg.FONT] += b"changed"
        with self.assertRaisesRegex(ValueError, "font"):
            self.payload()

    def test_reject_wrong_build(self):
        self.commit = "b" * 40
        with self.assertRaisesRegex(ValueError, "Rebuild"):
            self.payload()

    def test_reject_missing_embedded_notice(self):
        self.dll = self.dll.replace(self.files[pkg.CREDIT], b"")
        with self.assertRaisesRegex(ValueError, "embedded"):
            self.payload()

    def test_install_zip(self):
        expected = self.payload()
        with tempfile.TemporaryDirectory() as d:
            path = Path(d) / "archive.zip"
            for patch in ({}, {pkg.NOTICES: None}, {pkg.NOTICES: self.files[pkg.NOTO]},
                          {pkg.TTF: b"wrong"}, {"extra.txt": b"unexpected"}):
                with self.subTest(name=list(patch)), ZipFile(path, "w") as z:
                    for name, data in (expected | patch).items():
                        if data is not None:
                            z.writestr(name, data)
                if patch:
                    with self.assertRaises(ValueError):
                        pkg.check_install(path, expected)
                else:
                    pkg.check_install(path, expected)

    def test_source_zip(self):
        data = self.files["LICENSE"]
        oid = hashlib.sha1(b"blob %d\0" % len(data) + data, usedforsecurity=False).hexdigest()
        with tempfile.TemporaryDirectory() as d:
            path = Path(d) / "source.zip"
            with ZipFile(path, "w") as z:
                z.comment = self.commit.encode()
                z.writestr("LICENSE", data)
            with ZipFile(path) as z:
                pkg.check_source(z, self.commit, {"LICENSE": oid})
                for tree in [{}, {"LICENSE": oid, pkg.CREDIT: oid}, {"LICENSE": "0" * 40}]:
                    with self.assertRaises(ValueError):
                        pkg.check_source(z, self.commit, tree)
                with self.assertRaises(ValueError):
                    pkg.check_source(z, "f" * 40, {"LICENSE": oid})

    def test_version_boundary(self):
        def version(project, runtime):
            return pkg.version_of({
                pkg.MOD + "LilyMod.Android.csproj":
                    f"<Project><Version>{project}</Version></Project>".encode(),
                pkg.MOD + "src/LilyModCoreAndNani.cs":
                    f'const string ModVersion="{runtime}";'.encode(),
            }.__getitem__)
        self.assertEqual(version(self.v, self.v), self.v)
        for args in [("0.7.6", "0.7.6"), ("0.7.5", "0.7.5"), (self.v, "0.7.6")]:
            with self.assertRaises(ValueError):
                version(*args)
