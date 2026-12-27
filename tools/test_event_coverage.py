import json
import unittest
from pathlib import Path
from tempfile import TemporaryDirectory

from crawler import event_coverage as ec
from crawler.auth_assets.contract import compact, envelope_broad


class EventCoverageTests(unittest.TestCase):
    def setUp(self):
        tmp = TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.obs = self.root / "obs"
        self.obs.mkdir()
        self.caps = self.root / "input"
        self.caps.mkdir()
        self.out = self.root / "ready"
        self.banner = ec.STATIC + "chapter/eventchapter14_banner"
        self.window = dict(start_date="2026-02-01 12:00:00", end_date="2026-02-28 11:55:00")
        self.event = dict(**self.window, quest_id=99, chapter_sub_type=8, image_name="14",
                          banner_image_url=self.banner, chapter_name="do_not_copy")
        self.slot = dict(quest_id=99, difficulty_id=1, stage_id=111, battle_max_wave=2)

    def capture(self, ep, payload, hour="04:00", key="first", selector=None):
        raw = compact(envelope_broad(ep, payload, selector, "2026-02-01T" + hour + ":00Z"))
        f = self.caps / (ep[1:] + "__" + key + ".sanitized.json")
        f.write_bytes(raw)
        return f

    def lobby(self, events=None, **kw):
        return self.capture(ec.LOBBY, {"event_quest_lobby_canvas": {
            "chapter_list": [self.event] if events is None else events}}, **kw)

    def index(self, stages=None):
        self.capture(ec.WAR, {
            "total_war_canvas": dict(**self.window, quest_list=[self.slot] if stages is None else stages,
                                     mission_category_daily=11, mission_category=22,
                                     exchange_open_flg=True, bonus_character_flg=True),
            "help": [ec.STATIC+"help/total_war_1.png"]}, selector={"quest_id": "99"})

    def audit(self, **kw):
        projection = ec.project_events([self.caps])
        ec.audit_events(self.obs, self.root, self.root, self.out, projection=projection, **kw)
        return ec.read(self.out / "event_coverage.json")

    def test_pre_open_and_stale_lobby(self):
        self.lobby(hour="01:00")
        ec.store(self.root / "news/manifests/n.json", {
            "observed_at_utc": "20260201T012030000000Z", "details": [
                {"content": {"id": 7, "type": 2, "start_date": self.window["start_date"]}}
            ]})
        before = self.audit()
        self.assertEqual(before["notices"][0]["status"], "upcoming")
        self.assertEqual(before["upcoming"][0]["quest"], 99)
        self.assertIn("recheck_news_at_noon", before["summary"]["warnings"])
        after = self.audit(as_of="2026-02-01 12:15:00")
        self.assertEqual(after["notices"][0]["status"], "rescan_lobby")
        self.assertIn("lobby_predates_noon", after["summary"]["warnings"])
        self.assertIn("total_war_index_unobserved", after["active"][0]["route_gaps"])

    def test_regular_stage_and_detail_are_distinct(self):
        self.lobby([dict(self.event,chapter_sub_type=1)])
        self.capture(ec.MAIN, {"event_quest_canvas": dict(**self.window, quest_list=[
            dict(self.slot,banner_image_url=ec.STATIC+"chapter/stage99_banner")])})
        event = self.audit()["active"][0]
        self.assertIn("stage_111", event["route_gaps"])
        self.assertIn("stage", [x["role"] for x in event["images"]])
        self.capture(ec.QUEST_DETAIL, {"quest_detail_canvas":{"quest_detail":dict(self.slot,
                     star_mission=[{"description":"example"}])}},selector={"quest_stage_id":111})
        event = self.audit()["active"][0]
        self.assertFalse(event["route_gaps"])
        self.assertEqual(event["stages"][0]["evidence"]["descriptions"],1)
        self.assertNotIn("example",str(event))

    def test_campaign_timing_is_per_screen(self):
        f = self.root/"news/manifests/test.json"
        ec.store(f, {"details":[{"content":dict(id=i,title=t,start_date="2026-02-01 05:00:00")}
                    for i,t in enumerate(["ガチャ","ログインボーナス","日課パス"],1)]})
        ec.store(self.obs/"inventory.json", {"latest_public_routes":{
            "/home_index":"2026-01-31T15:23:00Z", "/gacha_index":"2026-02-01T01:00:00Z",
            "/logbo_index":"2026-02-01T01:00:00Z"}})
        checks = {r["endpoint"]:r["state"] for r in ec.campaign_check(
                  self.obs,[f],ec.stamp("2026-02-01 12:00:00"))}
        self.assertEqual(checks["/home_index"],"predates_notice")
        self.assertEqual(checks["/gacha_index"],"observed_after_notice")
        self.assertEqual(checks["/gacha_rate"],"unobserved")
        self.assertEqual(checks["/logbo_index"],"no_bonus_art_observed")
        self.assertEqual(checks["/loginpass_index"],"unobserved")

    def test_reused_art_and_no_payload_leak(self):
        self.lobby()
        ec.store(self.root / "all.json", [{"source": "archive", "file": "img.png", "url": self.banner}])
        d = self.audit(prior=[self.root])
        self.assertNotIn("do_not_copy", str(d))
        self.assertNotIn("do_not_copy", str(ec.project_events([self.caps])))
        self.assertTrue(d["active"][0]["reused_art_id"])
        self.assertEqual(d["summary"]["archive_urls_in_use"], [self.banner])
        self.assertEqual(d["summary"]["seed_gaps"], [99])

    def test_unknown_and_incomplete_routes_are_reported(self):
        self.lobby()
        self.index()
        self.capture(ec.MISSIONS, {"mission_category_list": {"22": [{"name":"mission"}]}})
        self.capture(ec.DETAIL, {"total_war_detail": {"quest_id":99, "stage_id":111, "now_wave_boss":[{"name":"boss"}]}})
        e = self.audit()["active"][0]
        self.assertIn("exchange_unobserved", e["route_gaps"])
        self.assertIn("mission_category_unobserved_11", e["route_gaps"])
        self.assertIn("bonus_list_unobserved", e["route_gaps"])
        self.assertIn("wave_count_unverified", e["stages"][0]["gaps"])
        self.assertIn("skill_text_incomplete", e["stages"][0]["gaps"])

    def test_detail_from_a_different_event_or_window_cannot_cover_a_stage(self):
        self.lobby()
        self.index()
        self.capture(ec.DETAIL, {"total_war_detail": {"quest_id":99, "stage_id":111}}, hour="02:01")
        self.capture(ec.DETAIL, {"total_war_detail": {"quest_id":88, "stage_id":111}}, key="other")
        self.assertEqual(self.audit()["active"][0]["stages"][0]["gaps"], ["detail_unobserved"])

    def test_full_route_and_client_candidates(self):
        self.lobby()
        self.index()
        self.capture(ec.MISSIONS, {"mission_category_list": {"22": [{"name":"A"}], "11": [{"name":"B"}]}})
        self.capture(ec.SPECIAL, {"quest_id": 99, "SpecialCharacterList":[{"bonus_type":2, "value":1.5}]})
        self.capture(ec.EXCHANGE, {"exchange_canvas":{"exchange_list":[{"event_id":99,"exchange_item":[{"id":1}]}]}})
        skill = {"id":51, "ability_name":"A", "ability_set1":{"description":"B", "ability1":{"start_phase":30}}}
        boss = {"name":"boss","skill":skill,"ultimate":skill}
        self.capture(ec.DETAIL, {"total_war_detail": {"quest_id":99, "stage_id":111,
                                                        "now_wave_boss":[boss,boss],"enemy_list":[boss]}})
        d = self.audit()
        self.assertFalse(d["active"][0]["route_gaps"])
        self.assertEqual(d["summary"]["composed_candidates"], 2)
        self.assertEqual(len(d["active"][0]["categories"]), 2)
        self.assertEqual(d["active"][0]["images"][-1]["role"], "help")

    def test_pinned_selection_and_newest_lobby(self):
        f = self.lobby()
        self.lobby([], hour="04:02", key="next")
        self.assertFalse(self.audit()["active"])
        import hashlib
        ec.store(self.caps / "latest_input.json", {"sha256":{f.name:hashlib.sha256(f.read_bytes()).hexdigest()}})
        self.assertEqual(self.audit()["active"][0]["quest"],99)
        f.write_bytes(f.read_bytes() + b"\n")
        self.assertIn("projection_incomplete", self.audit()["summary"]["warnings"])

    def test_unpinned_observations_are_only_partial_evidence(self):
        row = {"endpoint":ec.WAR, "last_seen":"2026-02-01T04:30:30Z", "url":ec.STATIC+"help/1.png?revision"}
        (self.obs / "urls.jsonl").write_text(json.dumps(row))
        s = ec.audit_events(self.obs, self.root, self.root, self.out)
        self.assertEqual(s["active_events"],0)
        self.assertIn("lobby_unobserved",s["warnings"])
        self.assertNotIn("?revision", str(ec.read(self.out / "event_coverage.json")))


if __name__ == "__main__":
    unittest.main()
