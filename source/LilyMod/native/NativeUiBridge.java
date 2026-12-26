package kr.lilymod;

import android.app.Activity;
import android.app.Application;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.view.View;
import android.view.ViewGroup;
import android.webkit.WebView;
import android.widget.TextView;
import org.json.JSONObject;

/** Local display translation for the DMM inquiry landing screen only. */
public final class NativeUiBridge implements Application.ActivityLifecycleCallbacks {
    private static NativeUiBridge instance;
    private static final String PATCHER="kr.kopatcher.app";
    private static final String CERT="cd90ac8ff1ed0173defe6b8033e2edc6ba2acc17729cd19a126c73846d414e69";
    private static final java.util.concurrent.ExecutorService receipts=
        java.util.concurrent.Executors.newSingleThreadExecutor();
    public static void report(Activity activity, String status) {
        android.content.Context ctx=activity.getApplicationContext();
        receipts.execute(() -> {
            try {
                android.content.pm.PackageManager pm=ctx.getPackageManager();
                android.content.pm.ProviderInfo p=pm.resolveContentProvider(PATCHER+".runtime",0);
                if(p==null || !PATCHER.equals(p.packageName))return;
                android.content.pm.Signature[] sigs;
                if(android.os.Build.VERSION.SDK_INT>=28) {
                    sigs=pm.getPackageInfo(PATCHER,0x08000000).signingInfo.getApkContentsSigners();
                } else {
                    sigs=pm.getPackageInfo(PATCHER,64).signatures;
                }
                if(sigs==null || sigs.length!=1)return;
                byte[] sha=java.security.MessageDigest.getInstance("SHA-256").digest(sigs[0].toByteArray());
                StringBuilder hex=new StringBuilder();
                for(byte b:sha) hex.append(String.format(java.util.Locale.ROOT,"%02x",b & 255));
                if(!CERT.equals(hex.toString()))return;
                String job;
                try(java.io.BufferedReader reader=new java.io.BufferedReader(new java.io.InputStreamReader(
                        ctx.getAssets().open("kopatcher/build.json"),"UTF-8"))) {
                    StringBuilder json=new StringBuilder();
                    String line;
                    while((line=reader.readLine())!=null)json.append(line).append('\n');
                    job=new JSONObject(json.toString()).getString("job");
                }
                android.net.Uri uri=android.net.Uri.parse("content://"+PATCHER+".runtime");
                for(int delay:new int[]{0,2000,5000}) {
                    if(delay!=0) {
                        try { Thread.sleep(delay); }
                        catch(InterruptedException e) { Thread.currentThread().interrupt(); return; }
                    }
                    try {
                        Bundle res=ctx.getContentResolver().call(uri,"report-v1",job+"|"+status,null);
                        if(res!=null)return;
                    } catch(Exception ignored) { /* Retry on the receipts executor. */ }
                }
            } catch(Exception ignored) { /* Optional local status must never block startup. */ }
        });
    }
    private final Handler handler = new Handler(Looper.getMainLooper());
    private JSONObject translations = new JSONObject();
    private long armedUntil;
    private Activity supportActivity;

    // Called by the Unity inquiry button hook, before DMM opens its own Activity.
    public static void install(final Activity unity, final String json) {
        unity.runOnUiThread(new Runnable() { public void run() {
            try {
                if (instance == null) {
                    instance = new NativeUiBridge();
                    unity.getApplication().registerActivityLifecycleCallbacks(instance);
                }
                instance.translations = new JSONObject(json);
                instance.armedUntil = android.os.SystemClock.uptimeMillis() + 30000;
            } catch (Exception e) { android.util.Log.w("LilyModNative", "Inquiry translation initialization failed", e); }
        }});
    }

    public void onActivityResumed(final Activity a) {
        if (!a.getClass().getName().equals("com.dmm.games.android.webview.DmmGamesWebViewActivity") ||
            android.os.SystemClock.uptimeMillis() > armedUntil) return;
        supportActivity = a;
        // Bounded retries allow the official page to finish loading. No server requests.
        for (int delay : new int[]{200, 800, 1800, 4000, 8000, 15000}) {
            handler.postDelayed(new Runnable() { public void run() {
                if (supportActivity == a && !a.isFinishing()) visit(a.getWindow().getDecorView());
            }}, delay);
        }
    }

