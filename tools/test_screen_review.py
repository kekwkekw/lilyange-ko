import hashlib
import json
from pathlib import Path
from tempfile import TemporaryDirectory
import unittest
from unittest.mock import patch

from crawler.screen_review import audit, BASE, require_exchange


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

    def test_mission_badges_exact_path_and_changed_source(self):
        from crawler.screen_review import require_art
        from PIL import Image
        rel = 'namecard/badge161501'
        url = BASE+rel
        self.lines('urls', [dict(url=BASE+'namecard/badge161601')])
        self.lines('current_urls', [dict(url=url+s, endpoint='/mission_index') for s in
                                   ('?private', '#private', '.png', '/extra', '0')]
                   + [dict(url=BASE+'namecard/badge167')])
        report = self.result()
        self.assertEqual(report['badge_review'], [rel,rel+'.png'])
        self.assertEqual(report['badge_observed'], 2)
        snapshot = self.out/'mission_badges.json'
        (self.ko/'images.json').write_text('{"images":{}}')
        self.assertNotIn('private',snapshot.read_text())
        with self.assertRaisesRegex(ValueError,'missing_url'):
            require_art(self.root,self.root,snapshot,'badge')
        src = self.root/'original.png'
        Image.new('RGBA',(2,2),'blue').save(src)
        original = hashlib.sha256(src.read_bytes()).hexdigest()
        target = self.ko/'images/b.png'
        target.parent.mkdir()
        Image.new('RGBA',(2,2),'green').save(target)
        h = hashlib.sha256(target.read_bytes()).hexdigest()
        for name, data in [
            ('bindings/images.json',dict(bindings=[dict(kind='url',url=url,image_id='b')])),
            ('authoring/ko/images/catalog.json',dict(images=[dict(id='b',publication='publish',
                sha256=h,source_png_sha256=original,size=[2,2])])),
            ('translations/ko/images.json',dict(images={'url:'+url:dict(kind='url',url=url,
                width=2,height=2,file='images/b.png',sha256=h)}))]:
            path = self.root/name
            path.parent.mkdir(parents=True,exist_ok=True)
            path.write_text(json.dumps(data))
        self.assertEqual(self.result()['badge_review'], [rel+'.png'])
        self.lines('current_urls',[dict(url=url)])
        self.assertEqual(self.result()['badge_review'], [])
        self.assertEqual(json.loads(snapshot.read_bytes())[0]['reason'],'binding_only')
        for color, expected in [('blue','verified'), ('red','source_changed')]:
            Image.new('RGBA',(2,2),color).save(src)
            self.result(inventory=[dict(url=url,file=src.name,original_sha256=hashlib.sha256(src.read_bytes()).hexdigest())],
                        png_dir=self.root)
            self.assertEqual(json.loads(snapshot.read_bytes())[0]['reason'],expected)
        with self.assertRaisesRegex(ValueError,'source_changed'):
            require_art(self.root,self.root,snapshot,'badge')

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

    def test_exchange_reuse_needs_own_route_and_compiled_png(self):
        from PIL import Image
        url=BASE+'mexchange/70'
        prior=BASE+'mexchange/90'
        self.lines('current_urls',[dict(url=url+'?private',endpoint='/exchange_index'),
                                   dict(url=url,endpoint='/exchange_index')])
        source=self.root/'original.png'
        Image.new('RGBA',(2,2),'blue').save(source)
        original=hashlib.sha256(source.read_bytes()).hexdigest()
        inventory=[dict(url=url,original_sha256=original,file=source.name,existing=True)]
        translated=self.ko/'images/old.png'
        translated.parent.mkdir()
        Image.new('RGBA',(2,2),'green').save(translated)
        digest=hashlib.sha256(translated.read_bytes()).hexdigest()
        def write(path,obj):
            path.parent.mkdir(parents=True,exist_ok=True)
            path.write_text(json.dumps(obj))
        def bind(routes):
            write(self.root/'bindings/images.json',dict(bindings=[
                dict(kind='url',url=u,image_id=u[-2:]) for u in routes]))
            write(self.ko/'images.json',dict(images={'url:'+u:dict(kind='url',url=u,width=2,height=2,
                  file='images/old.png',sha256=digest) for u in routes}))
        write(self.root/'authoring/ko/images/catalog.json',dict(images=[
            dict(id=id,size=[2,2],publication='publish',sha256=digest,source_png_sha256=h)
            for id,h in [('90','a'*64),('70',original)]]))
        def run():
            return self.result(inventory=inventory,png_dir=self.root)
        bind([prior])
        self.assertEqual(run()['promotion_review'],['mexchange/70'])
        snapshot=self.out/'exchange_logos.json'
        self.assertNotIn('private',snapshot.read_text())
        with self.assertRaisesRegex(ValueError,'missing_url'):
            require_exchange(self.root,self.root,snapshot)
        bind([prior,url])
        self.assertEqual(require_exchange(self.root,self.root,snapshot),1)
        self.assertEqual(run()['exchange_review'],[])
        self.assertEqual(json.loads(snapshot.read_bytes())[0]['reason'],'verified')
        translated.write_bytes(b'broken')
        self.assertEqual(run()['exchange_review'],['mexchange/70'])
        with self.assertRaisesRegex(ValueError,'invalid_png'):
            require_exchange(self.root,self.root,snapshot)

    def test_exchange_art_changes_and_failed_observations(self):
        from crawler.screen_review import check_exchange
        from PIL import Image
        url=BASE+'mexchange/70'
        self.lines('current_urls',[dict(url=url)])
        name=self.ko/'images/old.png'
        name.parent.mkdir()
        Image.new('RGBA',(2,2),'green').save(name)
        digest=hashlib.sha256(name.read_bytes()).hexdigest()
        for path,obj in [('bindings/images.json',dict(bindings=[dict(kind='url',url=url,image_id='70')])),
                         ('authoring/ko/images/catalog.json',dict(images=[dict(id='70',size=[2,2],
                          publication='publish',sha256=digest,source_png_sha256='a'*64)]))]:
            dest=self.root/path
            dest.parent.mkdir(parents=True,exist_ok=True)
            dest.write_text(json.dumps(obj))
        compiled={'url:'+url:dict(kind='url',url=url,width=2,height=2,file='images/old.png',sha256=digest)}
        (self.ko/'images.json').write_text(json.dumps(dict(images=compiled)))
        for mode,reason in [('live','source_changed'),('archive','source_unverified')]:
            row=dict(url=url,file=name.name,mode=mode,original_sha256=digest)
            report=self.result(inventory=[row],png_dir=name.parent)
            self.assertEqual(report['exchange_review'],['mexchange/70'])
            self.assertEqual(json.loads((self.out/'exchange_logos.json').read_bytes())[0]['reason'],reason)
        self.assertEqual(check_exchange(self.root,self.ko,compiled,[dict(url=url,source_hashes=None)])[0]['reason'],'binding_only')
        self.lines('current_urls',[])
        self.assertEqual(self.result()['exchange_review'],[])
        with self.assertRaisesRegex(ValueError,'No exchange'):
            require_exchange(self.root,self.root,self.out/'exchange_logos.json')

    def test_popup_exclusion_requires_current_bytes(self):
        from PIL import Image
        name='landing/popup_bnr_27010102'
        self.lines('urls',[dict(url=BASE+name)])
        folder=self.root/'images'
        (folder/'png').mkdir(parents=True)
        png=folder/'png/popup.png'
        Image.new('RGBA',(2,2),'white').save(png)
        digest=hashlib.sha256(png.read_bytes()).hexdigest()
        row=dict(url=BASE+name,mode='live',file=png.name,original_sha256=digest)
        def check(rows):
            (folder/'index.json').write_text(json.dumps(rows))
            return audit(self.root/'obs',self.root,self.out)
        (self.root/'obs').mkdir()
        (self.root/'urls.jsonl').rename(self.root/'obs/urls.jsonl')
        with patch('crawler.home_ads.exclusions',return_value={digest:'approved'}):
            self.assertEqual(check([row])['image_excluded'],1)
            self.assertEqual(check([row])['promotion_review'],[])
            for rows in ([],[dict(row,mode='archive')],[row,dict(row,mode='missing')]):
                self.assertEqual(check(rows)['promotion_review'],[name])
            Image.new('RGBA',(2,2),'blue').save(png)
            self.assertEqual(check([row])['promotion_review'],[name])
            self.assertEqual(check([dict(row,original_sha256=hashlib.sha256(png.read_bytes()).hexdigest())])['promotion_review'],[name])

    def test_team_and_threshold_require_assembled_labels(self):
        self.lines('texts', [dict(path_pattern='carnival_canvas.nameA',
                                 endpoint='/carnival_index', source_jp='ぷにぷに')])
        self.assertEqual(self.result()['reward_review'], 3)
        rules=[dict(method='UI',endpoint='/__ui',source_regex=expr,ko_format=fmt)
               for expr,fmt in [('^ぷにぷにの報酬$', '말랑말랑 보상'), ('^([0-9,]+)以上$', '{0} 이상')]]
        (self.ko/'api_templates.json').write_text(json.dumps(rules))
        self.assertEqual(self.result()['reward_review'], 0)
        self.lines('current_texts', [])
        report=self.result()
        self.assertEqual(report['reward_labels'], 0)
        self.assertEqual(report['book_observed'], 0)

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
