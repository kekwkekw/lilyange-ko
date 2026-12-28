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
Check("メインクエスト 第1部 1章","메인 퀘스트 제1부 1장");
Check("メインクエスト 第1部 8章","메인 퀘스트 제1부 8장");
Check("メインクエスト　第２部 １１章","메인 퀘스트 제2부 11장");
Check("メインクエスト 第1部 8章外伝",null);
Check("メインクエスト 第１部 １章","메인 퀘스트 제1부 1장");
const string cost="11個消費して1枚射ちます", costKo="11개를 소모해 표적 1장을 쏩니다";
const string best="自己ベスト：0.0 m（あと 0.1 m で更新）", bestKo="개인 최고 기록: 0.0 m (0.1 m 더 가면 갱신)";
Check(cost,costKo);
Check("\n"+cost,"\n"+costKo);
Check(" \r\n\r\n"+cost+" "," \r\n\r\n"+costKo+" ");
Check("ゴールド\n"+cost,"골드\n"+costKo);
Check("未知のアイテム\n"+cost,"未知のアイテム\n"+costKo);
Check("<color=#fff>ゴールド</color>\n"+cost,"<color=#fff>골드</color>\n"+costKo);
Check(best,bestKo);
Check(best+"\n",bestKo+"\n");
Check(best+"\r\n",bestKo+"\r\n");
Check("<color=#fff>"+best+"</color>","<color=#fff>"+bestKo+"</color>");
Check(best+"\r\n次へ",bestKo+"\r\n다음");
foreach(var (label,ko) in new[]{(cost,costKo),(best,bestKo)}) {
 Check("ミッション達成："+label,"미션 달성: "+ko);
 Check("「"+label+"」を解放しますか？","「"+ko+"」 개방할까요?");
}
const string choc="全星必見！？最高級素材で１からチョコ作ってみた！";
const string chocKo="온 우주 필견!? 최고급 재료로 １부터 초콜릿을 만들어 봤다! ";
Check(choc+"２",chocKo+"2");
Check("「"+choc.Replace('１','1')+"99」を解放しますか？","「"+chocKo+"99」 개방할까요?");
Check("１００ゴールドを消費して\nガチャチケットを購入しますか？","100골드를 소비하여\n「가챠 티켓」 구매할까요?");
Check("２０２６/１２/３１ ２３:５９:００から、\n「ビブリオ・キーリング」を消費して解放できます。","2026/12/31 23:59:00부터,\n「비블리오 키링」 소비 시 개방할 수 있습니다.");
Check("ノーマル　記録期間：～２０２７/１/８ ４:５９　（上位１００位まで表示）","노멀　기록 기간: ~2027/1/8 4:59　(상위 100위까지 표시)");
Check("한글１２\n１１個消費して1枚射ちます","한글１２\n"+costKo);
Check("スタミナ：16 軽減キャンペーン中!","스태미나：16 소비 감소 캠페인 중!");
Check("必要なファイルをダウンロードしますか？\n合計サイズ：11.68 MB\n\nWi-Fi環境でのダウンロードを推奨します。\n通信環境によっては時間がかかる場合があります。","필요한 파일을 다운로드할까요?\n전체 크기 11.68 MB\n\nWi-Fi 환경에서 다운로드하는 것을 권장합니다.\n통신 환경에 따라 시간이 걸릴 수 있습니다.");
Check("必要なファイルをダウンロードしますか？\n合計サイズ：1.19 GB\n\nWi-Fi環境でのダウンロードを推奨します。\n通信環境によっては時間がかかる場合があります。","필요한 파일을 다운로드할까요?\n전체 크기 1.19 GB\n\nWi-Fi 환경에서 다운로드하는 것을 권장합니다.\n통신 환경에 따라 시간이 걸릴 수 있습니다.");
Check("親愛度：レベル15達成【シュー】","친밀도 레벨 15 달성【슈】");
Check("りりあん体力テスト","리리안 체력 테스트");
Check("2026年12月21日 04時59分まで","2026년 12월 21일 04시 59분까지");
Check("親愛度：レベル15達成【未知の人物】",null);
Check("ルナストライク：+3達成【モル】","루나 스트라이크: +3 달성【몰】");
Check("あと １２ 日","12일 남음");
Check("あと{0}日",null);
Check("魔獣ヨーウィーからの挑戦状！1","마수 요위의 도전장! 1");
Check("魔獣ヨーウィーからの挑戦状！2","마수 요위의 도전장! 2");
Check("魔獣ヨーウィーからの挑戦状！１２３","마수 요위의 도전장! 123");
Check("「魔獣ヨーウィーからの挑戦状！2」を解放しますか？","「마수 요위의 도전장! 2」 개방할까요?");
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

