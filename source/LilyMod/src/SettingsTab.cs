using UnityEngine;
using HarmonyLib;
using Il2CppNaninovel;
using UnityEngine.Events;
using UnityEngine.UI;
using Object=UnityEngine.Object;

namespace LilyMod;

internal static partial class SettingsPanel
{
    internal static void GuardHomeReturn(HarmonyLib.Harmony h)
    {
        var method=AccessTools.DeclaredMethod(typeof(Il2CppNaninovel.UI.GameSettingsReturnButton),"OnButtonClick");
        h.Patch(method,prefix:new HarmonyMethod(typeof(SettingsPanel),nameof(AllowStoryReturn)));
    }
    static bool AllowStoryReturn(Il2CppNaninovel.UI.GameSettingsReturnButton __instance)
    {
        // The home prefab also has a novel listener with no Naninovel services.
        // Its own SettingWindowContent.ButtonClose is independent and must still run.
        try {
            return __instance.settingsMenu!=null || __instance.settingsManager!=null ||
                __instance.GetComponentInParent<Il2Cpp.SettingWindowContent>()==null;
        } catch {return true;}
    }
    internal static void WatchFocus(HarmonyLib.Harmony h)
    {
        var method=AccessTools.DeclaredMethod(typeof(Application),"InvokeFocusChanged",[typeof(bool)]);
        h.Patch(method,postfix:new HarmonyMethod(typeof(SettingsPanel),nameof(FocusChanged)));
    }
    static void FocusChanged(bool __0)
    {
        // Unity can suspend Update before a poll observes the loss of focus.
        if(!__0)tab?.Interrupt();
    }
    // Keep all callbacks and layout objects local to one visible settings window.
    sealed partial class TabView : IDisposable
    {
        Transform owner,host,nav,first,second;
        RectTransform layer,sheet,mirror,homeTabs;
        bool novel,disposed,opened,built;
        volatile bool interrupted;
        internal void Interrupt()=>interrupted=true;
        Image on,off,ok,track,fill,star;
        Sprite selectedTab,normalTab;
        Text sampleLabel,info;
        GameSettingsPreviewPrinter borrowedPreview;
        Action syncTitles;
        Font face;
        readonly List<Text> captions=new();
        readonly List<(CanvasGroup group,bool added,float alpha,bool hit,bool interact)> hidden=new();
        readonly List<(Button button,UnityAction callback)> listeners=new();
        readonly List<Action> redraw=new();
        static Color Ink=>new Color32(96,79,103,255);
        static Color Rose=>new Color32(223,70,136,255);
        static Color Paper=>new Color32(255,250,253,255);
        static T Need<T>(T o,string where) where T:UnityEngine.Object
        {
            if(o==null)throw new InvalidOperationException("Missing "+where);
            return o;
        }
        static Transform At(Transform t,string path)=>Need(t.Find(path),t.name+"/"+path);
        static RectTransform Box(Transform t)=>Need(t.GetComponent<RectTransform>(),t.name);
        static Image Skin(Transform t,string path=null)
        {
            var i=Need((path==null?t:At(t,path)).GetComponent<Image>(),path??t.name);
            Need(i.sprite,path??t.name);
            return i;
        }
        static RectTransform Make(Transform parent,string id,float x,float y,float w,float h)
        {
            var r=new GameObject("LilySettings."+id).AddComponent<RectTransform>();
            r.SetParent(parent,false);
            r.anchorMin=r.anchorMax=r.pivot=new Vector2(.5f,.5f);
            r.sizeDelta=new Vector2(w,h);
            r.anchoredPosition=new Vector2(x,y);
            return r;
        }
        static Image Art(RectTransform r,Image source,bool hit=false)
        {
            var i=r.gameObject.AddComponent<Image>();
            i.raycastTarget=hit;
            if(source!=null) {
                i.sprite=source.sprite;
                i.type=source.type;
                i.preserveAspect=source.preserveAspect;
                i.pixelsPerUnitMultiplier=source.pixelsPerUnitMultiplier;
                i.color=Color.white;
                if(i.type==Image.Type.Filled) {
                    i.fillMethod=source.fillMethod;i.fillOrigin=source.fillOrigin;
                    i.fillClockwise=source.fillClockwise;i.fillAmount=1;
                }
            }else i.color=Color.clear;
            return i;
        }
        Text Label(Transform parent,string value,float x,float y,float w,int size=20,
            TextAnchor align=TextAnchor.MiddleCenter,bool outlined=false)
        {
            // A left-aligned label is positioned by its left edge, not its pivot.
            var r=Make(parent,"Label",align==TextAnchor.MiddleLeft?x+w*.5f:x,y,w,size+12);
            var t=r.gameObject.AddComponent<Text>();
            t.raycastTarget=false;
            captions.Add(t);
            t.font=face;
            t.fontSize=size;
            t.fontStyle=FontStyle.Normal;
            t.horizontalOverflow=HorizontalWrapMode.Overflow;
            t.verticalOverflow=VerticalWrapMode.Overflow;
            t.alignment=align;
            t.supportRichText=false;
            t.color=outlined ? Color.white : Ink;
            if(outlined) {
                var edge=r.gameObject.AddComponent<Outline>();
                edge.effectColor=Rose;edge.effectDistance=new Vector2(1.4f,-1.4f);
            }
            t.text=value;
            return t;
        }
        Image Press(RectTransform r,Image skin,Action action)
        {
            var art=Art(r,skin,true);
            var b=r.gameObject.AddComponent<Button>();
            b.targetGraphic=art;
            var colors=b.colors;
            colors.pressedColor=new Color(1,.77f,.85f,1);
            colors.fadeDuration=.07f;
            b.colors=colors;
            UnityAction call=(Action)(()=>{
                if(disposed || tab!=this)return;
                try {
                    if(interrupted){interrupted=false;Leave();return;}
                    if(opened && dialogue)ReadSliders();
                    action();
                } catch(Exception e){Fallback(e);}
            });
            listeners.Add((b,call));
            b.onClick.AddListener(call);
            return art;
        }
        static Vector2 Center(Transform parent,Transform item)
        {
            var p=Box(item).rect.center;
            return parent.InverseTransformPoint(item.TransformPoint(new Vector3(p.x,p.y,0)));
        }
        static Transform HomeContent(Transform t)
        {
            for(int n=0;t!=null && n<5;n++,t=t.parent) {
                if(t.Find("Tabs/sound")!=null)return t;
                var c=t.Find("PopupWindowContent/Content")??t.Find("Content");
                if(c!=null && c.Find("Tabs/sound")!=null)return c;
            }
            throw new InvalidOperationException("home settings layout");
        }
        internal bool BelongsTo(Transform t)=>owner!=null && owner==t && layer!=null;
        internal void Mount(Transform t,bool isNovel)
        {
            owner=Need(t,"settings root");
            novel=isNovel;
            host=novel?t:HomeContent(t);
            nav=At(host,novel?"NavigationPanel":"Tabs");
            first=At(nav,novel?"SoundButton":"sound");
            second=At(nav,novel?"TextButton":"perfomance");
            if(novel) {
                on=Skin(first,"Image");off=Skin(first);
                Need(first.GetComponent<Toggle>(),"Sound toggle");
                Need(second.GetComponent<Toggle>(),"Text toggle");
            } else {
                var one=Skin(first);var two=Skin(second);
                bool firstOn=one.sprite.name.Contains("tab_on",StringComparison.OrdinalIgnoreCase);
                on=firstOn?one:two;
                off=firstOn?two:one;
            }
            selectedTab=on.sprite;
            normalTab=off.sprite;
            sampleLabel=Need(At(first,novel?"NavigationSoundLabel":"ButtonLabel").GetComponent<Text>(),"tab label");
            face=LegacyTypography.SettingsFont;
            if(face==null && sampleLabel.font!=null && sampleLabel.font.HasCharacter('한'))face=sampleLabel.font;
            if(face==null)throw new FontPending();
            ok=Skin(host,"ReturnPanel/ReturnButton");
            var slider=At(host,(novel?"Content/SoundPanel/":"Sliders/")+"MasterVolumePanel/MasterVolumeSlider");
            track=Skin(slider,"Background");
            fill=Skin(slider,"Fill Area/Fill");
            star=Skin(slider,"Handle Slide Area/Handle");
            layer=Make(host,"Root",0,0,0,0);
            layer.gameObject.AddComponent<LayoutElement>().ignoreLayout=true;
            var p=Center(layer,first);
            var q=Center(layer,second);
            var size=Box(second).rect.size;
            var at=q+(q-p);
            if(size.x<75 || size.y<20 || q.x-p.x<size.x*.8f || q.x-p.x>size.x*1.4f)
                throw new InvalidOperationException($"tab bounds {p.x}/{q.x} w={size.x}");
            var frame=At(host,novel?"Background/bg":"Image (1)");
            var middle=Center(layer,frame);
            var area=Box(frame).rect.size;
            var w=area.x-(novel?28:10);var h=area.y-(novel?32:10);
            if(w<490 || h<284 || at.x+size.x/2>middle.x+area.x/2)
                throw new InvalidOperationException($"settings area {area.x}x{area.y} / {at.x}");
            // On the home prefab the frame covers the bottom lip of Tabs.
            // Keep the page above the frame but draw all three headers behind it.
            if(!novel) {
                homeTabs=Make(host,"Headers",0,0,0,0);
                homeTabs.gameObject.AddComponent<LayoutElement>().ignoreLayout=true;
                homeTabs.SetSiblingIndex(frame.GetSiblingIndex());
            }
            var headers=novel?layer:homeTabs;
            var trigger=Make(headers,"Translation",at.x,at.y,size.x,size.y);
            var head=Press(trigger,off,OpenTab);
            Label(trigger,"번역",0,0,size.x,20,outlined:true);
            sheet=Make(layer,"Page",middle.x,middle.y,w,h);
            sheet.gameObject.SetActive(false);
            Art(sheet,novel?Skin(host,"Content/TextPanel"):null,true);
            mirror=Make(headers,"Tabs",0,0,0,0);
            mirror.gameObject.SetActive(false);
            var m1=Make(mirror,"First",p.x,p.y,size.x,size.y);
            var m2=Make(mirror,"Second",q.x,q.y,size.x,size.y);
            Press(m1,off,()=>Back(first));Press(m2,off,()=>Back(second));
            var a=Label(m1,"",0,0,size.x,20,outlined:true);
            var b=Label(m2,"",0,0,size.x,20,outlined:true);
            var other=Need(At(second,novel?"NavigationTextLabel":"ButtonLabel").GetComponent<Text>(),"tab label");
            void Mirror(Text label,Text src)
            {
                var title=src.text;
                label.font=LilytransStore.ContainsHangul(title)?face:src.font;
                label.text=title;
            }
            syncTitles=()=>{Mirror(a,sampleLabel);Mirror(b,other);};
            redraw.Add(()=>head.sprite=opened?selectedTab:normalTab);
            LilyModCore.Log?.Msg($"[LILY-SETTINGS] {(novel?"story":"home")} ready x={at.x} y={at.y} w={w} h={h} on={on.sprite.name} off={off.sprite.name}");
        }
        void Conceal(Transform t)
        {
            if(t==null)return;
            var c=t.GetComponent<CanvasGroup>();
            bool add=c==null;
            if(add)c=t.gameObject.AddComponent<CanvasGroup>();
            hidden.Add((c,add,c.alpha,c.blocksRaycasts,c.interactable));
            c.alpha=0;c.blocksRaycasts=false;c.interactable=false;
        }
        void Restore()
        {
            foreach(var (c,added,alpha,hit,interact) in hidden) {
                try {
                    if(c==null)continue;
                    c.alpha=alpha;c.blocksRaycasts=hit;c.interactable=interact;
                    if(added)Object.Destroy(c);
                }catch(Exception e){RuntimeModules.Fault("settings-restore",e);}
            }
            hidden.Clear();
            if(borrowedPreview!=null) {
                var printer=borrowedPreview;
                borrowedPreview=null;
                try {if(printer.Visible)printer.Hide();}
                catch(Exception e){RuntimeModules.Fault("settings-sample",e);}
            }
        }
        void OpenTab()
        {
            if(opened)return;
            draft=BeginEdit().Draft;
            if(!built){Build();built=true;}
            Conceal(nav);
            if(novel) {
                Conceal(At(host,"Content"));
                // The sound page does not start the sample. Only hide a sample we opened.
                var printer=host.Find("PreviewPrinter")?.GetComponent<GameSettingsPreviewPrinter>();
                if(printer!=null && !printer.Visible && printer.isActiveAndEnabled) {
                    borrowedPreview=printer;
                    printer.Show();
                }
            }
            else {
                Conceal(At(host,"Sliders"));
                Conceal(host.Find("others"));
            }
            opened=true;
            syncTitles();
            mirror.gameObject.SetActive(true);
            sheet.gameObject.SetActive(true);
            Draw();
        }
        void Leave()
        {
            if(!opened)return;
            opened=false;
            Restore();
            if(mirror!=null)mirror.gameObject.SetActive(false);
            if(sheet!=null)sheet.gameObject.SetActive(false);
            Cancel();
            dirty=false;preview=false;scope=2;
            if(!disposed)Draw();
        }
        void Back(Transform target)
        {
            Leave();
            if(novel) {
                var button=target.GetComponent<Toggle>();
                if(!button.isOn)button.isOn=true;
            }else target.GetComponent<Button>().onClick.Invoke();
        }
        public void Dispose()
        {
            if(disposed)return;
            disposed=true;
            try {
                if(layer!=null)layer.gameObject.SetActive(false);
                if(homeTabs!=null)homeTabs.gameObject.SetActive(false);
                Restore();
                foreach(var (button,callback) in listeners) {
                    if(button!=null)button.onClick.RemoveListener(callback);
                }
            } catch(Exception e){RuntimeModules.Fault("settings-dispose",e);}
            finally {
                listeners.Clear();redraw.Clear();
                if(layer!=null)Object.Destroy(layer.gameObject);
                if(homeTabs!=null)Object.Destroy(homeTabs.gameObject);
            }
        }
    }
}
