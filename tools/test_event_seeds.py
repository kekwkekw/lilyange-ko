import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

from crawler import event_coverage as ec, event_seeds as seeds, field_policy
from crawler.auth_assets import carnival, contract, pipeline


class ObservedEventTests(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.stage = dict(quest_id=2193, stage_id=21932001, story_id=0,
                          stage_name="イベント", quest_type=1, battle_max_wave=1)
        self.payload = dict(carnival_canvas=dict(nameA="チーム", point_log=[dict(name="private")]),
                            event_quest_canvas=dict(quest_list=[self.stage]), user_data={"name":"private"})

    def test_exact_evidence(self):
        raw = contract.compact(contract.envelope_broad(ec.LOBBY, dict(event_quest_lobby_canvas=dict(
            chapter_list=[dict(quest_id=2193, image_name=2999)])), {}, "2027-01-01T00:00:00Z"))
        (self.root / "event_quest_lobby_index__1.sanitized.json").write_bytes(raw)
        sha = "f" * 64
        path = "/sdcard/Android/data/jp.co.fanzagames.lilyange.mod/files/assets/res/img/chapter/"
        index = self.root / "device.txt"
        index.write_text("".join(sha+"  "+path+n+"\n" for n in [
            "eventchapter2193_banner", "eventchapter2200_banner_2606161000",
            "chapter2201_banner", "eventchapter2202_banner.more", "eventchapter9000_banner"]))
        proof = self.root / "proof.json"
        data = seeds.evidence([self.root], index)
        ec.store(proof, data)
        self.assertEqual(data["events"][0]["sources"], ["device_banner", "lobby"])
        base = {"items": [{"quest_id":2192}]}
        result = seeds.extend(base, proof)
        self.assertEqual(result["observed_additions"], [2193, 2200])
        self.assertEqual(result["items"][-1]["source_sha256"], contract.digest(proof.read_bytes()))
        self.assertEqual(len(base["items"]), 1)
        self.assertEqual(len(seeds.extend(result, proof)["items"]), 3)

    def test_private_carnival_fields(self):
        approved = carnival.project(ec.CARNIVAL, self.payload)
        self.assertNotIn("private", str(approved))
        self.assertEqual(carnival.project(ec.CARNIVAL, approved), approved)
        raw = dict(endpoint=ec.CARNIVAL, payload=self.payload, selectors={}, input_sha256="a"*64)
        text, assets = pipeline.normalize_broad_capture(raw)
        self.assertIn("チーム", str(text))
        self.assertNotIn("private", str((text, assets)))
        self.assertFalse(field_policy.needs_source_check("carnival_canvas.nameA", ec.CARNIVAL))
        self.assertTrue(field_policy.needs_source_check("carnival_canvas.nameA", "/other"))
        rewards = dict(carnival_reward=dict(reward_ranking_user=[dict(name="private")],
            reward_ranking=[dict(reward_rank_text="順位", item_list=[dict(name="報酬", player="private")])]))
        clean = carnival.project("/carnival_reward", rewards)
        self.assertIn("報酬", str(clean))
        self.assertNotIn("private", str(clean))

    def test_story_evidence(self):
        story = dict(self.stage, quest_type=0, battle_max_wave=0, stage_id=219301, story_id=219301)
        partial = dict(story, stage_id=219302, story_id=219302)
        partial.pop("battle_max_wave")
        self.payload["event_quest_canvas"]["quest_list"] += [story, partial]
        row = ec._project(dict(endpoint=ec.CARNIVAL, payload=self.payload, selectors={}))
        self.assertEqual(row["story_ids"], [219301])
        self.assertEqual([r["stage"] for r in row["stages"]], [21932001,219302])
        self.assertNotIn("private", str(row))

    def test_detail_belongs_to_offer(self):
        def snap(ep, body, **sel):
            return ec._project(dict(endpoint=ep, payload=body, selectors=sel,
                                    captured_at_utc="2027-01-01T01:00:00Z"))
        offer = dict(id=503, start_date="2027-01-01 00:00:00")
        index = snap(ec.GACHA, {"gacha_canvas": {"gacha_list":[offer,dict(offer,id=502)]}})
        rate = dict(m_gacha=dict(offer,banner_url=ec.STATIC+"mgacha/1094/banner_logo?token=private"),
                    gacha_rate=dict(normal=dict(name="private")))
        detail = snap(ec.RATE, rate, gacha_id="503")
        self.assertNotIn("private", str(detail))
        self.assertEqual([x["state"] for x in ec.gacha_details([index,detail])],
                         ["observed","detail_unobserved"])
        stale = dict(detail,start="2026-01-01")
        self.assertEqual(ec.gacha_details([index,stale])[0]["state"],"detail_unobserved")
        with self.assertRaises(ValueError):
            snap(ec.RATE, rate, gacha_id="502")
