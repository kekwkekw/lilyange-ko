using UnityEngine;
using UnityEngine.UI;

namespace LilyMod;

internal static partial class SettingsPanel
{
    sealed partial class TabView
    {
        DialogueOptions draft;
        int scope=2;
        bool dirty,preview,dialogue;
        int titleDelay;
        RectTransform general,detail;
        Slider bg,name;
        string shownSync;
        string Status=>dirty?"적용 전 · OK로 취소":preview?"미리보기 중 · OK로 종료":session!=null?"이번 실행에만 적용":LilytransStore.SyncCaption;
        float Width=>sheet.rect.width;
        void Draw()
        {
            foreach(var update in redraw)update();
            shownSync=LilytransStore.SyncCaption;
            info.text=Status;
        }
        void Change(DialogueOptions next)
        {
            BeginEdit();
            draft=next;
            dirty=true;
            Draw();
        }
        void Confirm()
        {
            try {
                ReadSliders();
                ApplyOptions(draft,scope);
            }catch(Exception e) {
                LilyModCore.Log?.Warning("[LILY-SETTINGS] could not apply "+e.GetType().Name);
                Cancel();dirty=preview=false;
                draft=DialogueOptions.From(LilytransStore.Config);
                Draw();
                info.text="적용 실패 · 이전 값 복원";
                return;
            }
            preview=scope==0;
            titleDelay=2;
            dirty=false;
            Draw();
            if(scope==2)info.text="기본값 저장 완료";
            LilyModCore.Log?.Msg($"[LILY-SETTINGS] applied scope={scope} language={draft.DisplayLanguage} font={draft.LegacyFontMode} bg={draft.DialogueWindowAlpha} name={draft.DialogueAuthorNameAlpha}");
        }
        void Choice(Transform parent,string title,float y,string[] choices,Func<int> get,Action<int> set)
        {
            float span=Width-168, start=-Width/2+147;
            float step=span/choices.Length;
            Label(parent,title,-Width/2+18,y,128,19,TextAnchor.MiddleLeft);
            for(int i=0;i<choices.Length;i++) {
                int index=i;
                Option(parent,choices[i],start+step*(i+.5f),y,Math.Min(154,step-4),
                    ()=>get()==index,()=>set(index));
            }
        }
        void Option(Transform parent,string caption,float x,float y,float w,Func<bool> selected,Action click)
        {
            var button=Make(parent,"Option",x,y,w,39);
            var img=Press(button,ok,click);
            var text=Label(button,caption,0,0,w,19,outlined:true);
            var edge=text.GetComponent<Outline>();
            redraw.Add(()=>{
                bool active=selected();
                img.color=active?Color.white:new Color(1,1,1,.22f);
                text.color=active?Color.white:Ink;
                edge.enabled=active;
            });
        }
        Slider Alpha(Transform parent,string caption,float y,Func<float> read,Action reset)
        {
            float left=-Width/2;
            Label(parent,caption,left+18,y,115,20,TextAnchor.MiddleLeft);
            Option(parent,"기본",left+154,y,84,()=>read()<0,reset);
            float w=Width-303;
            var region=Make(parent,"Scale",13+w/2+left+198,y,w,48);
            Art(region,null,true);
            var slider=region.gameObject.AddComponent<Slider>();
            var rail=Make(region,"Track",0,0,w,18);
            Art(rail,track);
            var filled=Make(rail,"Amount",0,0,w,18);
            Art(filled,fill);
            filled.anchorMin=Vector2.zero;filled.anchorMax=Vector2.one;
            filled.offsetMin=filled.offsetMax=Vector2.zero;
            var handle=Make(region,"Star",0,0,42,42);
            var starArt=Art(handle,star,true);
            handle.anchorMin=handle.anchorMax=new Vector2(0,.5f);
            handle.sizeDelta=new Vector2(42,42);
            slider.targetGraphic=starArt;
            slider.minValue=-1;slider.maxValue=100;slider.wholeNumbers=true;
            slider.fillRect=filled;slider.handleRect=handle;
            handle.sizeDelta=new Vector2(42,-6);
            slider.direction=Slider.Direction.LeftToRight;
            var percent=Label(parent,"",Width/2-49,y,72,19);
            redraw.Add(()=>{
                var a=read();
                slider.SetValueWithoutNotify(a<0?-1:MathF.Round(a*100));
                percent.text=a<0?"기본":$"{MathF.Round(a*100)}%";
            });
            return slider;
        }
        void Build()
        {
            var mid=sheet.rect.height/2;
            float top=mid-24, step=(sheet.rect.height-51)/5;
            general=Make(sheet,"Display",0,0,Width,2*mid);
            detail=Make(sheet,"Dialogue",0,0,Width,2*mid);
            Option(sheet,"표시",-69,top,132,()=>!dialogue,()=>{ReadSliders();dialogue=false;Draw();});
            Option(sheet,"대화창",69,top,132,()=>dialogue,()=>{dialogue=true;Draw();});
            redraw.Add(()=>{
                general.gameObject.SetActive(!dialogue);
                detail.gameObject.SetActive(dialogue);
            });
            Choice(general,"표시 언어",top-step,["한국어","일본어"],()=>draft.DisplayLanguage=="ja"?1:0,
                i=>Change(draft with{DisplayLanguage=i==0?"ko":"ja"}));
            // Preserve old configs without describing the game's fallback as a weight.
            string[] faces=["auto","bold","medium","regular","classic"];
            string[] labels=["자동","굵게","중간","얇게","원본"];
            if(draft.LegacyFontMode!="classic")labels=labels[..4];
            Choice(general,"UI 글꼴",top-2*step,labels,()=>Array.IndexOf(faces,draft.LegacyFontMode),
                i=>Change(draft with{LegacyFontMode=faces[i]}));
            int Mode()=>!draft.EnableTextReadability?2:draft.ReadabilityAlphaThreshold>=.999f?1:0;
            Choice(general,"가독성 보정",top-3*step,["자동","항상","끄기"],Mode,
                i=>Change(draft with{EnableTextReadability=i!=2,
                    ReadabilityAlphaThreshold=i==Mode() || i==2 ? draft.ReadabilityAlphaThreshold : i==1?1:.85f}));
            bg=Alpha(detail,"대화창",top-step,()=>draft.DialogueWindowAlpha,()=>Change(draft with{DialogueWindowAlpha=-1}));
            name=Alpha(detail,"이름창",top-2*step,()=>draft.DialogueAuthorNameAlpha,()=>Change(draft with{DialogueAuthorNameAlpha=-1}));
            Label(detail,"불투명도 0%는 완전히 투명하게 표시합니다.",0,top-3*step,Width-30,17);
            Choice(sheet,"적용 범위",top-4*step,["미리보기","이번 실행","기본값 저장"],()=>scope,i=>{scope=i;Change(draft);});
            float end=top-5*step;
            info=Label(sheet,"",-Width/2+17,end,198,16,TextAnchor.MiddleLeft);
            var cancel=Make(sheet,"Cancel",Width/2-231,end,119,40);
            Press(cancel,ok,Leave);
            Label(cancel,"취소",0,0,108,20,outlined:true);
            var accept=Make(sheet,"Apply",Width/2-90,end,146,46);
            Press(accept,ok,Confirm);
            var label=Label(accept,"",0,0,142,20,outlined:true);
            redraw.Add(()=>label.text=scope==0?"미리보기":scope==1?"이번만 적용":"저장 및 적용");
        }
        void ReadSliders()
        {
            if(!dialogue || !opened)return;
            static float Get(Slider s,float previous)
            {
                float raw=s.value;
                if(raw==MathF.Max(-1,MathF.Round(previous*100)))return previous;
                // A drag to the minimum means fully transparent. Only the separate
                // default button should re-enable the original game's opacity.
                return MathF.Max(0,raw)/100;
            }
            var a=Get(bg,draft.DialogueWindowAlpha);
            var b=Get(name,draft.DialogueAuthorNameAlpha);
            if(a!=draft.DialogueWindowAlpha || b!=draft.DialogueAuthorNameAlpha)
                Change(draft with{DialogueWindowAlpha=a,DialogueAuthorNameAlpha=b});
        }
        internal void Poll()
        {
            if(face==null) {
                face=LegacyTypography.SettingsFont;
                if(face!=null) {
                    foreach(var t in captions)if(t!=null && t.font==null)t.font=face;
                    syncTitles?.Invoke();
                }
            }
            if(interrupted || !Application.isFocused){interrupted=false;Leave();return;}
            if(!opened)return;
            if(!dirty && !preview && session==null && shownSync!=LilytransStore.SyncCaption) {
                if(info.text==shownSync)info.text=LilytransStore.SyncCaption;
                shownSync=LilytransStore.SyncCaption;
            }
            if(titleDelay>0 && --titleDelay==0)syncTitles();
            ReadSliders();
        }
    }
}
