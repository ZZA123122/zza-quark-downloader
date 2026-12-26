package com.zza.quarkdownloader;

import android.app.Activity;
import android.content.Intent;
import android.graphics.Color;
import android.os.Bundle;
import android.view.Gravity;
import android.view.ViewGroup;
import android.webkit.CookieManager;
import android.webkit.WebChromeClient;
import android.webkit.WebSettings;
import android.webkit.WebStorage;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

import java.util.LinkedHashMap;
import java.util.Map;

public class LoginActivity extends Activity {
    private WebView webView;
    private TextView tipText;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);

        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(Color.WHITE);
        root.setFitsSystemWindows(true);
        getWindow().setStatusBarColor(Color.parseColor("#1D4ED8"));

        // 顶部工具栏
        LinearLayout bar = new LinearLayout(this);
        bar.setOrientation(LinearLayout.HORIZONTAL);
        bar.setBackgroundColor(Color.parseColor("#1D4ED8"));
        bar.setPadding(24, 24, 24, 24);
        bar.setGravity(Gravity.CENTER_VERTICAL);

        Button btnCancel = new Button(this);
        btnCancel.setText("取消");
        btnCancel.setAllCaps(false);
        btnCancel.setTextColor(Color.WHITE);
        btnCancel.setGravity(Gravity.CENTER);
        btnCancel.setPadding(24, 12, 24, 12);
        btnCancel.setBackgroundColor(Color.parseColor("#1E40AF"));
        btnCancel.setOnClickListener(v -> finish());
        bar.addView(btnCancel);

        tipText = new TextView(this);
        tipText.setText("登录后点右侧抓取 Cookie");
        tipText.setTextColor(Color.WHITE);
        tipText.setTextSize(14);
        tipText.setGravity(Gravity.CENTER);
        tipText.setPadding(16, 0, 16, 0);
        LinearLayout.LayoutParams lpTip = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        bar.addView(tipText, lpTip);

        Button btnGrab = new Button(this);
        btnGrab.setText("抓取 Cookie");
        btnGrab.setAllCaps(false);
        btnGrab.setTextColor(Color.parseColor("#1D4ED8"));
        btnGrab.setGravity(Gravity.CENTER);
        btnGrab.setPadding(24, 12, 24, 12);
        btnGrab.setBackgroundColor(Color.WHITE);
        btnGrab.setOnClickListener(v -> captureCookie());
        bar.addView(btnGrab);

        root.addView(bar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        webView = new WebView(this);
        root.addView(webView, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        setContentView(root);

        // 清空上次登录态，支持多账号独立登录不串号
        CookieManager cm = CookieManager.getInstance();
        cm.setAcceptCookie(true);
        cm.setAcceptThirdPartyCookies(webView, true);
        cm.removeAllCookies(null);
        cm.flush();
        WebStorage.getInstance().deleteAllData();

        WebSettings ws = webView.getSettings();
        ws.setJavaScriptEnabled(true);
        ws.setDomStorageEnabled(true);
        ws.setDatabaseEnabled(true);
        ws.setUseWideViewPort(true);
        ws.setLoadWithOverviewMode(true);
        ws.setSupportZoom(true);
        ws.setBuiltInZoomControls(true);
        ws.setDisplayZoomControls(false);
        ws.setUserAgentString(QuarkApi.WEB_UA);

        webView.setWebViewClient(new WebViewClient());
        webView.setWebChromeClient(new WebChromeClient());
        webView.loadUrl("https://pan.quark.cn/?fr=pc&platform=pc");
    }

    private void captureCookie() {
        CookieManager cm = CookieManager.getInstance();
        cm.flush();
        Map<String, String> merged = new LinkedHashMap<>();
        String[] domains = {
                "https://quark.cn",
                "https://pan.quark.cn",
                "https://drive-pc.quark.cn",
                "https://drive-social-api.quark.cn"
        };
        for (String d : domains) {
            String raw = cm.getCookie(d);
            if (raw != null && !raw.trim().isEmpty()) {
                merged.putAll(QuarkApi.cookieToMap(raw));
            }
        }
        String full = QuarkApi.mapToCookie(merged);
        if (!merged.containsKey("__pus") || !merged.containsKey("__puus")) {
            Toast.makeText(this, "还没检测到完整登录态（缺 __pus/__puus），请进入网盘主页后再试", Toast.LENGTH_LONG).show();
            return;
        }
        Intent data = new Intent();
        data.putExtra("cookie", full);
        setResult(RESULT_OK, data);
        finish();
    }

    @Override
    protected void onDestroy() {
        if (webView != null) {
            webView.destroy();
        }
        super.onDestroy();
    }
}