    private void visit(View v) {
        if (v instanceof WebView) {
            WebView w = (WebView)v;
            String url = w.getUrl();
            if (url == null) return;
            android.net.Uri uri = android.net.Uri.parse(url);
            String host = uri.getHost();
            if (!"https".equalsIgnoreCase(uri.getScheme()) || host == null) return;
            host = host.toLowerCase(java.util.Locale.ROOT);
            if (!(host.equals("dmm.co.jp") || host.endsWith(".dmm.co.jp") ||
                  host.equals("dmm.com") || host.endsWith(".dmm.com") ||
                  host.equals("lilyange.saikyo.biz") || host.endsWith(".lilyange.saikyo.biz"))) return;
            // The DOM guard also runs on every injection. Input/form pages are excluded.
            String js = "(function(){'use strict';var b=document.body;if(!b||b.querySelector('input:not([type=hidden]),textarea,select,[contenteditable=true]'))return;" +
                "var s=b.innerText;if(s.indexOf('お問い合わせへのご注意')<0&&s.indexOf('문의 시 유의사항')<0)return;" +
                "if(s.indexOf('りりぃあんじぇ')<0&&s.indexOf('리리안제')<0)return;" +
                "var d=" + translations.toString() + ";var w=document.createTreeWalker(b,NodeFilter.SHOW_TEXT),n;" +
                "while(n=w.nextNode()){if(/^(SCRIPT|STYLE|NOSCRIPT)$/.test(n.parentElement.tagName))continue;" +
                "var t=n.nodeValue,k=t.trim();if(Object.prototype.hasOwnProperty.call(d,k))n.nodeValue=t.slice(0,t.indexOf(k))+d[k]+t.slice(t.indexOf(k)+k.length);}" +
                "document.documentElement.lang='ko';})();";
            w.evaluateJavascript(js, null);
            return;
        }
        // Only the SDK landing title, never editable text or form controls.
        if (v instanceof TextView && !(v instanceof android.widget.EditText)) {
            TextView t=(TextView)v;
            if (t.getText().toString().equals("お問い合わせ")) {
                String ko=translations.optString("お問い合わせ", "");
                if (!ko.isEmpty()) t.setText(ko);
            }
        }
        if (v instanceof ViewGroup) {
            ViewGroup g=(ViewGroup)v;
            for(int i=0;i<g.getChildCount();i++)visit(g.getChildAt(i));
        }
    }
    public void onActivityPaused(Activity a) {
        if(supportActivity==a) {
            supportActivity=null;
            handler.removeCallbacksAndMessages(null);
        }
        if(editor!=null && editor.getOwnerActivity()==a)editor.dismiss();
    }
    public void onActivityCreated(Activity a,Bundle b) {}
    public void onActivityStarted(Activity a) {}
    public void onActivityStopped(Activity a) {}
    public void onActivitySaveInstanceState(Activity a,Bundle b) {}
    public void onActivityDestroyed(Activity a) {
        if(supportActivity==a) {
            supportActivity=null;
            handler.removeCallbacksAndMessages(null);
        }
        if(launcher!=null && launcher.getContext()==a)removeLauncher();
    }
// The home settings and Naninovel text settings share this editor.
    // Unity consumes one result after focus returns. No Unity calls on Android's UI thread.
    private static android.app.AlertDialog editor;
    private static final String[] FONT_MODES={"auto","bold","medium","regular","classic"};
    private static volatile String ticket="";
    private static String result;
    private static boolean openRequested;
    private static synchronized void requestOpen() { openRequested=true; }
    private static synchronized void hideLauncher() { openRequested=false; }
    private static synchronized void begin(String id) {
        ticket=id;
        openRequested=false;
        result=null;
    }
    private static synchronized void finish(String id,String body) {
        if(!id.equals(ticket))return;
        ticket="";
        result=id+"|"+body;
    }
    public static synchronized String takeSettings() {
        // Saving and tapping the launcher can happen within one Unity poll.
        if(result!=null) { String value=result; result=null; return value; }
        if(openRequested) { openRequested=false; return "open"; }
        return null;
    }
    private static android.widget.RadioGroup pick(android.widget.LinearLayout root,String title,String[] labels,int selected) {
        android.content.Context c=root.getContext();
        TextView heading=new TextView(c);
        heading.setText(title);
        heading.setPadding(0,16,0,0);
        root.addView(heading);
        android.widget.RadioGroup group=new android.widget.RadioGroup(c);
        group.setOrientation(labels.length>4 || c.getResources().getConfiguration().screenWidthDp<420 ||
            c.getResources().getConfiguration().fontScale>1.1f ?
            android.widget.LinearLayout.VERTICAL:android.widget.LinearLayout.HORIZONTAL);
        for(int i=0;i<labels.length;i++) {
            android.widget.RadioButton b=new android.widget.RadioButton(c);
            b.setId(View.generateViewId());
            b.setText(labels[i]);
            b.setTextSize(14);
            group.addView(b);
            if(i==selected) group.check(b.getId());
        }
        root.addView(group);
        return group;
    }
    private static int selected(android.widget.RadioGroup g) {
        return g.indexOfChild(g.findViewById(g.getCheckedRadioButtonId()));
    }
    private static android.widget.SeekBar opacity(android.widget.LinearLayout root,String title,float alpha) {
        TextView text=new TextView(root.getContext());
        root.addView(text);
        android.widget.SeekBar bar=new android.widget.SeekBar(root.getContext());
        bar.setMax(101);
        bar.setOnSeekBarChangeListener(new android.widget.SeekBar.OnSeekBarChangeListener(){
            public void onStartTrackingTouch(android.widget.SeekBar b){}
            public void onStopTrackingTouch(android.widget.SeekBar b){}
            public void onProgressChanged(android.widget.SeekBar b,int n,boolean user) {
                text.setText(title+"   "+(n==0?"기본값":(n-1)+"%"));
            }
        });
        text.setText(title+"   기본값");
        bar.setProgress(alpha<0?0:1+Math.round(100*alpha));
        bar.setTag(bar.getProgress());
        root.addView(bar);
        return bar;
    }
    private static float value(android.widget.SeekBar bar,float initial) {
        int n=bar.getProgress();
        return n==(int)bar.getTag()?initial:n==0?-1:(n-1)/100f;
    }
    private static android.widget.Button launcher;
    private static void removeLauncher(){
        if(launcher!=null && launcher.getParent() instanceof ViewGroup)
            ((ViewGroup)launcher.getParent()).removeView(launcher);
        launcher=null;
    }
    public static void settings(Activity a,String request) {
        if(request.equals("button-show") || request.equals("button-hide")) {
            if(request.equals("button-hide"))hideLauncher();
            a.runOnUiThread(()->{
                removeLauncher();
                if(request.equals("button-hide")) { hideLauncher(); return; }
                if(a.isFinishing() || a.isDestroyed())return;
                try {
                    android.widget.Button b=new android.widget.Button(a);
                    b.setText("번역 설정");
                    b.setTextSize(15);
                    b.setTextColor(0xff76345a);
                    b.setAllCaps(false);
                    android.graphics.drawable.GradientDrawable bg=new android.graphics.drawable.GradientDrawable();
                    float unit=a.getResources().getDisplayMetrics().density;
                    bg.setColor(0xffffedf5);
                    bg.setCornerRadius(24*unit);
                    bg.setStroke((int)(2*unit),0xffe38db2);
                    b.setBackground(bg);
                    android.widget.FrameLayout.LayoutParams lp=new android.widget.FrameLayout.LayoutParams(
                        (int)(116*unit),(int)(43*unit),android.view.Gravity.RIGHT|android.view.Gravity.BOTTOM);
                    lp.setMargins(0,0,(int)(29*unit),(int)(22*unit));
                    b.setOnClickListener(v->{if(launcher==b)requestOpen();});
                    a.addContentView(b,lp);
                    launcher=b;
                }catch(RuntimeException ex){android.util.Log.w("LilyMod","Translation button unavailable",ex);}
            });
            return;
        }
        if(request.startsWith("!")) {
            a.runOnUiThread(()->android.widget.Toast.makeText(a,request.substring(1),android.widget.Toast.LENGTH_SHORT).show());
            return;
        }
        final String id=request.split("\\|",2)[0];
        begin(id);
        a.runOnUiThread(()->{
            if(editor!=null) editor.dismiss();
            if(id.equals("close") || !id.equals(ticket))return;
            try {
                JSONObject data=new JSONObject(request.substring(id.length()+1));
                android.app.AlertDialog.Builder b=new android.app.AlertDialog.Builder(a,android.R.style.Theme_Material_Light_Dialog_Alert);
                android.widget.ScrollView scroll=new android.widget.ScrollView(b.getContext());
                android.widget.LinearLayout root=new android.widget.LinearLayout(b.getContext());
                root.setOrientation(android.widget.LinearLayout.VERTICAL);
                int pad=(int)(20*a.getResources().getDisplayMetrics().density);
                root.setPadding(pad,0,pad,pad);
                scroll.addView(root);
                String font=data.getString("LegacyFontMode");
                float window=(float)data.getDouble("DialogueWindowAlpha"), name=(float)data.getDouble("DialogueAuthorNameAlpha");
                float threshold=(float)data.getDouble("ReadabilityAlphaThreshold");
                boolean on=data.getBoolean("EnableTextReadability");
                int readIndex=!on?2:threshold>=0.999f?1:0;
                android.widget.RadioGroup action=pick(root,"적용 범위",new String[]{"미리보기","이번 실행","기본값 저장"},2);
                TextView previewNote=new TextView(root.getContext());
                previewNote.setText("설정 화면을 닫거나 OK를 누르면 미리보기가 끝납니다. 유지하려면 번역 설정에서 저장하세요.");
                previewNote.setVisibility(View.GONE);
                root.addView(previewNote);
                android.widget.RadioGroup language=pick(root,"표시 언어",new String[]{"한국어","일본어"},data.getString("DisplayLanguage").equals("ja")?1:0);
                // Preserve the old game's font choice only for users who already selected it.
                String[] faceLabels={"자동","굵게","중간","얇게","원본"};
                int fontIndex=java.util.Arrays.asList(FONT_MODES).indexOf(font);
                if(!font.equals("classic"))faceLabels=java.util.Arrays.copyOf(faceLabels,4);
                android.widget.RadioGroup face=pick(root,"일반 UI 글꼴",faceLabels,Math.max(0,fontIndex));
                android.widget.RadioGroup outline=pick(root,"대사 가독성 보정",new String[]{"자동","항상","끄기"},readIndex);
                android.widget.SeekBar bg=opacity(root,"대화창 불투명도",window);
                android.widget.SeekBar author=opacity(root,"이름창 불투명도",name);
                TextView tip=new TextView(root.getContext());
                tip.setText("불투명도 슬라이더의 왼쪽 끝은 게임 설정을 따릅니다. 표시 언어는 지원되는 대사, 메뉴, 이미지에 적용됩니다. 일부 외부 화면은 다시 열어 주세요.");
                root.addView(tip);
                android.app.AlertDialog dialog=b.setView(scroll).setTitle("리리안제 번역 설정")
                    .setPositiveButton("저장 및 적용",(d,w)->{
                        if(!id.equals(ticket))return;
                        try {
                            data.put("DisplayLanguage",selected(language)==1?"ja":"ko");
                            data.put("LegacyFontMode",FONT_MODES[selected(face)]);
                            int mode=selected(outline);
                            data.put("EnableTextReadability",mode!=2);
                            if(mode!=readIndex && mode!=2)data.put("ReadabilityAlphaThreshold",mode==1?1:0.85);
                            data.put("DialogueWindowAlpha",value(bg,window));
                            data.put("DialogueAuthorNameAlpha",value(author,name));
                            finish(id,selected(action)+"|"+data);
                        }catch(Exception e){finish(id,"cancel");}
                    }).setNegativeButton("취소",null).create();
                if(instance==null) {
                    instance=new NativeUiBridge();
                    a.getApplication().registerActivityLifecycleCallbacks(instance);
                }
                dialog.setOwnerActivity(a);
                editor=dialog;
                dialog.setOnDismissListener(d->{
                    if(editor==d)editor=null;
                    finish(id,"cancel");
                });
                dialog.show();
                action.setOnCheckedChangeListener((group,checked)->{
                    int scope=selected(group);
                    if(scope<0)return;
                    previewNote.setVisibility(scope==0?View.VISIBLE:View.GONE);
                    dialog.getButton(android.content.DialogInterface.BUTTON_POSITIVE)
                          .setText(new String[]{"미리보기","이번만 적용","저장 및 적용"}[scope]);
                });
            }catch(Exception e){finish(id,"cancel");}
        });
    }

}
