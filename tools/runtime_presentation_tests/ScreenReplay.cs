using System.Reflection;
using Il2Cpp;
using LilyMod;
using UnityEngine.UI;

internal static class ScreenReplay
{
    internal static void Bind(string method,params object[] parameters)
        =>typeof(FieldHooks).GetMethod(method,BindingFlags.Static|BindingFlags.NonPublic)!.Invoke(null,parameters);
    internal static Text Cell(Slot slot,int id)
    {
        var text=new Text {Id=100000+id};
        var key=slot.Field;
        switch(key) {
            case Field.Banner:
                Bind("ListCell",new GachaList_Cell{date=text},new GachaList_ItemData{Pointer=new IntPtr(id)}); break;
            case Field.Title when slot.Area==Area.Gacha:
                Bind("Scroll",new GachaScrollNode{GachaName=text},id); break;
            case Field.Title or Field.Date or Field.RateNote:
                Bind("RateWindowRE",new GachaRateWindowContentRE{id=id,
                    GachaTitle=key==Field.Title?text:null,date=key==Field.Date?text:null,GachaMsg=key==Field.RateNote?text:null}); break;
            case Field.Name when slot.Area==Area.Rates:
                Bind("Rate",new GachaRateTableScrollNode{CharaName=text},new GachaRateCharacterModel{id=id}); break;
            case Field.Name when slot.Area==Area.Book: Bind("Book",new StoryAlbumScrollNode{nameTxt=text},id); break;
            case Field.Name when slot.Area==Area.Character:
                Bind("Character",new CharaInfoCanvasManager{charaName=text,ucn=new(){m_character_id=id}});break;
            case Field.GearName or Field.GearBody:
                Bind("Gear",new EquipmentPopupWindowContent{ItemInfoName=key==Field.GearName?text:null,
                    ItemInfoText=key==Field.GearBody?text:null},new EquipmentNode{equipment_id=id,current_level=3});break;
            case Field.EffectName or Field.EffectBody or Field.SkillTitle:
                int i=slot.Path.Contains("ability_set3")?2:slot.Path.Contains("ability_set2")?1:0;
                var w=new SkillPopupMultiWindowContent{skill_name=key==Field.SkillTitle?text:null,
                    text_ablity_name=[null,null,null],text_ablity_description=[null,null,null]};
                if(key==Field.EffectName) w.text_ablity_name[i]=text;
                if(key==Field.EffectBody) w.text_ablity_description[i]=text;
                Bind("Multiple",w,new ULTNode{id=id,ability_level=3},slot.Path.Contains("ult_"));break;
            case Field.Bio when slot.Area==Area.Book:
                Bind("Album",new AlbumSDCanvasManager{description=text});break;
            default:
                var c=new GachaCharaInfoWindowContent{chara_id=id};
                switch(key) {
                    case Field.Name:c.charaName=text;break;
                    case Field.Origin:c.profile_from=text;break;
                    case Field.Voice:c.profile_cv=text;break;
                    case Field.Height:c.profile_height=text;break;
                    case Field.Weight:c.profile_weight=text;break;
                    case Field.Birthday:c.profile_birthday=text;break;
                    case Field.Artist:c.profile_illust=text;break;
                    case Field.Bio:c.profile_description=text;break;
                    case Field.Quote:c.chara_word=text;break;
                }
                Bind("Profile",c);break;
        }
        if (LabelSlots.Get(text)?.Slot.Field!=key) throw new Exception("unbound "+key);
        return text;
    }
}
