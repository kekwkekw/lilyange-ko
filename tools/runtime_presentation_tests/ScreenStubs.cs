using UnityEngine;
using UnityEngine.UI;

// In-memory slots only. Signatures in the release build are checked separately against the game's interop.
namespace Il2Cpp;
public class GachaList_Cell:Component { public Text date,message; public void UpdateContent(){} }
public class GachaList_ItemData { public IntPtr Pointer; }
public class GachaScrollNode:Component { public Text GachaName; public void onShow(){} }
public class GachaCharaInfoWindowContent:Component {
    public int chara_id,viewIndex;
    public Text charaName,profile_from,profile_birthday,profile_height,profile_weight,profile_cv,profile_illust,
        profile_description,chara_word,ult_skill_name,passive_skill_name;
    public void SetView(){} public void SetWord(){}
}
public class GachaRateTableScrollNode:Component { public Text CharaName,RateNum,Rank; public void onShow(){} }
public class GachaRateCharacterModel { public int id; }
public class GachaRateWindowContent:Component { public Text GachaTitle,GachaDate,GachaMsg; public void SetGachaRateModel(){} }
public class GachaRateWindowContentRE:Component { public Text GachaTitle,date,GachaMsg; public int id;public void SetGachaRateModel(){} }
public class GachaLogTableScrollNode:Component { public Text CharaName,ResultText,DateText; public void onShow(){} }
public class GachaLogWindowContent:Component { public Text GachaTitle; public void SetGachaLogModel(){} }
public class StoryAlbumScrollNode:Component { public Text nameTxt; public void onShow(){} }
public class AlbumSDCanvasManager:Component { public Text nametxt,fromtxt,birthdaytxt,hieghttxt,weighttxt,cvtxt,illusttxt,description; public void SetProfile(){} }
public class CharaInfoCanvasManager:Component { public Text charaName; public int ucnIndex; public UserCharacterNode ucn; public void SetView(){} }
public class CharaCanvasManager:Component { public Text item_delete_date; public void RefreshItem(){} }
public class UserCharacterNode {public int m_character_id;}
public class CharaSkillUP:Component {public UserCharacterNode character; public Text ult_name,skill_name; public void SetText(){} }
public class SkillUltNode:Component {public new Text name;public void onShow(){} }
public class SkillPopupWindowContent:Component {public Text text_ablity1_name,text_ablity1_description; public void SubPanelTextSet(){} }
public class SkillPopupMultiWindowContent:Component {
    public Text skill_name;
    public List<Text> text_ablity_description,text_ablity_name;
    public void SubPanelTextSet(){}
}
public class AbilitySetNode {public int id;}
public class ULTNode {public int id,ability_level;}
public class EquipmentPopupWindowContent:Component {public Text ItemInfoName,ItemInfoText,LvText;public void EquipmentInfoWindowSet(){} }
public class EquipmentNode {public int equipment_id,current_level;}
public class StoryAlbumRelicStatusDisplayManager:Component {public Text itemNameTxt,itemDescriptionTxt;public void SetStatus(){} }
public class StoryAlbumRelicNode:Component {public Text relicNameTxt;public void onShow(){} }
