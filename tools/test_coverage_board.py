from pathlib import Path
from tempfile import TemporaryDirectory
import json
import unittest

from crawler import capture_receipts as rc, coverage_board as board, source_inventory as inv
from crawler import source_acquisition as ac, intake_sources as intake, source_delta


class CoverageTests(unittest.TestCase):
    def setUp(self):
        work=TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.r=Path(work.name)

    def test_unobserved_is_not_zero_display_work(self):
        self.assertIsNone(board.display_checks(self.r)["gacha"])
        (self.r/"gacha_layers.json").write_text(json.dumps(dict(summary=dict(slots=10,pending=4))))
        (self.r/"home_ads.json").write_text(json.dumps(dict(summary=dict(observed=16,popup_checks=2))))
        self.assertEqual(board.display_checks(self.r),dict(gacha=4,popup=2,home_issues=[]))

    def test_identity_without_redating(self):
        log="[10:44:30] [LILY-CAPTURE] Saved broad /character_book_index ("+"a"*12+", 2)"
        name="character_book_index__"+"1"*64+"__"+"a"*64+".sanitized.json"
        (self.r/name).write_text(json.dumps(dict(endpoint="/character_book_index",
             sanitized_sha256="a"*64,captured_at_utc="prior",payload={})))
        rows=list(rc.match(log,[name],[name]))
        self.assertEqual(rows[0]["disposition"],"reobserved")
        self.assertEqual(rc.summarize(rows,self.r)[0]["original_utc"],"prior")
        self.assertEqual(next(rc.match(log,[name,name.replace("1"*64,"2"*64)],[]))["disposition"],"ambiguous")
        self.assertFalse(list(rc.match(log.replace("character_book_index","login"),[name],[])))

    def test_album_index_is_not_an_id(self):
        src=dict(album_list=[dict(word="w",cv="x",unique_user="p")],chara_list=[])
        rows=list(rc.album_rows(src))
        self.assertEqual([x["field"] for x in rows],["word","cv"])
        self.assertIsNone(rows[0]["game_id"])
        src["chara_list"]=[dict(id=1613)]
        matched=next(rc.album_rows(src))
        self.assertEqual(matched["game_id"],"1613")
        self.assertFalse(matched["auto_bind"])

    def test_merge_only_selected_screen_files(self):
        from hashlib import sha256
        digest="a"*64
        name="quest_index__"+"1"*64+"__"+digest+".sanitized.json"
        data=json.dumps({"endpoint":"/quest_index","sanitized_sha256":digest,
                         "payload":{},"captured_at_utc":"old"}).encode()
        (self.r/name).write_bytes(data)
        receipt=dict(endpoint="/quest_index",mode="broad",digest_prefix=digest[:12],
                     disposition="reobserved",time_local="12:30:00",account="omit")
        ac.write(self.r/"receipts.json",[receipt])
        got=list(rc.merged([self.r]))[0]
        self.assertNotIn("account",got)
        self.assertEqual((got["original_utc"],got["input_sha256"]),("old",sha256(data).hexdigest()))
        ac.write(self.r/"latest_input.json",{"sha256":{}})
        self.assertEqual(list(rc.merged([self.r]))[0]["disposition"],"missing")

    def test_item_labels_are_not_player_records_or_ui_strings(self):
        payload={"character_index_canvas":{"user_accounting_item_list":[
            {"item_id":123456,"num":22,"get_from":[{"type":"ショップ","is_open":True},
                 {"type":"交換所","is_open":False}],"use_for":[{"type":"BOXガチャ"}]},
            {"get_from":[{"type":"ショップ"},None],"use_for":[{"type":"https://invalid"}]},
            None]}}
        self.assertEqual(list(rc.item_groups(payload)),
                         [("get_from",("ショップ","交換所")),("use_for",("BOXガチャ",))])
        self.assertFalse(list(rc.item_groups({})))

    def test_stage_identity_and_detail_are_independent(self):
        d=dict(quest_type=1,story_id=0,stage_name="イベントステージ1",quest_id=2191,
               difficulty_id=1,stage_id=21911001)
        payload={"event_quest_canvas":{"quest_list":[d,dict(d,story_id=1),
                 dict(d,quest_id=2188,stage_id=21881001)]}}
        rows=list(rc.stages("event_quest_main_index",payload))
        self.assertEqual(len(rows),2)
        info={"quest_detail_canvas":{"quest_detail":dict(d,enemy_list=[],drop_set=[])}}
        combined=rows+[dict(r,input_sha256="test") for r in rc.stages("quest_detail",info)]
        first=list(board.quest_board(combined))
        self.assertEqual([r["detail_observed"] for r in first],[False,True])
        again=list(board.quest_board(rows,first))
        self.assertTrue(again[1]["past_detail"])
        self.assertFalse(again[1]["detail_observed"])

    def test_open_before_locked_and_linked_by_full_key(self):
        import csv
        row=dict(quest_id=2,difficulty_id=1,stage_id=7,stage_name="例",star_ids=[],endpoint="/quest_index")
        inv.dump(self.r/"quest_links.jsonl",[dict(key=[2,1,7],state="locked",prerequisite_ids=[5,4]),
                                           dict(key=[2,2,7],state="open")])
        quests=list(board.quest_board([row,dict(row,difficulty_id=2)]))
        board.quest_plan(self.r,quests,[],False)
        with (self.r/"quest_followup.csv").open(encoding="utf-8-sig") as f:
            self.assertEqual([x[-2:] for x in list(csv.reader(f))[1:]],[["open",""],["locked","4 → 5"]])

    def test_quest_plan_preserves_proof_through_skipped_windows(self):
        stage=dict(quest_id=101,stage_id=1011001,difficulty_id=1,stage_name="1-1",star_ids=[1,1050])
        row=dict(stage,endpoint="/quest_index")
        hit=dict(stage,endpoint="/quest_detail",enemies=True,drops=True,input_sha256="aa")
        def advance(current):
            history=list(inv.lines(self.r/"quest_history.jsonl"))
            quests=list(board.quest_board(current,history))
            return board.quest_plan(self.r,quests,history,bool(history))
        self.assertEqual(advance([row,hit]),{"observed":1})
        self.assertEqual(advance([]),{})
        self.assertEqual(advance([row]),{"past_only":1})
        changed=dict(row,star_ids=[1,1060])
        new=dict(row,difficulty_id=2,stage_name="=new")
        self.assertEqual(advance([changed,new]),{"changed_since_detail":1,"first_in_index":1})
        self.assertIn("'=new",(self.r/"quest_followup.csv").read_text("utf-8-sig"))
        self.assertEqual(advance([changed,new]),{"changed_since_detail":1,"need_detail":1})
        self.assertEqual(next(inv.lines(self.r/"quest_history.jsonl"))["last_evidence"],["aa"])
        self.assertEqual(advance([changed,dict(hit,star_ids=[1,1060])]),{"observed":1})
        self.assertEqual(advance([changed]),{"past_only":1})
        self.assertEqual(advance([dict(changed,content_refs={"enemy_set":101})]),
                         {"changed_since_detail":1})

    def test_mission_logo_uses_referenced_chapter_even_when_ocr_empty(self):
        src=self.r/"local/obs"
        dst=self.r/"ready/Sources"
        img=self.r/"ready/Images"
        for p in (src,dst,img):
            p.mkdir(parents=True)
        path="img/chapter/chapter2073_minilogo"
        inv.dump(src/"mission_logos.jsonl",[dict(path=path,mission_id=2190)])
        inv.dump(dst/"images.jsonl",[dict(path=path,previous_sha256=["source"])])
        inv.dump(img/"inventory.jsonl",[dict(original_sha256="source",asset_id="logo",lane="06_review",jchars=0)])
        counts=source_delta.current_logos(self.r,self.r/"ready")
        self.assertEqual(counts,{"inspect":1})
        row=next(inv.lines(dst/"logo_review.jsonl"))
        self.assertEqual((row["path"],row["mission_ids"]),(path,[2190]))
        self.assertEqual(row["matches"][0]["ocr_japanese"],0)
        self.assertFalse(row["auto_bind"])

    def test_book_observation_does_not_exclude_other_flags(self):
        slots=dict(commands=200,covered=200,skills=88,exact=88)
        ahead=dict(id="1615",jp="sample",ko="",current=[],book=[],slots=slots,screens=[])
        seen=dict(ahead,id="1613",ko="ko",current=["/character_book_index label"],book=["label"])
        before=[dict(id="1615")]
        report=board.highlights([ahead,seen],before,[dict(change="source_changed",slot="story/chara1613_101/50:1")])
        self.assertEqual(ahead["flags"],["ahead","review","missing"])
        self.assertEqual(seen["flags"],["added","book_seen","changed"])
        self.assertEqual(report["counts"]["added"],1)

    def test_replay_and_separate_changes(self):
        slots={"skill/1":{("ai","ko")},"book/2":{("b",None)}}
        board.index_fields(self.r,slots,None)
        out=self.r/"second"
        out.mkdir()
        self.assertFalse(board.index_fields(out,slots,self.r)["changes"])
        new={"skill/1":{("ai","ko2")},"book/2":{("c",None)}}
        self.assertEqual(board.index_fields(out,new,self.r)["changes"],{
            "skill cdn_changed":1,"book source_changed":1})

    def test_current_urls_and_historical_restore(self):
        current=self.r/"local/obs"
        current.mkdir(parents=True)
        old=self.r/"prior"
        old.mkdir()
        key="img/mshop/shopset1.png"
        inv.dump(old/"images.jsonl",[dict(path=key,state="bound"),dict(path="img/mshop/other.png",state="fetch_failed")])
        inv.dump(current/"urls.jsonl",[dict(url=inv.ORIGIN+key,first_seen="f",last_seen="l"),
            dict(url="https://invalid.example/img/news/x.png"),dict(url=inv.ORIGIN+"img/banner/value")])
        intake.merge_observations(current)
        plan={x["path"]:x["plan"] for x in ac.candidates(self.r,None,old)}
        self.assertEqual(plan,{key:"fetch","img/banner/value":"local_reference",
                               "img/mshop/other.png":"previous_failure"})
        for p in ("img/../p.png","img/news/a.png?url=other","img/b/x"):
            with self.assertRaises(ValueError):
                ac.public_png(inv.ORIGIN+p)

    def test_image_metrics_distinguish_bytes_from_pixels(self):
        root=self.r/"local/images"
        root.mkdir(parents=True)
        inv.dump(root/"history.jsonl",[dict(path="img/example/a.png",sha256="a",size=[1,2],rgba="p")])
        rows=[dict(url=inv.ORIGIN+"img/example/"+h+".png",mode="live",file=h,
                   original_sha256=h,width=1,height=height,rgba="p") for h,height in [("b",2),("c",3)]]
        ac.write(root/"index.json",rows)
        stats=source_delta.image_comparison(self.r,self.r,None)
        self.assertEqual(stats["new_pixels"],1)
        self.assertEqual(stats["states"]["same_pixels"],1)

    def test_names_preserve_unknowns(self):
        self.assertEqual(board.name_source({"variants":["ルミナ(星座)"]}),"후보")
        self.assertEqual(board.name_source({"variants":["b"],"book_names":["c"]}),"도감")
        self.assertEqual(board.name_source({"variants":[]}),"라벨 없음")
