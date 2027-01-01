using System.Reflection;
using System.Text.Json;
using LilyMod;

if (args.Length is < 3 or > 7)
    throw new ArgumentException("Check <cdn> <ui-in.json> <ui-matches.json> [slot-audit.json [obs/texts.jsonl [partial.jsonl [unbound.jsonl]]]]");
if (args.Select(Path.GetFullPath).Distinct(StringComparer.OrdinalIgnoreCase).Count() != args.Length)
{
    Console.Error.WriteLine("Probe inputs and outputs must be separate paths.");
    return 2;
}
var load=typeof(LilytransStore).GetMethod("LoadCoreFromDir",BindingFlags.NonPublic|BindingFlags.Static)!;
void Load(string root)=>load.Invoke(null,new object[]{root});

Load(args[0]);
var seen=new Dictionary<string,string>();
foreach(var jp in JsonSerializer.Deserialize<string[]>(File.ReadAllBytes(args[1]))!) {
 if (LilytransStore.TryTranslateUi(jp,out var ko))seen[jp]=ko;
}
// A translated span can make TryTranslateUi succeed while another line remains Japanese.
// Retain the raw successes in memory for the independent API audit below.
var complete=seen.Where(x=>LilytransStore.CompleteUi(x.Key,x.Value)).ToDictionary();
File.WriteAllText(args[2],JsonSerializer.Serialize(complete));
Console.WriteLine(complete.Count);
// Keep the cold UI baseline unchanged. Slot diagnostics below simulate API observations.
if(args.Length >= 6)
    LilytransStore.PartialRoutes(args[4], args[5], seen);
if(args.Length >= 4)
    LilytransStore.AuditSlots(args[3], args.Length >= 5 ? args[4] : null, args.Length == 7 ? args[6] : null);
return 0;
namespace MelonLoader { public class MelonLogger { public class Instance { public void Msg(string s){} public void Warning(string s){} public void Error(string s){} } } }
namespace MelonLoader.Utils { public static class MelonEnvironment { public static string UserDataDirectory=>Path.GetTempPath(); } }
namespace LilyMod {
 // The offline probe calls LoadCoreFromDir only. Fail closed if a future
 // version starts restoring Unity display assets or staging downloads here.
 public static partial class LilytransStore {
    static readonly Dictionary<string,(string dir,JsonElement data)> DisplayRoots=new();
    static string Rel(string name)=>throw new NotSupportedException("No display storage");
    static bool EnabledDisplay(JsonElement data)=>throw new NotSupportedException("No display storage");
    static void RestoreDisplay(bool local)=>throw new NotSupportedException("Core probe only");
    static Task<string> StageDisplay(Dictionary<string,string> files,CancellationToken token,Action<Exception> recordFailure)=>throw new NotSupportedException("Core probe only");
 }
 internal static class Display {
    internal static JsonElement Read(string name,byte[] bytes)=>throw new NotSupportedException("No display storage");
 }
 public class ImageEntry { public string File,Sha256; public int Width,Height,Bytes; }
 public static class NativeUiPatch { public static void SyncState(string status)=>throw new NotSupportedException("No device sync"); }
 public static class LilyModCore { public const string ModVersion="offline-core-probe"; }
 public static class ImagePatch {
    public static bool LoadFromDisk(string s)=>throw new NotSupportedException("No Unity images");
    public static bool LoadFromDisk(string dir,string hash,List<ImageEntry> entries)=>throw new NotSupportedException("No Unity images");
    public static ImageEntry ParseEntry(string key,JsonElement row)=>throw new NotSupportedException("No Unity images");
 }
}
