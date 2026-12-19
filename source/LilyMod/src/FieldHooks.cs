using HarmonyLib;
using Il2Cpp;
using UnityEngine;
using UnityEngine.UI;
using H=HarmonyLib.Harmony;

namespace LilyMod;

// Bind the game's actual Text references before the model assigns them. Never set a model field,
// invoke a data loader, advance a selection or simulate a button.
internal static class FieldHooks
{
    static void Hook<T>(H h,string method,string prefix)
    {
        try {
            var original=AccessTools.DeclaredMethod(typeof(T),method) ?? throw new MissingMethodException();
            h.Patch(original,prefix:new HarmonyMethod(typeof(FieldHooks),prefix));
        } catch (Exception e) { RuntimeModules.Miss(typeof(T).Name+"."+method,e); }
    }
    internal static void Start()
    {
        RuntimeModules.Start("gacha-list",2,h=>{
            Hook<GachaList_Cell>(h,"UpdateContent",nameof(ListCell));
            Hook<GachaScrollNode>(h,"onShow",nameof(Scroll));
        });
        RuntimeModules.Start("gacha-profile",2,h=>{
            Hook<GachaCharaInfoWindowContent>(h,"SetView",nameof(Profile));
            Hook<GachaCharaInfoWindowContent>(h,"SetWord",nameof(Quote));
        });
        RuntimeModules.Start("rates",3,h=>{
            Hook<GachaRateTableScrollNode>(h,"onShow",nameof(Rate));
            Hook<GachaRateWindowContent>(h,"SetGachaRateModel",nameof(RateWindow));
            Hook<GachaRateWindowContentRE>(h,"SetGachaRateModel",nameof(RateWindowRE));
        });
        RuntimeModules.Start("history",2,h=>{
            Hook<GachaLogTableScrollNode>(h,"onShow",nameof(History));
            Hook<GachaLogWindowContent>(h,"SetGachaLogModel",nameof(HistoryWindow));
        });
        RuntimeModules.Start("book",2,h=>{
            Hook<StoryAlbumScrollNode>(h,"onShow",nameof(Book));
            Hook<AlbumSDCanvasManager>(h,"SetProfile",nameof(Album));
        });
        RuntimeModules.Start("character",2,h=>{
            Hook<CharaInfoCanvasManager>(h,"SetView",nameof(Character));
            Hook<CharaSkillUP>(h,"SetText",nameof(Upgrade));
        });
        RuntimeModules.Start("expiry",1,h=>Hook<CharaCanvasManager>(h,"RefreshItem",nameof(Expiry)));
        RuntimeModules.Start("skills",3,h=>{
            Hook<SkillPopupWindowContent>(h,"SubPanelTextSet",nameof(Single));
            Hook<SkillPopupMultiWindowContent>(h,"SubPanelTextSet",nameof(Multiple));
            Hook<SkillUltNode>(h,"onShow",nameof(SkillRow));
        });
        RuntimeModules.Start("equipment",3,h=>{
            Hook<EquipmentPopupWindowContent>(h,"EquipmentInfoWindowSet",nameof(Gear));
            Hook<StoryAlbumRelicStatusDisplayManager>(h,"SetStatus",nameof(Relic));
            Hook<StoryAlbumRelicNode>(h,"onShow",nameof(RelicRow));
        });
        bool Ready(string feature)=>RuntimeModules.Registered(feature);
        Area active=Area.None;
        if (Ready("ui")) {
            if (Ready("gacha-list")) active|=Area.Gacha;
            if (Ready("rates")) active|=Area.Rates;
            if (Ready("equipment")) active|=Area.Equipment;
            if (Ready("skills")) {
                active|=Area.Skill;
                if (Ready("gacha-profile")) active|=Area.Profile;
                if (Ready("book")) active|=Area.Book;
                if (Ready("character") && Ready("equipment")) active|=Area.Character;
            }
        }
        LilytransStore.PresentationAreas=active;
    }
    static void Mark(Component owner,Text label,Area area,Field kind,int row=0,int level=0,string path=null)
        =>LabelSlots.Bind(owner,label,new(area,kind,path),row,level);
    static void Fail(Exception e)=>RuntimeModules.Fault("field-binding",e);

