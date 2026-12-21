using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Il2CppNaninovel;
using Il2CppNaninovel.UI;
using Il2CppTMPro;
using LilyMod;

static class PhaseCTests
{
    static void Call(string name,params object[] p)=>typeof(StoryViews).GetMethod(name,BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,p);
    internal static void Run(Action<bool,string> check,string root)
    {
        var c=LilytransStore.Config;
        var old=DialogueOptions.From(c);
        string file=Path.Combine(LilytransStore.RootDir,"config.json");
        File.WriteAllText(file,"""{"DisplayLanguage":"ko","EnableAuthCapture":false,"developer":{"key":1},"DialogueWindowAlpha":-1}""");
        var original=File.ReadAllText(file);
        var draft=old with {DisplayLanguage="ja",DialogueWindowAlpha=0.3f,DialogueAuthorNameAlpha=0.6f,LegacyFontMode="medium"};
        var edit=new DialogueEdit(file,c);
        edit.Preview(draft,c);
        check(LilytransStore.OriginalUi && c.DialogueWindowAlpha==0.3f && File.ReadAllText(file)==original,"draft effects without saving");
        edit.Cancel(c);
        check(DialogueOptions.From(c)==old && File.ReadAllText(file)==original,"cancel restores previous session");
        edit=new(file,c);
        edit.Preview(draft,c);
        edit.Accept(c,false,old);
        check(File.ReadAllText(file)==original && DialogueOptions.From(c)==draft,"session only");
        edit=new(file,c);
        edit.Preview(old,c);
        edit.Cancel(c);
        check(DialogueOptions.From(c)==draft,"cancel restores a temporary override");
        edit=new(file,c);
        File.WriteAllText(file,original.Replace(":1}",":2}"));
        edit.Accept(c,true,old);
        var saved=JsonNode.Parse(File.ReadAllText(file));
        check((int)saved["developer"]["key"]==2 && !(bool)saved["EnableAuthCapture"] && (string)saved["DisplayLanguage"]=="ja" &&
            saved["EnableTextReadability"]==null && (float)saved["DialogueAuthorNameAlpha"]==0.6f,"save override with unknown unrelated fields preserved");
        edit=new(file,c);
        edit.Preview(old,c);
        File.WriteAllText(file,"""{"DisplayLanguage":"conflict"}""");
        bool rejected=false;
        try{edit.Accept(c,true,draft);}catch(IOException){rejected=true;}
        edit.Cancel(c);
        check(rejected && File.ReadAllText(file).Contains("conflict") && DialogueOptions.From(c)==draft,"external conflict leaves both originals intact");
        edit=new(file,c);
        edit.Preview(old,c);
        File.WriteAllText(file,"{");
        rejected=false;
        try{edit.Accept(c,true,draft);}catch(JsonException){rejected=true;}
        edit.Cancel(c);
        check(rejected && File.ReadAllText(file)=="{" && DialogueOptions.From(c)==draft,"invalid external edit fails without truncation");
        check(!(draft with {DialogueWindowAlpha=float.NaN}).Valid && !(draft with {DisplayLanguage="xx"}).Valid,"invalid option rejected");
        old.Apply(c);
        File.Delete(file);

        // These prologue labels are independent of the already-translated lines.
        foreach(var (prologueLabelJp,translation) in new[]{("子供","아이"),("おばちゃん","아주머니"),("村人の悲鳴","마을 사람의 비명")}) {
            var part=new StoryPart(prologueLabelJp,Kind:"name");
            c.DisplayLanguage="ko";
            check(part.Render()==translation,"prologue speaker "+prologueLabelJp);
            c.DisplayLanguage="ja";
            check(part.Render()==prologueLabelJp,"original speaker "+prologueLabelJp);
        }
        old.Apply(c);

// Exercise the same click handler, session and command parser as Android.
        var printer=new GameSettingsPreviewPrinter();
        var graphic=printer.revealableText;
        var attach=typeof(SettingsPanel).GetMethod("Attach",BindingFlags.NonPublic|BindingFlags.Static);
        printer.RevealableText.Text="キャンセル";
        attach.Invoke(null,[printer]);
        SettingsPanel.Reloaded();
        Tick(null);
        check(NativeUiPatch.Last=="button-show","settings launcher visible in text preview");
        check(printer.RevealableText.Text=="취소","settings preview uses UI translation");
        string Open() {
            Tick("open");
            return NativeUiPatch.Last.Split('|')[0];
        }
        void Tick(string value) {
            NativeUiPatch.Response=value;
            for(int i=0;i<6;i++)SettingsPanel.Tick();
            c=LilytransStore.Config; // Hot reload replaces the config instance.
        }
        string id=Open();
        Tick("old|1|"+JsonSerializer.Serialize(draft));
        check(SettingsPanel.Editing && DialogueOptions.From(c)==old,"stale modal ignored");
        Tick(id+"|0|"+JsonSerializer.Serialize(draft));
        check(printer.RevealableText.Text=="キャンセル" && SettingsPanel.Editing && DialogueOptions.From(c)==draft && !File.Exists(file),"apply modal preview");
        Tick(Open()+"|cancel");
        check(!SettingsPanel.Editing && DialogueOptions.From(c)==old && !File.Exists(file),"back cancels preview");
        Tick(Open()+"|0|"+JsonSerializer.Serialize(draft));
        graphic.canvasRenderer.Alpha=0;Tick(null);
        check(!SettingsPanel.Editing && DialogueOptions.From(c)==old,"hidden settings cancel preview");
        graphic.canvasRenderer.Alpha=1;
        Tick(Open()+"|1|"+JsonSerializer.Serialize(draft));
        check(!SettingsPanel.Editing && DialogueOptions.From(c)==draft && !File.Exists(file),"session survives menu close");
        Tick(Open()+"|2|"+JsonSerializer.Serialize(draft));
        check(!SettingsPanel.Editing && (string)JsonNode.Parse(File.ReadAllText(file))["DisplayLanguage"]=="ja","persist prior session through modal");
        SettingsPanel.Stop();
        check(NativeUiPatch.Last=="button-hide" && DialogueVisualPatch.Count>=5,"visual refresh and tap target cleanup");
        var home=new Il2Cpp.SettingWindowContent();
        void Home(string method)=>typeof(SettingsPanel).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Static).Invoke(null,[home]);
        Home("HomeOpened"); Tick(null);
        check(NativeUiPatch.Last=="button-show","home settings works without story preview");
        var token=Open();
        Home("HomeClosed");
        Tick(token+"|2|"+JsonSerializer.Serialize(old));
        check(!SettingsPanel.Editing && NativeUiPatch.Last=="button-hide" && DialogueOptions.From(c)==old &&
            (string)JsonNode.Parse(File.ReadAllText(file))["DisplayLanguage"]=="ko","rapid OK after save commits before hiding");
        Home("HomeOpened"); Tick(null);
        Tick(Open()+"|0|"+JsonSerializer.Serialize(draft));
        home.root.activeInHierarchy=false;Tick(null);
        check(NativeUiPatch.Last=="button-hide" && !SettingsPanel.Editing && DialogueOptions.From(c)==old,"inactive home cancels only preview");
        home.root.activeInHierarchy=true;Tick(null);
        Tick(Open()+"|2|"+JsonSerializer.Serialize(draft));
        Home("HomeClosed"); Tick(null);
        check(NativeUiPatch.Last=="button-hide" && DialogueOptions.From(c)==draft &&
            (string)JsonNode.Parse(File.ReadAllText(file))["DisplayLanguage"]=="ja","saved language survives home close");
        SettingsPanel.Stop();
        File.Delete(file);
        old.Apply(c);
        LilytransStore.PendingUiReload=false;

