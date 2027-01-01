"""Synthetic review fixtures. Neither network nor game data is required."""
import hashlib
from pathlib import Path
import tempfile
import unittest
from crawler import image_recheck as ir


def row(**overrides):
    base = dict(source="archive", asset_id="key", url="archive", name="chapter/eventchapter2073_banner",
                width=2, height=1, rgba="0"*64, state="archive", wire_sha256="1"*64)
    return dict(base, **overrides)


class RecheckTests(unittest.TestCase):
    def test_tiny_mission_icons_override_old_ocr_but_not_exclusions(self):
        icon = row(source="apk", name="baseframe_defaulticon", state="check", url="",
                   ocr=[dict(text="Wー2", confidence=.732)], original_sha256="f"*64)
        prior = {"key": "no_japanese_seen"}
        for state in ("check", "pixel_reuse", "changed", "mapped_unconfirmed"):
            _, checks = ir.review([dict(icon, state=state)], prior)
            self.assertIn("default_icon_needs_review", checks[0]["reasons"])
        self.assertFalse(ir.review([icon], prior, excluded={"f"*64: "user"})[1])
        self.assertFalse(ir.review([dict(icon, state="same_png")], prior)[1])
        for name in ("namecard/badge161501", "namecard/badge161501_2606161000"):
            badge = row(source="device", state="check", name=name, url="")
            for state in ("check", "changed", "mapped_unconfirmed", "pixel_reuse"):
                checks = ir.review([dict(badge,state=state)], prior)[1]
                self.assertEqual(checks[0]["reasons"], ["character_badge_needs_review"])
            self.assertFalse(ir.review([dict(badge,state="same_png")], {})[1])
            self.assertFalse(ir.review([dict(badge,approved_route=True)], {})[1])
        self.assertFalse(ir.review([dict(badge,name="namecard/badge167")], {})[1])

    def test_zero_ocr_campaign_art(self):
        for name in ("mgacha/4324/logo", "mgacha/4324/banner_logo", "mshop/shopset355.png",
                     "mloginpass/19", "chapter/stage2191_banner"):
            _, checks = ir.review([row(source="capture", state="check", name=name)], {})
            self.assertIn("observed_display_reference", checks[0]["reasons"])
        device = row(source="device", state="check", name="mloginbonus/189_001", url="")
        _, checks = ir.review([device], {})
        self.assertEqual(checks[0]["reasons"], ["device_display_without_url"])
        self.assertEqual(checks[0]["urls"], [])
        self.assertFalse(ir.review([device], {"key":"no_japanese_seen"})[1])
        self.assertFalse(ir.review([dict(device, original_sha256="x")], {}, excluded={"x":"user"})[1])

    def test_approved_identity_needs_source_author_and_deployed_bytes(self):
        with tempfile.TemporaryDirectory() as tmp:
            root = Path(tmp)
            compiled = root / "translations/ko/images"
            compiled.mkdir(parents=True)
            origin = root / "origin"
            edited = root / "approved.png"
            runtime = compiled / edited.name
            origin.write_bytes(b"source")
            edited.write_bytes(b"translation")
            runtime.write_bytes(edited.read_bytes())
            a = hashlib.sha256(origin.read_bytes()).hexdigest()
            b = hashlib.sha256(edited.read_bytes()).hexdigest()
            image = row(source="apk", state="check", original_sha256=a, ref=origin.name)
            author = dict(id="key", size=[2, 1], publication="publish", review_status="accepted",
                          source_png_sha256=a, sha256=b, file=edited.name)
            registry = {"scoped:Dialog": dict(width=2, height=1, file="images/approved.png", sha256=b)}

            def check(*rows, record=author):
                return ir.approved_routes(rows, root, root, [record], registry)

            self.assertEqual(check(image)["key"]["approved_paths"], ["scoped:Dialog"])
            alias = dict(image, source="device", asset_id="cache_key")
            self.assertFalse(check(alias))
            self.assertEqual(check(image, alias)["cache_key"]["match"], "indexed_device_alias")
            self.assertFalse(check(dict(image, height=2)))
            self.assertFalse(check(image, record=dict(author, review_status="pending")))
            self.assertFalse(check(dict(image, state="changed")))
            runtime.write_bytes(b"other")
            self.assertFalse(check(image))
            runtime.write_bytes(edited.read_bytes())
            edited.write_bytes(b"other")
            self.assertFalse(check(image))
            edited.write_bytes(runtime.read_bytes())
            origin.write_bytes(b"other")
            self.assertFalse(check(image))

    def test_previous_release_note_is_not_a_source_exclusion(self):
        self.assertTrue(all(ir.SHA.fullmatch(h) for h in ir.exclusions()))
        self.assertNotIn("_prior_review_only", ir.exclusions())
        self.assertTrue(all(ir.SHA.fullmatch(x["original_sha256"]) for x in ir.prior_reviews().values()))

    def test_high_confidence_same_line_only(self):
        evidence = row(source="apk", state="check", ocr=[
            dict(text="購入回数", confidence=.99)])
        old = {"key": "no_japanese_seen"}
        data, issues = ir.review([evidence], old)
        self.assertEqual(issues[0]["reasons"], ["ocr_conflicts_with_no_japanese"])
        self.assertNotIn("review_reasons", evidence)
        self.assertEqual(old["key"], "no_japanese_seen")
        evidence["ocr"] = [dict(text="文字", confidence=.6), dict(text="HP", confidence=.99)]
        self.assertEqual(ir.review([evidence], old)[1], [])

    def test_unchanged_reactivated_archive(self):
        self.assertFalse(ir.review([row()], {})[1])
        rows, issues = ir.review([row()], {}, [dict(url="archive")])
        self.assertEqual(rows[0]["source"], "reactivated")
        self.assertIn("archive_referenced_again", issues[0]["reasons"])

    def test_alias_requires_matching_bytes(self):
        self.assertFalse(ir.review([row()], {}, [dict(url="new")])[1])
        fresh = dict(url="new", wire_sha256="1"*64)
        self.assertEqual(ir.review([row()], {}, [fresh])[1][0]["urls"], ["new"])
        newer = dict(url="new", wire_sha256="2"*64)
        self.assertFalse(ir.review([row()], {}, [fresh, newer])[1])
        self.assertFalse(ir.review([row()], {}, [dict(newer, url="archive")])[1])

    def test_preserve_excluded_and_published_artwork(self):
        fresh = dict(url="archive")
        self.assertFalse(ir.review([row(state="same_png")], {}, [fresh])[1])
        opts = {"excluded": {"x": "user_excluded"}}
        data, issues = ir.review([row(original_sha256="x"), row(source="capture", url="new")],
                                 {}, [fresh], **opts)
        self.assertFalse(issues)
        self.assertTrue(all(x.get("excluded_sources") for x in data))
        self.assertFalse(ir.review([row()], {}, [fresh], layers={"archive"})[1])

    def test_reencoded_alias_needs_indexed_pixels_and_a_route(self):
        alias = row(source="capture", asset_id="new", name="x", url="new", wire_sha256="3"*64, state="check")
        fresh = dict(url="new", endpoint="screen", path="image")
        self.assertFalse(ir.review([row(), alias], {})[1])
        data, issues = ir.review([row(), alias], {}, [fresh])
        self.assertIn("observed_pixel_alias", issues[0]["reasons"])
        self.assertEqual(data[0]["observed_routes"], [("screen", "image")])
        self.assertFalse(ir.review([row(), dict(alias,state="same_png")], {}, [fresh])[1])
        self.assertFalse(ir.review([row(), dict(alias,state="mapped_unconfirmed")], {}, [fresh])[1])
        self.assertFalse(ir.review([row(), alias], {"new": "no_japanese_seen"}, [fresh])[1])
        self.assertFalse(ir.review([row(), dict(alias,width=1)], {}, [fresh])[1])

    def test_published_bytes_do_not_hide_unbound_alias(self):
        alias = dict(url="new", wire_sha256="1"*64)
        _, issues = ir.review([row(state="same_pixels")], {}, [alias])
        self.assertIn("unmapped_wire_alias", issues[0]["reasons"])

    def test_observed_guide_without_ocr_or_translation(self):
        _, issues = ir.review([row(name="help/example.png", state="check", source="capture")], {})
        self.assertIn("observed_display_reference", issues[0]["reasons"])

    def test_archive_background_not_text_by_default(self):
        data, issues = ir.review([row(name="bg/ground")], {}, [dict(url="archive")])
        self.assertEqual(data[0]["source"], "archive")
        self.assertFalse(issues)

    def test_sprite_name_and_size_alone_cannot_identify_source(self):
        x = row(source="apk", name="Base", state="check", url=None,
                ocr=[dict(text="限定", confidence=0.95)])
        y = dict(x, rgba="2"*64, asset_id="other")
        data, issues = ir.review([x, y], {"key": "no_japanese_seen"})
        self.assertEqual(len(issues), 1)
        self.assertIn("sprite_key_collision", issues[0]["reasons"])
        self.assertEqual(data[1]["sprite_key_collision"], 2)
        self.assertNotIn("sprite_key_collision", ir.review([x, x], {})[0][0])


if __name__ == "__main__":
    unittest.main()
