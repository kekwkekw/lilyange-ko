"""Regression tests for editable authoring, collisions, and crawler reuse."""
import copy,json,tempfile,unittest
from pathlib import Path
from unittest.mock import patch
import lily_cdn as c

class AuthoringTest(unittest.TestCase):
 def setUp(self):
  self.tmp=tempfile.TemporaryDirectory();self.base=Path(self.tmp.name);self.root=self.base/'repo';self.root.mkdir()
  c.write(self.root/'policy/HOLD_POLICY_FROZEN.md',{'frozen':True})
  rel='authoring/ko/master/abilities/shared.json';self.rel=rel
  self.entry={'entry_id':'one','source_jp':'追撃','source_sha256':c.digest('追撃'.encode()),'translation_ko':'추격','field_role':'effect_name','entity_refs':['ability:1/level:1/effect_name'],'publication':'publish','review_status':'accepted','protected_format':c.protected('추격')}
  c.write(self.root/rel,{'schema':1,'entries':[self.entry]})
  c.write(self.root/'authoring/manifest.json',{'files':[rel],'hold_policy_sha256':c.digest((self.root/'policy/HOLD_POLICY_FROZEN.md').read_bytes())})
  self.bindings=[{'kind':'api','endpoint':'/character_ability_info','path':'ult_list[*].ability_set1.name','entry_id':'one','authoring_file':rel},{'kind':'ui','entry_id':'one','authoring_file':rel}]
  c.write(self.root/'bindings/runtime.json',{'bindings':self.bindings});c.write(self.root/'bindings/scenarios.json',{})
  c.write(self.root/'authoring/ko/ui/patterns.json',[])
  core={k:{'path':'translations/ko/'+k+'.json'} for k in ('ui','names','api_dict','api_templates','scenario_index','ui_scoped')}
  c.write(self.root/'bindings/runtime_layout.json',{'assets':[],'base_manifest':{'core':core,'stats':{}}})
  c.write(self.root/'policy/field_roles.json',[['/character_ability_info','ult_list[*].ability_set1.name','skills'],['/character_book_index','characters_book[*].ult_group.ability_set1.name','skills']])
 def tearDown(self):self.tmp.cleanup()
 def test_platform_independent_mixed_case_fingerprint(self):
  upper=self.root/'HOLD.md';lower=self.root/'field.json';upper.write_bytes(b'A');lower.write_bytes(b'B')
  expected=c.digest([['HOLD.md',c.digest(b'A')],['field.json',c.digest(b'B')]])
  self.assertEqual(c.fingerprint_inputs(self.root,[lower,upper]),expected)
 def test_single_edit_propagates_and_build_is_deterministic(self):
  d=c.read(self.root/self.rel);d['entries'][0]['translation_ko']='추가 공격';c.write(self.root/self.rel,d)
  a=self.base/'a';b=self.base/'b';c.compile_cdn(self.root,a);c.compile_cdn(self.root,b)
  self.assertEqual(c.read(a/'translations/ko/ui.json')['追撃'],'추가 공격')
  self.assertEqual(c.read(a/'translations/ko/api_dict.json')['/character_ability_info']['ult_list[*].ability_set1.name']['追撃'],'추가 공격')
  self.assertEqual({p.relative_to(a).as_posix():p.read_bytes() for p in a.rglob('*') if p.is_file()},{p.relative_to(b).as_posix():p.read_bytes() for p in b.rglob('*') if p.is_file()})
 def test_context_collision_rejected_before_output(self):
  e=copy.deepcopy(self.entry);e.update(entry_id='two',translation_ko='다른 번역')
  c.write(self.root/self.rel,{'entries':[self.entry,e]})
  c.write(self.root/'bindings/runtime.json',{'bindings':self.bindings+[dict(self.bindings[0],entry_id='two')]})
  with self.assertRaisesRegex(ValueError,'collision'):c.compile_cdn(self.root,self.base/'bad')
  self.assertFalse((self.base/'bad').exists())
 def test_source_and_format_mutations_rejected(self):
  for key,value in [('source_jp','新しい原文'),('translation_ko','추격 123')]:
   e=copy.deepcopy(self.entry);e[key]=value;c.write(self.root/self.rel,{'entries':[e]})
   with self.assertRaises(ValueError):c.compile_cdn(self.root,self.base/'bad')
 def test_withheld_is_not_published(self):
  e=copy.deepcopy(self.entry);e.update(publication='withheld',review_status='review_required');c.write(self.root/self.rel,{'entries':[e]})
  c.compile_cdn(self.root,self.base/'out');self.assertEqual(c.read(self.base/'out/translations/ko/ui.json'),{})
 def test_crawler_reuses_only_known_unambiguous_field(self):
  master=self.base/'master';master.mkdir();c.write(master/'manifest.json',{})
  rec={'record_id':'r','entity_id':'character:1/skill:1','category':'skills','endpoint':'/character_book_index','path_pattern':'characters_book[*].ult_group.ability_set1.name','source_jp':'追撃'}
  new=dict(rec,record_id='x',endpoint='/unknown')
  with patch.object(c,'verified_master',return_value=[rec,new]):result=c.ingest(self.root,master,self.base/'delta',True)
  self.assertEqual(result['reusable_bindings'],1);self.assertEqual(result['pending_sources'],1)
  c.compile_cdn(self.root,self.base/'out');self.assertIn('/character_book_index',c.read(self.base/'out/translations/ko/api_dict.json'))
  with patch.object(c,'verified_master',return_value=[rec,new]):second=c.ingest(self.root,master,self.base/'again',True)
  self.assertEqual(second['reusable_bindings'],0)
  self.assertEqual(len(list(c.rows(self.root/'catalog/observations.jsonl'))),2)

 def test_scenario_guard_and_protected_format(self):
  doc={'fragments':{'1:0':{'g':'a'*64,'m':0,'lh':'x','t':'공격력 10% 상승'}}}
  rel='authoring/ko/scenarios/example.json';c.write(self.root/rel,doc)
  binding={'path':'translations/ko/scenarios/example.json','authoring_file':rel,'source_contract_sha256':c.digest({'1:0':{k:v for k,v in doc['fragments']['1:0'].items() if k!='t'}}),'translation_format_sha256':c.digest({'1:0':c.protected(doc['fragments']['1:0']['t'])})}
  c.write(self.root/'bindings/scenarios.json',{'example':binding})
  c.compile_cdn(self.root,self.base/'good')
  doc['fragments']['1:0']['t']='공격력 20% 상승';c.write(self.root/rel,doc)
  with self.assertRaisesRegex(ValueError,'protected'):c.compile_cdn(self.root,self.base/'bad')

if __name__=='__main__':unittest.main()
