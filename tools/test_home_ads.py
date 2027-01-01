import json
from datetime import datetime, timezone
from pathlib import Path
import tempfile
import unittest

from crawler import home_ads as h

NOW = datetime(2026,12,27,3,tzinfo=timezone.utc)
BIG = h.BASE+"img/landing/popup_bnr_26122702"
SMALL = h.BASE+"img/banner/home_bnr_26122702"


class HomeTest(unittest.TestCase):
    def setUp(self):
        td = tempfile.TemporaryDirectory()
        self.addCleanup(td.cleanup)
        self.root = Path(td.name)
        self.out = self.root/"out"
        for file, data in [
            ("authoring/ko/images/catalog.json", {"images":[dict(id="a", publication="publish",source_png_sha256="abc")]}),
            ("bindings/images.json", {"bindings":[dict(kind="url", image_id="a",url=SMALL)]})
        ]:
            p = self.root/file
            p.parent.mkdir(parents=True, exist_ok=True)
            p.write_text(json.dumps(data))

    def capture(self, n="a", day=27, small=SMALL, big=BIG):
        home = dict(banner_url=[small], landing_all=[dict(url=big)], landing=[])
        payload = dict(home_canvas=home, non_public="ignored")
        data = h.contract.envelope_broad("/home_index",payload,captured_at=f"2026-12-{day}T01:00:00Z")
        file = self.root/f"home_index__{n}.sanitized.json"
        file.write_bytes(h.contract.compact(data))
        return file

    def audit(self, rows=()):
        return h.audit(self.root,self.out,h.project([self.root]),rows,now=NOW)

    def test_idle_popup_still_tracked(self):
        self.capture()
        report=self.audit()
        self.assertEqual(report["states"],dict(bound_unverified=1,collect=1))
        popup=h.read(self.out/"popup_followup.json")["tasks"]
        self.assertEqual([(r["url"],r["banner_bound"]) for r in popup],[(BIG,True)])
        self.assertNotIn("ignored",(self.out/"home_ads.json").read_text())
        self.assertEqual(len((self.out/"home_ads_urls.jsonl").read_text().splitlines()),2)

    def test_newest_verified_capture_not_directory_order(self):
        self.capture()
        self.capture("z",22,SMALL+"51",BIG+"51")
        self.assertEqual(self.audit()["states"],dict(bound_unverified=1,collect=1))
        self.assertNotIn("renew_home_index",self.audit()["input_issues"])

    def test_stale_or_absent(self):
        self.assertIn("no_home_index",self.audit()["input_issues"])
        self.capture(day=23)
        self.assertIn("renew_home_index",self.audit()["input_issues"])

    def test_same_day_rollover_without_24h_gap(self):
        self.capture()
        snapshot = h.project([self.root])
        snapshot["captured_at_utc"] = "2026-12-26T15:23:10Z"
        issues = h.audit(self.root,self.out,snapshot,now=NOW)["input_issues"]
        self.assertEqual(issues, ["home_predates_05_kst", "home_predates_12_kst"])
        snapshot["captured_at_utc"] = NOW.isoformat()
        self.assertFalse(h.audit(self.root,self.out,snapshot,now=NOW)["input_issues"])

    def test_selection_hash_mismatch(self):
        file=self.capture()
        (self.root/"latest_input.json").write_text(json.dumps({"sha256":{file.name:"bad"}}))
        self.assertIn("incomplete_home_input",self.audit()["input_issues"])
        self.assertEqual(self.audit()["observed"],0)

    def test_untrusted_url_not_exported_and_partner_not_guessed(self):
        self.capture(big="https://invalid.example/img/landing/popup_bnr_26122702")
        self.assertEqual(self.audit()["unpaired"],["26122702"])
        self.assertNotIn("invalid.example",(self.out/"home_ads_urls.jsonl").read_text())

    def test_failure_change_and_exclusion(self):
        self.capture()
        excluded=next(iter(h.exclusions()))
        rows=[dict(url=SMALL,original_sha256="abc"),dict(url=BIG,original_sha256=excluded)]
        self.assertEqual(self.audit(rows)["states"],dict(matched=1,excluded=1))
        self.assertEqual(h.read(self.out/"popup_followup.json")["tasks"],[])
        self.assertEqual(self.audit([rows[0],dict(rows[1],mode="archive")])["popup_checks"],1)
        self.assertEqual(self.audit([rows[0],dict(rows[1],original_sha256="f"*64)])["popup_checks"],1)
        rows[0]["original_sha256"]="changed"
        self.assertEqual(self.audit(rows)["states"]["source_changed"],1)
        rows[0]["mode"]="archive"
        self.assertEqual(self.audit(rows)["states"]["refetch"],1)

    def test_png_encoding_and_tamper(self):
        from PIL import Image
        from PIL.PngImagePlugin import PngInfo
        im=Image.new("RGBA",(12,8),(54,22,11,255))
        file=self.root/"sample.png"
        im.save(file)
        canonical=h.contract.digest(file.read_bytes())
        meta=PngInfo()
        meta.add_text("comment","non pixel change")
        im.save(file,pnginfo=meta)
        row=dict(file=file.name,original_sha256=h.contract.digest(file.read_bytes()))
        self.assertNotEqual(row["original_sha256"],canonical)
        self.assertIn(canonical,h.original_hashes(row,self.root))
        file.write_bytes(b"changed")
        self.assertFalse(h.original_hashes(row,self.root))
