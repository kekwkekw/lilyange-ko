import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from crawler import ui_consumers as ui, client_text


class Consumers(unittest.TestCase):
    def test_signal(self):
        for source in ("Hストーリー①をホーム設定可能","Hストーリー②をホーム設定可能","まわす","まわさない",
                       "割る","割らない","撃つ","撃たない","サーバーエラー","クリック配置","ドラッグ配置",
                       "読み込み中…","（名前なし）"):
            self.assertEqual(ui.classify(source,"unclassified",[]),"wording",source)
        self.assertEqual(ui.classify("サーバーエラー","technical",["NetworkManager$$ShowError"]),"other")
        self.assertEqual(ui.classify("割る","unclassified",["HomeProfileChangeWindow$$.cctor"]),"internal")

    def test_exact_identity_and_guards(self):
        with TemporaryDirectory() as d:
            dest=Path(d)
            src=dest/"refs.jsonl"
            record=dict(source_file="a"*64,index=12,source_sha256="b"*64,methods=["Dummy$$SetButton"])
            src.write_text(json.dumps(record))
            def run(status="review",**change):
                row=dict(source_jp="開く",source_sha256="b"*64,review="unclassified",status=status,
                         references=[dict(source_file="a"*64,index=12,origin="apk_code")],origins=["apk_code"])
                row["references"][0].update(change)
                out=ui.report([row],src,dest)
                self.assertEqual(row["status"],status)
                return out, row
            out,row=run()
            self.assertEqual(out["matched"],1)
            self.assertTrue(client_text.short_signal(row))
            for change in (dict(source_file="c"*64),dict(index=8),dict(origin="web_code")):
                self.assertEqual(run(**change)[0]["candidates"],0)
            for status in ("withheld","non_display","reference","already_queued","story_guard","ui_hit"):
                self.assertEqual(run(status)[0]["candidates"],0)
            src.write_text(json.dumps(record)+"\n"+json.dumps(dict(record,methods=["Other"])))
            with self.assertRaises(ValueError):
                ui.load(src)
