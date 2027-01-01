import hashlib
import json
import tempfile
import unittest
from pathlib import Path

from crawler import community_roster as roster
from crawler import source_inventory as inv
from crawler.compare_sources import compare


class SourceTests(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.root = Path(work.name)

    def put(self, name, body):
        path = self.root / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(body if isinstance(body, str) else json.dumps(body), encoding="utf8")
        return path

    def test_json_only(self):
        self.assertEqual(roster.assignment("window.__A__ = [1];", "A"), [1])
        for text in ["window.__A__ = log(1);", "window.__A__ = []; alert(1)", "X = [];"]:
            with self.assertRaises(ValueError):
                roster.assignment(text, "A")
        self.assertEqual(roster.array('const rows = [\n[2,"x"],\n];', 'rows'), [[2, 'x']])
        with self.assertRaises(ValueError):
            roster.unique([[1],[1]], 0)

    def test_ids_and_hash(self):
        def table(filename, key, value):
            return self.put(filename+'.js', 'window.__'+key+'__ = '+json.dumps(value)+';')
        cards = [{"no":1,"Jname":"A（B）"},{"no":2,"Jname":"Z"}]
        skills = [{"no":2,"id":"z","game_id":1111,"Jname":"Z"},
                  {"no":1,"id":"a","game_id":1615,"Jname":"A(B)"}]
        table('characters','CHAR_DB',{"characters":cards})
        table('profiles','UR_PROFILES',[{"id":"a","copyPending":3}])
        table('taglines','UR_TAGLINES',{})
        table('skills','UR_SKILLS',skills)
        self.put('character-stats.js','const rows = [\n[1],\n];')
        self.put('equipment.js','const urEquipment = [\n[1,"a","b"],\n];')
        first = roster.load(self.root)["cards"][0]
        self.assertEqual(first["game_id"], "1615")
        self.assertTrue(first["provisional"])
        skills[0]["game_id"] = 1615
        table('skills','UR_SKILLS',skills)
        self.assertEqual([x["game_id"] for x in roster.load(self.root)["cards"]], [None,None])
        self.put("snapshot.json", {"characters.js":{"sha256":"0"*64}})
        with self.assertRaises(ValueError):
            roster.load(self.root)

    def test_split_app_cache(self):
        a = self.put("orig/img/mloginbonus/window_187","background")
        b = self.put("mod/img/mloginbonus/window_187","logo")
        index = self.root/"device"
        inv.index_device([a.parents[1],b.parents[1]],index)
        rows = inv.read_device(index)
        self.assertEqual(len(set(rows["img/mloginbonus/window_187"].values())),2)
        with self.assertRaises(FileExistsError):
            inv.index_device([a.parents[1],b.parents[1]],index)
        with self.assertRaises(ValueError):
            inv.read_device(self.put("broken","0"*64+"  "+inv.DEVICE+"/files/assets/res/img/../../escape"))

    def test_operating_paths(self):
        for path in ["img/mshop/", "img/../x","img/a/%23","img/a?user=3","img/a_v=3x"]:
            self.assertIsNone(inv.relative(inv.ORIGIN + path))
        self.assertIsNone(inv.relative("https://invalid.example/img/banner/asset"))
        self.assertTrue(inv.valid("img/banner/item_v=202611"))

    def test_absence_not_failure_or_alternate(self):
        urls = [inv.ORIGIN + "img/banner/item" + suffix for suffix in ["",".png","2","3"]]
        self.put("bindings/images.json",{"bindings":[]})
        self.put("translations/ko/display/gacha.json",{"routes":{}})
        self.put("authoring/ko/images/catalog.json",{"images":[]})
        self.put("local/images/index.json",[{"url":urls[0],"fetch_error":"404"},
                                           {"url":urls[2],"mode":"missing"},
                                           {"url":urls[3],"fetch_error":"timeout"}])
        self.put(inv.PROBES[0],[{"url":urls[i],"format":"plain_png","http_status":200}
                                for i in (0,1,3)])
        self.put(inv.PROBES[1],[{"url":urls[3],"http_status":404}])
        rows,_ = inv.images(self.root,self.root,None,self.root)
        self.assertEqual(len(rows),4)
        self.assertEqual(rows[0]["state"],"available_after_failure")
        self.assertEqual(rows[0]["observed_alternate"],"img/banner/item.png")
        self.assertEqual(rows[2]["state"],"missing_local")
        self.assertEqual(rows[3]["state"],"conflicting_reports")

    def test_official_only_and_book(self):
        self.put("character_ids.json",{"items":[{"character_id":i} for i in [1615,1617]]})
        self.put("catalog_names.json",{"items":[{"character_id":1615,"single_variant_label":"ルミナ(星座)"}]})
        self.put("character_names.json",{"items":[]})
        self.put("skills/snapshots/known-ids/coverage.json",{"items":[]})
        self.put("translations/ko/names.json",{})
        rows = list(roster.official_roster(self.root,self.root))
        self.assertEqual([x["name_key"] for x in rows],["review","unknown"])
        inv.merge_book(rows,[dict(endpoint="/character_book_index",character_id=1615,
                                  path_pattern="characters_book[*].chara_name",source_jp="ルミナ")])
        self.assertEqual(rows[0]["book_names"],["ルミナ"])
        self.assertFalse(rows[0]["auto_publish"])

    def test_changes(self):
        self.put("summary.json",{})
        self.put("device.jsonl",'{"path":"x","sha256":{}}\n{"path":"y"}\n')
        diff = inv.compare_previous(self.root,self.root,[],[],[
            dict(path="x",sha256={"orig":hashlib.sha256(b'x').hexdigest()})])
        self.assertEqual(diff,{"device":1})
        self.assertEqual(next(inv.lines(self.root/"changes.jsonl"))["fields"],["sha256"])

    def test_gacha_needs_correct_content_and_revision(self):
        path = "img/mgacha/1/gacha_img_1"
        self.put("authoring/ko/images/catalog.json",{"images":[]})
        layer = dict(id=11,sub=True,url=inv.ORIGIN+path,sourcePng="a",size=[5,8],rgba="b",revision="123")
        self.put("translations/ko/display/gacha.json",{"routes":{"1":layer}})
        inputs = [dict(name=path[4:]+"_"+rev,asset_id="x",width=5,height=8,
                       lane="07_unreviewed",original_sha256="a",rgba=rgba)
                  for rev,rgba in [("123","b"),("124","b"),("123","c")]]
        invfile = self.put("inventory.jsonl","\n".join(map(json.dumps,inputs)))
        assets = [dict(path=path,bindings=[],possible_cache=[path+"_123",path+"_124"])]
        result = list(inv.check_decisions(invfile,assets,self.root))
        self.assertEqual([i["state"] for i in result],["gacha_layer","inspect","inspect"])
        self.assertFalse(any(i["auto_bind"] for i in result))

    def test_parity_reports_only_related_tests(self):
        for tree in ("a","b"):
            self.put(tree+"/tools/crawler/translation_queue.py","")
        self.put("b/tools/test_translation_queue.py","")
        self.put("b/tools/test_package_lilymod.py","")
        self.put("b/tools/crawler/runtime_probe/test_probe.py","")
        parity = compare(self.root/"a",self.root/"b")
        self.assertEqual(parity["test_differences"],{"test_translation_queue.py":"missing_local",
                                                    "crawler/runtime_probe/test_probe.py":"missing_local"})
        self.assertNotIn("crawler/runtime_probe/test_probe.py", parity["differences"])
        self.assertFalse(parity["tests_aligned"])
        self.assertFalse(parity["aligned"])
