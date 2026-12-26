import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

import ko_terms


class KoreanTermsTests(unittest.TestCase):
    def setUp(self):
        self.terms = ko_terms.Terms(Path(__file__).resolve().parents[1])

    def test_news_passes_source_to_terms(self):
        with TemporaryDirectory() as tmp:
            root = Path(tmp)
            policy = root / ko_terms.POLICY
            policy.parent.mkdir()
            policy.write_text(json.dumps(self.terms.rules), encoding='utf-8')
            path = root / 'authoring/ko/display/news.json'
            path.parent.mkdir(parents=True)
            for field in ('translations', 'ui'):
                news = dict(translations={}, ui={}, images={}, categories=[])
                news[field]['リリアン一覧'] = '목록'
                path.write_text(json.dumps(news), encoding='utf-8')
                with self.subTest(field=field), self.assertRaisesRegex(ValueError, 'リリアン → 리리안'):
                    ko_terms.check(root, {}, {}, [])
                news[field]['リリアン一覧'] = '리리안 목록'
                path.write_text(json.dumps(news), encoding='utf-8')
                ko_terms.check(root, {}, {}, [])

    def test_residual_japanese(self):
        for char in 'あア星゛゜':
            with self.subTest(char=char):
                self.assertTrue(self.terms.issues('', '공지'+char))
        self.terms.rules['jp_allowlist'] = ['공지星']
        self.assertFalse(self.terms.issues('', '공지星'))
        self.assertTrue(self.terms.issues('', '기타 공지星'))

    def test_retired_terms(self):
        for old, new in [('릴리안','리리안'), ('셀렉트 박스','선택 상자'),
                         ('릴리 페스','리리 페스'), ('리리 디바이스','릴리 디바이스')]:
            with self.subTest(old=old):
                self.assertIn(f'{old} → {new}', self.terms.issues('', old))
                self.assertFalse(self.terms.issues('', new))

    def test_number_particles(self):
        for bad, good in [('1,000로', '1,000으로'), ('12,345,671으로', '12,345,671로'),
                          ('12346로', '12346으로'), ('12345으로', '12345로'),
                          ('3로(최대)', '3으로(최대)'), ('1으로(최소)', '1로(최소)')]:
            with self.subTest(bad=bad):
                self.assertTrue(self.terms.issues('', bad))
                self.assertFalse(self.terms.issues('', good))
        for text in ['A12346로', '0.12346로', '1,23로']:
            self.assertFalse(self.terms.issues('', text))
