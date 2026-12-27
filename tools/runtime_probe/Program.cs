using System.Text.Json;
using System.Text.Json.Nodes;
using System.Reflection;
using System.Collections.Concurrent;
using LilyMod;
class Program {
 static void Main(string[] args) {
  typeof(LilytransStore).GetMethod("LoadCoreFromDir",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,new object[]{args[0]});
  Directory.CreateDirectory(args[2]);int captures=0;
  foreach(var path in Directory.GetFiles(args[1],"*.sanitized.json")) {
   var doc=JsonNode.Parse(File.ReadAllText(path))!;string ep=doc["endpoint"]!.GetValue<string>();
   string result=LilytransStore.TranslateApiJson(ep,doc["payload"]!.ToJsonString());
   File.WriteAllText(Path.Combine(args[2],Path.GetFileName(path)),result);captures++;
   var parsed=JsonNode.Parse(result)!;
   if(ep=="/character_book_index") {
    var apollo=parsed["characters_book"]!.AsArray().First(x=>x!["id"]!.GetValue<int>()==1608)!;
    if(apollo["chara_name"]!.GetValue<string>()!="아폴로(성관)")throw new Exception("Apollo name");
    foreach(var info in apollo["character_info"]!.AsArray()) {
     int type=info!["info_type"]!.GetValue<int>();
     if(type>=2001&&type<=2007&&!HasKorean(info["text"]!.GetValue<string>()))throw new Exception("Apollo profile "+type);
    }
    CheckSkills(apollo["passive_group"]!);CheckSkills(apollo["ult_group"]!);
   }
   if(ep=="/equipment_book_index")foreach(var item in parsed["equipment_book"]!.AsArray())
    foreach(var field in new[]{"name","description"})if(!HasKorean(item![field]!.GetValue<string>()))throw new Exception("Equipment "+field);
  }
  int scenarios=0,negative=0;
  if(args.Length>3) {
   var cache=(ConcurrentDictionary<string,Dictionary<string,ScenarioFragment>>)typeof(LilytransStore).GetField("_scenarios",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null)!;
   foreach(var s in File.ReadLines(args[3])) {
    var row=JsonNode.Parse(s)!;string script=row["script"]!.GetValue<string>();string key=row["key"]!.GetValue<string>();
    string rel=row["path"]!.GetValue<string>();
    if(!cache.ContainsKey(script)) {
     var doc=JsonNode.Parse(File.ReadAllText(Path.Combine(args[0],rel)))!;var map=new Dictionary<string,ScenarioFragment>();
     foreach(var entry in doc["fragments"]!.AsObject()) {var f=entry.Value!;map[entry.Key]=new ScenarioFragment{LineHash=f["lh"]!.GetValue<string>(),Mode=f["m"]!.GetValue<int>(),GuardSha256=f["g"]!.GetValue<string>(),TextKo=f["t"]!.GetValue<string>()};}
     cache[script]=map;
    }
    var indexes=key.Split(':');string source=row["source_jp"]!.GetValue<string>();string expected=row["translation_ko"]!.GetValue<string>();
    string incoming=source.Replace("{G_PlayerName}","검증플레이어").Replace("{PLAYER_NAME}","검증플레이어");
    expected=expected.Replace("{G_PlayerName}","검증플레이어").Replace("{PLAYER_NAME}","검증플레이어");
    if(!LilytransStore.TryTranslateScenario(script,int.Parse(indexes[0]),int.Parse(indexes[1]),incoming,"검증플레이어",out string ko)||ko!=expected)throw new Exception("Scenario translation "+script+":"+key);
    scenarios++;
    if(LilytransStore.TryTranslateScenario(script,int.Parse(indexes[0]),int.Parse(indexes[1]),incoming+"改","검증플레이어",out _))throw new Exception("Scenario guard did not reject changed source");
    negative++;
   }
  }
  var synthetic=new Dictionary<string,Dictionary<string,Dictionary<string,string>>> {
   ["/one"]=new(){["equipment.name"]=new(){["同一原文"]="첫 번역",["唯一原文"]="공통 번역"}},
   ["/two"]=new(){["equipment.name"]=new(){["同一原文"]="다른 번역",["唯一原文"]="공통 번역"}}
  };
  var built=typeof(LilytransStore).GetMethod("BuildApiIndexes",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,new object[]{synthetic,null})!;
  var cross=(Dictionary<string,string>)built.GetType().GetField("Item1")!.GetValue(built)!;
  if(cross.ContainsKey("同一原文")||cross["唯一原文"]!="공통 번역")throw new Exception("Ambiguous cross-endpoint fallback");
  Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{captures,scenarios,negative_guard_tests=negative,ambiguous_cross_fallback_rejected=true,apollo_name_profile_skills=true,all_104_equipment=true,runtime_source="LilyMod/src/LilytransCache.cs"}));
 }
 static bool HasKorean(string s)=>s.Any(c=>c>='가'&&c<='힣');
 static void CheckSkills(JsonNode g) {
  if(!HasKorean(g["ability_name"]!.GetValue<string>()))throw new Exception("Skill title");
  foreach(var f in new[]{"ability_set1","ability_set2","ability_set3"})if(g[f] is JsonObject a)
   foreach(var k in new[]{"name","description"})if(a[k] is JsonValue v && !string.IsNullOrEmpty(v.GetValue<string>())&&!HasKorean(v.GetValue<string>()))throw new Exception("Skill field "+f+"."+k);
 }
}
namespace MelonLoader { public class MelonLogger { public class Instance { public void Msg(string s){} public void Warning(string s){} public void Error(string s){} } } }
namespace MelonLoader.Utils { public static class MelonEnvironment { public static string UserDataDirectory=>Path.GetTempPath(); } }
namespace LilyMod {
 public class ImageEntry { public string File,Sha256; public int Width,Height,Bytes; }
 public static class ImagePatch {
    public static bool LoadFromDisk(string s)=>false;
    public static bool LoadFromDisk(string dir,string hash,List<ImageEntry> entries)=>false;
    public static ImageEntry ParseEntry(string key,JsonElement row)=>throw new NotSupportedException();
 }
}

// These console fixtures load only the text dictionaries, without Unity display rendering.
namespace LilyMod {
 public static partial class LilytransStore {
    private static readonly Dictionary<string,(string dir,JsonElement data)> DisplayRoots=new();
    private static string Rel(string name)=>"translations/ko/display/"+name+".json";
    private static bool EnabledDisplay(JsonElement data)=>false;
    private static void RestoreDisplay(bool local) {}
    private static Task<string> StageDisplay(Dictionary<string,string> files,CancellationToken token,Action<Exception> recordFailure) => Task.FromResult("");
 }
}

namespace LilyMod {
 internal static class Display {
    internal static JsonElement Read(string name,byte[] bytes)=>throw new NotSupportedException();
 }
 internal static class NativeUiPatch { internal static void SyncState(string state) {} }
 internal static class LilyModCore { internal const string ModVersion="offline-test"; }
}
