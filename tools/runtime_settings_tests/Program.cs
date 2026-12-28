using System.Reflection;
using System.Text.Json;
using LilyMod;

var root=LilytransStore.RootDir;
Directory.CreateDirectory(root);
var file=Path.Combine(root,"config.json");
var c=LilytransStore.Config;
var ko=DialogueOptions.From(c);
var ja=ko with {DisplayLanguage="ja"};
var home=new Il2Cpp.SettingWindowContent();
var results=new Dictionary<string,bool>();
void Check(string key,bool ok)=>results.Add(key,ok);
void DialogueStyleChecks()
{
    var cfg=new LilyModConfig{EnableTextReadability=true,ReadabilityAlphaThreshold=.85f,
        DialogueWindowAlpha=1,DialogueAuthorNameAlpha=-1};
    DialogueStyle Current()=>DialogueStyle.Resolve(cfg,0f,1f);
    Check("full window survives native zero",Current()==new DialogueStyle(1,1,false,false));
    cfg.DialogueWindowAlpha=0;
    Check("transparent window and name",Current()==new DialogueStyle(0,0,true,true));
    cfg.DialogueAuthorNameAlpha=1;
    cfg.DialogueWindowAlpha=.85f;
    Check("85% inclusive, opaque name independent",Current()==new DialogueStyle(.85f,1,true,false));
    cfg.DialogueWindowAlpha=.86f;
    cfg.DialogueAuthorNameAlpha=0;
    Check("86% native body, readable name",Current()==new DialogueStyle(.86f,0,false,true));
    cfg.DialogueWindowAlpha=1;
    cfg.ReadabilityAlphaThreshold=1;
    Check("always includes 100%",Current()==new DialogueStyle(1,0,true,true));
    cfg.EnableTextReadability=false;
    Check("off preserves styles on both panels",Current()==new DialogueStyle(1,0,false,false));
    cfg.EnableTextReadability=true;
    cfg.ReadabilityAlphaThreshold=.85f;
    cfg.DialogueWindowAlpha=cfg.DialogueAuthorNameAlpha=-1;
    Check("default restores separate game alphas",Current()==new DialogueStyle(0,1,true,false));
}
DialogueStyleChecks();
void Tick(string value=null) {
    NativeUiPatch.Response=value;
    for(int i=0;i<6;i++)SettingsPanel.Tick();
}
void Reset() {
    SettingsPanel.Stop();
    ko.Apply(c);
    LilytransStore.RejectWrites=false;
    File.WriteAllText(file,"{\"other\":1}");
    SettingsPanel.Reloaded();
    home.isActiveAndEnabled=true;
    typeof(SettingsPanel).GetMethod("HomeOpened",BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,[home]);
    Tick();
}
string Open() {
    Tick("open");
    var value=NativeUiPatch.Last.Split('|');
    if(value.Length!=2 || value[0].Length!=32)throw new Exception("open");
    return value[0];
}
string Save(string id)=>id+"|2|"+JsonSerializer.Serialize(ja);
void TabChecks() {
    void Bind(string method, object target) =>
        typeof(SettingsPanel).GetMethod(method,BindingFlags.Static|BindingFlags.NonPublic).Invoke(null,[target]);
    TabProbe.Available=true;
    TabProbe.PendingFonts=2;
    Reset();
    Check("no separate launcher during transient font loss",TabProbe.Mounted==0 && NativeUiPatch.Last!="button-show");
    Tick();
    Check("one home tab and no Android launcher",TabProbe.Owner==home.transform && !TabProbe.IsStory &&
        TabProbe.Mounted==1 && NativeUiPatch.Last!="button-show");
    var preview=ja with {LegacyFontMode="medium",DialogueWindowAlpha=0,DialogueAuthorNameAlpha=1};
    TabProbe.Apply(preview,0);
    Check("preview applies without persistence",SettingsPanel.Editing && DialogueOptions.From(c)==preview &&
        File.ReadAllText(file)=="{\"other\":1}");
    Bind("HomeClosed",home);
    Tick();
    Check("home close cancels draft",!SettingsPanel.Editing && TabProbe.Owner==null &&
        DialogueOptions.From(c)==ko && TabProbe.Disposed==1);

    var menu=new Il2CppNaninovel.UI.GameSettingsMenu();
    Bind("BindStory",new Il2CppNaninovel.UI.GameSettingsReturnButton { Menu=menu });
    Tick();
    Check("story sound tab without preview printer",TabProbe.Owner==menu.transform && TabProbe.IsStory);
    TabProbe.Apply(preview,1);
    menu.Opacity=0;
    Tick();
    ko.Apply(c);
    SettingsPanel.Reloaded();
    Check("session survives hidden story and config reload",TabProbe.Owner==null &&
        DialogueOptions.From(c)==preview && File.ReadAllText(file)=="{\"other\":1}");
    menu.Opacity=1;
    Tick();
    TabProbe.Apply(ko,0);
    Bind("HomeOpened",home);
    Tick();
    Check("switching hosts cancels preview back to session",TabProbe.Owner==home.transform &&
        DialogueOptions.From(c)==preview && !SettingsPanel.Editing);
    var persisted=ja with { LegacyFontMode="classic", DialogueAuthorNameAlpha=0 };
    TabProbe.Apply(persisted,2);
    Check("save ends editing and skips config reload",!SettingsPanel.Editing && !LilytransStore.TryReloadConfigIfChanged());
    int afterSave=DialogueVisualPatch.Refreshes;
    menu.Visible=false;
    Bind("HomeClosed",home);
    Tick();
    SettingsPanel.Stop();
    Check("close after save does not refresh again",DialogueVisualPatch.Refreshes==afterSave);
    var saved=JsonDocument.Parse(File.ReadAllText(file)).RootElement;
    Check("save and immediate close preserve literal 0 and default -1",DialogueOptions.From(c)==persisted &&
        saved.GetProperty("DialogueAuthorNameAlpha").GetSingle()==0 &&
        !saved.TryGetProperty("DialogueWindowAlpha",out _) && saved.GetProperty("other").GetInt32()==1);

    Reset();
    TabProbe.Apply(preview,0);
    TabProbe.FailPoll=true;
    Tick();
    TabProbe.FailPoll=false;
    int attempts=TabProbe.Attempts;
    Tick();
    Check("failed tab restores state and stays on Android fallback",TabProbe.Owner==null &&
        TabProbe.Attempts==attempts && !SettingsPanel.Editing && DialogueOptions.From(c)==ko &&
        NativeUiPatch.Last=="button-show");
    var token=Open();
    Tick(Save(token));
    Check("fallback still saves after tab failure",DialogueOptions.From(c)==ja &&
        JsonDocument.Parse(File.ReadAllText(file)).RootElement.GetProperty("DisplayLanguage").GetString()=="ja");
    Reset();
    Check("fresh host retries the tab",TabProbe.Owner==home.transform && NativeUiPatch.Last=="button-hide");
    SettingsPanel.Stop();
    Bind("Attach",new Il2CppNaninovel.GameSettingsPreviewPrinter());
    Tick();
    Check("missing parent uses Android fallback",TabProbe.Owner==null && NativeUiPatch.Last=="button-show");
    SettingsPanel.Stop();
    TabProbe.Available=false;
    Check("no remaining test tabs",TabProbe.Mounted==TabProbe.Disposed);
}
try {
    Reset();
    var id=Open();
    Tick("stale|cancel");
    Check("stale callback ignored",SettingsPanel.Editing);
    File.WriteAllText(file,"{\"other\":2}");
    home.isActiveAndEnabled=false;
    Tick(Save(id));
    var disk=JsonDocument.Parse(File.ReadAllBytes(file)).RootElement;
    Check("immediate OK, unrelated edit preserved",c.DisplayLanguage=="ja" && disk.GetProperty("other").GetInt32()==2 && disk.GetProperty("DisplayLanguage").GetString()=="ja");
    Reset();
    id=Open();
    Tick(Save(id));
    id=Open();
    Tick(id+"|cancel");
    Check("immediate reopen cancel",c.DisplayLanguage=="ja" && File.ReadAllText(file).Contains("ja"));
    Reset();
    Tick(Open()+"|0|"+JsonSerializer.Serialize(ja));
    UnityEngine.Application.isFocused=false;
    Tick();
    UnityEngine.Application.isFocused=true;
    Check("background after preview",!SettingsPanel.Editing && DialogueOptions.From(c)==ko && File.ReadAllText(file)=="{\"other\":1}");
    Reset();
    Tick(Open()+"|1|"+JsonSerializer.Serialize(ja));
    ko.Apply(c);
    SettingsPanel.Reloaded();
    Check("session survives reload",DialogueOptions.From(c)==ja && File.ReadAllText(file)=="{\"other\":1}");
    SettingsPanel.Stop();
    Check("session cleared after stop",DialogueOptions.From(c)==ko);
    foreach(var fault in new[]{"deleted","invalid","incomplete","conflict","io","out of range"}) {
        Reset();
        id=Open();
        var message=Save(id);
        switch(fault) {
        case "deleted":File.Delete(file);break;
        case "invalid":File.WriteAllText(file,"{");break;
        case "incomplete":message=id+"|2|{\"DisplayLanguage\":\"ja\",\"LegacyFontMode\":\"auto\"}";break;
        case "conflict":File.WriteAllText(file,"{\"DisplayLanguage\":\"ko\",\"other\":2}");break;
        case "io":LilytransStore.RejectWrites=true;break;
        case "out of range":message=id+"|2|"+JsonSerializer.Serialize(ja with {DialogueWindowAlpha=9});break;
        }
        string Read()=>File.Exists(file)?File.ReadAllText(file):null;
        var before=Read();
        Tick(message);
        Check(fault,!SettingsPanel.Editing && DialogueOptions.From(c)==ko && before==Read() && NativeUiPatch.Last.StartsWith("!설정을 변경하지 못해"));
    }
    Reset();
    string custom=Path.Combine(root,"fonts");
    Directory.CreateDirectory(custom);
    File.WriteAllText(Path.Combine(custom,"lilyfonts.bundle"),"bad");
    var path=FontPack.Resolve(root);
    Check("embedded clean install",LilytransStore.Verified(path,FontPack.BundleHash));
    var license=Path.Combine(Path.GetDirectoryName(path),"ResourceHanRounded-OFL.txt");
    var size=new FileInfo(license).Length;
    File.WriteAllText(path,"bad");
    File.Delete(license);
    Check("repair pack and OFL",LilytransStore.Verified(FontPack.Resolve(root),FontPack.BundleHash) && size>1000 && size==new FileInfo(license).Length);
    Check("leave old loose fonts alone",File.ReadAllText(Path.Combine(custom,"lilyfonts.bundle"))=="bad");
    var stamp=File.GetLastWriteTimeUtc(path);
    Check("reuse same bytes",FontPack.Resolve(root)==path && File.GetLastWriteTimeUtc(path)==stamp);
    string Pack(string text,int days,bool custom=false) {
        byte[] data=System.Text.Encoding.UTF8.GetBytes(text);
        string key=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
        var dir=Path.Combine(root,"cache","fontpacks",key);
        Directory.CreateDirectory(dir);
        var bundle=Path.Combine(dir,"lilyfonts.bundle");
        File.WriteAllBytes(bundle,data);
        if(custom)File.WriteAllText(Path.Combine(dir,"my.txt"),"keep");
        var when=DateTime.UtcNow.AddDays(-days);
        File.SetLastWriteTimeUtc(bundle,when);
        Directory.SetLastWriteTimeUtc(dir,when);
        return bundle;
    }
    var rollback=Pack("previous",3);
    var obsolete=Pack("older",7);
    var unrelated=Pack("custom",8,true);
    FontPack.Trim(root);
    Check("trim verified old font bundle",!File.Exists(obsolete)&&File.Exists(rollback)&&File.Exists(path)&&File.Exists(unrelated));
    var fresh=Pack("new",0);
    FontPack.Trim(root);FontPack.Trim(root);
    Check("keep newest previous pack and custom",File.Exists(fresh)&&File.Exists(unrelated)&&File.Exists(path));
    var bad=File.ReadAllBytes(path);bad[bad.Length/2]^=1;File.WriteAllBytes(path,bad);
    Check("repair same-size bundle",LilytransStore.Verified(FontPack.Resolve(root),FontPack.BundleHash));
    using var dex=Assembly.GetExecutingAssembly().GetManifestResourceStream("LilyMod.native_ui.dex");
    using var buffer=new MemoryStream();
    dex.CopyTo(buffer);
    var bytes=buffer.ToArray();
    string ui=NativeUiCache.Install(root,bytes);
    File.WriteAllBytes(ui,bytes[..12]);
    Check("interrupted native UI repair",File.ReadAllBytes(NativeUiCache.Install(root,bytes)).SequenceEqual(bytes));
    File.WriteAllBytes(ui,bytes[..12]);
    LilytransStore.RejectWrites=true;
    bool failed=false;
    try { NativeUiCache.Install(root,bytes); } catch(IOException){failed=true;}
    Check("no broken dex on write failure",failed);
    TabChecks();
} finally {Directory.Delete(root,true);}
Console.WriteLine(JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));
return results.ContainsValue(false)?1:0;
