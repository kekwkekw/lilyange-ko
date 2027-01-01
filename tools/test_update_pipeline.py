import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch
import update_pipeline as u
import lily_cdn as c

class UpdateTest(unittest.TestCase):
    def setUp(self):
        self.tmp=tempfile.TemporaryDirectory();self.base=Path(self.tmp.name)
        self.root=self.base/'repo';self.run=self.base/'run';self.root.mkdir();self.run.mkdir()
        c.write(self.root/'manifest.json',{'old':1});c.write(self.root/'authoring/a.json',{'old':2})
        c.write(self.run/'cdn/manifest.json',{'new':1});c.write(self.run/'candidate/authoring/a.json',{'new':2})
        baseline=u.inventory(self.root)
        changes=[{'path':p,'before':baseline[p],'after':c.digest((self.run/a).read_bytes()),'artifact':a}
                 for p,a in [('manifest.json','cdn/manifest.json'),('authoring/a.json','candidate/authoring/a.json')]]
        c.write(self.run/'plan.json',{'root':str(self.root),'baseline':baseline,'changes':changes})
    def tearDown(self):self.tmp.cleanup()
    def test_omitted_layer_handoff_stops_before_any_write(self):
        plan=c.read(self.run/'plan.json')
        c.write(self.run/'plan.json',dict(plan,gacha_inputs='missing'))
        with self.assertRaisesRegex(ValueError,'Gacha evidence'):
            u.apply(self.run)
        self.assertFalse((self.run/'backup').exists())
        self.assertEqual(u.inventory(self.root),plan['baseline'])
    def test_stale_checkout_is_not_overwritten(self):
        c.write(self.root/'authoring/a.json',{'user_edit':1})
        with self.assertRaisesRegex(ValueError,'changed since'):u.apply(self.run)
        self.assertEqual(c.read(self.root/'authoring/a.json'),{'user_edit':1})
    def test_modified_artifact_is_rejected_before_writes(self):
        c.write(self.run/'cdn/manifest.json',{'unexpected':1});before=u.inventory(self.root)
        with self.assertRaisesRegex(ValueError,'artifact changed'):u.apply(self.run)
        self.assertEqual(u.inventory(self.root),before)
    def test_apply_manifest_last_and_backup(self):
        original=u.os.replace;written=[]
        def replace(src,dst):written.append(Path(dst).name);original(src,dst)
        with patch.object(u.os,'replace',side_effect=replace):u.apply(self.run)
        self.assertEqual(written[-1],'manifest.json')
        self.assertEqual(c.read(self.run/'backup/authoring/a.json'),{'old':2})
    def test_write_failure_rolls_back(self):
        original=u.os.replace;calls=[];before=u.inventory(self.root)
        def replace(src,dst):
            calls.append(dst)
            if len(calls)==2:raise OSError('injected write failure')
            original(src,dst)
        with patch.object(u.os,'replace',side_effect=replace),self.assertRaises(OSError):u.apply(self.run)
        self.assertEqual(u.inventory(self.root),before)
    def test_queue_groups_routes_without_losing_holds(self):
        delta=self.run/'delta'
        rows=[{'source_sha256':'a','source_jp':'名称','reason':'translation_or_context_review','requires_translation_review':True,'path':p} for p in ('x.name','y.name')]
        rows.append({'source_sha256':'b','source_jp':'保留','reason':'withheld_source','requires_translation_review':False})
        c.jsonlines(delta/'remaining_pending.jsonl',rows)
        u.queue(self.root,delta,self.run);q=list(c.rows(self.run/'translation_queue.jsonl'))
        self.assertEqual(len(q),1);self.assertEqual(len(q[0]['contexts']),2)
        self.assertEqual(len(list(c.rows(self.run/'pending_sources.jsonl'))),2)

    def test_queue_combines_route_flags_and_respects_disposition(self):
        delta=self.run/'delta'
        c.write(self.root/'review/asset_dispositions.json',{'units':[
            {'source_sha256s':['b'],'disposition':'needs_formula_evidence'}]})
        rows=[{'source_sha256':sha,'source_jp':sha,'reason':'review',
               'requires_translation_review':flag} for sha,flag in [('a',False),('a',True),('b',True)]]
        c.jsonlines(delta/'remaining_pending.jsonl',rows)
        u.queue(self.root,delta,self.run)
        self.assertEqual([x['source_sha256'] for x in c.rows(self.run/'translation_queue.jsonl')],['a'])

    def test_reference_units_and_active_holds_are_not_observation_counts(self):
        delta=self.run/'delta'
        c.jsonlines(self.root/'review/reference_units.jsonl',[{'id':'ref'}])
        c.jsonlines(self.root/'review/withheld_units.jsonl',[{'id':'live'}])
        c.jsonlines(self.root/'review/source_decisions.jsonl',[
            {'source_sha256':'a','unit_ids':['ref'],'status':'reference_only'},
            {'source_sha256':'b','unit_ids':['ref','live']}])
        c.jsonlines(delta/'remaining_pending.jsonl',[
            {'source_sha256':s,'source_jp':s,'reason':'review','requires_translation_review':True}
            for s in ('a','a','b','c')])
        report=u.queue(self.root,delta,self.run)
        self.assertEqual(report['review'],{'withheld_units':1,'reference_units':1})
        self.assertEqual(report['pending_route_reasons'],{'reference_only':2,'withheld_source':1,'review':1})
        self.assertEqual(c.withheld_sources(self.root),{'b'})
        self.assertEqual([x['source_sha256'] for x in c.rows(self.run/'translation_queue.jsonl')],['c'])

    def test_unapproved_route_does_not_block_text(self):
        delta=self.run/'delta'
        c.jsonlines(delta/'remaining_pending.jsonl',[
            dict(source_sha256=c.digest(text.encode()),source_jp=text,reason='new_schema',
                 endpoint='/example_detail',path=path,requires_translation_review=True)
            for path,text in [('enemy.name','名称'),('other.name','名称'),('player.name','秘密'),('other.key','判定')]])
        report=u.queue(self.root,delta,self.run)
        units=list(c.rows(self.run/'translation_queue.jsonl'))
        self.assertEqual([x['source_jp'] for x in units],['名称'])
        self.assertEqual(len(units[0]['contexts']),2)
        self.assertTrue(units[0]['requires_route_review'])
        self.assertFalse(units[0]['auto_publish'])
        self.assertEqual(report['unapproved_paths'],3)
        self.assertNotIn('秘密',(self.run/'pending_sources.jsonl').read_text(encoding='utf8'))
        self.assertNotIn('判定',(self.run/'pending_routes.jsonl').read_text(encoding='utf8'))

    def test_crawler_identity_survives_catalog_import(self):
        row={'record_id':'test','achievement_id':101,'badge_id':202,'source_jp':'称号'}
        result=c.recover_record(row,None,{}, {})
        self.assertEqual(result['achievement_id'],101)
        self.assertEqual(result['badge_id'],202)

if __name__=='__main__':unittest.main()
