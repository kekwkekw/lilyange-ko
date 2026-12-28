import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from crawler import client_text as c, source_inventory as inv, catalog_links


class ClientTextTests(unittest.TestCase):
    def test_partial_values_do_not_cover_ui_or_examples(self):
        from unittest.mock import patch
        with TemporaryDirectory() as tmp:
            root=Path(tmp)
            source="価格\n購入しますか？"
            fmt="あと{0}日"
            refs=[{"kind":"literal","origin":"apk_code"}]
            entries={source:refs,fmt:refs}
            hits={source:"가격\n購入しますか？","あと1日":"1일 남음","あと27日":"27일 残り"}
            with patch.object(c,"lookup_set",return_value=(set(),set())), \
                 patch.object(c.inv,"read",side_effect=lambda p:{"non_display":[]} if "review_text" in p.name else {}):
                results={x["source_jp"]:x for x in c.cases(entries,hits,root,root,None)}
            self.assertEqual(results[source]["status"],"review")
            self.assertEqual(c.pattern_result(results[fmt]),"예시 일부 일치")
            self.assertFalse(c.complete_ui(source,"<b>가격</b> ﾁｹｯﾄ"))
            self.assertTrue(c.complete_ui(source,"<b>가격</b>\n구매할까요?"))

    def test_local_bridge_never_assumes_equivalence(self):
        web={"local_keys":[("a","text"),("a","text"),("b","image")]}
        apk={"local_keys":[["a","text"],["b","font"]]}
        match=catalog_links.compare_local(web,apk)
        self.assertEqual(match["matching_keys"],1)
        self.assertEqual(match["web_only"],[("b","image")])
        self.assertFalse(match["byte_equivalence"])
        with TemporaryDirectory() as tmp:
            root=Path(tmp)
            folder=root/"streaming/catalogs/old/raw"
            folder.mkdir(parents=True)
            (folder/"old.json").write_text("unverified")
            (root/"streaming/streaming_inventory.json").write_text(json.dumps(
                {"source_files":[dict(status="DOWNLOADED",url="path/catalog.json",sha256="other")]}))
            self.assertEqual(catalog_links.web_bootstrap(root)["state"],"unverified_or_multiple")

    def test_renamed_bundle_and_missing_dependencies(self):
        embedded={"links":[dict(key="ui",type="prefab",bundles=["old"])]}
        new=dict(key="ui",type="prefab",bundles=["now","shader"])
        def checked(links,acquired,scanned):
            return next(catalog_links.compare(embedded,{"links":links},set(acquired),set(scanned)))
        self.assertEqual(checked([dict(new,type="tex")],[],[])["state"],"unknown_key")
        self.assertEqual(checked([new,dict(new,bundles=["duplicate"])],[],[])["state"],"ambiguous")
        self.assertEqual(checked([new],["now"],["now"])["state"],"missing_content")
        self.assertEqual(checked([new],new["bundles"],["now"])["state"],"text_not_checked")
        ok=checked([new],new["bundles"],new["bundles"])
        self.assertEqual(ok["state"],"current_bundle_scanned")
        self.assertFalse(ok["same_bundle"] or ok["byte_equivalence"])

    def test_subsets_and_mixed_samples(self):
        row=dict(review="unclassified",origins=["apk_code"],source_jp="1分未満")
        self.assertTrue(c.short_signal(row))
        self.assertFalse(c.short_signal(dict(row,review="technical")))
        self.assertEqual(c.pattern_result(dict(review="format",format_samples=[dict(hit=True),dict(hit=False)])),
                         "예시 일부 일치")

    def test_hints_do_not_assume_display(self):
        self.assertEqual(c.review_kind("交換所にアイテムが存在しません",{"literal"}),"message")
        self.assertEqual(c.review_kind("収穫ボタンを押す",{"untyped","editor_field"}),"authoring")
        self.assertEqual(c.review_kind("何日目",{"object_name"}),"authoring")
        self.assertEqual(c.review_kind("ここにセリフ",{"label"}),"sample")
        self.assertEqual(c.review_kind("あと{0}日",{"literal"}),"format")

    def test_specimens_are_not_source_text(self):
        self.assertEqual(c.examples("あと{0}日"),["あと1日","あと27日"])
        self.assertEqual(c.examples("期間：yyyy年 MM月 dd日 HH:mm"),["期間：2026年 12月 28日 16:12"])
        self.assertEqual(c.examples("操作{操作説明}"),[])
        self.assertEqual(c.examples("単純な文字列"),[])

    def test_streaming_manifest_hash_not_url_hash(self):
        from hashlib import sha256
        from unittest.mock import patch
        from collections import Counter
        with TemporaryDirectory() as tmp:
            r=Path(tmp); s=r/"support/runs/support-01"
            p=s/"streaming/files/raw/url_hash.bundle"
            p.parent.mkdir(parents=True); p.write_bytes(b"data")
            manifest={"stages":{"streaming":{"artifacts":[dict(destination="old/"+p.name,
                            sha256=sha256(b"data").hexdigest())]}}}
            (s/"manifest.json").write_text(json.dumps(manifest))
            with patch.object(c.unity,"inspect_bytes",return_value={"rows":[]}) as inspect:
                status=Counter()
                list(c.inputs(r,r,r,status))
                self.assertEqual(status["streaming_scanned"],1)
                p.write_bytes(b"different")
                list(c.inputs(r,r,r,status))
                self.assertEqual(status["streaming_unverified"],1)
                self.assertEqual(inspect.call_count,1)
