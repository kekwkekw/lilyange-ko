import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from crawler import gacha_layers as layers, gacha_gpu as gpu


class LayerQueueTests(unittest.TestCase):
    def setUp(self):
        temp = TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.url = "https://lilyange.webaccel.saikyo.biz/img/mgacha/4321/gacha_img"
        self.slot = dict(id=494, sub=False, url=self.url, state="measured", visible=False,
                         probeGpu="b"*64, sourcePng="a"*64, revision="2606161000")
        self.route = dict(self.slot, observedGpu="b"*64, labels=[[0,0,1,1,1,"한정!!",1,"d"*64]])
        self.route_path = self.root/"authoring/ko/display/gacha.json"

    def run_check(self, images=()):
        result = layers.audit(self.root, self.root, [self.root], images)
        data = layers.read(self.root/"gacha_layers.json")
        self.assertEqual(result, data["summary"])
        return data

    def test_no_data_does_not_assert_success(self):
        self.assertEqual(self.run_check()["summary"]["scope"], "not_observed")

    def test_no_ocr_freshest_index_and_public_fields_only(self):
        for i in [0, 1]:
            item = dict(id=494+i, gacha_image_url=self.url+"?2606161000",
                        gacha_image_sub_url=[self.url+"_1", self.url+"_12"])
            layers.write(self.root/f"gacha_index__{i}.sanitized.json",
                         dict(endpoint="/gacha_index",captured_at_utc=str(i),
                              payload=dict(private="never-copy",gacha_canvas=dict(gacha_list=[item]))))
        data = self.run_check([dict(url=self.url, state="same_pixels", score=0)])
        self.assertEqual([r["id"] for r in data["slots"]], [495]*3)
        self.assertEqual(data["summary"]["states"], {"measurement_required":3})
        self.assertNotIn("never-copy", json.dumps(data))

    def test_no_dedup_by_shared_pixels_or_ordinary_png(self):
        images = [dict(url=self.url+s, original_sha256="a"*64, state="same_png")
                  for s in ("", "_2")]
        data = self.run_check(images+[dict(url=self.url.replace("gacha_img","banner_logo"))])
        self.assertEqual(data["summary"]["pending"], 2)
        self.assertEqual([r["sub"] for r in data["slots"]], [False, True])

    def test_no_text_requires_same_reviewed_source(self):
        record = {k:self.slot[k] for k in ("id","url","sub","revision","sourcePng")}
        layers.write(self.root/"review/gacha_no_text.json", dict(schema=1, slots=[record]))
        self.assertEqual(self.run_check([dict(url=self.url)])["summary"]["pending"], 1)
        gpu.store(self.root, [self.slot])
        self.assertEqual(self.run_check()["summary"]["states"], {"no_text":1})
        self.assertEqual(self.run_check()["summary"]["pending"], 0)
        self.assertEqual(self.run_check([dict(url=self.url, original_sha256="c"*64)])["summary"]["pending"], 1)
        for change in (dict(id=495), dict(url=self.url+"_1",sub=True),
                       dict(revision="2606162000"), dict(sourcePng="c"*64)):
            gpu.store(self.root,[dict(self.slot, **change)])
            self.assertEqual(self.run_check()["slots"][0]["status"], "review_layer")

    def test_fresh_revision_blocks_stale_measurement_for_no_text_and_plate(self):
        gpu.store(self.root, [self.slot])
        record = {k:self.slot[k] for k in ("id","url","sub","revision","sourcePng")}
        layers.write(self.root/"review/gacha_no_text.json", dict(schema=1, slots=[record]))
        def index(rev):
            item = dict(id=494, gacha_image_url=self.url+"?"+rev)
            layers.write(self.root/"gacha_index_1.sanitized.json",
                         dict(endpoint="/gacha_index",payload=dict(gacha_canvas=dict(gacha_list=[item]))))
        index("2612221000")
        pinned = layers.project([self.root])
        self.assertEqual(pinned[0]["revision"], "2612221000")
        self.assertEqual(self.run_check()["summary"]["states"], {"revision_conflict":1})
        layers.write(self.route_path,dict(routes={"c"*64:self.route},plates={"d"*64:"plate"}))
        self.assertEqual(self.run_check()["summary"]["pending"], 1)
        self.assertEqual(layers.audit(self.root,self.root,[self.root],slots=pinned)["pending"], 1)
        index(self.slot["revision"])
        self.assertEqual(self.run_check()["summary"]["states"], {"registered":1})
        self.assertEqual(self.run_check([dict(url=self.url+"?2612221000")])["summary"]["pending"], 1)

    def test_measurement_is_not_translation(self):
        gpu.store(self.root,[self.slot])
        self.assertEqual(self.run_check()["slots"][0]["status"], "review_layer")
        layers.write(self.route_path,dict(routes={"c"*64:self.route}))
        self.assertEqual(self.run_check()["slots"][0]["status"], "missing_plate")
        layers.write(self.route_path,dict(routes={"c"*64:self.route},plates={"d"*64:"plate"}))
        row = self.run_check()["slots"][0]
        self.assertEqual(row["status"], "registered")
        self.assertFalse(row["observed_on_screen"])
        self.assertEqual(self.run_check([dict(url=self.url, original_sha256="f"*64)])["slots"][0]["status"], "source_conflict")
        for change, expected in [(dict(revision="2606162000"), "changed_source"),
                                 (dict(observedGpu="f"*64), "gpu_unbound"), (dict(labels=[]), "empty_layer")]:
            layers.write(self.route_path,dict(routes={"c"*64:dict(self.route,**change)}))
            self.assertEqual(self.run_check()["slots"][0]["status"], expected)
