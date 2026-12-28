using System.Reflection;
using System.Text.Json;
using LilyMod;
using UnityEngine;
using UnityEngine.UI;
using Il2CppTMPro;

LilytransStore.TestLoad(args[0]);
var log=new List<string>();
void Check(bool b,string title) { if(!b) throw new Exception(title);log.Add(title); }
object Call(string name,params object[] p)=>typeof(UiTextPatch).GetMethod(name,BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,p);
object[] Begin(Component c,string value) {
    object[] p=[c,value,null]; Call(c is Text?"Legacy":"Tmp",p); return p;
}
void End(object[] p,Exception e=null) {
    if (e==null) {
        if (p[0] is Text t) t.text=(string)p[1];
        else ((TMP_Text)p[0]).text=(string)p[1];
    }
    if (Call("Finish",e,p[2])!=e) throw new Exception("exception changed");
}
void Put(Component c,string value)=>End(Begin(c,value));
if(args.Length==4) {
    var options=new JsonSerializerOptions{Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    var rows=JsonSerializer.Deserialize<List<Prefab>>(File.ReadAllText(args[2]));
    using var output=new StreamWriter(args[3]);
    foreach(var row in rows) {
        if (!LilytransStore.TryTranslateUi(row.jp,out string ko) || !LilytransStore.ContainsHangul(ko) ||
            PresentationRules.NameField(row.owner)) continue;
        var face=PresentationRules.Select("auto","MPLUSRounded1c-Bold",row.owner,ko,row.size,row.style is 1 or 3);
        output.WriteLine(JsonSerializer.Serialize(new {row,ko,face=face.ToString()},options));
    }
}
var testRoot=MelonLoader.Utils.MelonEnvironment.UserDataDirectory;
try {
 if (args.Length==2 && args[1]=="--chapter-only") {
    ChapterTests.Run(Check);
    Console.WriteLine(JsonSerializer.Serialize(new{count=log.Count,checks=log}));
    return;
 }
 var dir=Directory.CreateDirectory(Path.Combine(LilytransStore.RootDir,"fonts")).FullName;
 Check(new[]{"ButtonLabel icon","ButtonLabel info_button","ButtonLabel CommonButton","CommonOutlineWhiteText PopupWindowBase"}
    .All(n=>PresentationRules.Select("auto","MPLUSRounded1c-Bold",n,"짧은 제목",20,false)==TextFace.Bold),"label role takes priority over parent decoration");
 Check(PresentationRules.Select("auto","MPLUSRounded1c-Bold","icon","장비",20,false)==TextFace.Classic,"regular icon excluded");
 RuntimeModules.Start("ui",6,UiTextPatch.Apply);
 FieldHooks.Start();
 Check((int)LilytransStore.PresentationAreas==127,"all seven response groups with registered hooks");
 PhaseCTests.Run(Check,args[0]);
 var gift=new Text{Id=91069};
 gift.transform.parent=new UnityEngine.Transform{name="PresentWindow"};
 Put(gift,"シリアルコード特典♪");
 Check(gift.text=="시리얼 코드 특전♪","cold gift history uses approved API exact label");
 Put(gift,"運営からの補填です(Poison・Sweet・Festivalログインボーナス)");
 Check(gift.text=="운영팀 보상 지급입니다(Poison・Sweet・Festival 로그인 보너스)","approved English event punctuation");
 var unrelatedGift=new Text{Id=91068};
 Put(unrelatedGift,"シリアルコード特典♪");
 Check(unrelatedGift.text=="シリアルコード特典♪","cold gift label not globally indexed");
 Put(gift,"ハートグミ詰め合わせ × 8");
 Check(gift.text=="하트 구미 모둠 × 8","gift label and quantity");
 Put(gift,"体力テスト　上位50%の報酬です");
 Check(gift.text=="체력 테스트 상위 50% 보상입니다.","gift reason after cell reuse");
 Put(gift,"2026/12/17 20:13に受け取りました");
 Check(gift.text=="2026/12/17 20:13에 수령했습니다","receipt in present window");
 LilytransStore.Config.DisplayLanguage="ja";Call("LegacyEnabled",gift);
 Check(gift.text=="2026/12/17 20:13に受け取りました","restore receipt in Japanese");
 LilytransStore.Config.DisplayLanguage="ko";Call("LegacyEnabled",gift);
 var battle=new Text{Id=91070};
 battle.transform.parent=new UnityEngine.Transform{name="BattleCanvas"};
 Put(battle,"フェルト(サンタ)");
 Check(battle.text=="펠트(산타)","direct character label outside book");
 var rotating=new Text{Id=91071};
 rotating.transform.parent=new UnityEngine.Transform{name="GachaCanvas"};
 const string indexed="[5]【スゥ(雪まつり)】ピックアップガチャ";
 Put(rotating,indexed);
 Check(rotating.text=="[5]【스우(눈 축제)】 픽업 가챠","rotating gacha list slot");
 LilytransStore.Config.DisplayLanguage="ja"; Call("LegacyEnabled",rotating);
 Check(rotating.text==indexed,"restore indexed gacha source");
 LilytransStore.Config.DisplayLanguage="ko"; Call("LegacyEnabled",rotating);
 Check(rotating.text=="[5]【스우(눈 축제)】 픽업 가챠","reapply indexed gacha");
 var outside=new Text{Id=91072};
 Put(outside,indexed);
 Check(outside.text==indexed,"no indexed gacha extrapolation outside gacha");
 if(args.Length>=5) Replay.Run(args[0],args[2],args[3..],(text,value)=>Put(text,value),text=>Call("LegacyEnabled",text));
 PhaseBTests.Run(Check,(c,v)=>Put(c,v),c=>Call(c is Text?"LegacyEnabled":"TmpEnabled",c),Begin,End,Call);
 PortraitTests.Run(Check);
 Check(AssetReadiness.Portrait("res/img/character/chara1001_icon") &&
       AssetReadiness.Portrait("https://assets.test/path/chara2358_list.png?rev=77"),"portrait and icon route");
 Check(!new[]{"story.png","chara12_icon2","chara_icon","chara123_normalEF","inv?chara123_icon",
       "notchara12_icon","chara3_list/other","chara123_icon.jpg",null}.Any(AssetReadiness.Portrait),
       "exclude backgrounds and unrelated routes");
 Check(AssetReadiness.BackgroundOnly(6000,1,true,true),"allow delayed decoration after validated data");
 Check(!AssetReadiness.BackgroundOnly(5999,1,true,true) && !AssetReadiness.BackgroundOnly(6000,1,false,true) &&
       !AssetReadiness.BackgroundOnly(6000,1,true,false) && !AssetReadiness.BackgroundOnly(9999,2,true,true) &&
       !AssetReadiness.BackgroundOnly(9999,0,true,true),"no early, stale, empty or ambiguous background skip");
 AdversarialTests.Run(args[0],Check,Put,c=>Call(c is Text?"LegacyEnabled":"TmpEnabled",c));
 var t=new Text{fontStyle=FontStyle.BoldAndItalic};
 var original=t.font;
 string jp="キャンセル";
 Put(t,jp);
 Check(t.text=="취소" && UiTextPatch.Lookup(t,t.text)?.Source==jp,"real dictionary and source");
 Check(t.font.name=="Noto" && LegacyTypography.Status[TextFace.Bold]=="missing","missing fonts use Noto");
 File.WriteAllText(Path.Combine(dir,"ResourceHanRoundedKR-Bold.ttf"),"corrupt");
 LegacyTypography.ForgetMisses();Call("LegacyEnabled",t);
 Check(t.font.name=="Noto" && LegacyTypography.Status[TextFace.Bold]=="invalid","bad hash uses Noto");
 foreach(var file in Directory.GetFiles(args[1],"*.ttf")) File.Copy(file,Path.Combine(dir,Path.GetFileName(file)),true);
 LegacyTypography.ForgetMisses();Call("LegacyEnabled",t);
 Check(t.font.name.EndsWith("-Bold") && t.fontStyle==FontStyle.Italic,"bold avoids doubling and retains italic");
 var expired=t.font;
 expired.Destroyed=true;
 LilytransStore.PendingUiReload=false;
 Check(LegacyTypography.SettingsFont!=null && LegacyTypography.SettingsFont!=expired &&
       LilytransStore.PendingUiReload,"settings discards dead Unity object and schedules siblings");
 Call("LegacyEnabled",t);
 Check(t.font==LegacyTypography.SettingsFont && t.fontStyle==FontStyle.Italic,"rebind existing caption");
 t.font.Destroyed=true;
 LilytransStore.PendingUiReload=false;
 LegacyTypography.CheckFonts();
 Check(LilytransStore.PendingUiReload,"idle UI notices destroyed font without opening settings");
 Call("LegacyEnabled",t);
 LilytransStore.PendingUiReload=false;
 LegacyTypography.CheckFonts();
 Check(!LilytransStore.PendingUiReload && t.font!=null,"no refresh loop after repair");
 var before=UiTextPatch.Lookup(t,t.text);
 LilytransStore.SetTestTranslation(jp,"취소하기");Call("LegacyEnabled",t);
 Check(t.text=="취소하기" && UiTextPatch.Lookup(t,t.text).Edition>before.Edition,"refresh after edition change");
 LilytransStore.Config.EnableUiTranslation=false;Call("LegacyEnabled",t);
 Check(t.text==jp && t.font==original && t.fontStyle==FontStyle.BoldAndItalic,"recover owned text font and style");
 LilytransStore.Config.EnableUiTranslation=true;Call("LegacyEnabled",t);
 var failed=Begin(t,"닫기");End(failed,new InvalidOperationException());
 Check(UiTextPatch.Lookup(t,"취소하기")?.Source==jp,"exception preserves earlier binding");
 Put(t,"취소하기");Call("LegacyEnabled",t);
 Check(UiTextPatch.Lookup(t,t.text)==null,"same output from game discards stale translation");
 Put(t,"설명입니다. 아주 길게 두 줄로 표시하는 설명입니다.");
 Check(t.font.name.EndsWith("-Medium"),"body medium");
 foreach(var (mode,suffix) in new[]{("bold","-Bold"),("regular","Noto"),("medium","-Medium")}) {
    LilytransStore.Config.LegacyFontMode=PresentationRules.Mode(mode);
    Put(t,"한국어 본문입니다.");
    Check(t.font.name.EndsWith(suffix) && t.fontStyle==FontStyle.Italic,"explicit weight "+mode);
    Check(PresentationRules.Select(mode,"MPLUSRounded1c-Bold","damage","표시",20,true)==TextFace.Classic,
          "preserve special face in "+mode);
 }
 LilytransStore.Config.LegacyFontMode="auto";
 Put(t,"123");Check(t.font==original && t.fontStyle==FontStyle.BoldAndItalic,"number reuse restores original");
 t.transform.name="NameTitle";Put(t,"한국어");
 var other=new Font("other",true);t.font=other;
 Put(t,"123");Check(t.font==other,"respect external game font");
 var another=new Text{Id=2};Put(another,jp);
 var reused=new Text{Id=2,text=another.text};Call("LegacyEnabled",reused);
 Check(UiTextPatch.Lookup(reused,reused.text)==null,"same instance id different object");
 var c=new Text{Id=3,Input=typeof(InputField)};Put(c,jp);Call("LegacyEnabled",c);
 Check(c.text==jp && UiTextPatch.Lookup(c,jp)==null,"legacy inactive input excluded");
 Put(c,"한글 닉네임");Call("LegacyEnabled",c);
 Check(c.text=="한글 닉네임" && c.font.name=="Noto" && UiTextPatch.Lookup(c,c.text)==null,"editable Hangul fallback without tracking");
 Check(PresentationRules.PersonalPath("roster[*].user_name") && PresentationRules.PersonalPath("user_data.name")
    && !PresentationRules.PersonalPath("character_index_canvas.user_character_list[*].name"),"separate user and character names");
 var tmp=new TextMeshProUGUI{Id=4,Input=typeof(TMP_InputField)};Put(tmp,jp);Call("TmpEnabled",tmp);
 Check(tmp.text==jp && UiTextPatch.Lookup(tmp,jp)==null,"TMP input excluded");
 tmp.Input=null;tmp.transform.parent=new Transform{name="Nick_Name"};Put(tmp,jp);
 Check(tmp.text==jp,"nickname field excluded");
 tmp.transform.parent=null;NaninovelPatch.Name=jp;Put(tmp,jp);
 Check(tmp.text==jp,"player name collision");
 NaninovelPatch.Name="";Put(tmp,jp);
 Check(tmp.text=="취소하기","plain TMP translated");
 NaninovelPatch.Name=jp;Call("TmpEnabled",tmp);
 Check(tmp.text==jp && UiTextPatch.Lookup(tmp,tmp.text)==null,"late player-name recognition restores owned original");
 NaninovelPatch.Name="";
 var outer=Begin(tmp,jp);Put(tmp,(string)outer[1]);End(outer);
 Check(UiTextPatch.Lookup(tmp,tmp.text)?.Source==jp,"nested echo");
 var old=Begin(tmp,jp);Put(tmp,"새 내용");End(old,new InvalidOperationException());
 Check(UiTextPatch.Lookup(tmp,tmp.text)==null && tmp.text=="새 내용","nested newer write wins");
 var androidMplus=new Text{Id=90004,font=new Font("MPLUSRounded1c-Bold",true)};
 Put(androidMplus,"한글");
 Check(androidMplus.font.name.EndsWith("-Bold"),"Android MPLUS fallback coverage does not suppress role font");
 Put(androidMplus,"100");
 Check(androidMplus.font.name=="MPLUSRounded1c-Bold","MPLUS restore after Korean text");
 var first=new Text{Id=5};Put(first,jp);
 for (int i=10;i<3200;i++) Put(new Text{Id=i},jp);
 Check(UiTextPatch.Lookup(first,first.text)?.Source==jp,"no 3000-entry reset");
 Put(first,null);Check(UiTextPatch.Lookup(first,"취소하기")==null && first.font.name.StartsWith("MPLUS"),"clear on empty setter");
 LilytransStore.Config.LegacyFontMode="classic";Put(first,jp);
 Check(first.font.name=="Noto","classic mode");
 LilytransStore.Config.LegacyFontMode="medium";Call("LegacyEnabled",first);
 Check(first.font.name.EndsWith("Medium"),"medium mode");
 LilytransStore.SetTestTranslation(jp,null);Call("LegacyEnabled",first);
 Check(first.text==jp,"removed entry restores source");
 RuntimeModules.Start("failure",1,h=>throw new Exception("private text"));
 RuntimeModules.Start("ui",6,UiTextPatch.Apply);
 RuntimeModules.Start("partial",7,UiTextPatch.Apply);
 RuntimeModules.Start("incomplete",6,UiTextPatch.Apply,required:["Absent.Missing"]);
 RuntimeModules.Start("off",1,h=>throw new Exception(),false);
 RuntimeModules.Save();
 string status=File.ReadAllText(Path.Combine(LilytransStore.RootDir,"runtime-status.json"));
 var m=JsonDocument.Parse(status).RootElement.GetProperty("modules");
 string State(string area)=>m.GetProperty(area).GetProperty("state").GetString();
 Check(State("failure")=="failed" && State("ui")=="registered" && State("partial")=="partial" && State("off")=="disabled","failure isolation and partial state");
 Check(State("incomplete")=="partial","missing required target despite nominal count");
 Check(HarmonyLib.Harmony.RolledBack.SetEquals(["kr.lilymod.android.failure"]),"rollback only failed owner");
 Check(!status.Contains("private text") && !status.Contains(jp),"status does not include payloads");
 RuntimeModules.Stop();
 Check(UiTextPatch.Active==0,"clear tracking on stop");
 Check(LegacyTypography.Active==0,"font leases released on stop");
 ChapterTests.Run(Check);
 Console.WriteLine(JsonSerializer.Serialize(new{count=log.Count,checks=log}));
} finally {
 if (Path.GetDirectoryName(testRoot)==Path.TrimEndingDirectorySeparator(Path.GetTempPath()) &&
     Path.GetFileName(testRoot).StartsWith("lily-test-") && Directory.Exists(testRoot)) Directory.Delete(testRoot,true);
}
record Prefab(string id,string owner,string jp,int size,int style,int fit,int lo,int hi,float? width,float? height,int overflow);
