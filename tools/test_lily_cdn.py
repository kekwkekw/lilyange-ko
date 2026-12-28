"""Regression tests for editable authoring, collisions, and crawler reuse."""
import copy,json,tempfile,unittest
from io import BytesIO
from pathlib import Path
from unittest.mock import patch
from PIL import Image
from lily_display import compile_display
import lily_cdn as c
from connect_existing_translations import connect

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
 def gacha_fixture(self):
  stream=BytesIO()
  Image.new('RGBA',(4,2)).save(stream,format='PNG')
  data=stream.getvalue()
  sha=c.digest(data)
  meta=dict(file=f'display/gacha/plates/{sha}.png',width=4,height=2,bytes=len(data))
  path=self.root/'authoring/ko'/meta['file']
  path.parent.mkdir(parents=True)
  path.write_bytes(data)
  route=dict(id=1,sub=False,url='https://lilyange.webaccel.saikyo.biz/img/mgacha/1/gacha_img',
             sourcePng='a'*64,revision='2606161000',rgba='b'*64,observedGpu='c'*64,
             size=[2000,720],labels=[[1998,719,2,1,1,'한정',1,sha]])
  obj=dict(schema=2,enabled=True,routes={'d'*64:route},plates={sha:meta})
  source=self.root/'authoring/ko/display/gacha.json'
  c.write(source,obj)
  return source,obj,path,sha

 def test_external_gacha_plates_deterministic_and_fingerprinted(self):
  source,obj,path,sha=self.gacha_fixture()
  first,second=self.base/'first',self.base/'second'
  with patch.object(c,'fingerprint_inputs',wraps=c.fingerprint_inputs) as fingerprint:
   c.compile_cdn(self.root,first)
  root,inputs=fingerprint.call_args.args
  self.assertEqual(inputs.count(path.resolve()),1)
  manifest=c.read(first/'manifest.json')
  self.assertEqual(manifest['authoring']['input_digest'],c.fingerprint_inputs(root,inputs))
  self.assertNotEqual(manifest['authoring']['input_digest'],c.fingerprint_inputs(root,[p for p in inputs if p!=path.resolve()]))
  c.compile_cdn(self.root,second)
  plate='translations/ko/'+obj['plates'][sha]['file']
  for rel in ['manifest.json','translations/ko/display/gacha.json',plate]:
   self.assertEqual((first/rel).read_bytes(),(second/rel).read_bytes())
  self.assertEqual(c.read(first/'translations/ko/display/gacha.json'),obj)
  self.assertEqual((first/plate).read_bytes(),path.read_bytes())

 def test_external_gacha_plate_validation(self):
  source,obj,path,sha=self.gacha_fixture()
  data=path.read_bytes()
  def reject():
   with self.assertRaises(ValueError):
    compile_display(self.root,self.base/'out',{},set())
  path.unlink()
  reject()
  path.write_bytes(data[:-1]+bytes([data[-1]^1]))
  reject()
  path.write_bytes(data)
  meta=obj['plates'][sha]
  for changes in [dict(file='../other.png'),dict(width=2),dict(height=True),dict(width=16385),
                  dict(bytes=len(data)+1),dict(bytes=33554432),dict(bytes=0)]:
   with self.subTest(changes=changes):
    c.write(source,dict(obj,plates={sha:dict(meta,**changes)}))
    reject()
  extra='e'*64
  for plates in [{},None,{sha:meta,extra:dict(meta,file=f'display/gacha/plates/{extra}.png')}]:
   c.write(source,dict(obj,plates=plates))
   reject()
  label=obj['routes']['d'*64]['labels'][0]
  for coords in [[1999,719,2,1],[0,720,2,1],[-1,0,2,1]]:
   label[:4]=coords
   c.write(source,obj)
   reject()
  label[:4]=[0,0,1,1]
  c.write(source,dict(obj,plates={sha:dict(meta,width=2)}))
  reject()
  label[:4]=[0,0,2,1]
  bad=b'X'+data[1:]
  label[7]=c.digest(bad)
  name=f'display/gacha/plates/{label[7]}.png'
  (self.root/'authoring/ko'/name).write_bytes(bad)
  c.write(source,dict(obj,plates={label[7]:dict(meta,file=name)}))
  reject()

 def test_display_schema_versions(self):
  for name,version in [('gacha',1),('gacha',3),('news',2),('fortune',2)]:
   source=self.root/f'authoring/ko/display/{name}.json'
   c.write(source,dict(schema=version))
   with self.subTest(name=name,version=version),self.assertRaisesRegex(ValueError,'schema'):
    compile_display(self.root,self.base/'out',{},set())
   source.unlink()

 def test_news_digit_width_and_residual_japanese(self):
  source=self.root/'authoring/ko/display/news.json'
  def build(ko):
   c.write(source,dict(schema=1,articles={},translations={'１２月3日':ko}))
   compile_display(self.root,self.base/'out',{},set())
  build('12월 ３일')
  for ko in ['12월 4일','12월 3日','12월 3일゛']:
   with self.subTest(ko=ko),self.assertRaises(ValueError):
    build(ko)

 def test_published_text_can_display_without_authorizing_reuse(self):
  from observed_text_routes import approved_index, numeric_bases
  for status in ('project_provisional','published_baseline'):
   e=dict(self.entry,review_status=status,source_jp='追撃1',translation_ko='추격 1',source_sha256=c.digest('追撃1'.encode()))
   e['protected_format']=c.protected(e['translation_ko'])
   c.write(self.root/self.rel,{'entries':[e]})
   c.compile_cdn(self.root,self.base/status)
   self.assertEqual(c.read(self.base/status/'translations/ko/ui.json')['追撃1'],'추격 1')
   index,choose,_=approved_index(self.root,{'one':(self.rel,e)})
   self.assertIsNone(choose('追撃1'))
   self.assertIsNone(numeric_bases(index,choose)('追撃'))
   self.assertNotIn('追撃1',c.ko_terms.approved_pairs(self.root))
 def test_unconfirmed_difference_vetoes_new_route(self):
  entries={'one':(self.rel,self.entry),'two':(self.rel,dict(self.entry,review_status='project_provisional',translation_ko='연격'))}
  self.assertFalse(c.ko_terms.allowed_ids(entries,set()))
  entries['two'][1]['translation_ko']='추격'
  self.assertEqual(c.ko_terms.allowed_ids(entries,set()),{'one'})
  self.assertFalse(c.ko_terms.allowed_ids(entries,{self.entry['source_sha256']}))
 def test_korean_terms_across_routes(self):
  terms=c.ko_terms.Terms(Path(__file__).resolve().parents[1])
  for jp,ko in [('シュー(星冠)','슈(별왕관)'),('新キャラ(星冠)','새 캐릭터(왕관)'),('トーリ(ひな祭り)','토리(히나마쓰리)'),('親愛度','친애도'),('ぷにチャ','푸니챠'),('ルナフォース','루나포스'),('','상한을 2150로 설정'),('','레벨을 15으로 올리기')]:
   with self.subTest(ko=ko):self.assertTrue(terms.issues(jp,ko))
  for jp,ko in [('シュー(星冠)','슈(성관)'),('トーリ(ひな祭り)','토리(히나마츠리)'),('好感度','호감도'),('','레벨을 15로 올리기'),('','2150으로 설정'),('','1로 설정'),('','별의 관리자')]:
   self.assertFalse(terms.issues(jp,ko))
  self.assertEqual(terms.hints('機械士殿','ダリア')['機械士殿'],'기계사 공')
  self.assertNotIn('機械士殿',terms.hints('機械士殿','other'))
  self.assertFalse(terms.issues('','루나포스',image='5aef5423ff29'))
  self.assertTrue(terms.issues('','루나포스',image='new'))
 def test_scoped_image_groups_require_distinct_complete_paths(self):
  import base64
  from lily_images import compile_images
  png='authoring/ko/images/png/example.png'
  (self.root/png).parent.mkdir(parents=True,exist_ok=True)
  (self.root/png).write_bytes(base64.b64decode('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII='))
  c.write(self.root/'authoring/ko/images/catalog.json',{'images':[dict(id='a',file=png,size=[1,1],publication='publish',review_status='accepted')]})
  a=dict(kind='scoped',name='slot',image_id='a',size=[1,1],path='Canvas/Popup/Left',group_size=2)
  b=dict(a,path='Canvas/Popup/Right')
  def build(items):
   c.write(self.root/'bindings/images.json',{'bindings':items})
   return compile_images(self.root,self.base/'out')
  self.assertEqual(build([a,b,dict(a,path='Canvas/Dialog/Right',group_size=1)])[2],3)
  entries=c.read(self.base/'out/translations/ko/images.json')['images']
  self.assertEqual(entries['scoped:'+a['path']]['group_size'],2)
  for items in ([a],[a,a],[a,dict(b,group_size=3)],[a,dict(b,path='Canvas/Other/Right')],[dict(a,path='Left',group_size=1)]):
   with self.subTest(items=items),self.assertRaises(ValueError):build(items)
 def test_platform_independent_mixed_case_fingerprint(self):
  upper=self.root/'HOLD.md';lower=self.root/'field.json';upper.write_bytes(b'A');lower.write_bytes(b'B')
  expected=c.digest([['HOLD.md',c.digest(b'A')],['field.json',c.digest(b'B')]])
  self.assertEqual(c.fingerprint_inputs(self.root,[lower,upper]),expected)

 def prepare_display_route(self):
  c.write(self.root/'policy/display_routes.json',{'routes':[{'id':'home_voice','source':{'categories':['character_voice_lines'],'domains':['abilities'],'roles':['effect_name'],'endpoint':'/character_book_index','info_types':[10002]},'targets':[{'endpoint':'/home_index','path':'home_canvas.home_chara[*].text.{info_type}'}]}]})
  o={'record_id':'observed','category':'character_voice_lines','entity_id':'character:1/info:10','endpoint':'/character_book_index','info_type':10002,'source_jp':self.entry['source_jp']}
  c.jsonlines(self.root/'catalog/observations.jsonl',[o,dict(o,record_id='wrong_code',info_type=10003),dict(o,record_id='wrong_endpoint',endpoint='/user_state')])
 def test_display_route_is_scoped_and_idempotent(self):
  self.prepare_display_route();result=connect(self.root,self.base/'routes',True)
  self.assertEqual(result['new_bindings'],1)
  c.compile_cdn(self.root,self.base/'out');api=c.read(self.base/'out/translations/ko/api_dict.json')
  self.assertEqual(api['/home_index'],{'home_canvas.home_chara[*].text.10002':{'追撃':'추격'}})
  self.assertEqual(connect(self.root,self.base/'again',True)['new_bindings'],0)
 def test_withheld_source_cannot_expand_even_from_baseline(self):
  self.prepare_display_route()
  e=copy.deepcopy(self.entry);e['review_status']='published_baseline';c.write(self.root/self.rel,{'entries':[e]})
  c.jsonlines(self.root/'review/withheld_units.jsonl',[{'id':'held-unit'}]);c.jsonlines(self.root/'review/source_decisions.jsonl',[{'source_sha256':self.entry['source_sha256'],'unit_ids':['held-unit']}])
  result=connect(self.root,self.base/'routes',True)
  self.assertEqual(result['new_bindings'],0);self.assertEqual(result['pending_reasons'],{'withheld_source':1})
 def test_reference_is_not_an_active_hold_or_a_reuse_source(self):
  self.prepare_display_route()
  c.jsonlines(self.root/'review/reference_units.jsonl',[{'id':'ref'}])
  c.jsonlines(self.root/'review/source_decisions.jsonl',[
      {'source_sha256':self.entry['source_sha256'],'unit_ids':['ref'],'status':'reference_only'}])
  result=connect(self.root,self.base/'routes',True)
  self.assertEqual(result['pending_reasons'],{'reference_only':1})
  self.assertEqual(result['new_bindings'],0)
  self.assertNotIn(self.entry['source_jp'],c.ko_terms.approved_pairs(self.root))
  c.compile_cdn(self.root,self.base/'out')
  self.assertEqual(c.read(self.base/'out/manifest.json')['review'],{'withheld_units':0,'reference_units':1})
  c.jsonlines(self.root/'review/withheld_units.jsonl',[{'id':'ref'}])
  with self.assertRaisesRegex(ValueError,'both withheld and reference'):
   c.ReviewIndex(self.root)

 def test_conflicting_display_translations_are_not_selected_by_order(self):
  self.prepare_display_route();e=copy.deepcopy(self.entry);e.update(entry_id='two',translation_ko='다른 의미')
  c.write(self.root/self.rel,{'entries':[self.entry,e]});result=connect(self.root,self.base/'routes')
  self.assertEqual(result['new_bindings'],0);self.assertEqual(result['pending_reasons'],{'context_conflict':1})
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
  self.assertEqual(len(list(c.rows(self.root/'catalog/observations.jsonl'))),1)

 def test_private_fields_are_not_authoring_observations(self):
  from observed_text_routes import private_record
  self.assertTrue(private_record({'endpoint':'/home_index','path_pattern':'user_data.name'}))
  self.assertTrue(private_record({'endpoint':'/chat_index','path_pattern':'chat_data.message_list4[*].message'}))
  self.assertFalse(private_record({'endpoint':'/quest_index','path_pattern':'quest_canvas.chapter_list[*].comment'}))

 def test_equipment_composition_tracks_base_and_holds(self):
  c.write(self.root/'authoring/ko/ui/compositions.json',{'note':{'source_suffix':'(注記)','translation_suffix':'(주석)'}})
  b=dict(self.bindings[0],composition={'rule':'note','separator':'\n\n'})
  c.write(self.root/'bindings/runtime.json',{'bindings':[b]})
  c.compile_cdn(self.root,self.base/'composed')
  mapping=c.read(self.base/'composed/translations/ko/api_dict.json')['/character_ability_info']['ult_list[*].ability_set1.name']
  self.assertEqual(mapping,{'追撃\n\n(注記)':'추격\n\n(주석)'})
  sid=c.digest('追撃\n\n(注記)'.encode())
  c.jsonlines(self.root/'review/withheld_units.jsonl',[{'id':'held'}]);c.jsonlines(self.root/'review/source_decisions.jsonl',[{'source_sha256':sid,'unit_ids':['held']}])
  c.compile_cdn(self.root,self.base/'held_composed')
  self.assertEqual(c.read(self.base/'held_composed/translations/ko/api_dict.json'),{})

 def test_numeric_template_keeps_withheld_title_untranslated(self):
  from observed_text_routes import compile_patterns
  c.write(self.root/'authoring/ko/ui/patterns.json',[{'id':'title','endpoint':'/story_index','paths':['titles[*]'],'base_entry_id':'one','strip_number':False}])
  sid=c.digest('追撃2'.encode())
  c.jsonlines(self.root/'review/withheld_units.jsonl',[{'id':'held'}]);c.jsonlines(self.root/'review/source_decisions.jsonl',[{'source_sha256':sid,'unit_ids':['held']}])
  c.jsonlines(self.root/'catalog/observations.jsonl',[{'source_jp':'追撃2'}])
  _,entries=c.load_authoring(self.root);rule=compile_patterns(self.root,entries)[0]
  import re
  self.assertIsNone(re.fullmatch(rule['source_regex'],'追撃2'))
  self.assertEqual(re.fullmatch(rule['source_regex'],'追撃3').group(1),'3')
  self.assertEqual(rule['ko_format'],'추격 {0}')

 def test_numeric_template_normalized_stem_exclusion_and_conflict(self):
  from observed_text_routes import compile_patterns
  import re
  rule={'id':'title','endpoint':'/story_index','paths':['titles[*]'],'base_entry_id':'one','strip_number':True}
  path=self.root/'authoring/ko/ui/patterns.json'
  c.write(path,[rule])
  blocked='第１部！２'
  c.jsonlines(self.root/'review/withheld_units.jsonl',[{'id':'held'}])
  c.jsonlines(self.root/'review/source_decisions.jsonl',[{'source_sha256':c.digest(blocked.encode()),'unit_ids':['held']}])
  c.jsonlines(self.root/'catalog/observations.jsonl',[{'source_jp':blocked}])
  entry=dict(self.entry,source_jp='第１部！1',translation_ko='제１부! 1')
  entry['source_sha256']=c.digest(entry['source_jp'].encode())
  entries={'one':(self.rel,entry)}
  compiled=compile_patterns(self.root,entries)[0]
  self.assertIsNone(re.fullmatch(compiled['source_regex'],'第1部！2'))
  self.assertEqual(re.fullmatch(compiled['source_regex'],'第1部！3').group(1),'3')
  self.assertEqual(compiled['ko_format'],'제１부! {0}')
  self.assertEqual(entry['source_jp'],'第１部！1')
  c.write(path,[rule,dict(rule,id='other',base_entry_id='two')])
  entries['two']=(self.rel,dict(entry,entry_id='two',source_jp='第1部！1',source_sha256=c.digest('第1部！1'.encode()),translation_ko='다른 제목 1'))
  with self.assertRaisesRegex(ValueError,'Conflicting normalized title'):compile_patterns(self.root,entries)

 def test_scenario_guard_and_protected_format(self):
  doc={'fragments':{'1:0':{'g':'a'*64,'m':0,'lh':'x','t':'공격력 10% 상승'}}}
  rel='authoring/ko/scenarios/example.json';c.write(self.root/rel,doc)
  binding={'path':'translations/ko/scenarios/example.json','authoring_file':rel,'source_contract_sha256':c.digest({'1:0':{k:v for k,v in doc['fragments']['1:0'].items() if k!='t'}}),'translation_format_sha256':c.digest({'1:0':c.protected(doc['fragments']['1:0']['t'])})}
  c.write(self.root/'bindings/scenarios.json',{'example':binding})
  c.compile_cdn(self.root,self.base/'good')
  doc['fragments']['1:0']['t']='공격력 20% 상승';c.write(self.root/rel,doc)
  with self.assertRaisesRegex(ValueError,'protected'):c.compile_cdn(self.root,self.base/'bad')

 def test_ui_label_capture_contract_survives_build(self):
  rule={'id':'ui_confirm_story_unlock','endpoint':'/__ui','method':'UI','paths':['*'],'source_regex':'^「(.+)」を解放しますか？$','ko_format':'「{0}」 개방할까요?','translate_captures':[0],'basis':'reviewed context'}
  c.write(self.root/'authoring/ko/ui/patterns.json',[rule])
  c.compile_cdn(self.root,self.base/'labels')
  result=c.read(self.base/'labels/translations/ko/api_templates.json')[0]
  self.assertEqual(result['translate_captures'],[0])
  self.assertEqual(result['ko_format'],'「{0}」 개방할까요?')
  self.assertNotIn('basis',result)

 def test_ui_label_capture_rejects_invalid_group_and_scope(self):
  from observed_text_routes import compile_patterns
  for indexes,method in [([-1],'UI'),([1],'UI'),(['0'],'UI'),({},'UI'),([0],'GET')]:
   rule={'id':'label','endpoint':'/__ui','method':method,'paths':['*'],'source_regex':'^「(.+)」$','ko_format':'「{0}」','translate_captures':indexes}
   c.write(self.root/'authoring/ko/ui/patterns.json',[rule])
   with self.subTest(indexes=indexes,method=method),self.assertRaisesRegex(ValueError,'capture'):
    compile_patterns(self.root,{})

if __name__=='__main__':unittest.main()