    static void ListCell(GachaList_Cell __instance,GachaList_ItemData __0) {
        try {
            var c=__instance;
            int key=__0?.Pointer.GetHashCode() ?? 0;
            Mark(c,c.date,Area.Gacha,Field.Banner,key);
            Mark(c,c.message,Area.Gacha,Field.Title,key);
        }catch(Exception e){Fail(e);}
    }
    static void Scroll(GachaScrollNode __instance,int __0) {
        try {Mark(__instance,__instance.GachaName,Area.Gacha,Field.Title,__0);}catch(Exception e){Fail(e);}
    }
    static void Profile(GachaCharaInfoWindowContent __instance) {
        try {
            var c=__instance;
            void Set(Text label,Field kind,string path=null)=>Mark(c,label,Area.Profile,kind,c.chara_id,c.viewIndex,path);
            Set(c.charaName,Field.Name,"chara_list[*].chara_name");
            Set(c.profile_from,Field.Origin); Set(c.profile_birthday,Field.Birthday);
            Set(c.profile_height,Field.Height); Set(c.profile_weight,Field.Weight);
            Set(c.profile_cv,Field.Voice); Set(c.profile_illust,Field.Artist);
            Set(c.profile_description,Field.Bio); Set(c.chara_word,Field.Quote);
            Set(c.ult_skill_name,Field.SkillTitle,"chara_list[*].ult_group.ability_name");
            Set(c.passive_skill_name,Field.SkillTitle,"chara_list[*].passive_group.ability_name");
        }catch(Exception e){Fail(e);}
    }
    static void Quote(GachaCharaInfoWindowContent __instance) {
        try {var c=__instance; Mark(c,c.chara_word,Area.Profile,Field.Quote,c.chara_id,c.viewIndex);}
        catch(Exception e){Fail(e);}
    }
    static void Rate(GachaRateTableScrollNode __instance,GachaRateCharacterModel __0) {
        try {
            var c=__instance; int id=__0?.id ?? 0;
            Mark(c,c.CharaName,Area.Rates,Field.Name,id);
            Mark(c,c.RateNum,Area.Rates,Field.Numeric,id);
            Mark(c,c.Rank,Area.Rates,Field.Numeric,id);
        }catch(Exception e){Fail(e);}
    }
    static void RateWindow(GachaRateWindowContent __instance) {
        try {
            var c=__instance;
            Mark(c,c.GachaTitle,Area.Rates,Field.Title);Mark(c,c.GachaDate,Area.Rates,Field.Date);
            Mark(c,c.GachaMsg,Area.Rates,Field.RateNote);
        }catch(Exception e){Fail(e);}
    }
    static void RateWindowRE(GachaRateWindowContentRE __instance) {
        try {
            var c=__instance;
            Mark(c,c.GachaTitle,Area.Rates,Field.Title,c.id);Mark(c,c.date,Area.Rates,Field.Date,c.id);
            Mark(c,c.GachaMsg,Area.Rates,Field.RateNote,c.id);
        }catch(Exception e){Fail(e);}
    }
    static void History(GachaLogTableScrollNode __instance,int __0) {
        try {
            var c=__instance;
            Mark(c,c.CharaName,Area.Rates,Field.Name,__0);
            Mark(c,c.ResultText,Area.Rates,Field.HistoryResult,__0);
            Mark(c,c.DateText,Area.Rates,Field.Date,__0);
        }catch(Exception e){Fail(e);}
    }
    static void HistoryWindow(GachaLogWindowContent __instance) {
        try { Mark(__instance,__instance.GachaTitle,Area.Gacha,Field.Title); }catch(Exception e){Fail(e);}
    }
    static void Book(StoryAlbumScrollNode __instance,int __0) {
        try { Mark(__instance,__instance.nameTxt,Area.Book,Field.Name,__0); }catch(Exception e){Fail(e);}
    }
    static void Album(AlbumSDCanvasManager __instance) {
        try {
            var c=__instance;
            Mark(c,c.nametxt,Area.Book,Field.Name);
            foreach (var label in new[]{ c.fromtxt,c.birthdaytxt,c.hieghttxt,c.weighttxt,c.cvtxt,c.illusttxt,c.description })
                Mark(c,label,Area.Book,Field.Bio);
        }catch(Exception e){Fail(e);}
    }
    static void Character(CharaInfoCanvasManager __instance) {
        try { Mark(__instance,__instance.charaName,Area.Character,Field.Name,__instance.ucn?.m_character_id ?? __instance.ucnIndex); }
        catch(Exception e){Fail(e);}
    }
    static void Expiry(CharaCanvasManager __instance) {
        try { Mark(__instance,__instance.item_delete_date,Area.Character,Field.Date); }catch(Exception e){Fail(e);}
    }
    static void Upgrade(CharaSkillUP __instance) {
        try {
            var c=__instance;int id=c.character?.m_character_id ?? 0;
            Mark(c,c.skill_name,Area.Character,Field.SkillTitle,id,path:"character_index_canvas.user_character_list[*].passive_group.ability_name");
            Mark(c,c.ult_name,Area.Character,Field.SkillTitle,id,path:"character_index_canvas.user_character_list[*].ult_group.ability_name");
        }catch(Exception e){Fail(e);}
    }
    static void SkillRow(SkillUltNode __instance,int __0) {
        try { Mark(__instance,__instance.name,Area.Skill,Field.SkillTitle,__0); }catch(Exception e){Fail(e);}
    }
    static void Single(SkillPopupWindowContent __instance,AbilitySetNode __0) {
        try {
            var c=__instance; int id=__0?.id ?? 0;
            Mark(c,c.text_ablity1_name,Area.Skill,Field.EffectName,id);
            Mark(c,c.text_ablity1_description,Area.Skill,Field.EffectBody,id);
        }catch(Exception e){Fail(e);}
    }
    static void Multiple(SkillPopupMultiWindowContent __instance,ULTNode __0,bool __1) {
        try {
            var c=__instance;
            int id=__0?.id ?? 0,level=__0?.ability_level ?? 0;
            string root=__1 ? "ult_list[*]." : "passive_list[*].";
            Mark(c,c.skill_name,Area.Skill,Field.SkillTitle,id,level,root+"ability_name");
            for(int i=0;i<3;i++) {
                string path=root+"ability_set"+(i+1)+".";
                if(c.text_ablity_name!=null && i<c.text_ablity_name.Count)
                    Mark(c,c.text_ablity_name[i],Area.Skill,Field.EffectName,id,level,path+"name");
                if(c.text_ablity_description!=null && i<c.text_ablity_description.Count)
                    Mark(c,c.text_ablity_description[i],Area.Skill,Field.EffectBody,id,level,path+"description");
            }
        }catch(Exception e){Fail(e);}
    }
    static void Gear(EquipmentPopupWindowContent __instance,EquipmentNode __0) {
        try {
            var c=__instance;int id=__0?.equipment_id ?? 0,lv=__0?.current_level ?? 0;
            Mark(c,c.ItemInfoName,Area.Equipment,Field.GearName,id,lv);
            Mark(c,c.ItemInfoText,Area.Equipment,Field.GearBody,id,lv);
            Mark(c,c.LvText,Area.Equipment,Field.Numeric,id,lv);
        }catch(Exception e){Fail(e);}
    }
    static void Relic(StoryAlbumRelicStatusDisplayManager __instance) {
        try {
            var c=__instance;
            Mark(c,c.itemNameTxt,Area.Equipment,Field.GearName);
            Mark(c,c.itemDescriptionTxt,Area.Equipment,Field.GearBody);
        }catch(Exception e){Fail(e);}
    }
    static void RelicRow(StoryAlbumRelicNode __instance,int __0) {
        try { Mark(__instance,__instance.relicNameTxt,Area.Equipment,Field.GearName,__0); }catch(Exception e){Fail(e);}
    }
}
