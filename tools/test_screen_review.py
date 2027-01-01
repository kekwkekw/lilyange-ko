import hashlib
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest

from crawler.screen_review import audit, BASE


class ScreenReviewTests(unittest.TestCase):
    def setUp(self):
        tmp=TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root=Path(tmp.name)
        self.ko=self.root/'translations/ko'
        self.ko.mkdir(parents=True)
        self.out=self.root/'out'

    def lines(self, name, rows):
        (self.root/(name+'.jsonl')).write_text(''.join(json.dumps(r)+'\n' for r in rows),encoding='utf8')

    def result(self, **kwargs):
        return audit(self.root,self.root,self.out,**kwargs)

    def test_previous_year_still_on_screen(self):
        routes=['banner/home_bnr_26122901','landing/popup_bnr_26122901','mloginpass/12','mshop/shopset334.png']
        self.lines('urls',[dict(url=BASE+'banner/not_active')])
        self.lines('current_urls',[dict(url=BASE+s+'?discard',endpoint='/home_index') for s in routes]
                   +[dict(url=BASE+routes[-1],endpoint='/shop_index'),dict(url=BASE+'banner/../x'),
                     dict(url='https://example.org/img/mshop/shopset334.png')])
        report=self.result()
        self.assertEqual(report['image_review'],4)
        self.assertEqual(report['promotion_review'],sorted(routes))
        (self.ko/'images.json').write_text(json.dumps({'images':{'url:'+BASE+s:{} for s in routes}}))
        self.assertEqual(self.result()['image_review'],0)
        lines=(self.out/'observed_promotions.jsonl').read_text()
        self.assertNotIn('discard',lines)
        self.assertIn('/shop_index',lines)
        self.lines('current_urls',[])
        self.assertEqual(self.result()['image_routes'],0)

    def test_item_alone_not_enough(self):
        item='鏡餅'
        self.lines('texts',[dict(path_pattern='carnival_canvas.item'+side+'1.name',source_jp=item,
                                endpoint='/carnival_index') for side in 'AB']
                   +[dict(path_pattern='carnival_canvas.news',source_jp='PRIVATE',endpoint='/carnival_index')])
        (self.ko/'ui.json').write_text(json.dumps({item:'떡'}))
        self.assertEqual(self.result()['news_review'],1)
        rule=dict(method='UI',endpoint='/__ui',source_regex=r'^・([^<>]+)が鏡餅を([0-9,]+)個獲得しました！$')
        for fmt,want in [('・{0}님 鏡餅 {1}개',1),('떡 {1}개',1),('・{0}님이 떡 {1}개 획득!',0)]:
            (self.ko/'api_templates.json').write_text(json.dumps([dict(rule,ko_format=fmt)]))
            self.assertEqual(self.result()['news_review'],want)
        self.assertEqual(self.result(excluded={hashlib.sha256(item.encode()).hexdigest()})['news_items'],1)
        text=(self.out/'composed_news.jsonl').read_text(encoding='utf8')
        self.assertNotIn('PRIVATE',text)
        self.assertIsNone(json.loads(text)['sample'])