Check("待機","대기");
Check("待機2","대기2");
Check("攻撃①","공격①");
Check("攻撃②","공격②");
Check("被ダメ","피격");
Check("ダウン","다운");
Check("歩き","걷기");
Check("タッチ","터치");
Check("あなたの記録","내 기록");
Check("記録なし","기록 없음");
Check("新しいデータがあります","새 데이터가 있습니다");
Check("タイトルに戻ります","타이틀로 돌아갑니다");
Check("多重ログインエラー","중복 로그인 오류");
Check("2回スキップします","2회 스킵합니다");
Check("スタミナを消費して6回スキップします","스태미나를 소비해 6회 스킵합니다");
Check("30個使用でスタミナを110回復","30개 사용 시 스태미나 110 회복");
Check("1個使用で挑戦回数を3回復","1개 사용 시 도전 횟수 3 회복");
Check("1回のバトルで合計400,000ダメージ与える。","전투 1회에서 총 400,000 피해를 준다.");
Check("バッジ【パセリ(おめかし)】","배지【파세리(단장)】");
Check("ベース【パセリ(おめかし)+】","베이스【파세리(단장)+】");
Check("ベース【未登録の人物+】",null);
Check("ハートグミ詰め合わせ × 8","하트 구미 모둠 × 8");
Check("ガラスのバラ(UR) × 3","유리 장미(UR) × 3");
Check("体力テスト　上位50%の報酬です","체력 테스트 상위 50% 보상입니다.");
Check("12/17 メンテナンスご協力のお礼","12/17 점검 협조 감사 보상");
Check("2026/12/17 20:13に受け取りました","2026/12/17 20:13에 수령했습니다");
Check("イベントステージLv1をクリアすると開放されます。","이벤트 스테이지 Lv1 클리어 시 개방됩니다.");
Check("未登録の品 × 3",null);
Check("2回スキップしますかも",null);
Check("ミッション、ショップ","미션, 상점");
Check("イベント、ステージドロップ","이벤트, 스테이지 드롭");
Check("交換所、ミッション、ショップ、ステージ報酬","교환소, 미션, 상점, 스테이지 보상");
Check("ミッション、交換所、ショップ、ログインボーナス、ステージ報酬","미션, 교환소, 상점, 로그인 보너스, 스테이지 보상");
Check("必要数","필요 수");
Check("DMM ポイント","DMM 포인트");
Check("藍沢夏癒(コハル) 夏乃うめ(ルミナ)","아이자와 나츠유(코하루) 나츠노 우메(루미나)");
Check("終了確認","종료 확인");
Check("ゲームを終了しますか？","게임을 종료할까요?");
Check("お問い合わせ","문의하기");
Check("お問い合わせへのご注意","문의 시 유의사항");
Check("お問い合わせへ","문의하기");
Check("ご意見・ご要望へ","의견·요청 보내기");
Check("不具合の報告へ","오류 신고하기");
Check("特定商取引法に基づく表示","특정상거래법에 따른 표시");
Check("GAMESチャットサポート","GAMES 채팅 지원");
Check("よりご連絡ください。","을 통해 문의해 주세요.");
Check("このゲーム「りりぃあんじぇ」に関する操作方法や不具合等のお問い合わせはこちらで承ります。","게임 「리리안제」의 조작 방법이나 오류 등에 관한 문의는 이곳에서 접수합니다.");
Check("※いただいたお問い合わせは通常ゲーム提供者より72時間以内に返信致します。","※접수된 문의에는 보통 게임 제공자가 72시간 이내에 답변합니다.");
Check("※繁忙期、長期休業時期につきましてはご返信にお時間を頂く場合がございます。いただいた順にご返信致しますのでご了承いただけますと幸いです。","※문의가 많거나 장기 휴무인 경우 답변이 늦어질 수 있습니다. 접수 순서대로 답변드리니 양해 부탁드립니다.");
Check("コミュニティ機能やDMMポイントチャージに関するお問い合わせに関しましては、別途","커뮤니티 기능이나 DMM 포인트 충전에 관한 사항은 별도로 ");
Check("残り0回","0회 남음");
Check("1回&10回(1～10回目)","1회&10회(1～10번째)");
Check("5日目","5일째");
Check("93075票","93075표");
Check("0票","0표");
Check("12位","12위");
Check("100000個","100000개");
Check("到達フロア 55F","도달 층 55F");
Check("必要数：40個","필요 수：40개");
Check("2026年12月21日04時59分まで","2026년 12월 21일 04시 59분까지");
Check("結果発表：2026年12月1日4:59まで","결과 발표: 2026년 12월 1일 4:59까지");
Check("販売期間：2026/12/01 04:59まで","판매 기간: 2026/12/01 04:59까지");
Check("このパスは2026/12/29 04:59に削除されます。","이 패스는 2026/12/29 04:59에 삭제됩니다.");
Check("勝手に変換しないユーザー名",null);
// Gacha body is translated by its scoped API field before display.
Check("獲得確率について",null);
// Optional local sanitized captures exercise real profile structures without publishing player data.
if (args.Length > 3) {
 var expected=JsonSerializer.Deserialize<Dictionary<string,string>>(File.ReadAllText(args[3]))!;
 int titleChecks=0, privacyChecks=0;
 void Compare(JsonElement before, JsonElement after) {
  if(before.ValueKind==JsonValueKind.Object) {
   if(before.TryGetProperty("achievement_id",out _) && before.TryGetProperty("text",out var title)) {
    string source=title.GetString()!;
    bool pass=after.GetProperty("text").GetString()==(expected.TryGetValue(source,out var ko)?ko:source);
    titleChecks++;if(!pass)failures++;
   }
   foreach(var p in before.EnumerateObject()) {
    if(p.Name is "user_name" or "player_name" or "user_comment") {
     privacyChecks++;if(p.Value.GetRawText()!=after.GetProperty(p.Name).GetRawText())failures++;
    }
    Compare(p.Value,after.GetProperty(p.Name));
   }
  } else if(before.ValueKind==JsonValueKind.Array) {
   for(int i=0;i<before.GetArrayLength();i++)Compare(before[i],after[i]);
  }
 }
 int initialFailures=failures;
 foreach(string file in Directory.GetFiles(args[2],"*.json")) {
  using var capture=JsonDocument.Parse(File.ReadAllText(file));var root=capture.RootElement;
  var payload=root.GetProperty("payload");string endpoint=root.GetProperty("endpoint").GetString()!;
  using var translated=JsonDocument.Parse(LilytransStore.TranslateApiJson(endpoint,payload.GetRawText()));
  Compare(payload,translated.RootElement);
 }
 results.Add(new{profile_title_checks=titleChecks,player_field_checks=privacyChecks,pass=failures==initialFailures});
}

