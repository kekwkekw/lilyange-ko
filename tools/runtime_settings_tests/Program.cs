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
} finally {Directory.Delete(root,true);}
Console.WriteLine(JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));
return results.ContainsValue(false)?1:0;
