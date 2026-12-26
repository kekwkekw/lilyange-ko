import update_pipeline
from pathlib import Path
import tempfile
from types import SimpleNamespace
import unittest
from unittest.mock import patch

import lily_cdn
from lily_display import bind_gacha, validate_gacha
from crawler import gacha_gpu as gpu

class GachaGpuTests(unittest.TestCase):
    def setUp(self):
        tmp=tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root=Path(tmp.name)
        self.row=dict(id=9001,sub=False,url="https://lilyange.webaccel.saikyo.biz/img/mgacha/17/gacha_img",
                      sourcePng="a"*64, revision="2606161000")
        self.slot=dict(self.row,state="measured",probeGpu="b"*64,visible=False)
        self.image=dict(self.row,size=[2000,720],rgba="d"*64,labels=[])
        self.obj={"schema":2,"enabled":True,"routes":{"e"*64:self.image},"plates":{}}
        gpu.store(self.root,[self.slot])

    def test_unregistered_id_and_repeat(self):
        with self.assertRaisesRegex(ValueError,"Missing observedGpu"):
            validate_gacha(self.obj)
        self.assertEqual(bind_gacha(self.obj,[self.root]),1)
        self.assertEqual(self.image["observedGpu"],self.slot["probeGpu"])
        self.assertEqual(bind_gacha(self.obj,[self.root]),0)

    def test_main_and_sub_order(self):
        url=self.row["url"]+"_1"
        self.obj['routes']['f'*64]=dict(self.image,sub=True,url=url,sourcePng='0'*64)
        gpu.store(self.root,[dict(self.slot,sub=True,url=url,sourcePng='0'*64,probeGpu='c'*64),self.slot])
        self.assertEqual(bind_gacha(self.obj,[self.root]),2)
        self.assertEqual(self.image['observedGpu'],'b'*64)
        self.assertEqual(self.obj['routes']['f'*64]['observedGpu'],'c'*64)

    def test_no_inference_by_size_id_or_stale_url(self):
        for changes in [dict(id=9002),dict(url=self.slot['url'].replace('/17/','/18/')),
                        dict(revision="2606161001"),dict(sourcePng="c"*64)]:
            gpu.store(self.root,[dict(self.slot,**changes)])
            with self.assertRaisesRegex(ValueError,"Missing observedGpu"):
                bind_gacha(self.obj,[self.root])

    def test_invalid_input(self):
        for changes in [dict(sub=True),dict(probeGpu="abcd"),dict(extra="not allowed"),
                        dict(url=self.slot['url']+'?account=x'),dict(id=True),dict(visible=1)]:
            with self.assertRaises(ValueError):
                gpu.store(self.root,[dict(self.slot,**changes)])

    def test_conflicts_and_changing_sources(self):
        b=self.root/'b'
        gpu.store(b,[dict(self.slot,probeGpu="c"*64)])
        with self.assertRaisesRegex(ValueError,"Conflicting"):
            gpu.collect([self.root,b])
        self.image['observedGpu']='c'*64
        with self.assertRaisesRegex(ValueError,"disagrees"):
            bind_gacha(self.obj,[self.root])
        self.obj['routes']['f'*64]=dict(self.image,url=self.slot['url']+'_1',sub=True,sourcePng='0'*64)
        with self.assertRaisesRegex(ValueError,"Ambiguous"):
            validate_gacha(self.obj)

    def test_rollback(self):
        target=self.root/'authoring/ko/display/gacha.json'
        lily_cdn.write(target,self.obj)
        old=target.read_bytes()
        with patch.object(lily_cdn,"compile_cdn",side_effect=ValueError("other failure")):
            with self.assertRaisesRegex(ValueError,"other failure"):
                lily_cdn.build_with_gacha(self.root,self.root/'out',[self.root])
        self.assertEqual(target.read_bytes(),old)

    def test_changed_device_file(self):
        def device(adb,serial,args,check):
            if args[0]=='pull':
                Path(args[-1]).write_bytes((self.root/gpu.NAME).read_bytes())
            return SimpleNamespace(returncode=0,stdout="c"*64+"  "+args[-1])
        report=gpu.pull(device,"adb","unit","example.app",self.root/'out')
        self.assertEqual(report['measured'],0)
        self.assertEqual(gpu.parse(self.root/'out'/gpu.NAME)[0]['state'],'changed')

    def test_handoff_uses_only_validated_fields(self):
        gpu.handoff([self.root],self.root/'copy')
        self.assertEqual(gpu.parse(self.root/'copy'/gpu.NAME),[self.slot])
        self.assertIsNone(gpu.handoff([self.root/'missing'],self.root/'copy2'))

    def test_normal_pipeline_detects_receipt_and_only_changes_candidate(self):
        checkout=self.root/'checkout'
        rel='authoring/ko/display/gacha.json'
        lily_cdn.write(checkout/rel,self.obj)
        run=self.root/'run'
        with patch.object(update_pipeline.subprocess,'run'), patch.object(update_pipeline,'queue',return_value={}), patch.object(lily_cdn,'compile_cdn',return_value={}):
            report=update_pipeline.prepare(checkout,run,captures=self.root)
        self.assertEqual(report['gpu_bound'],1)
        self.assertEqual(lily_cdn.read(checkout/rel),self.obj)
        self.assertEqual(lily_cdn.read(run/'candidate'/rel)['routes']['e'*64]['observedGpu'],'b'*64)

    def test_prepare_does_not_bind_old_measurement_when_new_snapshot_is_empty(self):
        new = self.root/'new'
        for folder,day in ((self.root,21),(new,22)):
            lily_cdn.write(folder/'gacha_index.sanitized.json', dict(
                endpoint='/gacha_index',captured_at_utc=f'2026-12-{day}T12:00:00Z',
                payload=dict(gacha_canvas=dict(gacha_list=[dict(id=9001,gacha_image_url=self.row['url'])]))))
        checkout = self.root/'checkout'
        rel = 'authoring/ko/display/gacha.json'
        lily_cdn.write(checkout/rel,self.obj)
        run = self.root/'run'
        with patch.object(update_pipeline.subprocess,'run'), patch.object(update_pipeline,'queue',return_value={}), patch.object(lily_cdn,'compile_cdn',return_value={}):
            with self.assertRaisesRegex(ValueError,"Missing observedGpu"):
                update_pipeline.prepare(checkout,run,captures=new,gacha_captures=[self.root])
        self.assertEqual(lily_cdn.read(run/'candidate'/rel),self.obj)
        self.assertEqual(lily_cdn.read(checkout/rel),self.obj)
