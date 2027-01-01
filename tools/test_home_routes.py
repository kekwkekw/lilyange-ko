"""Offline controls for speaker-independent identity, pre-home coverage and holds."""
import unittest
from tempfile import TemporaryDirectory
from pathlib import Path
import lily_cdn as c
from crawler import home_routes as h
from crawler.auth_assets.pipeline import normalize_capture


def observation(cid=1615, n=10002, text="おはよう", cat="character_voice_lines"):
    return dict(endpoint=h.BOOK, path_pattern=h.VOICE if n != 0 else h.NAME,
                source_jp=text, category=cat, character_id=cid, info_type=n,
                record_id=c.digest([cid, n, text, cat]))


def owner(row, ko="좋은 아침", status="accepted", uid="a"):
    name = row.get("path_pattern") == h.NAME
    jp = row["source_jp"]
    rel = "authoring/ko/master/" + ("characters" if name else "character_info") + "/x.json"
    return (rel, dict(entry_id=uid, field_role="chara_name" if name else "text",
                      publication="publish", review_status=status, source_jp=jp,
                      source_sha256=c.digest(jp.encode()), translation_ko=ko))


def routes(records, entries, bindings=(), excluded=()):
    return h.plan(None, entries, bindings, records, h.roster(records, {10002}), excluded, {10002})[0]


class HomeTest(unittest.TestCase):
    def test_book_beats_catalog_even_if_only_one_variant(self):
        name = observation(n=0, text="ルミナ(星座)", cat="character_names")
        item = dict(character_id=1615, single_variant_label="ルミナ", base_portrait_labels=["ルミナ"])
        self.assertEqual(next(h.official_names([item], [name]))["state"], "conflict")
        item["single_variant_label"] = name["source_jp"]
        self.assertEqual(next(h.official_names([item], []))["state"], "candidate")
        self.assertEqual(next(h.official_names([item], [name]))["state"], "confirmed")
        item["variant_event_labels"] = ["別名"]
        self.assertEqual(next(h.official_names([item], []))["state"], "conflict")
        self.assertFalse(list(h.official_names([dict(character_id=1615, base_portrait_labels=["ルミナ"])], [])))

    def test_name_is_not_inferred_from_base(self):
        name = observation(n=0, text="ルミナ(星座)", cat="character_names")
        base = dict(name, source_jp="ルミナ")
        self.assertFalse(routes([name], {"a":owner(base, "루미나")}))
        links = routes([name], {"a":owner(name, "루미나(성좌)")})
        self.assertEqual({r.get("path") for r in links}, {None, h.NAME, *h.paths(0)})

    def test_variant_only_needs_explicit_approval_and_never_creates_book_data(self):
        variant = h.variant_record(1615, "ルミナ(星座)")
        a = owner(dict(variant,path_pattern=h.NAME), "루미나(성좌)")
        self.assertFalse(routes([variant], {"a":a}))
        a[1]["observation_refs"] = [variant["record_id"]]
        self.assertEqual([r["kind"] for r in routes([variant], {"a":a})], ["name"])
        self.assertFalse(routes([variant, h.variant_record(1615, "ルミナ")], {"a":a}))
        self.assertFalse(routes([variant, observation(n=0,text="別名",cat="character_names")], {"a":a}))

    def test_legacy_category_needs_matching_owner_and_path(self):
        row = observation(cat="character_voice_lines_1615")
        entries = {"a":owner(row)}
        links = routes([row], entries)
        self.assertEqual({r["path"] for r in links}, {h.VOICE, *h.paths(10002)})
        self.assertFalse(routes([row], entries, links))
        for bad in (dict(row, character_id=1616), dict(row, endpoint="/user_state"),
                    dict(row, path_pattern="album_list[*].word"), dict(row, info_type=10007)):
            self.assertFalse(routes([bad], entries))

    def test_number_recovery_and_wildcard_scope(self):
        old = observation(n=None, cat="character_info")
        entries = {"a":owner(old)}
        self.assertFalse(routes([old], entries))
        self.assertEqual(len(routes([old, observation()], entries)), 3)
        witness = dict(old, endpoint=h.HOME, path_pattern=h.paths(None)[0], info_type=19999)
        self.assertFalse(routes([old, dict(witness,character_id=1616)], entries))
        self.assertFalse(routes([old, dict(witness,source_jp="別")], entries))
        self.assertEqual({r["path"] for r in routes([old,witness],entries)}, set(h.paths(None)))
        self.assertFalse(routes([old, witness, observation(n=10007)],entries))
        self.assertEqual(len(routes([observation(), witness], entries)), 5)

    def test_held_provisional_and_conflicting_never_authorize(self):
        r = observation()
        a = owner(r)
        self.assertFalse(routes([r], {"a":a}, excluded={a[1]["source_sha256"]}))
        self.assertFalse(routes([r], {"a":owner(r,status="project_provisional")}))
        self.assertFalse(routes([r], {"a":a, "b":owner(r, "안녕",uid="b")}))
        with self.assertRaises(ValueError):
            h.roster([r, observation(text="違う")], {10002})

    def test_slot_guards_and_incomplete_crawl(self):
        r = observation()
        slots = h.roster([r], {10002})
        self.assertEqual(h.roster([], {10002}, slots), slots)
        for rows in ([], [dict(r,source_jp="変更")], [dict(r,character_id=2)]):
            with self.assertRaises(ValueError):
                h.sources(rows,slots,{10002})
        checked = h.sources([r], slots, {10002})
        api = {h.BOOK:{h.VOICE:{r["source_jp"]:"안녕"}}}
        self.assertEqual(len(h.validate(checked,{10002},{},api,set())),3)
        api[h.HOME] = {p:{r["source_jp"]:"안녕"} for p in h.paths(10002)}
        self.assertEqual(len(h.validate(checked,{10002},{},api,set())),1)
        api[h.HOME][h.paths(None)[0]] = {r["source_jp"]:"다른 번역"}
        self.assertEqual(len(h.validate(checked,{10002},{},api,set())),2)

    def test_home_uses_target_id_only_in_speech_lists(self):
        item = dict(target_id=1615, text={"10002":"おはよう"})
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            capture = dict(endpoint=h.HOME, broad=True, selectors={}, input_sha256="0"*64,
                           payload={"home_canvas":{k:[item] for k in h.LISTS}})
            records,_ = normalize_capture(capture)
            speech = [r for r in records if r["path_pattern"] in h.paths(None)]
            self.assertEqual(len(speech),2)
            self.assertTrue(all((x["character_id"],x["info_type"])==(1615,10002) for x in speech))
            self.assertFalse(h.codes_for(root))
