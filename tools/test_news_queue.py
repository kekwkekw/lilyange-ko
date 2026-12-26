import json
from hashlib import sha256
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from crawler.news_queue import audit_news


def dump(file, data):
    file.parent.mkdir(parents=True, exist_ok=True)
    file.write_text(json.dumps(data, ensure_ascii=False), encoding="utf8")


def digest(s):
    return sha256(s.encode("utf8")).hexdigest()


class NoticeQueueTests(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.out = self.root / "Text/02_review"
        self.display = self.root / "translations/ko/display/news.json"

    def snapshot(self, day, ident, body, extra=(), wrong_id=False, tamper=False):
        folder = self.root / str(day)
        raw = json.dumps(dict(id=ident + int(wrong_id), title="TITLE", message=body))
        h = digest(raw)
        path = folder / "news/raw" / (h + ".bin")
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(raw + (" " if tamper else ""), encoding="utf8")
        url = "https://lilyange.saikyo.biz/gadget_news_detail/"
        dump(folder / "news/manifests/file.json", dict(
            observed_at_utc=f"2026-12-{day:02}T01:02:03Z",
            declared_details=[dict(url=url + str(n)) for n in (ident, *extra)],
            details=[dict(url=url + str(ident), outcome="parsed", raw_sha256=h)]))
        return folder, h

    def entries(self, name):
        return list(map(json.loads, (self.out / ("notice_" + name + ".jsonl")).read_bytes().splitlines()))

    def test_review_does_not_publish_or_mix_historical_revisions(self):
        old, _ = self.snapshot(1, 91, "前の状態<br>同じ")
        other, _ = self.snapshot(2, 92, "古い記事")
        latest, _ = self.snapshot(3, 91, "今月<br>同じ<br>同じ", extra=[92])
        result = audit_news(latest, self.root, self.root, prior=[other, old])
        self.assertEqual((result["pending"],result["history_only"]),(2,2))
        self.assertEqual(result["latest_menu_prior_only"],1)
        self.assertEqual(result["latest_registration_needed"],["91"])
        self.assertEqual({r["source_jp"] for r in self.entries("history")},{"前の状態","古い記事"})
        row = next(r for r in self.entries("pending") if r["source_jp"] == "同じ")
        self.assertEqual([x["position"] for x in row["contexts"]],[3,5,3])
        self.assertFalse(row["automatic_publish"])

    def test_reject_wrong_id_and_hash(self):
        bad, _ = self.snapshot(1, 20, "偽", wrong_id=True)
        newer, _ = self.snapshot(2, 21, "偽", tamper=True)
        result = audit_news(newer, self.root, self.root, prior=[bad])
        self.assertEqual((result["verified_chunks"],result["pending"]), (0,0))
        self.assertTrue({"hash_mismatch","article_id_mismatch"} <= {x["reason"] for x in self.entries("issues")})

    def test_missing_latest_must_not_promote_an_old_snapshot(self):
        old, _ = self.snapshot(1, 71, "古い記事")
        result = audit_news(self.root/"missing", self.root, self.root, prior=[old])
        self.assertEqual((result["pending"],result["history_only"]),(0,1))
        self.assertEqual(self.entries("issues"), [{"reason":"news_unobserved"}])

    def test_held_and_reference_text_stays_out(self):
        newest, _ = self.snapshot(3, 25, "禁止<br>参考<br>対象")
        review = self.root / "review"
        dump(review / "withheld_units.jsonl", {"id":"held"})
        dump(review / "reference_units.jsonl", {"id":"ref"})
        (review/"source_decisions.jsonl").write_text("\n".join(
            json.dumps(dict(unit_ids=[u],source_sha256=digest(text))) for u,text in [("held","禁止"),("ref","参考")]))
        summary = audit_news(newest, self.root, self.root)
        self.assertEqual(summary["excluded_occurrences"],{"withheld_source":1,"reference_only":1})
        self.assertEqual([x["source_jp"] for x in self.entries("pending")],["対象"])
        for f in self.out.glob("notice_*"):
            self.assertNotRegex(f.read_text("utf8"),"禁止|参考")

    def test_cdn_coverage_and_node_registry_are_checked_independently(self):
        newest, h = self.snapshot(3, 5, "内容")
        dump(self.display, dict(translations={"内容":"existing"}, articles={}))
        self.assertEqual(audit_news(newest,self.root,self.root)["latest_registration_needed"], ["5"])
        dump(self.display, dict(articles={"5":dict(title="TITLE",sequence=["内容"],raw=h)}))
        summary = audit_news(newest,self.root,self.root)
        self.assertEqual(summary["pending"],1)
        self.assertEqual(summary["latest_registration_needed"],[])

    def test_image_links_are_reference_only_and_off_origin_rejected(self):
        newest, _ = self.snapshot(3,5,'<img src="https://lilyange.webaccel.saikyo.biz/img/news/1.png">'
                                      '<img src="https://example.test/secret">')
        summary = audit_news(newest,self.root,self.root)
        self.assertEqual(summary["issues"],1)
        self.assertEqual(summary["image_reference_urls"],1)
        self.assertTrue(self.entries("images")[0]["reference_only"])
        for f in self.out.glob("notice_*"):
            self.assertNotIn("secret",f.read_text("utf8"))


if __name__ == "__main__":
    unittest.main()