        const string jp="むかしむかし　この　せかい　が　まだなかったころ",ko="옛날 옛적, 아직 이 세계가 존재하지 않았을 무렵";
        const string second="なにもない　くうかんに　かみさまが　うまれました",ko2="아무것도 없는 공간에 신이 태어났습니다.";
        var a=new StorySpot("10101",8,0);
        var b=new StorySpot("10101",10,0);
        var view=new RevealableTextPrinterPanel();
        var live=view.RevealableText;
        void Print(StorySpot spot,string incoming,string raw,string template=null) {
            StoryViews.Begin(spot,raw,template);
            Write(incoming);
        }
        void Write(string incoming) {
            object[] args=[view,incoming,null];
            Call("Printing",args);
            live.Text=(string)args[1];
            Call("Printed",args);
        }
        c.DisplayLanguage="ko";
        // Observed on Android: PrintText, raw text plus LF, next PrintText
        // with both original fragments. A second write need not start a turn.
        const string x="最初の行",y="次の行",kx="첫 번째 줄",ky="다음 줄";
        var one=new StorySpot("inline-fixture",28,0);
        var two=one with{Inline=2};
        LilytransStore.TestFragment(one,x,kx);
        LilytransStore.TestFragment(two,y,ky);
        Print(one,x,x);
        Write(x+"\n");
        check(live.Text==kx+"\n","standalone raw line break");
        Print(two,x+"\n"+y,y);
        check(live.Text==kx+"\n"+ky,"append after a standalone line break");
        Write(x+"\n"+y);
        check(live.Text==kx+"\n"+ky,"same turn full raw rewrite");
        c.DisplayLanguage="ja";StoryViews.Tick(true);
        check(live.Text==x+"\n"+y,"raw fragment sequence restored");
        c.DisplayLanguage="ko";StoryViews.Tick(true);
        check(live.Text==kx+"\n"+ky,"fragment sequence translated again");
        Print(one,x,x);
        StoryViews.Begin(two,y);
        Write(x);
        check(live.Text==kx,"late prefix during next inline command");
        Write("");Write(x+"\r\n"+y);
        check(live.Text==kx+"\r\n"+ky,"recover coalesced inline writes after clear");
        Write("unrelated "+x+"\n"+y);
        check(live.Text=="unrelated "+x+"\n"+y,"unknown inline prefix left intact");
        StoryViews.Begin(one,x);StoryViews.Begin(two,y);
        Write(x+"\n"+y);
        check(live.Text==kx+"\n"+ky,"no first setter");
        Write("");
        StoryViews.Begin(b,second);
        Write(x+"\n"+second);
        check(live.Text==x+"\n"+second,"never reconstruct across scripts");
        check(new StoryPart(jp,b,"","line").Render()==jp && new StoryPart(jp+"!",a,"","line").Render()==jp+"!","spot and raw hash both mandatory");
        LilytransStore.DeferStory("mock",100);
        check(!LilytransStore.CanFetchStory("mock",15099) && LilytransStore.CanFetchStory("mock",15100),"bounded retry interval");
        Print(a,jp,jp);
        check(live.Text==ko,"approved line before reveal");
        LilytransStore.TestSetPending("10101",true);
        Print(a,jp,jp);
        check(live.Text==jp,"uncached line stays original");
        LilytransStore.TestSetPending("10101",false);
        StoryViews.Tick(false);
        check(live.Text==ko,"same-turn cache commit updates first line");
        live.Revealing=true;live.RevealProgress=0.4f;
        c.DisplayLanguage="ja";
        StoryViews.Tick(true);
        check(live.Text==ko && live.RevealProgress==0.4f,"hold language swap during typing");
        live.Revealing=false;live.RevealProgress=1;
        for(int i=0;i<6;i++)StoryViews.Tick(false);
        check(live.Text==jp,"swap after reveal without reprinting");
        c.DisplayLanguage="ko";LilytransStore.StoryRevision++;
        StoryViews.Tick(false);
        check(live.Text==ko,"late delivery refresh");
        Print(b,ko+"\n"+second,second);
        check(live.Text==ko+"\n"+ko2,"append on a translated prefix");
        c.DisplayLanguage="ja";StoryViews.Tick(true);
        check(live.Text==jp+"\n"+second,"restore both original fragments");
        StoryViews.Begin(a,jp);
        c.DisplayLanguage="ko";LilytransStore.StoryRevision++;StoryViews.Tick(false);
        check(live.Text==jp+"\n"+second,"late prior turn cannot paint after advance");
        Print(a,jp,jp);
        live.Text="different";
        c.DisplayLanguage="ja";StoryViews.Tick(true);
        check(live.Text=="different","new writer wins");
        Print(a,jp,jp);
        view.isActiveAndEnabled=false;
        c.DisplayLanguage="ko";StoryViews.Tick(true);
        check(live.Text==jp,"inactive printer deferred");
        view.isActiveAndEnabled=true;
        for(int i=0;i<30;i++)StoryViews.Tick(false);
        check(live.Text==ko,"resume same line after activation");
        c.DisplayLanguage="ko";
        var speaker=new TextMeshProUGUI{Id=9014,text="シュー"};
        view.AuthorNamePanel.Children=[speaker];speaker.transform.parent=view.AuthorNamePanel.transform;
        Call("Author",view,"シュー");
        check(speaker.text=="슈","printer speaker bound to author panel only");
        c.DisplayLanguage="ja";StoryViews.Tick(true);
        check(speaker.text=="シュー","printer speaker reverts with language");
        c.DisplayLanguage="ko";
        var line=new TextMeshProUGUI{Id=9011,text=jp};
        var author=new TextMeshProUGUI{Id=9012,text="シュー"};
        var cell=new BacklogMessage{Id=9010,Children=[line,author],Message=jp,Author=author.text,Voice="original",rollbackSpot=new("10101",8,0)};
        line.transform.parent=author.transform.parent=cell.transform;
        Call("Initialized",cell,jp,"シュー",cell.rollbackSpot);
        check(line.text==ko && author.text=="슈" && cell.Message==jp && cell.Author=="シュー","backlog uses raw model and separate labels");
        cell.Message=line.text=jp+second;
        StoryViews.Begin(b,second);
        Call("MessageChanged",cell,cell.Message);
        Call("Appended",cell,second);
        check(line.text==ko+ko2 && cell.Voice=="original" && cell.rollbackSpot.LineIndex==8,"backlog append retains rollback spot and voice");
        c.DisplayLanguage="ja";StoryViews.Tick(true);
        check(line.text==cell.Message && author.text==cell.Author,"backlog and author restore");
        c.DisplayLanguage="ko";
        NaninovelPatch.Name="シュー";
        StoryViews.Tick(true);
        check(author.text=="シュー","player name collision");
        NaninovelPatch.Name="";
        Call("ResetCell",cell);
        line.text="other";StoryViews.Tick(true);
        check(line.text=="other","reused backlog cell is released");
        var choice=new ChoiceState{Summary="キャンセル",Id="01",OnSelectScript="jump"};
        var button=new ChoiceHandlerButton{Id=9020,Children=[line]};
        line.transform.parent=button.transform;
        line.text=choice.Summary;
        Call("Choice",button,choice);
        check(line.text=="취소" && choice.Summary=="キャンセル" && choice.Id=="01" && choice.OnSelectScript=="jump","choice presentation preserves actions");
        var hist=new TextMeshProUGUI{Id=9030,text="<b>▶ キャンセル</b>"};
        cell.Children=[hist];hist.transform.parent=cell.transform;cell.Message=hist.text;
        var summary=new Il2CppSystem.Collections.Generic.List<Il2CppSystem.Tuple<string,bool>>{new(choice.Summary,true)};
        Call("ChoiceHistory",new BacklogPanel{LastMessage=cell},summary);
        check(summary[0].Item1==choice.Summary && summary[0].Item2,"selected tuple retained");
        check(hist.text=="<b>▶ 취소</b>" && cell.Message=="<b>▶ キャンセル</b>","history retains selection and markup");
        c.DisplayLanguage="ja";StoryViews.Tick(true);
        check(line.text==choice.Summary && hist.text==cell.Message,"choice history and live choices return to Japanese");
        // Auto-advance simulation: both source scripts arrive late, newest first.
        // The old line cannot repaint the new printer or reset a partial reveal.
        const string next="うっ……！",translatedNext="윽……!";
        c.DisplayLanguage="ko";
        LilytransStore.TestSetPending("10101",true);
        LilytransStore.TestSetPending("10102",true);
        Print(a,jp,jp);
        Print(new StorySpot("10102",11,0),next,next);
        live.Revealing=true;live.RevealProgress=0.41f;
        LilytransStore.TestSetPending("10102",false);
        StoryViews.Tick(false);
        check(live.Text==next && live.RevealProgress==0.41f && line.text=="취소" && hist.text=="<b>▶ 취소</b>",
            "new line received mid-reveal, independent choice and history repainted");
        c.DisplayLanguage="ja";StoryViews.Tick(true);
        LilytransStore.TestSetPending("10101",false);StoryViews.Tick(false);
        c.DisplayLanguage="ko";StoryViews.Tick(true);
        check(live.Text==next && live.RevealProgress==0.41f && cell.Voice=="original" && cell.rollbackSpot.LineIndex==8 &&
            summary[0].Item2 && choice.OnSelectScript=="jump","arrival of previous script cannot repaint or modify selection");
        live.Revealing=false;live.RevealProgress=1f;
        for(int i=0;i<8;i++)StoryViews.Tick(false);
        check(live.Text==translatedNext && live.RevealProgress==1f,"only the latest line after reveal");
        Call("ResetCell",cell);
        cell.Message=hist.text=next;cell.rollbackSpot=new("10102",11,0);
        Call("Initialized",cell,next,"",cell.rollbackSpot);
        check(hist.text==translatedNext && cell.Message==next,"pooled history becomes a new message");
        c.DisplayLanguage="ja";StoryViews.Tick(true);
        check(live.Text==next && hist.text==next && line.text==choice.Summary,"rapid switch restores the new line and original summary");
        check(StoryText.Choices("キャンセルできません",["キャンセル"],"")==null &&
            StoryText.Choices("未キャンセル",["キャンセル"],"")==null,
            "backlog matches a complete choice, not another phrase");
        const string dynamic="ここはワールドシミュレーター内。ポラリスとシューに雪遊びに誘われ、{G_PlayerName}も一緒にやってきたのだが……";
        const string named="이곳은 월드 시뮬레이터 안. 폴라리스와 슈의 눈놀이 제안에 シュー도 함께 왔는데……";
        NaninovelPatch.Name="シュー";
        string originalLine=dynamic.Replace("{G_PlayerName}",NaninovelPatch.Name);
        var namedSpot=new StorySpot("218603",16,0);
        c.DisplayLanguage="ko";
        Print(namedSpot,originalLine,originalLine,dynamic);
        Call("ResetCell",cell);
        cell.Message=hist.text=originalLine;cell.rollbackSpot=new("218603",16,0);
        Call("Initialized",cell,originalLine,"",cell.rollbackSpot);
        check(live.Text==named && hist.text==named && cell.Message==originalLine,
            "authored player token disambiguates an identical character name in printer and backlog");
        check(new StoryPart(originalLine+"!",namedSpot,"シュー","line",dynamic).Render()==originalLine+"!" &&
            new StoryPart(originalLine,namedSpot,"シュー","line",dynamic+"!").Render()==originalLine,
            "mismatched dynamic template cannot authorize a changed line");
        c.DisplayLanguage="ja";StoryViews.Tick(true);
        check(live.Text==originalLine && hist.text==originalLine,"duplicate player name restored on both labels");
        NaninovelPatch.Name="";
        old.Apply(c);StoryViews.Clear();
        string input=Environment.GetEnvironmentVariable("LILY_STORY_FIXTURES");
        if(!string.IsNullOrEmpty(input)) Replay(input,root,check);
    }
    static void Replay(string input,string root,Action<bool,string> check)
    {
        int total=0,hits=0,names=0,choices=0,choiceHits=0,restored=0,player=0,fail=0;
        int sameApproved=0,nonJapaneseMissing=0,japaneseMissing=0,playerChecks=0,playerFailures=0,collisions=0,legacyPlayerMisses=0;
        var scripts=new HashSet<string>();
        var issues=new List<string>();
        foreach(string kind in new[]{"dialogue","choices"})
        foreach(string row in File.ReadLines(Path.Combine(input,kind+".jsonl"))) {
            using var doc=JsonDocument.Parse(row);
            var x=doc.RootElement;
            string template=x.GetProperty("text").GetString();
            string raw=template.Replace("{G_PlayerName}","검수자");
            var spot=new StorySpot(x.GetProperty("script").GetString(),x.GetProperty("line_index").GetInt32(),x.GetProperty("inline_index").GetInt32());
            string who=x.GetProperty("speaker").GetString();
            var part=new StoryPart(raw,spot,"검수자",kind=="dialogue"?"line":"choice");
            LilytransStore.Config.DisplayLanguage="ko";
            string ko=part.Render();
            if(kind=="dialogue") {
                total++;
                if(ko!=raw){hits++;scripts.Add(spot.Script);if(raw.Contains("검수자"))player++;}
                else if(LilytransStore.TryTranslateScenario(spot.Script,spot.Line,spot.Inline,raw,"검수자",out var same) && same==raw)
                    sameApproved++;
                else if(LilytransStore.ContainsJapanese(raw)) {
                    japaneseMissing++;
                    if(issues.Count<12)issues.Add(spot.ToString());
                }
                else nonJapaneseMissing++;
                if(new StoryPart(who,default,"검수자","name").Render()!=who)names++;
                if(template!=raw)foreach(string nick in new[]{"슈","シュー","취소"}) {
                    playerChecks++;
                    string incoming=template.Replace("{G_PlayerName}",nick);
                    string expected=ko.Replace("검수자",nick);
                    var legacy=new StoryPart(incoming,spot,nick,"line");
                    if(template.Contains(nick))collisions++;
                    if(legacy.Render()!=expected)legacyPlayerMisses++;
                    bool repeated=incoming.IndexOf(nick,StringComparison.Ordinal)!=incoming.LastIndexOf(nick,StringComparison.Ordinal);
                    var withPosition=legacy with { Template=repeated?template:null };
                    if(withPosition.Render()!=expected)playerFailures++;
                    LilytransStore.Config.DisplayLanguage="ja";
                    if(withPosition.Render()!=incoming)playerFailures++;
                    LilytransStore.Config.DisplayLanguage="ko";
                }
            }else {choices++;if(ko!=raw)choiceHits++;}
            LilytransStore.Config.DisplayLanguage="ja";
            if(part.Render()==raw)restored++;else fail++;
            LilytransStore.Config.DisplayLanguage="ko";
            if(part.Render()!=ko)fail++;
        }
        string output=Environment.GetEnvironmentVariable("LILY_STORY_REPORT");
        if(string.IsNullOrEmpty(output))output=Path.Combine(root,"..","story-replay.json");
        File.WriteAllText(output,JsonSerializer.Serialize(new{total,hits,scripts=scripts.Count,names,player,choices,choiceHits,restored,fail,
            sameApproved,nonJapaneseMissing,japaneseMissing,playerChecks,playerFailures,collisions,legacyPlayerMisses,issues}));
        check(fail==0 && playerFailures==0 && hits>50000 && choiceHits>0,"real Naninovel replay round trips");
    }
}
