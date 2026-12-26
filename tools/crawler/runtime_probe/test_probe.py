"""Standalone regression test. No app, downloads, secret data, or repository writes."""
from hashlib import sha256
import json
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest


class ProbeTest(unittest.TestCase):
    def test_scoped_rejection_is_reported_separately(self):
        here = Path(__file__).resolve().parent
        source = here.parents[2] / "source/LilyMod/src"
        if not (source / "DisplayCatalog.cs").is_file():
            source = here.parents[3] / "repo/source/LilyMod/src"
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            project = root / "probe"
            shutil.copytree(here, project, ignore=shutil.ignore_patterns("bin", "obj", "__pycache__"))
            subprocess.run(["dotnet", "build", project / "Check.csproj", f"-p:ModSource={source}",
                            "-c", "Release", "--configfile", project / "NuGet.config"], check=True)
            # Synthetic fixture for the same mismatch as a spelled-out quantity in a gear popup.
            path = "exchange_canvas.exchange_list[*].exchange_item[*].equipment.description"
            event = "/exchange_index"
            source_text = "テスト１"
            direct = "テスト２"
            values = {source_text: "A", direct: "B2"}
            ko = root / "translations/ko"
            ko.mkdir(parents=True)
            for name, data in {
                "ui": {"テスト": "A"},
                "names": {"名前": "B"},
                "api_dict": {event: {path: values}},
                "scenario_index": {"test": {"path": "translations/ko/scenarios/test.json", "sha256": "a"*64}},
                "api_templates": [{"endpoint": "/__ui", "source_regex": "^X$", "ko_format": "Y"}],
            }.items():
                (ko / (name+".json")).write_text(json.dumps(data), encoding="utf-8")
            inp = root / "inputs.json"
            inp.write_text(json.dumps(["テスト", source_text, direct]), encoding="utf-8")
            obs = root / "observations.jsonl"
            obs.write_text(json.dumps({"endpoint": event, "path_pattern": path,
                                       "source_jp": source_text, "equipment_id": 42}) + "\n", encoding="utf-8")
            UI, report = root / "ui.json", root / "audit.json"
            cmd = ["dotnet", project / "bin/Release/net10.0/Check.dll", root, inp, UI]
            subprocess.run(cmd, check=True)
            before = UI.read_bytes()
            self.assertEqual(json.loads(before)["テスト"], "A")
            subprocess.run([*cmd, report, obs], check=True)
            self.assertEqual(UI.read_bytes(), before)
            doc = json.loads(report.read_bytes())
            self.assertEqual(doc["summary"]["checked"], 2)
            self.assertEqual(len(doc["issues"]), 1)
            issue = doc["issues"][0]
            self.assertEqual(issue["reason"], "value_guard")
            self.assertEqual(issue["source_sha256"], sha256(source_text.encode()).hexdigest())
            self.assertEqual(issue["equipment_ids"], [42])
            self.assertTrue(issue["ui_lookup"])
            self.assertFalse(issue["display_accepted"])
            self.assertNotIn(source_text, json.dumps(doc, ensure_ascii=False))


if __name__ == "__main__":
    unittest.main()
