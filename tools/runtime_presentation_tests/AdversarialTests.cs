using Il2Cpp;
using Il2CppTMPro;
using LilyMod;
using UnityEngine;
using UnityEngine.UI;
using System.Text.Json;

internal static class AdversarialTests
{
    internal static void Run(string root,Action<bool,string> check,Action<Component,string> put,Action<Component> refresh)
    {
        var failures=new List<string>();
        void Expect(bool success,string name) {
            if(success)check(true,name);
            else failures.Add(name);
        }
        int next=400000;
        Text Cell(string owner=null) {
            var t=new Text{Id=++next};
            if(owner!=null)t.transform.parent=new Transform{name=owner};
            return t;
        }
        var cfg=LilytransStore.Config;
        var reused=Cell();
        var original=reused.font;
        reused.fontStyle=FontStyle.BoldAndItalic;
        reused.Input=typeof(InputField);
        foreach(var user in new[]{"슈","シュー","취소"}) {
            NaninovelPatch.Name=user;
            put(reused,user);refresh(reused);
            Expect(reused.text==user && UiTextPatch.Lookup(reused,user)==null,"input does not acquire binding "+next++);
        }
        reused.Input=null;
        put(reused,"キャンセル");refresh(reused);
        cfg.DisplayLanguage="ja";refresh(reused);
        Expect(reused.text=="キャンセル" && reused.font==original && reused.fontStyle==FontStyle.BoldAndItalic,
            "player nickname equal to translated caption does not erase source or font");
        cfg.DisplayLanguage="ko";refresh(reused);
        Expect(reused.text=="취소","caption translated after nickname collision");
        put(reused,"1200");
        Expect(reused.text=="1200" && reused.font==original && reused.fontStyle==FontStyle.BoldAndItalic,"user to caption to number restores font");
        var tmp=new TextMeshProUGUI{Id=++next};
        NaninovelPatch.Name="";
        tmp.transform.parent=new Transform{parent=new(){parent=new(){parent=new(){name="Player_Name"}}}};
        put(tmp,"キャンセル");
        Expect(tmp.text=="キャンセル" && UiTextPatch.Lookup(tmp,tmp.text)==null,"nested player label remains private");
        tmp.transform.parent=null;
        put(tmp,"キャンセル");NaninovelPatch.Name="취소";cfg.DisplayLanguage="ja";refresh(tmp);
        Expect(tmp.text=="キャンセル","TMP late nickname equals translated output");
        NaninovelPatch.Name="シュー";cfg.DisplayLanguage="ko";
        var book=Cell();
        ScreenReplay.Bind("Book",new StoryAlbumScrollNode{nameTxt=book},1);
        put(book,"シュー");refresh(book);
        Expect(book.text=="슈" && UiTextPatch.Private(book,"シュー"),"bound public character despite collision, inspection stays private");
        book.Input=typeof(InputField);put(book,"シュー");refresh(book);
        Expect(book.text=="シュー" && UiTextPatch.Lookup(book,book.text)==null,"editable parent wins over earlier game role");
        NaninovelPatch.Name="";
        Expect(PresentationRules.PersonalPath("player_data[*].name") && PresentationRules.PersonalPath("users[*].user_data[].comment") &&
            PresentationRules.PersonalPath("nickname[*]") && !PresentationRules.PersonalPath("user_character_list[*].name"),
            "array privacy keeps player and character paths distinct");

        // Gacha list fields and parent hierarchy recorded in the JP/KO Unity label snapshots.
        var message=Cell();
        var date=Cell();
        var row=new GachaList_Cell{message=message,date=date};
        Transform parent=null;
        foreach(string piece in "MainCanvas/MainCanvasRoot/GachaCanvas/content_Scroll/Canvas/ScrollView/Content/myCell(Clone)/Image".Split('/'))
            parent=new Transform{name=piece,parent=parent};
        message.transform=new Transform{name="Text",parent=parent};
        date.transform=new Transform{name="CommonText",parent=new Transform{name="DateObj",parent=parent}};
        var detail=Cell();
        var outside=Cell("InventoryCanvas");
        foreach(var (from,to,jp,ko) in new[]{
            (0,5,"【スゥ(雪まつり)】ピックアップガチャ","【스우(눈 축제)】 픽업 가챠"),
            (1,4,"【マティ・スゥ(雪まつり)】ステップアップガチャ","【마티・스우(눈 축제)】 스텝업 가챠")
        }) {
            foreach(int position in new[]{from,to}) {
                string key=$"[{position}]";
                ScreenReplay.Bind("ListCell",row,new GachaList_ItemData{Pointer=new IntPtr(100+position)});
                ScreenReplay.Bind("Scroll",new GachaScrollNode{GachaName=detail},position);
                put(message,key+jp);put(detail,jp);put(outside,key+jp);
                Expect(message.text==key+ko && detail.text==ko && outside.text==key+jp,
                    "reordered list and detail agree, outside unchanged "+position);
            }
        }
        foreach(var (jp,ko) in new[]{("あと０秒","0초"),("あと59秒","59초"),("あと１分","1분"),("あと59分","59분"),
            ("あと0時間","0시간"),("あと23時間","23시간"),("あと１日","1일"),("あと99999日","99999일"),
            ("<color=#AA33dd44>あと１２日</color>","<color=#AA33dd44>12일</color>")}) {
            put(date,jp);put(outside,jp);
            var unscoped=outside.text;
            bool ok=date.text==ko && !unscoped.Contains('{') && LilytransStore.SameValues(jp,unscoped);
            cfg.DisplayLanguage="ja";refresh(date);refresh(outside);
            ok &= date.text==jp && outside.text==jp;
            cfg.DisplayLanguage="ko";refresh(date);refresh(outside);
            Expect(ok && date.text==ko && outside.text==unscoped,"badge round trip "+ko);
        }
        Expect(!LilytransStore.SameValues("攻撃-９％","공격 +9%") && !LilytransStore.SameValues("Lv.75","Lv.57") &&
            !LilytransStore.SameValues("1,500円","1,050엔"),"signed percentages, levels and price cannot silently change");
        var currency=Cell("GachaCanvas");
        foreach(var (jp,ko) in new[]{("無料","무료"),("虹星石(有償)","무지개 별석(유상)"),
            ("虹星石(無償)","무지개 별석(무상)"),("ガチャチケット","가챠 티켓")}) {
            put(currency,jp);
            bool ok=currency.text==ko;
            cfg.DisplayLanguage="ja";refresh(currency);
            ok &= currency.text==jp;
            cfg.DisplayLanguage="ko";refresh(currency);
            Expect(ok && currency.text==ko,"distinct gacha currency "+ko);
        }

        // No production files are changed. Each edition is constructed in the test's temporary directory.
        string scratch=Path.Combine(MelonLoader.Utils.MelonEnvironment.UserDataDirectory,"reload");
        string dir=Directory.CreateDirectory(Path.Combine(scratch,"translations","ko")).FullName;
        foreach(string file in new[]{"names.json","ui.json","scenario_index.json"})
            File.Copy(Path.Combine(root,"translations","ko",file),Path.Combine(dir,file));
        const string source="更新確認専用の報酬",home="更新確認専用の案内",title="更新確認専用の抽選";
        const string weeklyPath="weekly_list[*].item_description",categoryPath="mission_category_list[*][*].item_description";
        void Load(int edition) {
            var map=new Dictionary<string,Dictionary<string,Dictionary<string,string>>>{
                ["/home_index"]=new(){["news_list[*].note"]=new(){["検査の基準"]="기준"}},
                ["/mission_index"]=new(){[categoryPath]=new(){[source]="분류"+edition}},
                ["/gacha_index"]=new()
            };
            if(edition!=3) {
                map["/home_index"]["news_list[*].note"][home]="안내"+edition;
                map["/mission_index"][weeklyPath]=new(){[source]="주간"+edition};
                map["/gacha_index"]["gacha_canvas.gacha_list[*].name"]=new(){[title]="추첨"+edition};
            }
            File.WriteAllText(Path.Combine(dir,"api_dict.json"),JsonSerializer.Serialize(map));
            var template=new{endpoint="/home_index",id="probe",paths=new[]{"news_list[*].timer"},
                source_regex=edition==3?"^対象外([0-9]+)$":"^検査残り([0-9]+)$",ko_format="남음 {0}회 "+edition};
            File.WriteAllText(Path.Combine(dir,"api_templates.json"),JsonSerializer.Serialize(new[]{template}));
            LilytransStore.TestLoad(scratch);
        }
        try {
            Load(1);
            void Observe(string ep,string payload) =>
                Expect(ReferenceEquals(payload,LilytransStore.PrepareDisplayJson(ep,payload)),"immutable fixture "+ep);
            Observe("/home_index",JsonSerializer.Serialize(new{news_list=new[]{new{note=home,timer="検査残り７"}}}));
            var item=new{item_description=source};
            Observe("/mission_index",JsonSerializer.Serialize(new{weekly_list=new[]{item},mission_category_list=new[]{new[]{item}}}));
            Observe("/gacha_index",JsonSerializer.Serialize(new{gacha_canvas=new{gacha_list=new[]{new{name=title}}}}));
            var cells=new[]{Cell("HomeCanvas"),Cell("WeeklyList"),Cell("MissionCategoryList"),message,Cell("HomeCanvas"),Cell(null),Cell("ShopCanvas")};
            string[] raw=[home,source,source,title,"検査残り７",source,source];
            for(int i=0;i<cells.Length;i++)put(cells[i],raw[i]);
            foreach(int edition in new[]{1,2,3,4}) {
                if(edition!=1)Load(edition);
                string[] expected=["안내"+edition,"주간"+edition,"분류"+edition,"추첨"+edition,"남음 7회 "+edition,source,source];
                if(edition==3)foreach(int i in new[]{0,1,3,4})expected[i]=raw[i];
                foreach(string language in new[]{"ko","ja","ko"}) {
                    cfg.DisplayLanguage=language;
                    for(int i=0;i<cells.Length;i++) {
                        refresh(cells[i]);
                        Expect(cells[i].text==(language=="ja"?raw:expected)[i],
                            $"live dictionary edition {edition} language {language} field {i}");
                    }
                }
            }
        } finally {
            cfg.DisplayLanguage="ko";
            LilytransStore.TestLoad(root);
        }
        check(failures.Count==0,"reload and collision failures "+string.Join(", ",failures.Distinct()));
    }
}