// A controlled fixture verifies ambiguity and withheld titles without altering project decisions.
string fixture=Path.Combine(Path.GetTempPath(),"lily-ui-tests-"+Guid.NewGuid().ToString("N"));
string core=Path.Combine(fixture,"translations","ko");Directory.CreateDirectory(core);
void Save(string name,object value)=>File.WriteAllText(Path.Combine(core,name),JsonSerializer.Serialize(value));
Save("ui.json",new { sentinel="ok" });
Save("names.json",new Dictionary<string,string> { ["sentinel"]="ok", ["試験１"]="전각 이름", ["試験1"]="반각 이름" });
Save("api_dict.json",new { sentinel=new{label=new{sentinel="ok"}} });
Save("scenario_index.json",new{sentinel=new{path="translations/ko/scenarios/test/sentinel.json",sha256=new string('0',64)}});
var rules=new object[]{
 new{id="ui_confirm_story_unlock",endpoint="/__ui",method="UI",paths=new[]{"*"},source_regex="^「(.{1,300})」を解放しますか？$",ko_format="「{0}」 개방할까요?",translate_captures=new[]{0}},
 new{id="title_stem_test",endpoint="/story_index",paths=new[]{"titles[*]"},source_regex="^(?!確認済の物語2$)確認済の物語([0-9]+)$",ko_format="검수한 이야기 {0}"},
 new{id="title_stem_ambiguous_a",endpoint="/story_index",paths=new[]{"titles[*]"},source_regex="^文脈別の物語([0-9]+)$",ko_format="첫 문맥 {0}"},
 new{id="title_stem_ambiguous_b",endpoint="/quest_index",paths=new[]{"titles[*]"},source_regex="^文脈別の物語([0-9]+)$",ko_format="다른 문맥 {0}"}
};
Save("api_templates.json",rules);
try {
 Load(fixture);
 Check("「試験１」を解放しますか？","「전각 이름」 개방할까요?");
 Check("「試験1」を解放しますか？","「반각 이름」 개방할까요?");
 Check("「確認済の物語3」を解放しますか？","「검수한 이야기 3」 개방할까요?");
 Check("「確認済の物語2」を解放しますか？",null);
 Check("「文脈別の物語1」を解放しますか？",null);
 Check("文脈別の物語1",null);
 Check("確認済の物語2",null);
} finally {
 string expectedPrefix=Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar+"lily-ui-tests-";
 if(Path.GetFullPath(fixture).StartsWith(expectedPrefix,StringComparison.OrdinalIgnoreCase))Directory.Delete(fixture,true);
}
var output=JsonSerializer.Serialize(new{failures,cases=results},new JsonSerializerOptions{WriteIndented=true,Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping});
Console.WriteLine(output);if(args.Length>1)File.WriteAllText(args[1],output);Environment.ExitCode=failures==0?0:1;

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
