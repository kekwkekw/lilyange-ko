import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from crawler import quest_links as q, source_inventory as inv, snapshot_evidence


def stage(k=1,role="list",**overrides):
    row=dict(quest_id=5001,difficulty_id=1,stage_id=k,stage_name=str(k),starmission_id1=1,
             enemy_set=k,first_reward=2,drop_reward=73,story_id=0,release_flg=False,
             star_mission=[dict(id=1,description="条件")],enemy_list=[dict(id=k,name="敵")],
             drop_set=[dict(item_type=1,item_id=2,name="ドロップ")],
             prize_set=[dict(item_type=2,item_id=2,name="報酬")])
    row.update(overrides)
    return dict(q.stage(row,role),endpoint="/quest_detail" if role=="detail" else "/quest_index",
                input_sha256=str(k)*64)


class QuestLinksTests(unittest.TestCase):
    def test_locked_behind_story_is_one_frontier(self):
        import csv
        with TemporaryDirectory() as tmp:
            dest=Path(tmp)
            inv.dump(dest/"quest_evidence.jsonl",[stage(1,release_flg=True),
                      stage(2,story_id=9,conditions_id=1),stage(3,conditions_id=2)])
            inv.dump(dest/"positions.jsonl",[dict(script=9,status="covered")])
            q.build(dest,dest,dest/"positions.jsonl",dest,dest)
            with (dest/"quest_frontier.csv").open(encoding="utf-8-sig") as f:
                self.assertEqual(list(csv.reader(f))[1:], [["1","1","2","1","1","1"]])

    def test_star_and_drop_are_not_a_stage_hit(self):
        rows,_,_=q.catalog([stage(2),stage(1,"detail")],[])
        r=rows[0]
        self.assertEqual(r["stars"][0]["payload"],"条件")
        self.assertEqual(r["drops"]["state"],"current_id")
        self.assertEqual(r["enemies"]["state"],"unknown")
        self.assertFalse(r["detail_observed"] or r["auto_bind"])

    def test_different_difficulty_and_no_reference(self):
        for kwargs,expected in [({"difficulty_id":2},"unknown"),({"drop_reward":0},"no_ref")]:
            r=q.catalog([stage(2,**kwargs),stage(1,"detail")],[])[0][0]
            self.assertEqual(r["drops"]["state"],expected)

    def test_conflicting_item_type_and_star_text(self):
        left=stage(1,"detail")
        right=stage(2,"detail",drop_set=[dict(item_id=2,item_type=5,name="ドロップ")],
                    star_mission=[dict(id=1,description="別")])
        r=q.catalog([stage(3),left],[right])[0][0]
        self.assertEqual(r["stars"][0]["state"],"conflict")
        self.assertEqual(r["drops"]["state"],"conflict")
        self.assertNotIn("payload",r["drops"])

    def test_same_stage_changed_ref_and_past_only(self):
        r=q.catalog([stage(2)],[stage(2,"detail")])[0][0]
        self.assertTrue(r["matched_history"])
        self.assertFalse(r["detail_observed"])
        r=q.catalog([stage(2,enemy_set=5)],[stage(2,"detail")])[0][0]
        self.assertFalse(r["matched_history"])
        self.assertEqual(r["enemies"]["state"],"unknown")

    def test_excludes_irrelevant_history(self):
        lobby=dict(role="lobby",tower=5001,opened=False,title="塔",input_sha256="old")
        rows,towers,_=q.catalog([lobby],[stage(2),stage(5,quest_id=2020)])
        self.assertEqual(len(rows),1)
        self.assertEqual(rows[0]["state"],"history_list")
        self.assertEqual(towers[0]["current_list"],0)
        self.assertEqual(towers[0]["detail"],0)
        self.assertEqual(towers[0]["history_detail"],0)

    def test_chain_through_story_and_cycle(self):
        one=stage(1,release_flg=True)
        two=stage(2,story_id=40011,conditions_id=1,conditions_name="1")
        three=stage(3,conditions_id=2,conditions_name="2")
        r=q.catalog([one,two,three],[])[0][-1]
        self.assertEqual((r["prerequisite_state"],r["prerequisite_ids"]),("open_frontier",[2,1]))
        one.update(opened=False,requires=3)
        self.assertEqual(q.catalog([one,two,three],[])[0][-1]["prerequisite_state"],"cycle")
        three["requires_label"]="not the same stage"
        self.assertEqual(q.catalog([one,two,three],[])[0][-1]["prerequisite_state"],"label_changed")

    def test_no_implicit_identity_or_pii(self):
        payload={"quest_preparation_canvas":dict(chapter_quest=[dict(quest_id=2,difficulty_id=1,
                 stage_id=5,enemy_set=8,user_quest={"name":"private"})],user_party_list=["private"],
                 enemy_group_set=[dict(set_id=9,enemy_group=[dict(enemy_id=8,enemy=dict(id=8))])])}
        self.assertFalse(list(q.project("quest_preparation",payload)))
        wave=payload["quest_preparation_canvas"]["enemy_group_set"][0]
        wave["set_id"]=8
        wave["enemy_group"][0]["enemy"].update(name="敵",secret="private")
        result=list(q.project("quest_preparation",payload))
        self.assertEqual(result[0]["enemies"][0][0],8)
        self.assertNotIn("private",str(result))
        wave["enemy_group"][0]["enemy_id"]=3
        self.assertFalse(list(q.project("quest_preparation",payload)))

    def test_replay_cannot_silently_switch_inputs(self):
        with TemporaryDirectory() as tmp:
            r=Path(tmp)
            (r/"obs").mkdir()
            (r/"obs/inventory.json").write_text("{}")
            snapshot_evidence.capture(r,[],[],None,r/"ep")
            snapshot_evidence.check(r,r/"ep")
            (r/"obs/inventory.json").write_text('{"other":1}')
            with self.assertRaises(ValueError):
                snapshot_evidence.check(r,r/"ep")

    def test_join_schedule_and_dont_guess(self):
        with TemporaryDirectory() as tmp:
            root=Path(tmp)
            p=root/"guide/snapshots/guide/strings.jsonl"
            p.parent.mkdir(parents=True)
            inv.dump(p, [dict(source_jp=s,json_pointer=f"/guide/7/data/{i}/text")
                       for i,s in enumerate(["・甲タワー","・乙タワー","日水土曜日に1日","・丙タワー"])])
            self.assertEqual(q.schedules(root),{"乙":"일수토"})

    def test_empty_is_not_complete(self):
        with TemporaryDirectory() as tmp:
            r=Path(tmp)
            b=q.build(r,r,r/"absent",r,r)
            self.assertEqual(b["source"],"not_supplied")
            self.assertFalse(b["auto_open"])
