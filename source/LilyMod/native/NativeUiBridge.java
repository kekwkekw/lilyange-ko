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
                    job=new JSONObject(reader.readLine()).getString("job");
                }
                android.net.Uri uri=android.net.Uri.parse("content://"+PATCHER+".runtime");
                ctx.getContentResolver().call(uri,"report-v1",job+"|"+status,null);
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
    public void onActivityPaused(Activity a) { if(supportActivity==a)supportActivity=null; }
    public void onActivityCreated(Activity a,Bundle b) {}
    public void onActivityStarted(Activity a) {}
    public void onActivityStopped(Activity a) {}
    public void onActivitySaveInstanceState(Activity a,Bundle b) {}
    public void onActivityDestroyed(Activity a) { if(supportActivity==a)supportActivity=null; }
}
