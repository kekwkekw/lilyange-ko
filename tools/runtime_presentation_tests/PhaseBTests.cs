using UnityEngine;
using UnityEngine.UI;
using LilyMod;
using Il2Cpp;
using Il2CppTMPro;
using System.Reflection;

internal static class PhaseBTests
{
    public static void Run(Action<bool,string> check,Action<Component,string> put,Action<Component> refresh,
        Func<Component,string,object[]> begin,Action<object[],Exception> end,Func<string,object[],object> call)
    {
        var cfg=LilytransStore.Config;
        int n=50000;
        Text T()=>new(){Id=++n};
        var log=new GachaLogTableScrollNode{CharaName=T(),ResultText=T(),DateText=T()};
        ScreenReplay.Bind("History",log,17);
        put(log.CharaName,"アポロ(星冠)");put(log.ResultText,"×10");put(log.DateText,"2026/12/19 04:59");
        check(log.CharaName.text=="아폴로(성관)" && log.ResultText.text=="×10" &&
            log.DateText.text=="2026/12/19 04:59","synthetic history row and date");
        cfg.DisplayLanguage="ja";refresh(log.CharaName);
        check(log.CharaName.text=="アポロ(星冠)","restore synthetic history");
        cfg.DisplayLanguage="ko";refresh(log.CharaName);
        check(log.CharaName.text=="아폴로(성관)","reapply history without request");
        ScreenReplay.Bind("History",log,18);
        check(UiTextPatch.Lookup(log.CharaName,log.CharaName.text)==null,"row identity invalidates old binding");
        var rate=new GachaRateTableScrollNode{CharaName=T(),RateNum=T(),Rank=T()};
        ScreenReplay.Bind("Rate",rate,new GachaRateCharacterModel{id=1608});
        const string percent="<color=#ffffff>0.0375%</color>";
        put(rate.RateNum,percent); put(rate.Rank,"UR"); put(rate.CharaName,"アポロ(星冠)");
        var late=begin(rate.CharaName,"アポロ(星冠)");
        ScreenReplay.Bind("Rate",rate,new GachaRateCharacterModel{id=1614});
        put(rate.CharaName,"フェルト(サンタ)");
        call("Finish",[null,late[2]]);
        cfg.DisplayLanguage="ja";refresh(rate.CharaName);refresh(rate.RateNum);refresh(rate.Rank);
        check(rate.RateNum.text==percent && rate.Rank.text=="UR","probability markup and rank");
        check(rate.CharaName.text=="フェルト(サンタ)","late completion cannot reclaim recycled row");
        cfg.DisplayLanguage="ko";refresh(rate.CharaName);
        check(rate.CharaName.text=="펠트(산타)" && UiTextPatch.Lookup(rate.CharaName,rate.CharaName.text)?.Scope.Row==1614,"new character after recycling");
        var gear=new EquipmentPopupWindowContent{ItemInfoName=T(),ItemInfoText=T(),LvText=T()};
        ScreenReplay.Bind("Gear",gear,new EquipmentNode{equipment_id=123,current_level=9});
        put(gear.LvText,"Lv. 9");
        check(LabelSlots.Get(gear.ItemInfoText).Level==9 && LabelSlots.Get(gear.ItemInfoName).Slot.Field==Field.GearName && gear.LvText.text=="Lv. 9","equipment id level and split fields");
        var multi=new SkillPopupMultiWindowContent{skill_name=T(),text_ablity_description=[T(),T(),T()],text_ablity_name=[T(),T(),T()]};
        ScreenReplay.Bind("Multiple",multi,new ULTNode{id=8001,ability_level=4},false);
        var prev=LabelSlots.Get(multi.text_ablity_description[2]);
        ScreenReplay.Bind("Multiple",multi,new ULTNode{id=8001,ability_level=5},false);
        check(prev.Level==4 && prev.Slot.Path=="passive_list[*].ability_set3.description" &&
            prev.Serial!=LabelSlots.Get(multi.text_ablity_description[2]).Serial,"same ability new level rebind");
        var banner=new GachaList_Cell{date=T()};
        ScreenReplay.Bind("ListCell",banner,new GachaList_ItemData{Pointer=new IntPtr(83)});
        put(banner.date,"<color=#ffaabb>あと１２日</color>");
        check(banner.date.text=="<color=#ffaabb>12일</color>","tagged banner short form");
        cfg.DisplayLanguage="ja";refresh(banner.date);
        check(banner.date.text=="<color=#ffaabb>あと１２日</color>","restore fullwidth banner");
        cfg.DisplayLanguage="ko";
        var expiry=new CharaCanvasManager{item_delete_date=T()};
        ScreenReplay.Bind("Expiry",expiry);put(expiry.item_delete_date,"2027/01/01 04:59 まで");
        check(expiry.item_delete_date.text=="2027/01/01 04:59까지","expiry punctuation preserved");
        var tmp=new TextMeshProUGUI{Id=++n};
        {
            object[] skip=[tmp,"スタミナを消費して{0}回スキップします",6f,null];
            call("Days",skip);end([tmp,skip[1],skip[3]],null);
            check(tmp.text=="스태미나를 소비해 6회 스킵합니다","numeric skip count");
            object[] rec=[tmp,"{0}個使用でスタミナを{1}回復",30f,110f,null];
            call("Recovery",rec);end([tmp,rec[1],rec[4]],null);
            check(tmp.text=="30개 사용 시 스태미나 110 회복","TMP recovery pair");
            cfg.DisplayLanguage="ja";refresh(tmp);
            check(tmp.text=="30個使用でスタミナを110回復","restore recovery pair without tokens");
            cfg.DisplayLanguage="ko";refresh(tmp);
            check(tmp.text=="30개 사용 시 스태미나 110 회복","retranslate recovery pair");
        }
        foreach(int days in new[]{0,1,12,120}) {
            object[] p=[tmp,"あと{0}日",(float)days,null];
            call("Days",p);end([tmp,p[1],p[3]],null);
            check(tmp.text==days+"일 남음","TMP integer days "+days);
            cfg.DisplayLanguage="ja";refresh(tmp);
            check(tmp.text=="あと"+days+"日","restore formatted days "+days);
            cfg.DisplayLanguage="ko";refresh(tmp);
            check(tmp.text==days+"일 남음","repeat formatted days "+days);
        }
        foreach(var pair in new[]{("あと{0}日",-1f),("あと{0}日",1.25f),("あと{1}日",1f),("価格 {0}円",120f)}) {
            object[] p=[tmp,pair.Item1,pair.Item2,null];
            call("Days",p);call("Finish",[null,p[3]]);
            check((string)p[1]==pair.Item1,"unknown format retained "+pair.Item2);
        }
        check(!LilytransStore.ResolveDisplay("あと{0}日",default,out _,out _),"unbound variable never translated");
        check(LilytransStore.SameValues("1,000円 0.05％","1,000엔 0.05%") &&
            !LilytransStore.SameValues("1,000円 0.05％","1,000엔 0.5%"),"price and probability guard");
        var map=DisplayCatalog.Build(new(){
            ["/gacha_rate"]=new(){["gacha_rate.normal.character_list[*].name"]=new(){["同名"]="확률표 이름"}},
            ["/character_book_index"]=new(){["characters_book[*].chara_name"]=new(){["同名"]="도감 이름"}}
        });
        map.Observe("同名");
        check(map.Find("同名",default,out var ambiguous)==null && ambiguous,"ambiguous unscoped name rejected");
        check(map.Find("同名",new(Area.Rates,Field.Name),out _)=="확률표 이름" &&
            map.Find("同名",new(Area.Book,Field.Name),out _)=="도감 이름","same source distinct screen names");
        var prior=LilytransStore.PresentationAreas;
        LilytransStore.PresentationAreas=Area.None;
        string sample="{\"equipment_book\":[{\"id\":16,\"name\":\"未登録名\",\"price\":1000}],\"user_data\":{\"name\":\"アポロ(星冠)\"}}";
        check(LilytransStore.PrepareDisplayJson("/equipment_book_index",sample)==sample,"unknown equipment and personal name untouched");
        LilytransStore.PresentationAreas=prior;
        var model=new GachaCharaInfoWindowContent{charaName=T(),chara_id=1614,viewIndex=1};
        ScreenReplay.Bind("Profile",model);
        put(model.charaName,"フェルト(サンタ)");
        check(model.charaName.text=="펠트(산타)" && model.chara_id==1614 && model.viewIndex==1,"profile selection unchanged");
        put(banner.date,"あと4時間");
        check(banner.date.text=="4시간","short badge under one day");
        var note=T();put(note,"10回(10回目)");
        check(note.text=="10회(10번째)","step bonus label");
        put(note,"購入10回(10回目)");
        check(note.text=="購入10回(10回目)","no partial match on step label");
        var config=Path.Combine(LilytransStore.RootDir,"config.json");
        File.WriteAllText(config,"{\"DisplayLanguage\":\"ja\",\"LegacyFontMode\":\"auto\"}");
        check(LilytransStore.TryReloadConfigIfChanged() && LilytransStore.OriginalUi,"read local ja setting");
        refresh(model.charaName);
        check(model.charaName.text=="フェルト(サンタ)","visible profile in Japanese");
        File.WriteAllText(config,"{\"DisplayLanguage\":\"ko\",\"LegacyFontMode\":\"auto\"}");
        File.SetLastWriteTimeUtc(config,DateTime.UtcNow.AddSeconds(3));
        check(LilytransStore.TryReloadConfigIfChanged() && !LilytransStore.OriginalUi,"read local ko setting");
        refresh(model.charaName);
        check(model.charaName.text=="펠트(산타)" && model.chara_id==1614 && model.viewIndex==1,"reapply visible profile");
    }
}
