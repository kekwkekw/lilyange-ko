from datetime import datetime, timezone
import json
from pathlib import Path
import tempfile
import unittest
from PIL import Image
from crawler import shop_tiles as s

URL = s.PREFIX + "shopset5623.png"
NOW = datetime(2026,12,27,3,tzinfo=timezone.utc)


class ShopTiles(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.before, self.after, self.png = [self.root/k for k in ("before","after","png")]
        for d in (self.before,self.after,self.png):
            d.mkdir()
        Image.new("RGB",(4,4),"red").save(self.png/"a.png")
        self.b = (self.png/"a.png").read_bytes()
        self.digest = s.contract.digest(self.b)
        self.live = dict(url=URL, mode="live", file="a.png", original_sha256=self.digest)
        for name,data in [
            ("bindings/images.json", dict(bindings=[dict(kind="url", image_id="a", url=URL)])),
            ("authoring/ko/images/catalog.json",dict(images=[dict(id="a",publication="publish",
                review_status="accepted",source_png_sha256=self.digest)]))]:
            p = self.root/name
            p.parent.mkdir(parents=True)
            p.write_text(json.dumps(data))

    def put(self, day, url=URL, endpoint="/shop_index"):
        data = dict(shop_canvas=dict(shop_list2=[dict(m_shop_item=[dict(image_url=url)])]))
        cap = s.contract.envelope_broad(endpoint,data,captured_at=f"2026-12-{day}T01:00:00Z")
        f = self.root/f"shop_index__{day}.sanitized.json"
        f.write_bytes(s.contract.compact(cap))
        return f

    def check(self, inventory=(), **kw):
        snap = s.project([self.root],self.before,self.after)
        return s.audit(self.root,self.root,snap,inventory,png_dir=self.png,now=NOW,**kw)

    def test_latest_and_queried_routes(self):
        self.put(22, URL.replace("5623","12"))
        self.put(27,"/img/mshop/shopset5623.png?ignored")
        (self.after/"shopset5623_2606161000").write_bytes(self.b)
        r = self.check([self.live])
        self.assertEqual(r["states"], {"matched":1})
        self.assertFalse(r["requires_followup"])
        self.assertNotIn("ignored",(self.root/"shop_urls.jsonl").read_text())

    def test_cache_changes_without_shop_and_unchanged_old_cache(self):
        for d in (self.before,self.after):
            (d/"shopset355_1").write_bytes(self.b)
            (d/"shopset5623_2").write_bytes(self.b if d == self.after else b"old")
        (self.after/"unrelated").write_bytes(self.b)
        r = self.check()
        self.assertEqual((r["cache_only"],r["pending"]),(1,1))
        self.assertIn("no_shop_index",r["input_issues"])
        self.assertEqual(json.loads((self.root/"shop_pending.jsonl").read_text())["url"],URL)
        self.assertEqual(self.check([self.live])["states"],{"matched":1})
        self.assertEqual(self.check([dict(self.live,mode="archive")])["states"],{"refetch":1})
        (self.after/"shopset5623_2").write_bytes(b"different")
        self.assertEqual(self.check([self.live])["states"],{"cache_unverified":1})
        key = s.contract.digest(b"different")
        self.assertEqual(self.check([self.live], cache_png={key:self.digest})["states"],{"matched":1})
        self.assertEqual(self.check([self.live], cache_png={key:"other"})["states"],{"cache_mismatch":1})

    def test_stale_and_change_at_same_url(self):
        self.put(22)
        r = self.check([self.live], campaign=dict(state="predates_notice"))
        self.assertIn("renew_shop_index",r["input_issues"])
        self.assertIn("revisit_shop_after_notice",r["input_issues"])
        Image.new("RGB",(4,4),"blue").save(self.png/"a.png")
        self.assertEqual(self.check([self.live])["states"],{"refetch":1})
        self.live["original_sha256"] = s.contract.digest((self.png/"a.png").read_bytes())
        self.assertEqual(self.check([self.live])["states"],{"source_changed":1})

    def test_filters_and_pinned_input(self):
        self.put(26, URL, "/loginpass_index")
        self.put(27, "https://invalid.example/img/mshop/shopset2.png")
        self.assertEqual(self.check()["shop_urls"],0)
        f = self.put(25)
        (self.root/"latest_input.json").write_text(json.dumps({"sha256": {f.name:"incorrect"}}))
        r = self.check()
        self.assertEqual(r["shop_urls"],0)
        self.assertIn("invalid_shop_input",r["input_issues"])
        self.assertNotIn("invalid.example",(self.root/"shop_tiles.json").read_text())
        with self.assertRaises(ValueError):
            s.project([],self.after,self.after)
