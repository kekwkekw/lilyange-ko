"""Exercise the real queue on small synthetic observations without bundled game data."""
import hashlib
import json
import sys
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import patch
from crawler import translation_queue as q
from crawler.field_review import verify_split
from crawler.field_policy import private_path, quarantine
from observed_text_routes import eligible_records


class FieldReview(unittest.TestCase):
    def test_template_checks_rendered_captures(self):
        rule={"source_regex":r"報酬：(.+)","ko_format":"보상: {0}"}
        self.assertTrue(q.complete_template("報酬：100",rule))
        self.assertFalse(q.complete_template("報酬：金貨",rule))
        self.assertFalse(q.complete_template("報酬：100",dict(rule,ko_format="보상: {2}")))

    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)
        self.src = self.root / "local"
        self.official = self.root / "public"
        self.out = self.root / "draft"
        def save(f, value):
            f.parent.mkdir(parents=True,exist_ok=True)
            f.write_text(json.dumps(value) if value is not None else "", encoding="utf8")
        for name,data in {"api_dict":{}, "ui":{"기존名":"existing"}, "names":{},
                          "api_templates":[], "scenario_index":{}}.items():
            save(self.root/"translations/ko"/(name+".json"),data)
        save(self.root/"policy/observed_text_fields.json", {"fields":[]})
        save(self.root/"policy/field_roles.json", [])
        save(self.root/"review/asset_dispositions.json",{"units":[]})
        save(self.src/"scenarios/positions.jsonl",None)
        save(self.src/"obs/texts.jsonl", None)
        save(self.src/"apk/texts.json",[])
        for s in ("skills/snapshots/known-ids", "guide/snapshots/guide","boxes/snapshots/known-boxes"):
            save(self.official/s/"strings.jsonl",None)
        save(self.official/"event-special/strings.json",[])
        save(self.src/"ui-matches.json", {"기존名":"existing"})
        save(self.root/"translations/ko/display/news.json", {"translations":{"任務を1回":"sample"}})
        self.reg=SimpleNamespace(withheld={q.sha("保留")}, references={q.sha("参考")},
             excluded={q.sha("保留"),q.sha("参考")},counts={"withheld_units":1,"reference_units":1})

    def ingest(self, pairs):
        records=[dict(endpoint="/future_detail",category="live_ui",path_pattern=path,
                      source_jp=src,unsafe_extra="discard") for path,src in pairs]
        q.emit(self.src/"obs/texts.jsonl",records)
        with patch.object(q.cdn,"ReviewIndex",return_value=self.reg), \
             patch.object(q.ko_terms,"approved_pairs",return_value={"기존名":"existing"}), \
             patch.object(q.ko_terms,"Terms",return_value=SimpleNamespace(issues=lambda *args:[])):
            q.run(self.root,self.src,self.official,self.out)
        return list(q.iterrows(self.out/"field_review.jsonl")),list(q.iterrows(self.out/"translation.jsonl"))

    def test_partial_cached_ui_stays_in_translation(self):
        source="100虹星石を消費して\nガチャチケットを購入しますか？"
        (self.src/"ui-matches.json").write_text(json.dumps({source:"무지개 별석 100개를 소비하여\nガチャチケットを購入しますか？"}),encoding="utf8")
        fields,units=self.ingest([("popup.description",source)])
        self.assertEqual([x["source_jp"] for x in units],[source])
        self.assertFalse(fields[0]["ui_runtime_hit"])

    def test_unknown_fields_are_parallel_to_text(self):
        fields,units=self.ingest([("enemy[].name","同一"),("boss.name","同一"),("other.name","기존名")])
        self.assertEqual((len(fields),len(units),len(units[0]["contexts"])),(3,1,2))
        self.assertEqual(fields[-1]["text_status"],"reuse_check_path")
        self.assertTrue(all(not x["auto_publish"] for x in fields))
        self.assertNotIn("unsafe_extra",str(units))
        self.assertFalse(eligible_records(self.root, [dict(endpoint="/future_detail",path_pattern="boss.name",source_jp="同一")]))
        with self.assertRaises(ValueError):
            verify_split(fields,[dict(units[0],auto_publish=True)],set())

    def test_never_export_private_or_unscreened_text(self):
        fields,units=self.ingest([("users[*].name","秘密"),("npc.bioData","未確認"),
                                   ("npc.name","危険 https://example.com"),("npc.name","公式")])
        self.assertEqual([v["source_jp"] for v in units],["公式"])
        self.assertNotIn("source_jp",fields[0])
        self.assertEqual(fields[0]["text_status"],"source_type_review")
        raw="".join(p.read_text(encoding="utf8") for p in self.out.iterdir())
        for x in ["秘密","未確認","危険"]:
            self.assertNotIn(x,raw)

    def test_hold_and_reference_are_separate(self):
        fields,units=self.ingest([("boss.name","保留"),("boss.name","参考")])
        self.assertEqual((fields,units),([],[]))
        self.assertEqual(q.read(self.out/"report.json")["counts"],{"held":1,"reference_only":1})
        self.assertNotIn("参考",(self.out/"reference_only.jsonl").read_text())

    def test_notice_evidence_keeps_exact_source(self):
        fields,units=self.ingest([("mission.name","「任務」を1回")])
        self.assertEqual(units[0]["notice_match"],"objective_quotes")
        self.assertEqual(units[0]["source_jp"],"「任務」を1回")
        self.assertFalse(units[0]["translation_ko"])
        self.assertFalse(q.notice_match("「任務」を2回",{"任務を1回":"sample"},set()))

    def test_sensitive_boundary(self):
        for key in ("userProfile.name","user_list[*].name","privateMessage","guild.members[].name","playerName"):
            self.assertTrue(private_path("/home_index",key),key)
        self.assertTrue(private_path("/event_ranking","entries[*].name"))
        self.assertFalse(private_path("/snowroll_ranking","achievement_secondHalf.text"))
        self.assertTrue(quarantine("/future","quest.name","test@example.com"))
        self.assertFalse(quarantine("/future","quest.name","任務"))

if __name__=="__main__":
    unittest.main()
