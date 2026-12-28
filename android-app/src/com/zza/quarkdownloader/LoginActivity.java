package com.zza.quarkdownloader;

import android.app.Activity;
import android.content.Intent;
import android.graphics.Color;
import android.graphics.drawable.GradientDrawable;
import android.os.Build;
import android.os.Bundle;
import android.view.Gravity;
import android.view.View;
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

    private int dp(int v) {
        return Math.round(v * getResources().getDisplayMetrics().density);
    }

    private GradientDrawable pill(int bg, int rDp) {
        GradientDrawable d = new GradientDrawable();
        d.setColor(bg);
        d.setCornerRadius(dp(rDp));
        return d;
    }

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);

        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(Color.parseColor("#FAFBFD"));
        root.setFitsSystemWindows(true);
        getWindow().setStatusBarColor(Color.parseColor("#FAFBFD"));
        if (Build.VERSION.SDK_INT >= 23) {
            getWindow().getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR);
        }

        // 顶部 Material You 浅色操作条
        LinearLayout bar = new LinearLayout(this);
        bar.setOrientation(LinearLayout.HORIZONTAL);
        bar.setBackgroundColor(Color.parseColor("#FAFBFD"));
        bar.setPadding(dp(12), dp(10), dp(12), dp(10));
        bar.setGravity(Gravity.CENTER_VERTICAL);

        Button btnCancel = new Button(this);
        btnCancel.setText("取消");
        btnCancel.setAllCaps(false);
        btnCancel.setTextSize(13);
        btnCancel.setTextColor(Color.parseColor("#334155"));
        btnCancel.setGravity(Gravity.CENTER);
        btnCancel.setPadding(dp(14), dp(6), dp(14), dp(6));
        btnCancel.setMinHeight(dp(36));
        btnCancel.setMinimumHeight(dp(36));
        btnCancel.setBackground(pill(Color.parseColor("#F1F4F9"), 10));
        btnCancel.setOnClickListener(v -> finish());
        bar.addView(btnCancel);

        tipText = new TextView(this);
        tipText.setText("登录夸克后点右侧抓取");
        tipText.setTextColor(Color.parseColor("#111827"));
        tipText.setTextSize(14);
        tipText.setGravity(Gravity.CENTER);
        tipText.setPadding(dp(8), 0, dp(8), 0);
        bar.addView(tipText, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        Button btnGrab = new Button(this);
        btnGrab.setText("抓取 Cookie");
        btnGrab.setAllCaps(false);
        btnGrab.setTextSize(13);
        btnGrab.setTextColor(Color.WHITE);
        btnGrab.setGravity(Gravity.CENTER);
        btnGrab.setPadding(dp(14), dp(6), dp(14), dp(6));
        btnGrab.setMinHeight(dp(36));
        btnGrab.setMinimumHeight(dp(36));
        btnGrab.setBackground(pill(Color.parseColor("#3B67E8"), 10));
        btnGrab.setOnClickListener(v -> captureCookie());
        bar.addView(btnGrab);

        root.addView(bar, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        View divider = new View(this);
        divider.setBackgroundColor(Color.parseColor("#E6EAF2"));
        root.addView(divider, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(1)));

        webView = new WebView(this);
        root.addView(webView, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));
        setContentView(root);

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
