using System.Text.Json;
using System.Text.RegularExpressions;
using Il2Cpp;

namespace LilyMod;
internal static partial class Display
{
    static WebViewManager window;
    static WebViewObject browser;
    static bool sendNews;
    static float readyAt,expires;
    static bool pending,requested;
    static string program;
    static string chunks;
    static int offset;
    static Queue<(string url,string sha)> images=new();
    static string current;
    const string NoticePath=@"gadget_(?:gamenews|news)(?:\?(?:id=[0-9]{1,10}|[0-9]+))?\z";
    static bool Allowed(string url)=>url!=null && Regex.IsMatch(url,@"\Ahttps://lilyange\.saikyo\.biz/"+NoticePath);
    // Only an originally allowed game notice can reach the WebView callbacks.
    // Android appends its own query at load time. Never store it or send it to JS.
    static bool LoadedNotice(string url)=>Allowed(url)||url!=null && Regex.IsMatch(url,
        @"\Ahttps://lilyange\.saikyo\.biz/gadget_(?:gamenews|news)\?opensocial_viewer_id=[^&#\s]+&session_id=[^&#\s]+&os=[0-9]+\z");
    static void ClearPage(){browser=null;images.Clear();chunks=null;offset=0;}
    static void Opening(WebViewManager __instance,string __0){
        ClearPage();window=__instance;
        requested=pending=Allowed(__0)||Regex.IsMatch(__0??"",@"\A/?"+NoticePath);
        readyAt=UnityEngine.Time.unscaledTime+1.1f;expires=readyAt+35;
        Info("web request allowed="+pending);
        Info("web open "+(__0?.Contains("gadget_gamenews")==true?"notices":"other"));
    }
    static void Closing(){requested=false;pending=false;ClearPage();window=null;}
    static void Loading(WebViewObject __instance,string __0) {
        if(window==null||(window.webViewObject!=null&&window.webViewObject!=__instance)||!Uri.TryCreate(__0,UriKind.Absolute,out var u))return;
        bool doc=u.GetLeftPart(UriPartial.Authority)=="https://lilyange.saikyo.biz" && (u.AbsolutePath=="/gadget_gamenews"||u.AbsolutePath=="/gadget_news");
        Info("notice url match="+doc+" query="+(u.Query.Length==0?"empty":Regex.IsMatch(u.Query,@"^\?\d+$")?"revision":Allowed(__0)?"detail":LoadedNotice(__0)?"app":"other"));
        if(!doc||!requested||!LoadedNotice(__0)){ClearPage();pending=false;return;}
        pending=true;
        readyAt=UnityEngine.Time.unscaledTime+1.35f;expires=readyAt+35;
    }
    static void Started(WebViewObject __instance){
        if(browser==__instance){ClearPage();pending=false;}
    }
    static void Loaded(WebViewObject __instance,string __0){
        try{
            if(window==null)return;
            Info("web loaded owner="+(window.webViewObject==__instance)+" news="+LoadedNotice(__0));
            if(!requested||window.webViewObject!=__instance)return;
            if(!LoadedNotice(__0)){ClearPage();pending=false;return;}
            ClearPage();pending=false;browser=__instance;sendNews=true;
        }catch{ClearPage();}
    }
    const string Scope=@"window===top&&location.origin==='https://lilyange.saikyo.biz'&&/^\/gadget_(gamenews|news)$/.test(location.pathname)&&/^(?:\?(?:id=[0-9]{1,10}|[0-9]+|opensocial_viewer_id=[^&#\s]+&session_id=[^&#\s]+&os=[0-9]+))?$/.test(location.search)";
    static string Ascii(string source){
        var a=new System.Text.StringBuilder();
        foreach(var c in source)if(c>127)a.Append("\\u").Append(((int)c).ToString("X4"));else a.Append(c);
        return a.ToString();
    }
    static void Send(string body){
        browser.EvaluateJS("(function(){if(!("+Scope+"))return;"+body+"})();");
    }
    static void Pump(){
        if(pending){
            if(UnityEngine.Time.unscaledTime<readyAt)return;
            if(UnityEngine.Time.unscaledTime>expires){pending=false;return;}
            readyAt=UnityEngine.Time.unscaledTime+0.35f;
            var w=window.webViewObject;
            if(w==null)return;
            int progress=w.Progress();
            if(progress<100)return;
            pending=false;browser=w;sendNews=true;
            Info("web ready via manager");
        }
        if(browser==null)return;
        if(window==null||browser!=window.webViewObject){ClearPage();return;}
        if(sendNews){
            sendNews=false;chunks=null;images.Clear();offset=0;
            if(LilytransStore.OriginalUi||!On(news)||!LilytransStore.Config.EnableUiTranslation){
                browser.EvaluateJS("if("+Scope+"&&window.__lilyNews)window.__lilyNews.close()");return;
            }
            if(program==null){
                using var stream=typeof(Display).Assembly.GetManifestResourceStream("LilyMod.Notice.js");
                using var reader=new StreamReader(stream);
                program=reader.ReadToEnd();
            }
            // A few Android implementations truncate large calls. Ship inert ASCII chunks first.
            var encoded=Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(news.GetRawText()));
            Send("window.__lilyParts=[];");
            for(int i=0;i<encoded.Length;i+=24000){
                var chunk=encoded.Substring(i,Math.Min(24000,encoded.Length-i));
                Send("if(window.__lilyParts)window.__lilyParts.push('"+chunk+"');");
            }
            Send("if(!window.__lilyParts)return;var d=JSON.parse(new TextDecoder().decode(Uint8Array.from(atob(window.__lilyParts.join('')),c=>c.charCodeAt(0))));delete window.__lilyParts;("+Ascii(program)+")(d);");
            if(LilytransStore.Config.EnableImageTranslation)
                foreach(var e in news.GetProperty("images").EnumerateObject()){
                    var sha=e.Value.GetProperty("sha").GetString();
                    if(sha?.Length==64 && e.Name.StartsWith("https://lilyange.webaccel.saikyo.biz/img/news/"))images.Enqueue((e.Name,sha));
                }
            Info("notice loaded; pictures="+images.Count);
            return;
        }
        if(!LilytransStore.Config.EnableImageTranslation)return;
        if(chunks==null){
            if(images.Count==0)return;
            var image=images.Dequeue();
            var b=ImagePatch.VerifiedPayload("url:"+image.url,image.sha);
            if(b==null||b.Length>5*1024*1024)return;
            current=JsonSerializer.Serialize(image.url);chunks=Convert.ToBase64String(b);offset=0;
        }
        var part=chunks.Substring(offset,Math.Min(48000,chunks.Length-offset));
        var end=offset+part.Length==chunks.Length;
        browser.EvaluateJS("if("+Scope+"&&window.__lilyNews)window.__lilyNews.part("+current+","+offset+",'"+part+"',"+(end?"true":"false")+")");
        offset+=part.Length;
        if(end){chunks=null;offset=0;}
    }
}
