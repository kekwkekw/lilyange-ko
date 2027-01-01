import hashlib
import unittest
from crawler.affinity_badges import review
from crawler.reuse_routes import require
from crawler.screen_review import BASE


class AffinityTests(unittest.TestCase):
    def run_book(self, rows=(), urls=(), broken=None):
        name = hashlib.sha256('名前'.encode()).hexdigest()
        book = {'1001': dict(name_sha256=name, badge='badge100101', source_sha256='a'*64, png_alias=True),
                '1002': dict(name_sha256=name, no_18=True)}
        texts = [dict(endpoint='/character_book_index', path_pattern='characters_book[*].chara_name',
                      source_jp=s, character_id=i) for i, s in rows]
        def verify(routes):
            return [dict(r, state='review', reason='missing_url') for r in routes if r['url'].endswith('.png') and broken]
        return review(texts, urls, verify, BASE, dict(book=book, checked='2027-01-02'))

    def test_empty_or_partial_is_not_new(self):
        self.assertEqual(self.run_book()['unobserved'], [1001, 1002])
        got = self.run_book([(1002, '名前'), (None, '名前')])
        self.assertEqual((got['invalid'], got['review'], got['unobserved']), (1, [], [1001]))
        self.assertTrue(got['rows'][1]['no_18_at_inspection'])

    def test_new_and_changed_without_url(self):
        got = self.run_book([(1001,'名前'), (1001,'別名'), (1002,'名前'), (1003,'新規')])
        self.assertEqual(got['review'], [1001, 1003])
        self.assertEqual(len(got['routes']), 2)
        self.assertIsNone(got['rows'][-1]['prior_badge'])
        self.assertFalse(got['rows'][-1]['auto_publish'])

    def test_missing_alias_and_new_evidence(self):
        row = dict(url=BASE+'namecard/badge100201', state='url_bound')
        self.assertEqual(self.run_book(urls=[row], broken=True)['review'], [1001, 1002])
        row.update(url=BASE+'namecard/badge100101', state='review', reason='source_changed')
        self.assertEqual(self.run_book(urls=[row])['review'], [1001])

    def test_detail_popup_requires_owner_and_fallback(self):
        row = dict(endpoint='/example', path='item', source_jp='例\n文', detail_ui=True)
        for detail, ui in [('요약','요약'),('상세\n설명','요약'),('상세\n설명','상세\n설명')]:
            def check():
                require([row], {'/example':{'item':{'例\n文':detail}}}, [], ui={'例\n文':ui})
            if ui == '요약':
                self.assertRaises(ValueError, check)
            else:
                check()
