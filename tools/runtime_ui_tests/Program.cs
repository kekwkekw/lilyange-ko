using System.Reflection;
using System.Text.Json;
using LilyMod;

var load=typeof(LilytransStore).GetMethod("LoadCoreFromDir",BindingFlags.NonPublic|BindingFlags.Static)!;
void Load(string root)=>load.Invoke(null,new object[]{root});
var results=new List<object>();int failures=0;
void Check(string input,string expected) {
 bool matched=LilytransStore.TryTranslateUi(input,out var actual);
 bool pass=expected==null?!matched:matched&&actual==expected;
 results.Add(new{input,expected,actual,matched,pass});if(!pass)failures++;
}
Load(args[0]);
Check("自由と解放の機械1","자유와 해방의 기계 1");
Check("自由と解放の機械1をクリアすると開放されます。","자유와 해방의 기계 1 클리어 시 개방됩니다.");
Check("「自由と解放の機械1」を解放しますか？","「자유와 해방의 기계 1」 개방할까요?");
Check("自由と解放の機械99999をクリアすると開放されます。","자유와 해방의 기계 99999 클리어 시 개방됩니다.");
Check("メインクエスト2部1-1をクリアすると開放されます。","메인 퀘스트 2부 1-1 클리어 시 개방됩니다.");
Check("「자유와 해방의 기계」を解放しますか？","「자유와 해방의 기계」 개방할까요?");
Check("「루미나」を解放しますか？","「루미나」 개방할까요?");
Check("「시즈쿠」を解放しますか？","「시즈쿠」 개방할까요?");
Check("「コハル」を解放しますか？","「코하루」 개방할까요?");
Check("未確認の物語をクリアすると開放されます。",null);
Check("「未確認の物語」を解放しますか？",null);
Check("「「自由と解放の機械1」を解放しますか？」を解放しますか？",null);
Check("1分56秒","1분 56초");
Check("あと3日2時間42分56秒","3일 2시간 42분 56초 남음");
Check("植物園 Lv20","식물원 Lv20");
Check("<color=#fff>ドロップ量 +30%</color>","<color=#fff>드롭 수량 +30%</color>");
Check("「label {0}」を解放しますか？","「label {0}」 개방할까요?");

// A controlled fixture verifies ambiguity and withheld titles without altering project decisions.
string fixture=Path.Combine(Path.GetTempPath(),"lily-ui-tests-"+Guid.NewGuid().ToString("N"));
string core=Path.Combine(fixture,"translations","ko");Directory.CreateDirectory(core);
void Save(string name,object value)=>File.WriteAllText(Path.Combine(core,name),JsonSerializer.Serialize(value));
Save("ui.json",new Dictionary<string,string>());Save("names.json",new Dictionary<string,string>());
Save("api_dict.json",new Dictionary<string,object>());Save("scenario_index.json",new Dictionary<string,object>());
var rules=new object[]{
 new{id="ui_confirm_story_unlock",endpoint="/__ui",method="UI",paths=new[]{"*"},source_regex="^「(.{1,300})」を解放しますか？$",ko_format="「{0}」 개방할까요?",translate_captures=new[]{0}},
 new{id="title_stem_test",endpoint="/story_index",paths=new[]{"titles[*]"},source_regex="^(?!確認済の物語2$)確認済の物語([0-9]+)$",ko_format="검수한 이야기 {0}"},
 new{id="title_stem_ambiguous_a",endpoint="/story_index",paths=new[]{"titles[*]"},source_regex="^文脈別の物語([0-9]+)$",ko_format="첫 문맥 {0}"},
 new{id="title_stem_ambiguous_b",endpoint="/quest_index",paths=new[]{"titles[*]"},source_regex="^文脈別の物語([0-9]+)$",ko_format="다른 문맥 {0}"}
};
Save("api_templates.json",rules);
try {
 Load(fixture);
 Check("「確認済の物語3」を解放しますか？","「검수한 이야기 3」 개방할까요?");
 Check("「確認済の物語2」を解放しますか？",null);
 Check("「文脈別の物語1」を解放しますか？",null);
} finally {
 string expectedPrefix=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar+"lily-ui-tests-";
 if(Path.GetFullPath(fixture).StartsWith(expectedPrefix,StringComparison.OrdinalIgnoreCase))Directory.Delete(fixture,true);
}
var output=JsonSerializer.Serialize(new{failures,cases=results},new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
Console.WriteLine(output);if(args.Length>1)File.WriteAllText(args[1],output);Environment.ExitCode=failures==0?0:1;

namespace MelonLoader { public class MelonLogger { public class Instance { public void Msg(string s){} public void Warning(string s){} public void Error(string s){} } } }
namespace MelonLoader.Utils { public static class MelonEnvironment { public static string UserDataDirectory=>Path.GetTempPath(); } }
namespace LilyMod { public static class ImagePatch { public static void LoadFromDisk(string s){} public static Task<bool> PrepareFromCdnAsync(System.Net.Http.HttpClient h,string b,string c,string d)=>Task.FromResult(false); } }
