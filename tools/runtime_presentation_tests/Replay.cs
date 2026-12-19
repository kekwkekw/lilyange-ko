using System.Text.Json;
using UnityEngine.UI;
using LilyMod;

// This program never sends a request. Values are compared in memory, and only aggregate
// coverage and the affected field paths (not the contents of captures) are exported.
internal static class Replay
{
    sealed class Stats
    {
        public int files,leaves,translated,unchanged,unchangedJapanese,extraKorean,originalFailures,koreanFailures,restoreFailures,
            retryFailures,otherFailures,numericChecks,numericDifferences,unboundDifferences,
            afterLoadFailures,afterReloadFailures,lateJaFailures,lateKoFailures,contextFailures,exactChecks,exactFailures;
        public Dictionary<string,int> failures=new(), roles=new(), skipped=new(), unbound=new(), common=new();
    }
    internal static void Run(string root,string output,string[] dirs, Action<Text,string> put,Action<Text> refresh)
    {
        const Area all=Area.Profile|Area.Rates|Area.Gacha|Area.Book|Area.Character|Area.Skill|Area.Equipment;
        var report=new SortedDictionary<string,Stats>();
        var cell=new Text{Id=90001};
        var tested=new HashSet<(string,Slot,string,string)>();
        var files=new HashSet<string>();
        var reopen=new List<(Text cell,string source,string ko,Stats stats,string path)>();
        static UnityEngine.Transform Ancestors(string path) {
            UnityEngine.Transform parent=null;
            foreach(string segment in path.Split('/'))parent=new UnityEngine.Transform{name=segment,parent=parent};
            return parent;
        }
        int index=0, scanned=0, unsupported=0, duplicates=0;
        var dictionary=JsonSerializer.Deserialize<Dictionary<string,Dictionary<string,Dictionary<string,string>>>>(
            File.ReadAllBytes(Path.Combine(root,"translations","ko","api_dict.json")));
        var inputs=dirs.SelectMany(d=>Directory.GetFiles(d,"*.sanitized.json")).Order();
        var reverse=Environment.GetEnvironmentVariable("LILY_REPLAY_REVERSE")=="1";
        foreach(var file in reverse ? inputs.Reverse() : inputs.AsEnumerable()) {
            scanned++;
            string ep="/"+Path.GetFileName(file).Split("__")[0];
            if(!LilytransStore.ShouldTranslateApi(ep)){unsupported++;continue;}
            using var doc=JsonDocument.Parse(File.ReadAllBytes(file));
            if (doc.RootElement.GetProperty("endpoint").GetString()!=ep) throw new InvalidDataException("wrong endpoint");
            var input=doc.RootElement.GetProperty("payload");
            string json=input.GetRawText();
            if(!files.Add(ep+LilytransStore.Sha256BytesHex(System.Text.Encoding.UTF8.GetBytes(json)))){duplicates++;continue;}
            if(!report.TryGetValue(ep,out var s)) report[ep]=s=new();
            s.files++;
            string expected=LilytransStore.TranslateApiJson(ep,json);
            LilytransStore.PresentationAreas=all;
            LilytransStore.Config.DisplayLanguage="ja";
            string model=LilytransStore.PrepareDisplayJson(ep,json);
            if(!ReferenceEquals(json,model))throw new Exception("Japanese model mutated");
            LilytransStore.Config.DisplayLanguage="ko";
            if(!ReferenceEquals(json,LilytransStore.PrepareDisplayJson(ep,json)))throw new Exception("Korean model mutated");
            using var before=JsonDocument.Parse(expected);
            using var after=JsonDocument.Parse(model);
            void Visit(JsonElement raw,JsonElement old,JsonElement current,string path)
            {
                if (raw.ValueKind!=current.ValueKind || old.ValueKind!=current.ValueKind) throw new Exception("type "+ep);
                if (raw.ValueKind==JsonValueKind.Object) {
                    if(raw.EnumerateObject().Count()!=current.EnumerateObject().Count()) throw new Exception("object shape");
                    foreach(var pair in raw.EnumerateObject()) Visit(pair.Value,old.GetProperty(pair.Name),current.GetProperty(pair.Name),
                        path.Length==0 ? pair.Name : int.TryParse(pair.Name,out _) ? path+"[*]" : path+"."+pair.Name);
                    return;
                }
                if (raw.ValueKind==JsonValueKind.Array) {
                    if(raw.GetArrayLength()!=current.GetArrayLength()) throw new Exception("array shape");
                    for(int i=0;i<raw.GetArrayLength();i++) Visit(raw[i],old[i],current[i],path+"[*]");
                    return;
                }
                s.leaves++;
                if(raw.ValueKind!=JsonValueKind.String) {
                    if(raw.GetRawText()!=current.GetRawText()) s.otherFailures++;
                    return;
                }
                string source=raw.GetString(),ko=old.GetString(),value=current.GetString();
                var slot=DisplayCatalog.Classify(ep,path);
                // Independent of the legacy matcher and template path: read
                // the approved exact field table directly from disk.
                if(dictionary.TryGetValue(ep,out var fields) && fields.TryGetValue(path,out var entries) &&
                    entries.TryGetValue(source.Replace("\r\n","\n"),out var exact) && !PresentationRules.PersonalPath(path)) {
                    s.exactChecks++;
                    if(ko!=exact){s.exactFailures++;Fail("approval");}
                }
                if(slot==default && ko==source)return;
                void Fail(string reason) {
                    string key=reason+" "+path;
                    s.failures[key]=s.failures.GetValueOrDefault(key)+1;
                }
                if(source!=value){ s.originalFailures++; Fail("model"); }
                if (source==ko) {
                    s.unchanged++;
                    if(LilytransStore.ContainsJapanese(source)) {
                        s.unchangedJapanese++;
                        var extra=ScreenReplay.Cell(slot,++index);
                        put(extra,value);
                        var rendered=extra.text;
                        // U+30FB is the list bullet in six original rate notes. Require its preservation.
                        bool bullet=source.StartsWith("・",StringComparison.Ordinal);
                        bool sameBullet=bullet==rendered.StartsWith("・",StringComparison.Ordinal);
                        string body=bullet && sameBullet ? rendered[1..] : rendered;
                        if(sameBullet && LilytransStore.ContainsHangul(rendered) && !LilytransStore.ContainsJapanese(body) &&
                           LilytransStore.SameValues(source,rendered)) s.extraKorean++;
                        else s.skipped[path]=s.skipped.GetValueOrDefault(path)+1;
                        LilytransStore.Config.DisplayLanguage="ja";refresh(extra);
                        if(extra.text!=source) {s.restoreFailures++;Fail("extra-ja");}
                        LilytransStore.Config.DisplayLanguage="ko";refresh(extra);
                        if(extra.text!=rendered) {s.retryFailures++;Fail("extra-ko");}
                    }
                    return;
                }
                s.translated++;
                string role=slot.Field.ToString();
                s.roles[role]=s.roles.GetValueOrDefault(role)+1;
                if(!tested.Add((slot==default?ep:"",slot,source,ko))) return;
                bool differs=!LilytransStore.ResolveDisplay(value,default,out var generic,out _) || generic!=ko;
                if (differs) { s.unboundDifferences++;s.unbound[path]=s.unbound.GetValueOrDefault(path)+1; }
                if (slot.Field is Field.EffectBody or Field.Banner or Field.Date or Field.RateNote) {
                    s.numericChecks++;
                    if(!LilytransStore.SameValues(value,ko)) {s.numericDifferences++;Fail("values");}
                }
                cell=slot==default ? new Text{Id=++index} : ScreenReplay.Cell(slot,++index);
                // Parent paths from the APK prefabs. Mission tabs share a viewer:
                // test the actual shared parent separately from the optional tab hints.
                const string mission="MissionWindow/PopupWindowContent/SimpleTableScrollViewer/Scroll View/Viewport/Content";
                if(slot==default)cell.transform.parent=Ancestors(ep switch {
                    "/character_index"=>"CharaCanvas/Item_New/Item/Scroll View/Viewport/Content",
                    "/event_quest_main_index"=>"EventQuestMainCanvas/parent/RightUI/EventListTableScrollViewer/Image/Scroll View/Viewport/Content",
                    "/exchange_index"=>"ExchangeCanvas/ShopSelectScrollViewer/ShopSelectScrollViewer/Scroll View/Viewport/Content",
                    "/loginpass_index"=>"LoginPassWindow/PopupWindowContent/SimpleTableScrollViewer/Scroll View/Viewport/Content",
                    "/shop_index"=>"ShopCanvas/WindowGroup/content/ShopTableScrollViewer/Scroll View/Viewport/Content",
                    "/gacha_index"=>"GachaCanvas/content_Scroll/Canvas/ScrollView/Content",
                    "/mission_index"=>path.StartsWith("weekly_list[")?mission+"/WeeklyList":
                        path.StartsWith("mission_category_list[")?mission+"/MissionCategoryList":mission,
                    "/gacha_trade"=>"GachaTradeWindow/PopupWindowContent/GachaLogTableScrollViewer/Scroll View/Viewport/Content",
                    "/harvest"=>"PlantCanvas/canvas_content/window/harvest/hervest_root/hervest_copy_obj",
                    "/present_index"=>"PresentWindow/PopupWindowContent/SimpleTableScrollViewer/Scroll View/Viewport/Content",
                    "/tower_quest_main_index"=>"TowerQuestCanvas","/plant_index"=>"PlantCanvas/canvas_content/window",
                    "/random_box_content"=>"RandomBoxContent",_=>"Other"});
                put(cell,value);
                if(cell.text!=ko){s.koreanFailures++;Fail("ko");}
                LilytransStore.Config.DisplayLanguage="ja";refresh(cell);
                if(cell.text!=source){s.restoreFailures++;Fail("ja");}
                LilytransStore.Config.DisplayLanguage="ko";refresh(cell);
                if(cell.text!=ko){s.retryFailures++;Fail("ko2");}
                if(differs) {
                    // A contextless or unrelated owner must not select a different
                    // endpoint's long label. Recycle one cell through all three owners.
                    var loose=new Text{Id=500000+index};
                    string expected=generic??source;
                    bool approved=expected==source || LilytransStore.TestPublicUi(value)==expected ||
                        slot.Field==Field.Banner && LilytransStore.TryTranslateUi(value,out var badge) && badge==expected;
                    string category=expected==source?"original":slot.Field==Field.Banner?"timer":
                        slot.Field==Field.EffectBody?"effect":"item";
                    s.common[category]=s.common.GetValueOrDefault(category)+1;
                    put(loose,value);
                    bool safe=approved && LilytransStore.SameValues(value,expected) && loose.text==expected;
                    loose.transform.parent=new UnityEngine.Transform{name="UnrelatedCanvas"};
                    put(loose,value);
                    safe &= loose.text==expected;
                    put(loose,"123");
                    safe &= loose.text=="123" && UiTextPatch.Lookup(loose,loose.text)==null;
                    if(slot==default) {
                        if(ep=="/mission_index") {
                            loose.transform.parent=Ancestors(mission);
                            put(loose,value);
                            safe &= loose.text==expected || loose.text==ko;
                        }
                        loose.transform.parent=cell.transform.parent;
                        put(loose,value);
                        safe &= loose.text==ko;
                        loose.transform.parent=null;
                        refresh(loose);
                        safe &= loose.text==expected;
                    }else {
                        var owner=cell.transform.parent;
                        cell.transform.parent=new UnityEngine.Transform{name="ShopCanvas"};
                        put(cell,value);
                        safe &= cell.text==ko;
                        cell.transform.parent=owner;
                    }
                    if(!safe){s.contextFailures++;Fail("context");}
                }
                reopen.Add((cell,source,ko,s,path));
            }
            Visit(input,before.RootElement,after.RootElement,"");
        }
        // A cell can outlive the response and the translation generation that populated it.
        // Distinguish changes caused by new observations from changes caused by a dictionary reload.
        foreach (var row in reopen) {
            refresh(row.cell);
            if (row.cell.text!=row.ko) {
                row.stats.afterLoadFailures++;
                string key="pooled "+row.path;
                row.stats.failures[key]=row.stats.failures.GetValueOrDefault(key)+1;
            }
        }
        LilytransStore.TestLoad(root);
        foreach (var row in reopen) {
            refresh(row.cell);
            if (row.cell.text!=row.ko) {
                row.stats.afterReloadFailures++;
                string key="reloaded "+row.path;
                row.stats.failures[key]=row.stats.failures.GetValueOrDefault(key)+1;
            }
            LilytransStore.Config.DisplayLanguage="ja";refresh(row.cell);
            if(row.cell.text!=row.source)row.stats.lateJaFailures++;
            LilytransStore.Config.DisplayLanguage="ko";refresh(row.cell);
            if(row.cell.text!=row.ko)row.stats.lateKoFailures++;
        }
        var data=new{unique=tested.Count,scanned,unsupported,duplicates,reverse,endpoints=report};
        File.WriteAllText(output,JsonSerializer.Serialize(data,new JsonSerializerOptions{WriteIndented=true,IncludeFields=true}));
        if(report.Count<7 || tested.Count==0 || report.Values.Any(x=>x.skipped.Count+x.otherFailures+x.originalFailures+x.koreanFailures+x.restoreFailures+x.retryFailures+x.numericDifferences+x.afterLoadFailures+x.afterReloadFailures+x.lateJaFailures+x.lateKoFailures+x.contextFailures+x.exactFailures>0))
            throw new InvalidDataException("replay mismatch, see aggregate results");
    }
}
