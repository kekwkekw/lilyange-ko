import unittest
from tempfile import TemporaryDirectory
from pathlib import Path
from check_authoring_build import differences


class CheckBuild(unittest.TestCase):
    def test_both_directions_only_managed_output(self):
        with TemporaryDirectory() as folder:
            root=Path(folder)
            out=root/"out"
            for parent in (root,out):
                (parent/"translations/ko").mkdir(parents=True)
                (parent/"translations/ko/ui.json").write_bytes(b"same")
            (root/"notes.md").write_bytes(b"ignore")
            self.assertEqual(differences(root,out),(1,[]))
            (out/"manifest.json").write_bytes(b"missing")
            (root/"translations/ko/ui.json").write_bytes(b"other")
            for d in ("translations","fonts"):
                (root/d).mkdir(exist_ok=True)
                (root/d/"obsolete").write_bytes(b"stale")
            self.assertCountEqual(differences(root,out)[1],["missing manifest.json",
                "different translations/ko/ui.json","stale fonts/obsolete","stale translations/obsolete"])
