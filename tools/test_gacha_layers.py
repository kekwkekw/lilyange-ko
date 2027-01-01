import json
import hashlib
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
        sha = "d"*64
        self.plates = {sha: dict(file=f"display/gacha/plates/{sha}.png", width=2, height=2, bytes=68)}

    def run_check(self, images=()):
        result = layers.audit(self.root, self.root, [self.root], images)
        data = layers.read(self.root/"gacha_layers.json")
        self.assertEqual(result, data["summary"])
        return data

    def test_no_data_does_not_assert_success(self):
        self.assertEqual(self.run_check()["summary"]["scope"], "not_observed")

    def compiled(self):
        ko = self.root/"translations/ko"
        sha = hashlib.sha256(b"plate").hexdigest()
        self.route["labels"][0][7] = sha
        file = f"display/gacha/plates/{sha}.png"
        (ko/file).parent.mkdir(parents=True)
        (ko/file).write_bytes(b"plate")
        layers.write(ko/"images.json", dict(images={}))
        layers.write(ko/"display/gacha.json", dict(enabled=True, routes={"x":self.route},
                     plates={sha:dict(file=file)}))
        layers.write(self.root/"review/gacha_labels.json",
                     dict(schema=1, slots=[dict(self.slot, required_labels=["한정!!"])]))
        layers.write(self.root/"review/gacha_no_text.json", dict(schema=1, slots=[]))
        return ko, ko/file

    def test_unedited_art_keeps_main_and_alternate_tasks(self):
        alt = dict(self.slot, sub=True, url=self.url+"_1")
        gpu.store(self.root,[self.slot,alt])
        layers.write(self.route_path, dict(routes={"old":dict(self.route,id=1)}, plates=self.plates))
        result=self.run_check([dict(url=self.url, action="skip", ocr="")])
        self.assertEqual(result["summary"]["pending"],2)
        tasks=layers.read(self.root/"gacha_label_tasks.json")["tasks"]
        self.assertEqual([t["slot"]["sub"] for t in tasks],[False,True])
        self.assertEqual(tasks[0]["reuse_candidates"][0]["text"],"한정!!")
        self.assertEqual(tasks[0]["slot"]["probeGpu"],self.slot["probeGpu"])

    def test_review_replays_binding_not_old_status(self):
        ko, plate = self.compiled()
        def check(row):
            return layers.require(self.root,self.root,[dict(schema=1,slots=[row])])
        self.assertEqual(check(dict(self.slot,status="review_layer")),1)
        for change in (dict(sub=True,url=self.url+"_1"),dict(id=495),dict(revision="27010101"),
                       dict(sourcePng="1"*64),dict(probeGpu="2"*64),dict(status="source_conflict")):
            with self.subTest(change=change), self.assertRaises(ValueError):
                check(dict(self.slot,**change))
        plate.write_bytes(b"wrong")
        with self.assertRaisesRegex(ValueError,"plate"):
            check(self.slot)

    def test_review_counts_repeated_labels_and_preserves_art(self):
        ko, _ = self.compiled()
        path=ko/"display/gacha.json"
        data=layers.read(path)
        for change in (dict(labels=[]),dict(labels=self.route["labels"]*2),
                       dict(replacement="e"*64),dict(observedGpu="f"*64)):
            data["routes"]["x"]=dict(self.route,**change)
            layers.write(path,data)
            with self.subTest(change=change), self.assertRaises(ValueError):
                layers.require(self.root,self.root)

    def test_new_logo_without_main_and_unmeasured_alternate(self):
        ko,_=self.compiled()
        logo=dict(url=self.url.replace("4321/gacha_img","4322/banner_logo"),sha256="e"*64)
        layers.write(ko/"images.json",dict(images={"logo":logo}))
        with self.assertRaisesRegex(ValueError,"unreviewed main"):
            layers.require(self.root,self.root)
        with self.assertRaisesRegex(ValueError,"measurement"):
            layers.require(self.root,self.root,[dict(schema=1,slots=[dict(self.slot,measurement="absent")])])

    def test_no_text_only_if_exact_and_reviewed(self):
        ko,_=self.compiled()
        layers.write(ko/"display/gacha.json",dict(enabled=True,routes={}))
        layers.write(self.root/"review/gacha_no_text.json",dict(schema=1,slots=[self.slot]))
        with self.assertRaises(ValueError):
            layers.require(self.root,self.root)
        layers.write(self.root/"review/gacha_labels.json",
                     dict(schema=1,slots=[dict(self.slot,required_labels=[])]))
        self.assertEqual(layers.require(self.root,self.root),1)

    def write_index(self, folder, stamp, sub=None):
        row = dict(id=self.slot["id"], gacha_image_url=self.url, gacha_image_sub_url=sub)
        layers.write(folder/"gacha_index_1.sanitized.json",
                     dict(endpoint="/gacha_index", captured_at_utc=stamp,
                          payload=dict(gacha_canvas=dict(gacha_list=[row]))))

    def test_alternate_scalar_keeps_revision_and_validation(self):
        url = self.url + "_12?2612221000"
        for sub in (url, [url]):
            self.write_index(self.root, "", sub)
            self.assertEqual(layers.project([self.root]), [
                dict(id=494, url=self.url, sub=False),
                dict(id=494, url=self.url+"_12", sub=True, revision="2612221000")])
        for sub in (self.url, self.url+"_2?token=x", {}, False, ["bad"]):
            self.write_index(self.root, "", sub)
            with self.assertRaises(ValueError):
                layers.project([self.root])

    def test_conflicting_undated_receipts_survive_handoff_and_replay(self):
        old, new, ready = (self.root/name for name in ("old", "new", "ready"))
        route = dict(self.route, sub=True, url=self.url+"_1")
        layers.write(self.route_path, dict(schema=2, routes={"a":self.route, "b":route}, plates=self.plates))
        gpu.store(old, [self.slot, dict(self.slot, sub=True, url=self.url+"_1")])
        for state in ("changed", "ambiguous", "missing", "pending", "error"):
            gpu.store(new, [dict(self.slot, state=state, revision="2612222359" if state=="changed" else "",
                                 sourcePng=None, probeGpu=None)])
            for dirs in ([old,new], [new,old]):
                summary = layers.audit(self.root, self.root, dirs)
                self.assertEqual(summary["states"], {"measurement_required":1, "registered":1})
                gpu.handoff(dirs,ready)
                pending = gpu.parse(ready/gpu.NAME)[0]
                self.assertEqual(pending["state"], "ambiguous")
                self.assertIsNone(pending["probeGpu"])
                self.assertEqual(layers.audit(self.root,ready,[ready]),summary)

    def test_dated_failure_then_recovery_and_tied_captures(self):
        a, b = self.root/"a", self.root/"b"
        bad = dict(self.slot, state="missing", revision="", sourcePng=None, probeGpu=None)
        gpu.store(a,[self.slot])
        gpu.store(b,[bad])
        self.write_index(a,"2026-12-21T12:00:00Z")
        self.write_index(b,"2026-12-22T12:00:00Z")
        reviewed = {k:self.slot[k] for k in ("id","url","sub","revision","sourcePng")}
        layers.write(self.root/"review/gacha_no_text.json",dict(schema=1,slots=[reviewed]))
        for dirs in ([a,b], [b,a]):
            self.assertEqual(layers.audit(self.root,self.root,dirs)["states"], {"measurement_required":1})
            gpu.handoff(dirs,self.root)
            self.assertEqual(gpu.parse(self.root/gpu.NAME),[bad])
        self.write_index(a,"2026-12-22T12:00:00Z")
        self.assertEqual(layers.audit(self.root,self.root,[a,b])["pending"],1)
        self.write_index(a,"2026-12-22T12:05:00Z")
        self.assertEqual(layers.audit(self.root,self.root,[a,b])["states"], {"no_text":1})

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
        layers.write(self.route_path,dict(schema=2,routes={"c"*64:self.route},plates=self.plates))
        self.assertEqual(self.run_check()["summary"]["pending"], 1)
        self.assertEqual(layers.audit(self.root,self.root,[self.root],slots=pinned)["pending"], 1)
        index(self.slot["revision"])
        self.assertEqual(self.run_check()["summary"]["states"], {"registered":1})
        self.assertEqual(self.run_check([dict(url=self.url+"?2612221000")])["summary"]["pending"], 1)

    def test_measurement_is_not_translation(self):
        gpu.store(self.root,[self.slot])
        self.assertEqual(self.run_check()["slots"][0]["status"], "review_layer")
        layers.write(self.route_path,dict(schema=2,routes={"c"*64:self.route},plates={}))
        self.assertEqual(self.run_check()["slots"][0]["status"], "missing_plate")
        layers.write(self.route_path,dict(schema=2,routes={"c"*64:self.route},plates=self.plates))
        row = self.run_check()["slots"][0]
        self.assertEqual(row["status"], "registered")
        self.assertFalse(row["observed_on_screen"])
        self.assertEqual(self.run_check([dict(url=self.url, original_sha256="f"*64)])["slots"][0]["status"], "source_conflict")
        for change, expected in [(dict(revision="2606162000"), "changed_source"),
                                 (dict(observedGpu="f"*64), "gpu_unbound"), (dict(labels=[]), "empty_layer")]:
            layers.write(self.route_path,dict(schema=2,routes={"c"*64:dict(self.route,**change)},plates={}))
            self.assertEqual(self.run_check()["slots"][0]["status"], expected)
