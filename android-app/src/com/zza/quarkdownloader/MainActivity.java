package com.zza.quarkdownloader;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.ContentUris;
import android.content.ContentValues;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.database.Cursor;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.os.Handler;
import android.os.Looper;
import android.provider.MediaStore;
import android.text.Editable;
import android.text.InputType;
import android.text.TextUtils;
import android.text.TextWatcher;
import android.webkit.MimeTypeMap;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import java.io.File;
import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Comparator;
import java.util.Date;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.TreeSet;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicLong;

public class MainActivity extends Activity {
    private static final int REQ_LOGIN = 1001;

    // Material You 浅色云母极简色板（与电脑端 1:1 统一）
    private static final int COL_BG = Color.parseColor("#FAFBFD");
    private static final int COL_CARD = Color.parseColor("#F3F5F9");
    private static final int COL_CARD_CHECKED = Color.parseColor("#E3ECFD");
    private static final int COL_PILL_ACTIVE = Color.parseColor("#D7E2F9");
    private static final int COL_CIRCLE_BLUE = Color.parseColor("#DCE6FA");
    private static final int COL_CIRCLE_GRAY = Color.parseColor("#E6E9F0");
    private static final int COL_PRIMARY = Color.parseColor("#3B67E8");
    private static final int COL_BLUE_TEXT = Color.parseColor("#2E5AAC");
    private static final int COL_TEXT = Color.parseColor("#111827");
    private static final int COL_MUTED = Color.parseColor("#64748B");

    private final Handler ui = new Handler(Looper.getMainLooper());
    private final ExecutorService bg = Executors.newCachedThreadPool();

    private AccountStore store;
    private List<AccountStore.Account> accounts = new ArrayList<>();

    private String sharePwdId = null;
    private String sharePasscode = "";
    private String shareStoken = null;
    private String sharePdirFid = "0";
    private final List<String[]> dirStack = new ArrayList<>();
    private List<QuarkApi.ShareFile> currentFiles = new ArrayList<>();
    private final Set<String> checkedFids = new HashSet<>();

    // 动态多任务并行队列
    private final List<DownloadEngine.TaskItem> queue = new ArrayList<>();
    private final Map<String, TextView[]> queueRowViews = new HashMap<>(); // [subInfo, status]
    private AtomicBoolean queueCancelled = null;
    private volatile boolean queueRunning = false;
    private final AtomicLong windowBytes = new AtomicLong(0);
    private double globalSpeedBps = 0;

    // 底部 5 Tab 页面切换
    private final View[] pages = new View[5];
    private final TextView[] navIcons = new TextView[5];
    private final TextView[] navLabels = new TextView[5];
    private TextView topSpeedPill;

    // Page 0: 解析浏览
    private EditText urlInput;
    private EditText pwdInput;
    private TextView dirTitleLabel;
    private TextView dirCountLabel;
    private TextView pathLabel;
    private LinearLayout fileContainer;
    private TextView selFileLabel;
    private Button dlSelBtn;
    private Button dlAllBtn;
    private boolean allCheckedFlag = false;

    // Page 1: 账号池
    private TextView accSubLabel;
    private LinearLayout accContainer;

    // Page 2: 下载任务
    private TextView queueSummaryLabel;
    private Button startQueueBtn;
    private Button stopQueueBtn;
    private ProgressBar progressBar;
    private TextView statusLabel;
    private LinearLayout queueContainer;

    // Page 3: 本地文件管理
    private String localRelPath = ""; // 相对 Download/QuarkDownloader/ 的子目录，"" 为根
    private String localCategory = "all";
    private EditText localSearchInput;
    private TextView localDirTitle;
    private TextView localDirStats;
    private TextView localPathLabel;
    private LinearLayout localFilesContainer;
    private final Map<String, Button> localCatBtns = new HashMap<>();

    // Page 4: 设置与日志
    private EditText parallelInput;
    private EditText connInput;
    private EditText chunkInput;
    private TextView logView;
    private ScrollView logScroll;

    private final Runnable speedTick = new Runnable() {
        @Override
        public void run() {
            long delta = windowBytes.getAndSet(0);
            double inst = delta / 0.5;
            globalSpeedBps = queueRunning ? (globalSpeedBps * 0.45 + inst * 0.55) : 0;
            updateDashboard();
            ui.postDelayed(this, 500);
        }
    };

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        store = new AccountStore(this);
        accounts = store.load();

        if (Build.VERSION.SDK_INT >= 33) {
            if (checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
                requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, 101);
            }
        } else if (Build.VERSION.SDK_INT <= 28) {
            if (checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) != PackageManager.PERMISSION_GRANTED) {
                requestPermissions(new String[]{Manifest.permission.WRITE_EXTERNAL_STORAGE}, 102);
            }
        }

        buildUi();
        renderAccounts();
        renderFileRows();
        renderQueueList();
        refreshLocalFiles();
        selectTab(0);
        ui.postDelayed(speedTick, 500);
        log("ZZA夸克下载器 v3.3 就绪 · 内置本地文件管理 + 多任务并行引擎");
    }

    @Override
    protected void onDestroy() {
        ui.removeCallbacks(speedTick);
        super.onDestroy();
    }

    private int dp(int v) {
        return Math.round(v * getResources().getDisplayMetrics().density);
    }

    private GradientDrawable roundBg(int color, int radiusDp, int strokeColor) {
        GradientDrawable d = new GradientDrawable();
        d.setColor(color);
        d.setCornerRadius(dp(radiusDp));
        if (strokeColor != 0) d.setStroke(dp(1), strokeColor);
        return d;
    }

    private GradientDrawable circleBg(int color) {
        GradientDrawable d = new GradientDrawable();
        d.setShape(GradientDrawable.OVAL);
        d.setColor(color);
        return d;
    }

    private Button makePill(String text, String style, View.OnClickListener listener) {
        Button b = new Button(this);
        b.setText(text);
        b.setAllCaps(false);
        b.setSingleLine(true);
        b.setGravity(Gravity.CENTER);
        b.setTextSize(12.5f);
        b.setPadding(dp(12), dp(6), dp(12), dp(6));
        b.setMinHeight(dp(36));
        b.setMinimumHeight(dp(36));
        b.setStateListAnimator(null);
        if ("primary".equals(style)) {
            b.setTextColor(Color.WHITE);
            b.setTypeface(null, Typeface.BOLD);
            b.setBackground(roundBg(COL_PRIMARY, 11, 0));
        } else if ("tonal".equals(style)) {
            b.setTextColor(Color.parseColor("#1E3A8A"));
            b.setBackground(roundBg(COL_CIRCLE_BLUE, 11, 0));
        } else if ("danger".equals(style)) {
            b.setTextColor(Color.parseColor("#B91C1C"));
            b.setBackground(roundBg(Color.parseColor("#FEF2F2"), 11, Color.parseColor("#FCA5A5")));
        } else {
            b.setTextColor(Color.parseColor("#334155"));
            b.setBackground(roundBg(Color.WHITE, 11, Color.parseColor("#E2E8F0")));
        }
        b.setOnClickListener(listener);
        return b;
    }

    private EditText makeNumInput(String def) {
        EditText et = new EditText(this);
        et.setText(def);
        et.setInputType(InputType.TYPE_CLASS_NUMBER);
        et.setTextSize(13.5f);
        et.setTextColor(COL_TEXT);
        et.setGravity(Gravity.CENTER);
        et.setBackground(roundBg(Color.WHITE, 10, Color.parseColor("#DCE2EC")));
        et.setPadding(dp(8), dp(6), dp(8), dp(6));
        return et;
    }

    private TextView makePageTitle(String text) {
        TextView tv = new TextView(this);
        tv.setText(text);
        tv.setTextSize(24);
        tv.setTypeface(null, Typeface.BOLD);
        tv.setTextColor(COL_TEXT);
        tv.setPadding(0, dp(4), 0, dp(10));
        return tv;
    }

    private void buildUi() {
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(COL_BG);
        root.setFitsSystemWindows(true);
        getWindow().setStatusBarColor(COL_BG);
        if (Build.VERSION.SDK_INT >= 23) {
            getWindow().getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR);
        }

        // 顶部极简轻盈栏（胡桃头像 + 名称 + 实时速度胶囊）
        LinearLayout topBar = new LinearLayout(this);
        topBar.setOrientation(LinearLayout.HORIZONTAL);
        topBar.setGravity(Gravity.CENTER_VERTICAL);
        topBar.setPadding(dp(16), dp(10), dp(16), dp(6));

        ImageView avatar = new ImageView(this);
        avatar.setImageResource(R.mipmap.ic_launcher);
        LinearLayout.LayoutParams avLp = new LinearLayout.LayoutParams(dp(28), dp(28));
        avLp.rightMargin = dp(8);
        topBar.addView(avatar, avLp);

        TextView appTitle = new TextView(this);
        appTitle.setText("ZZA夸克下载器");
        appTitle.setTextSize(15);
        appTitle.setTypeface(null, Typeface.BOLD);
        appTitle.setTextColor(COL_TEXT);
        topBar.addView(appTitle, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        topSpeedPill = new TextView(this);
        topSpeedPill.setText("0 B/s");
        topSpeedPill.setTextSize(12);
        topSpeedPill.setTypeface(null, Typeface.BOLD);
        topSpeedPill.setTextColor(COL_BLUE_TEXT);
        topSpeedPill.setBackground(roundBg(COL_CIRCLE_BLUE, 14, 0));
        topSpeedPill.setPadding(dp(12), dp(5), dp(12), dp(5));
        topSpeedPill.setOnClickListener(v -> selectTab(2));
        topBar.addView(topSpeedPill);
        root.addView(topBar);

        // 主内容区（5 个 Tab 页面切换）
        FrameLayout contentFrame = new FrameLayout(this);
        pages[0] = buildParsePage();
        pages[1] = buildAccountsPage();
        pages[2] = buildQueuePage();
        pages[3] = buildLocalFilesPage();
        pages[4] = buildSettingsPage();
        for (View p : pages) {
            contentFrame.addView(p, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        }
        root.addView(contentFrame, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));

        // 底部 Material You 导航栏（柔和雾蓝激活胶囊）
        View div = new View(this);
        div.setBackgroundColor(Color.parseColor("#E9EDF5"));
        root.addView(div, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(1)));

        LinearLayout bottomNav = new LinearLayout(this);
        bottomNav.setOrientation(LinearLayout.HORIZONTAL);
        bottomNav.setBackgroundColor(Color.parseColor("#F8FAFD"));
        bottomNav.setPadding(dp(6), dp(8), dp(6), dp(8));

        String[] icons = {"🔗", "☁", "⬇", "📁", "⚙"};
        String[] labels = {"解析", "账号", "下载", "文件", "设置"};
        for (int i = 0; i < 5; i++) {
            final int idx = i;
            LinearLayout item = new LinearLayout(this);
            item.setOrientation(LinearLayout.VERTICAL);
            item.setGravity(Gravity.CENTER);
            item.setOnClickListener(v -> selectTab(idx));

            TextView ic = new TextView(this);
            ic.setText(icons[i]);
            ic.setTextSize(15.5f);
            ic.setGravity(Gravity.CENTER);
            ic.setTextColor(COL_TEXT);
            LinearLayout.LayoutParams icLp = new LinearLayout.LayoutParams(dp(48), dp(28));
            item.addView(ic, icLp);

            TextView lb = new TextView(this);
            lb.setText(labels[i]);
            lb.setTextSize(11);
            lb.setGravity(Gravity.CENTER);
            lb.setPadding(0, dp(3), 0, 0);
            item.addView(lb);

            navIcons[i] = ic;
            navLabels[i] = lb;
            bottomNav.addView(item, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        }
        root.addView(bottomNav);

        setContentView(root);
    }

    private void selectTab(int idx) {
        for (int i = 0; i < 5; i++) {
            boolean active = (i == idx);
            pages[i].setVisibility(active ? View.VISIBLE : View.GONE);
            navIcons[i].setBackground(active ? roundBg(COL_PILL_ACTIVE, 14, 0) : null);
            navLabels[i].setTypeface(null, active ? Typeface.BOLD : Typeface.NORMAL);
            navLabels[i].setTextColor(active ? COL_TEXT : COL_MUTED);
        }
        if (idx == 3) refreshLocalFiles();
    }

    private ScrollView wrapScroll(LinearLayout body) {
        ScrollView sv = new ScrollView(this);
        body.setPadding(dp(16), dp(4), dp(16), dp(24));
        sv.addView(body);
        return sv;
    }

    // ==================== Page 0: 网盘解析 ====================
    private View buildParsePage() {
        LinearLayout body = new LinearLayout(this);
        body.setOrientation(LinearLayout.VERTICAL);
        body.addView(makePageTitle("网盘解析"));

        // 圆角柔和分享链接输入卡
        LinearLayout searchCard = new LinearLayout(this);
        searchCard.setOrientation(LinearLayout.VERTICAL);
        searchCard.setBackground(roundBg(COL_CARD, 16, 0));
        searchCard.setPadding(dp(14), dp(12), dp(14), dp(12));

        urlInput = new EditText(this);
        urlInput.setHint("粘贴夸克分享链接或整段口令");
        urlInput.setHintTextColor(COL_MUTED);
        urlInput.setTextColor(COL_TEXT);
        urlInput.setTextSize(13.5f);
        urlInput.setBackground(roundBg(Color.WHITE, 10, Color.parseColor("#E2E8F0")));
        urlInput.setPadding(dp(12), dp(9), dp(12), dp(9));
        searchCard.addView(urlInput);

        LinearLayout pwdRow = new LinearLayout(this);
        pwdRow.setOrientation(LinearLayout.HORIZONTAL);
        pwdRow.setGravity(Gravity.CENTER_VERTICAL);
        pwdRow.setPadding(0, dp(8), 0, 0);
        pwdInput = new EditText(this);
        pwdInput.setHint("提取码（可选）");
        pwdInput.setHintTextColor(COL_MUTED);
        pwdInput.setTextColor(COL_TEXT);
        pwdInput.setTextSize(13);
        pwdInput.setBackground(roundBg(Color.WHITE, 10, Color.parseColor("#E2E8F0")));
        pwdInput.setPadding(dp(12), dp(8), dp(12), dp(8));
        LinearLayout.LayoutParams lpPwd = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        lpPwd.rightMargin = dp(8);
        pwdRow.addView(pwdInput, lpPwd);
        pwdRow.addView(makePill("解析分享", "primary", v -> parseShare()));
        searchCard.addView(pwdRow);
        body.addView(searchCard);

        // 目录返回与操作栏（复刻 YunX：← 夸克网盘 / 共 N 项 + 全选）
        LinearLayout dirBar = new LinearLayout(this);
        dirBar.setOrientation(LinearLayout.HORIZONTAL);
        dirBar.setGravity(Gravity.CENTER_VERTICAL);
        dirBar.setPadding(0, dp(14), 0, dp(4));

        Button backBtn = makePill("←", "ghost", v -> goUp());
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(dp(40), dp(36));
        blp.rightMargin = dp(10);
        dirBar.addView(backBtn, blp);

        LinearLayout dirInfo = new LinearLayout(this);
        dirInfo.setOrientation(LinearLayout.VERTICAL);
        dirTitleLabel = new TextView(this);
        dirTitleLabel.setText("夸克网盘");
        dirTitleLabel.setTextSize(15);
        dirTitleLabel.setTypeface(null, Typeface.BOLD);
        dirTitleLabel.setTextColor(COL_TEXT);
        dirCountLabel = new TextView(this);
        dirCountLabel.setText("等待解析分享链接");
        dirCountLabel.setTextSize(12);
        dirCountLabel.setTextColor(COL_MUTED);
        dirInfo.addView(dirTitleLabel);
        dirInfo.addView(dirCountLabel);
        dirBar.addView(dirInfo, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        dirBar.addView(makePill("全选", "tonal", v -> {
            allCheckedFlag = !allCheckedFlag;
            toggleAllChecks(allCheckedFlag);
        }));
        body.addView(dirBar);

        pathLabel = new TextView(this);
        pathLabel.setText("📁 夸克网盘");
        pathLabel.setTextSize(12.5f);
        pathLabel.setTextColor(COL_BLUE_TEXT);
        pathLabel.setPadding(dp(2), dp(2), 0, dp(10));
        body.addView(pathLabel);

        fileContainer = new LinearLayout(this);
        fileContainer.setOrientation(LinearLayout.VERTICAL);
        body.addView(fileContainer);

        // 底部柔和入队条
        LinearLayout actCard = new LinearLayout(this);
        actCard.setOrientation(LinearLayout.VERTICAL);
        actCard.setBackground(roundBg(COL_CARD, 16, 0));
        actCard.setPadding(dp(14), dp(12), dp(14), dp(12));
        LinearLayout.LayoutParams acLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        acLp.topMargin = dp(8);
        actCard.setLayoutParams(acLp);

        selFileLabel = new TextView(this);
        selFileLabel.setText("勾选文件或文件夹即可多任务并行下载");
        selFileLabel.setTextSize(12.5f);
        selFileLabel.setTextColor(COL_MUTED);
        selFileLabel.setPadding(0, 0, 0, dp(8));
        actCard.addView(selFileLabel);

        LinearLayout enqBtns = new LinearLayout(this);
        enqBtns.setOrientation(LinearLayout.HORIZONTAL);
        dlSelBtn = makePill("下载所选（含文件夹）", "primary", v -> enqueueSelected(false));
        dlAllBtn = makePill("下载全部", "tonal", v -> enqueueSelected(true));
        LinearLayout.LayoutParams ep1 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1.35f);
        ep1.rightMargin = dp(8);
        enqBtns.addView(dlSelBtn, ep1);
        enqBtns.addView(dlAllBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        actCard.addView(enqBtns);
        body.addView(actCard);

        return wrapScroll(body);
    }

    // ==================== Page 1: 账号池 ====================
    private View buildAccountsPage() {
        LinearLayout body = new LinearLayout(this);
        body.setOrientation(LinearLayout.VERTICAL);
        body.addView(makePageTitle("账号池"));

        accSubLabel = new TextView(this);
        accSubLabel.setText("多账号并发叠加，实测 10+ MiB/s");
        accSubLabel.setTextSize(13);
        accSubLabel.setTextColor(COL_MUTED);
        accSubLabel.setPadding(0, 0, 0, dp(12));
        body.addView(accSubLabel);

        LinearLayout accBtns = new LinearLayout(this);
        accBtns.setOrientation(LinearLayout.HORIZONTAL);
        accBtns.setPadding(0, 0, 0, dp(14));
        Button btnLogin = makePill("＋ 登录添加", "primary", v -> startActivityForResult(new Intent(this, LoginActivity.class), REQ_LOGIN));
        Button btnManual = makePill("粘贴 Cookie", "tonal", v -> showManualCookieDialog());
        Button btnRefresh = makePill("刷新", "ghost", v -> refreshAccounts());
        LinearLayout.LayoutParams bp1 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1.2f); bp1.rightMargin = dp(6);
        LinearLayout.LayoutParams bp2 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1.1f); bp2.rightMargin = dp(6);
        accBtns.addView(btnLogin, bp1);
        accBtns.addView(btnManual, bp2);
        accBtns.addView(btnRefresh, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 0.8f));
        body.addView(accBtns);

        accContainer = new LinearLayout(this);
        accContainer.setOrientation(LinearLayout.VERTICAL);
        body.addView(accContainer);

        return wrapScroll(body);
    }

    // ==================== Page 2: 下载任务 ====================
    private View buildQueuePage() {
        LinearLayout body = new LinearLayout(this);
        body.setOrientation(LinearLayout.VERTICAL);
        body.addView(makePageTitle("下载任务"));

        LinearLayout sumCard = new LinearLayout(this);
        sumCard.setOrientation(LinearLayout.VERTICAL);
        sumCard.setBackground(roundBg(COL_CARD, 16, 0));
        sumCard.setPadding(dp(14), dp(14), dp(14), dp(14));
        LinearLayout.LayoutParams scLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        scLp.bottomMargin = dp(12);
        sumCard.setLayoutParams(scLp);

        queueSummaryLabel = new TextView(this);
        queueSummaryLabel.setText("实时总速度 0 B/s · 0/0 任务");
        queueSummaryLabel.setTextSize(14);
        queueSummaryLabel.setTypeface(null, Typeface.BOLD);
        queueSummaryLabel.setTextColor(COL_TEXT);
        sumCard.addView(queueSummaryLabel);

        progressBar = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        progressBar.setMax(1000);
        LinearLayout.LayoutParams lpProg = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(8));
        lpProg.topMargin = dp(8);
        sumCard.addView(progressBar, lpProg);

        statusLabel = new TextView(this);
        statusLabel.setText("队列空闲（已保存至 Download/QuarkDownloader/）");
        statusLabel.setTextSize(12);
        statusLabel.setTextColor(COL_MUTED);
        statusLabel.setPadding(0, dp(6), 0, dp(10));
        sumCard.addView(statusLabel);

        LinearLayout qBtns = new LinearLayout(this);
        qBtns.setOrientation(LinearLayout.HORIZONTAL);
        startQueueBtn = makePill("继续", "primary", v -> startQueueIfNeeded());
        stopQueueBtn = makePill("暂停全部", "danger", v -> stopQueue());
        stopQueueBtn.setEnabled(false);
        Button retryBtn = makePill("重试失败", "tonal", v -> retryFailed());
        Button clearBtn = makePill("清已完成", "ghost", v -> clearCompleted());
        LinearLayout.LayoutParams qp1 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f); qp1.rightMargin = dp(5);
        LinearLayout.LayoutParams qp2 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f); qp2.rightMargin = dp(5);
        LinearLayout.LayoutParams qp3 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f); qp3.rightMargin = dp(5);
        qBtns.addView(startQueueBtn, qp1);
        qBtns.addView(stopQueueBtn, qp2);
        qBtns.addView(retryBtn, qp3);
        qBtns.addView(clearBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        sumCard.addView(qBtns);
        body.addView(sumCard);

        queueContainer = new LinearLayout(this);
        queueContainer.setOrientation(LinearLayout.VERTICAL);
        body.addView(queueContainer);

        return wrapScroll(body);
    }

    // ==================== Page 3: 本地文件管理系统 ====================
    private static class LocalFileEntry {
        String name;
        long size;
        long modifiedMs;
        boolean isDir;
        String relSubDir; // for folders
        Uri contentUri;   // API 29+ MediaStore Uri
        File diskFile;    // API < 29 direct File
        String fullDisplayPath;
    }

    private View buildLocalFilesPage() {
        LinearLayout body = new LinearLayout(this);
        body.setOrientation(LinearLayout.VERTICAL);
        body.addView(makePageTitle("本地文件"));

        // 搜索 + 分类筛选卡片
        LinearLayout filterCard = new LinearLayout(this);
        filterCard.setOrientation(LinearLayout.VERTICAL);
        filterCard.setBackground(roundBg(COL_CARD, 16, 0));
        filterCard.setPadding(dp(12), dp(10), dp(12), dp(10));

        localSearchInput = new EditText(this);
        localSearchInput.setHint("搜索已下载的文件名…");
        localSearchInput.setHintTextColor(COL_MUTED);
        localSearchInput.setTextColor(COL_TEXT);
        localSearchInput.setTextSize(13.5f);
        localSearchInput.setBackground(roundBg(Color.WHITE, 10, Color.parseColor("#E2E8F0")));
        localSearchInput.setPadding(dp(12), dp(8), dp(12), dp(8));
        localSearchInput.addTextChangedListener(new TextWatcher() {
            @Override public void beforeTextChanged(CharSequence s, int start, int count, int after) {}
            @Override public void onTextChanged(CharSequence s, int start, int before, int count) {}
            @Override public void afterTextChanged(Editable s) { refreshLocalFiles(); }
        });
        filterCard.addView(localSearchInput);

        LinearLayout catRow = new LinearLayout(this);
        catRow.setOrientation(LinearLayout.HORIZONTAL);
        catRow.setPadding(0, dp(8), 0, 0);
        String[][] cats = {{"all", "全部"}, {"video", "视频"}, {"image", "图片"}, {"archive", "压缩包"}, {"doc", "文档"}};
        for (int i = 0; i < cats.length; i++) {
            final String k = cats[i][0];
            Button b = makePill(cats[i][1], "all".equals(k) ? "primary" : "ghost", v -> setLocalCat(k));
            b.setPadding(dp(6), dp(4), dp(6), dp(4));
            b.setMinHeight(dp(30));
            b.setMinimumHeight(dp(30));
            b.setTextSize(11.5f);
            localCatBtns.put(k, b);
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            if (i < cats.length - 1) lp.rightMargin = dp(5);
            catRow.addView(b, lp);
        }
        filterCard.addView(catRow);
        body.addView(filterCard);

        // 目录头栏（← 已下载文件 / 共 N 项 + 刷新）
        LinearLayout dirBar = new LinearLayout(this);
        dirBar.setOrientation(LinearLayout.HORIZONTAL);
        dirBar.setGravity(Gravity.CENTER_VERTICAL);
        dirBar.setPadding(0, dp(12), 0, dp(4));

        Button backBtn = makePill("←", "ghost", v -> {
            if (!localRelPath.isEmpty()) {
                int idx = localRelPath.lastIndexOf('/');
                localRelPath = idx > 0 ? localRelPath.substring(0, idx) : "";
                refreshLocalFiles();
            }
        });
        LinearLayout.LayoutParams blp = new LinearLayout.LayoutParams(dp(40), dp(36));
        blp.rightMargin = dp(10);
        dirBar.addView(backBtn, blp);

        LinearLayout dirInfo = new LinearLayout(this);
        dirInfo.setOrientation(LinearLayout.VERTICAL);
        localDirTitle = new TextView(this);
        localDirTitle.setText("已下载文件");
        localDirTitle.setTextSize(15);
        localDirTitle.setTypeface(null, Typeface.BOLD);
        localDirTitle.setTextColor(COL_TEXT);
        localDirStats = new TextView(this);
        localDirStats.setText("共 0 项");
        localDirStats.setTextSize(12);
        localDirStats.setTextColor(COL_MUTED);
        dirInfo.addView(localDirTitle);
        dirInfo.addView(localDirStats);
        dirBar.addView(dirInfo, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        dirBar.addView(makePill("刷新", "tonal", v -> refreshLocalFiles()));
        body.addView(dirBar);

        localPathLabel = new TextView(this);
        localPathLabel.setText("📁 Download / QuarkDownloader");
        localPathLabel.setTextSize(12.5f);
        localPathLabel.setTextColor(COL_BLUE_TEXT);
        localPathLabel.setPadding(dp(2), dp(2), 0, dp(10));
        body.addView(localPathLabel);

        localFilesContainer = new LinearLayout(this);
        localFilesContainer.setOrientation(LinearLayout.VERTICAL);
        body.addView(localFilesContainer);

        return wrapScroll(body);
    }

    private void setLocalCat(String cat) {
        localCategory = cat;
        for (Map.Entry<String, Button> e : localCatBtns.entrySet()) {
            boolean active = e.getKey().equals(cat);
            e.getValue().setTextColor(active ? Color.WHITE : Color.parseColor("#334155"));
            e.getValue().setBackground(roundBg(active ? COL_PRIMARY : Color.WHITE, 11, active ? 0 : Color.parseColor("#E2E8F0")));
        }
        refreshLocalFiles();
    }

    private static String classifyAndroidFile(String name) {
        int dot = name.lastIndexOf('.');
        String ext = dot >= 0 ? name.substring(dot).toLowerCase(Locale.US) : "";
        if (ext.equals(".mp4") || ext.equals(".mkv") || ext.equals(".avi") || ext.equals(".mov") || ext.equals(".flv") || ext.equals(".webm")) return "video";
        if (ext.equals(".jpg") || ext.equals(".jpeg") || ext.equals(".png") || ext.equals(".webp") || ext.equals(".gif") || ext.equals(".bmp")) return "image";
        if (ext.equals(".zip") || ext.equals(".rar") || ext.equals(".7z") || ext.equals(".tar") || ext.equals(".gz")) return "archive";
        if (ext.equals(".pdf") || ext.equals(".doc") || ext.equals(".docx") || ext.equals(".xls") || ext.equals(".xlsx") || ext.equals(".txt") || ext.equals(".md")) return "doc";
        return "other";
    }

    private void refreshLocalFiles() {
        final String kw = localSearchInput != null ? localSearchInput.getText().toString().trim().toLowerCase(Locale.US) : "";
        final String curRel = localRelPath;
        final String cat = localCategory;

        bg.submit(() -> {
            List<LocalFileEntry> dirs = new ArrayList<>();
            List<LocalFileEntry> files = new ArrayList<>();

            if (Build.VERSION.SDK_INT >= 29) {
                String basePrefix = Environment.DIRECTORY_DOWNLOADS + "/QuarkDownloader";
                String curPrefix = curRel.isEmpty() ? (basePrefix + "/") : (basePrefix + "/" + curRel + "/");
                Set<String> childDirs = new TreeSet<>(String.CASE_INSENSITIVE_ORDER);
                String[] proj = {
                        MediaStore.Downloads._ID,
                        MediaStore.Downloads.DISPLAY_NAME,
                        MediaStore.Downloads.SIZE,
                        MediaStore.Downloads.DATE_MODIFIED,
                        MediaStore.Downloads.RELATIVE_PATH
                };
                try (Cursor c = getContentResolver().query(
                        MediaStore.Downloads.EXTERNAL_CONTENT_URI,
                        proj,
                        MediaStore.Downloads.RELATIVE_PATH + " LIKE ?",
                        new String[]{basePrefix + "%"},
                        MediaStore.Downloads.DATE_MODIFIED + " DESC")) {
                    if (c != null) {
                        while (c.moveToNext()) {
                            long id = c.getLong(0);
                            String name = c.getString(1);
                            long size = c.getLong(2);
                            long modMs = c.getLong(3) * 1000L;
                            String rp = c.getString(4);
                            if (name == null || rp == null) continue;
                            if (!rp.endsWith("/")) rp = rp + "/";
                            if (!rp.startsWith(curPrefix)) continue;

                            String rest = rp.substring(curPrefix.length());
                            if (rest.isEmpty()) {
                                if (!kw.isEmpty() && !name.toLowerCase(Locale.US).contains(kw)) continue;
                                if (!"all".equals(cat) && !classifyAndroidFile(name).equals(cat)) continue;
                                LocalFileEntry e = new LocalFileEntry();
                                e.name = name;
                                e.size = size;
                                e.modifiedMs = modMs;
                                e.isDir = false;
                                e.contentUri = ContentUris.withAppendedId(MediaStore.Downloads.EXTERNAL_CONTENT_URI, id);
                                e.fullDisplayPath = rp + name;
                                files.add(e);
                            } else if ("all".equals(cat)) {
                                int slash = rest.indexOf('/');
                                String sub = slash >= 0 ? rest.substring(0, slash) : rest;
                                if (!sub.isEmpty() && (kw.isEmpty() || sub.toLowerCase(Locale.US).contains(kw))) {
                                    childDirs.add(sub);
                                }
                            }
                        }
                    }
                } catch (Exception ex) {
                    log("读取本地下载目录失败：" + ex.getMessage());
                }
                for (String sub : childDirs) {
                    LocalFileEntry d = new LocalFileEntry();
                    d.name = sub;
                    d.isDir = true;
                    d.relSubDir = curRel.isEmpty() ? sub : (curRel + "/" + sub);
                    d.fullDisplayPath = curPrefix + sub;
                    dirs.add(d);
                }
            } else {
                File base = new File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), "QuarkDownloader");
                File curDir = curRel.isEmpty() ? base : new File(base, curRel);
                File[] arr = curDir.exists() ? curDir.listFiles() : null;
                if (arr != null) {
                    for (File f : arr) {
                        if (f.getName().endsWith(".merging") || f.getName().startsWith(".")) continue;
                        if (!kw.isEmpty() && !f.getName().toLowerCase(Locale.US).contains(kw)) continue;
                        if (f.isDirectory()) {
                            if (!"all".equals(cat)) continue;
                            LocalFileEntry d = new LocalFileEntry();
                            d.name = f.getName();
                            d.isDir = true;
                            d.modifiedMs = f.lastModified();
                            d.relSubDir = curRel.isEmpty() ? f.getName() : (curRel + "/" + f.getName());
                            d.diskFile = f;
                            d.fullDisplayPath = f.getAbsolutePath();
                            dirs.add(d);
                        } else {
                            if (!"all".equals(cat) && !classifyAndroidFile(f.getName()).equals(cat)) continue;
                            LocalFileEntry e = new LocalFileEntry();
                            e.name = f.getName();
                            e.size = f.length();
                            e.modifiedMs = f.lastModified();
                            e.isDir = false;
                            e.diskFile = f;
                            e.fullDisplayPath = f.getAbsolutePath();
                            files.add(e);
                        }
                    }
                }
                Collections.sort(files, (a, b) -> Long.compare(b.modifiedMs, a.modifiedMs));
            }

            long totalBytes = 0;
            for (LocalFileEntry f : files) totalBytes += f.size;
            final long fTotalBytes = totalBytes;
            final int totalItems = dirs.size() + files.size();

            ui.post(() -> {
                String title = curRel.isEmpty() ? "已下载文件" : (curRel.contains("/") ? curRel.substring(curRel.lastIndexOf('/') + 1) : curRel);
                localDirTitle.setText(title);
                localDirStats.setText("共 " + totalItems + " 项（" + dirs.size() + " 文件夹 · " + files.size() + " 文件 · " + DownloadEngine.human(fTotalBytes) + "）");
                localPathLabel.setText("📁 Download / QuarkDownloader" + (curRel.isEmpty() ? "" : (" / " + curRel.replace("/", " / "))));

                localFilesContainer.removeAllViews();
                if (totalItems == 0) {
                    LinearLayout empty = new LinearLayout(this);
                    empty.setBackground(roundBg(COL_CARD, 14, 0));
                    empty.setPadding(dp(14), dp(16), dp(14), dp(16));
                    TextView tv = new TextView(this);
                    tv.setText(kw.isEmpty() && "all".equals(cat)
                            ? "暂无已下载文件，下载完成的文件会自动显示在这里（支持打开、重命名、删除）"
                            : "当前筛选条件下没有匹配的文件");
                    tv.setTextSize(13);
                    tv.setTextColor(COL_MUTED);
                    empty.addView(tv);
                    localFilesContainer.addView(empty);
                    return;
                }

                SimpleDateFormat sdf = new SimpleDateFormat("yyyy-MM-dd HH:mm", Locale.US);
                for (LocalFileEntry d : dirs) {
                    LinearLayout row = makeLocalRow(d.name, "文件夹", "📁", COL_CIRCLE_BLUE, COL_TEXT, "›");
                    row.setOnClickListener(v -> {
                        localRelPath = d.relSubDir;
                        refreshLocalFiles();
                    });
                    localFilesContainer.addView(row);
                }

                for (LocalFileEntry f : files) {
                    String c = classifyAndroidFile(f.name);
                    String glyph = "📄";
                    int cbg = COL_CIRCLE_GRAY;
                    if ("video".equals(c)) { glyph = "🎬"; cbg = Color.parseColor("#FCE7F3"); }
                    else if ("image".equals(c)) { glyph = "🖼"; cbg = Color.parseColor("#DCFCE7"); }
                    else if ("archive".equals(c)) { glyph = "📦"; cbg = Color.parseColor("#FEF3C7"); }
                    String dateStr = f.modifiedMs > 0 ? (" · " + sdf.format(new Date(f.modifiedMs))) : "";
                    LinearLayout row = makeLocalRow(f.name, DownloadEngine.human(f.size) + dateStr, glyph, cbg, COL_TEXT, "⋮");
                    row.setOnClickListener(v -> showLocalFileActions(f));
                    localFilesContainer.addView(row);
                }
            });
        });
    }

    private LinearLayout makeLocalRow(String title, String sub, String glyph, int circleColor, int fgColor, String trailing) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setBackground(roundBg(COL_CARD, 14, 0));
        row.setPadding(dp(12), dp(11), dp(14), dp(11));
        LinearLayout.LayoutParams rp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        rp.bottomMargin = dp(8);
        row.setLayoutParams(rp);

        TextView circle = makeCircleIcon(glyph, circleColor, fgColor);
        LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(dp(40), dp(40));
        clp.rightMargin = dp(12);
        row.addView(circle, clp);

        LinearLayout mid = new LinearLayout(this);
        mid.setOrientation(LinearLayout.VERTICAL);
        TextView t = new TextView(this);
        t.setText(title);
        t.setTextSize(14);
        t.setTextColor(COL_TEXT);
        t.setSingleLine(true);
        t.setEllipsize(TextUtils.TruncateAt.MIDDLE);
        TextView s = new TextView(this);
        s.setText(sub);
        s.setTextSize(12);
        s.setTextColor(COL_MUTED);
        mid.addView(t);
        mid.addView(s);
        row.addView(mid, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        TextView r = new TextView(this);
        r.setText(trailing);
        r.setTextSize(20);
        r.setTextColor(COL_MUTED);
        r.setPadding(dp(8), 0, 0, 0);
        row.addView(r);
        return row;
    }

    private void showLocalFileActions(LocalFileEntry entry) {
        String[] actions = {"用系统应用打开", "重命名", "删除文件", "查看路径与大小"};
        new AlertDialog.Builder(this)
                .setTitle(entry.name)
                .setItems(actions, (d, which) -> {
                    if (which == 0) openLocalEntry(entry);
                    else if (which == 1) renameLocalEntry(entry);
                    else if (which == 2) deleteLocalEntry(entry);
                    else new AlertDialog.Builder(this)
                            .setTitle("文件详情")
                            .setMessage("名称：" + entry.name + "\n大小：" + DownloadEngine.human(entry.size) + "\n路径：" + entry.fullDisplayPath)
                            .setPositiveButton("知道了", null).show();
                }).show();
    }

    private void openLocalEntry(LocalFileEntry entry) {
        try {
            String ext = "";
            int dot = entry.name.lastIndexOf('.');
            if (dot >= 0 && dot < entry.name.length() - 1) ext = entry.name.substring(dot + 1).toLowerCase(Locale.US);
            String mime = MimeTypeMap.getSingleton().getMimeTypeFromExtension(ext);
            if (mime == null || mime.isEmpty()) mime = "*/*";
            Intent intent = new Intent(Intent.ACTION_VIEW);
            Uri uri = entry.contentUri != null ? entry.contentUri : Uri.fromFile(entry.diskFile);
            intent.setDataAndType(uri, mime);
            intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION | Intent.FLAG_ACTIVITY_NEW_TASK);
            startActivity(Intent.createChooser(intent, "选择打开方式"));
        } catch (Exception e) {
            Toast.makeText(this, "无法打开：" + e.getMessage(), Toast.LENGTH_LONG).show();
        }
    }

    private void renameLocalEntry(LocalFileEntry entry) {
        EditText et = new EditText(this);
        et.setText(entry.name);
        new AlertDialog.Builder(this).setTitle("重命名文件").setView(et)
                .setPositiveButton("确定", (d, w) -> {
                    String newName = DownloadEngine.sanitizeName(et.getText().toString().trim());
                    if (newName.isEmpty() || newName.equals(entry.name)) return;
                    try {
                        if (entry.contentUri != null) {
                            ContentValues cv = new ContentValues();
                            cv.put(MediaStore.Downloads.DISPLAY_NAME, newName);
                            getContentResolver().update(entry.contentUri, cv, null, null);
                        } else if (entry.diskFile != null) {
                            File dst = new File(entry.diskFile.getParentFile(), newName);
                            entry.diskFile.renameTo(dst);
                        }
                        Toast.makeText(this, "已重命名为 " + newName, Toast.LENGTH_SHORT).show();
                        refreshLocalFiles();
                    } catch (Exception e) {
                        Toast.makeText(this, "重命名失败：" + e.getMessage(), Toast.LENGTH_LONG).show();
                    }
                }).setNegativeButton("取消", null).show();
    }

    private void deleteLocalEntry(LocalFileEntry entry) {
        new AlertDialog.Builder(this).setTitle("确认删除").setMessage("确定删除 " + entry.name + "？")
                .setPositiveButton("删除", (d, w) -> {
                    try {
                        if (entry.contentUri != null) {
                            getContentResolver().delete(entry.contentUri, null, null);
                        } else if (entry.diskFile != null) {
                            entry.diskFile.delete();
                        }
                        Toast.makeText(this, "已删除", Toast.LENGTH_SHORT).show();
                        refreshLocalFiles();
                    } catch (Exception e) {
                        Toast.makeText(this, "删除失败：" + e.getMessage(), Toast.LENGTH_LONG).show();
                    }
                }).setNegativeButton("取消", null).show();
    }

    // ==================== Page 4: 设置与日志 ====================
    private View buildSettingsPage() {
        LinearLayout body = new LinearLayout(this);
        body.setOrientation(LinearLayout.VERTICAL);
        body.addView(makePageTitle("设置"));

        LinearLayout paramCard = new LinearLayout(this);
        paramCard.setOrientation(LinearLayout.VERTICAL);
        paramCard.setBackground(roundBg(COL_CARD, 16, 0));
        paramCard.setPadding(dp(14), dp(14), dp(14), dp(14));
        LinearLayout.LayoutParams pcLp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        pcLp.bottomMargin = dp(12);
        paramCard.setLayoutParams(pcLp);

        TextView pTitle = new TextView(this);
        pTitle.setText("多任务并发引擎参数");
        pTitle.setTextSize(14);
        pTitle.setTypeface(null, Typeface.BOLD);
        pTitle.setTextColor(COL_TEXT);
        pTitle.setPadding(0, 0, 0, dp(10));
        paramCard.addView(pTitle);

        LinearLayout paramRow = new LinearLayout(this);
        paramRow.setOrientation(LinearLayout.HORIZONTAL);
        paramRow.setGravity(Gravity.CENTER_VERTICAL);
        TextView l0 = new TextView(this); l0.setText("并行任务:"); l0.setTextSize(12.5f); l0.setTextColor(COL_MUTED);
        parallelInput = makeNumInput("2");
        TextView l1 = new TextView(this); l1.setText("  每号线程:"); l1.setTextSize(12.5f); l1.setTextColor(COL_MUTED);
        connInput = makeNumInput("4");
        TextView l2 = new TextView(this); l2.setText("  每段MiB:"); l2.setTextSize(12.5f); l2.setTextColor(COL_MUTED);
        chunkInput = makeNumInput("4");

        paramRow.addView(l0);
        paramRow.addView(parallelInput, new LinearLayout.LayoutParams(dp(46), ViewGroup.LayoutParams.WRAP_CONTENT));
        paramRow.addView(l1);
        paramRow.addView(connInput, new LinearLayout.LayoutParams(dp(46), ViewGroup.LayoutParams.WRAP_CONTENT));
        paramRow.addView(l2);
        paramRow.addView(chunkInput, new LinearLayout.LayoutParams(dp(46), ViewGroup.LayoutParams.WRAP_CONTENT));
        paramCard.addView(paramRow);

        TextView saveHint = new TextView(this);
        saveHint.setText("保存路径：手机内部存储 / Download / QuarkDownloader /");
        saveHint.setTextSize(12);
        saveHint.setTextColor(COL_MUTED);
        saveHint.setPadding(0, dp(10), 0, 0);
        paramCard.addView(saveHint);
        body.addView(paramCard);

        LinearLayout logCard = new LinearLayout(this);
        logCard.setOrientation(LinearLayout.VERTICAL);
        logCard.setBackground(roundBg(COL_CARD, 16, 0));
        logCard.setPadding(dp(14), dp(12), dp(14), dp(14));

        TextView lTitle = new TextView(this);
        lTitle.setText("实时运行日志");
        lTitle.setTextSize(14);
        lTitle.setTypeface(null, Typeface.BOLD);
        lTitle.setTextColor(COL_TEXT);
        lTitle.setPadding(0, 0, 0, dp(8));
        logCard.addView(lTitle);

        logScroll = new ScrollView(this);
        logScroll.setBackground(roundBg(Color.WHITE, 12, Color.parseColor("#E6EAF2")));
        logScroll.setPadding(dp(10), dp(8), dp(10), dp(8));
        logView = new TextView(this);
        logView.setTextColor(Color.parseColor("#334155"));
        logView.setTextSize(11);
        logView.setTypeface(Typeface.MONOSPACE);
        logScroll.addView(logView);
        logCard.addView(logScroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(260)));
        body.addView(logCard);

        return wrapScroll(body);
    }

    private void log(String msg) {
        String ts = new SimpleDateFormat("HH:mm:ss", Locale.US).format(new Date());
        ui.post(() -> {
            logView.append("[" + ts + "] " + msg + "\n");
            logScroll.post(() -> logScroll.fullScroll(View.FOCUS_DOWN));
        });
    }

    private void updateDashboard() {
        int total, done;
        long totalBytes = 0, doneBytes = 0;
        synchronized (queue) {
            total = queue.size();
            done = 0;
            for (DownloadEngine.TaskItem t : queue) {
                if (t.isCompleted()) done++;
                totalBytes += t.totalBytes;
                doneBytes += Math.min(t.totalBytes, t.downloadedBytes);
            }
        }
        String spdStr = DownloadEngine.human(globalSpeedBps) + "/s";
        topSpeedPill.setText(spdStr);
        queueSummaryLabel.setText("实时总速度 " + spdStr + "  ·  " + done + "/" + total + " 任务");
        if (totalBytes > 0) {
            double pct = Math.min(100.0, doneBytes * 100.0 / totalBytes);
            progressBar.setProgress((int) (pct * 10));
            if (queueRunning) {
                statusLabel.setText(String.format(Locale.US, "总进度 %.1f%% · %s / %s · %s",
                        pct, DownloadEngine.human(doneBytes), DownloadEngine.human(totalBytes), spdStr));
                sendService(DownloadService.ACTION_UPDATE, "ZZA夸克下载器 (" + done + "/" + total + ")",
                        String.format(Locale.US, "%.1f%% · %s", pct, spdStr), (int) pct);
            }
        }
    }

    private TextView makeCircleIcon(String glyph, int bgColor, int fgColor) {
        TextView ic = new TextView(this);
        ic.setText(glyph);
        ic.setTextSize(16);
        ic.setTextColor(fgColor);
        ic.setGravity(Gravity.CENTER);
        ic.setBackground(circleBg(bgColor));
        return ic;
    }

    private void renderAccounts() {
        ui.post(() -> {
            accContainer.removeAllViews();
            int okCnt = 0;
            for (AccountStore.Account a : accounts) if ("ok".equals(a.status)) okCnt++;
            accSubLabel.setText("共 " + accounts.size() + " 个账号（" + okCnt + " 个可用）· 长按或点右侧可移除");

            if (accounts.isEmpty()) {
                LinearLayout empty = new LinearLayout(this);
                empty.setOrientation(LinearLayout.HORIZONTAL);
                empty.setGravity(Gravity.CENTER_VERTICAL);
                empty.setBackground(roundBg(COL_CARD, 14, 0));
                empty.setPadding(dp(14), dp(14), dp(14), dp(14));
                TextView tv = new TextView(this);
                tv.setText("暂无账号，点上方「＋ 登录添加」或「粘贴 Cookie」添加夸克账号");
                tv.setTextSize(13);
                tv.setTextColor(COL_MUTED);
                empty.addView(tv);
                accContainer.addView(empty);
                return;
            }
            for (AccountStore.Account a : accounts) {
                LinearLayout row = new LinearLayout(this);
                row.setOrientation(LinearLayout.HORIZONTAL);
                row.setGravity(Gravity.CENTER_VERTICAL);
                row.setBackground(roundBg(COL_CARD, 14, 0));
                row.setPadding(dp(12), dp(12), dp(12), dp(12));
                LinearLayout.LayoutParams rp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                rp.bottomMargin = dp(8);
                row.setLayoutParams(rp);

                boolean ok = "ok".equals(a.status);
                TextView circle = makeCircleIcon("👤", ok ? COL_CIRCLE_BLUE : Color.parseColor("#FEE2E2"), ok ? COL_BLUE_TEXT : Color.parseColor("#B91C1C"));
                LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(dp(40), dp(40));
                clp.rightMargin = dp(12);
                row.addView(circle, clp);

                LinearLayout info = new LinearLayout(this);
                info.setOrientation(LinearLayout.VERTICAL);
                TextView nick = new TextView(this);
                nick.setText(a.nickname);
                nick.setTextSize(14.5f);
                nick.setTextColor(COL_TEXT);
                TextView st = new TextView(this);
                st.setText(ok ? "● 可用" : "● 已失效");
                st.setTextSize(12);
                st.setTextColor(ok ? Color.parseColor("#16A34A") : Color.parseColor("#DC2626"));
                info.addView(nick);
                info.addView(st);
                row.addView(info, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

                Button del = makePill("移除", "ghost", v -> confirmRemoveAccount(a));
                row.addView(del);
                row.setOnLongClickListener(v -> { confirmRemoveAccount(a); return true; });
                accContainer.addView(row);
            }
        });
    }

    private void confirmRemoveAccount(AccountStore.Account a) {
        new AlertDialog.Builder(this).setTitle("移除账号").setMessage("确定移除 " + a.nickname + "？")
                .setPositiveButton("移除", (d, w) -> { accounts.remove(a); store.save(accounts); renderAccounts(); })
                .setNegativeButton("取消", null).show();
    }

    @Override
    protected void onActivityResult(int req, int res, Intent data) {
        super.onActivityResult(req, res, data);
        if (req == REQ_LOGIN && res == RESULT_OK && data != null) {
            String ck = data.getStringExtra("cookie");
            if (ck != null && !ck.isEmpty()) verifyAndSaveCookie(ck, "");
        }
    }

    private void showManualCookieDialog() {
        EditText et = new EditText(this);
        et.setHint("粘贴包含 __pus 和 __puus 的完整 Cookie");
        et.setMinLines(4);
        et.setTextSize(12);
        new AlertDialog.Builder(this).setTitle("粘贴 Cookie").setView(et)
                .setPositiveButton("验证并添加", (d, w) -> {
                    String val = et.getText().toString().trim();
                    if (!val.isEmpty()) verifyAndSaveCookie(val, "（手动）");
                }).setNegativeButton("取消", null).show();
    }

    private void verifyAndSaveCookie(String cookie, String tag) {
        bg.submit(() -> {
            try {
                QuarkApi.AccountResult ar = QuarkApi.accountInfo(cookie);
                String action = store.upsert(accounts, ar.nickname, ar.cookie);
                renderAccounts();
                log("账号" + action + tag + "：" + ar.nickname);
                ui.post(() -> Toast.makeText(this, "账号" + action + "：" + ar.nickname, Toast.LENGTH_SHORT).show());
            } catch (Exception e) {
                log("验证失败：" + e.getMessage());
                ui.post(() -> Toast.makeText(this, "Cookie 无效：" + e.getMessage(), Toast.LENGTH_LONG).show());
            }
        });
    }

    private void refreshAccounts() {
        if (accounts.isEmpty()) return;
        List<AccountStore.Account> snap = new ArrayList<>(accounts);
        bg.submit(() -> {
            for (AccountStore.Account a : snap) {
                try {
                    String ck = QuarkApi.refreshSession(a.cookie);
                    QuarkApi.AccountResult ar = QuarkApi.accountInfo(ck);
                    a.cookie = ar.cookie;
                    if (!ar.nickname.isEmpty()) a.nickname = ar.nickname;
                    a.status = "ok";
                    a.lastCheck = System.currentTimeMillis() / 1000L;
                    log("账号可用：" + a.nickname);
                } catch (Exception e) {
                    a.status = "expired";
                    log("账号失效：" + a.nickname + " — " + e.getMessage());
                }
            }
            store.save(accounts);
            renderAccounts();
        });
    }

    private AccountStore.Account pickAccount() {
        for (AccountStore.Account a : accounts) if ("ok".equals(a.status)) return a;
        return accounts.isEmpty() ? null : accounts.get(0);
    }

    private void parseShare() {
        String raw = urlInput.getText().toString().trim();
        if (raw.isEmpty()) { Toast.makeText(this, "请先粘贴夸克分享链接", Toast.LENGTH_SHORT).show(); return; }
        AccountStore.Account acc = pickAccount();
        if (acc == null) { Toast.makeText(this, "请先到「账号」页添加夸克账号", Toast.LENGTH_SHORT).show(); selectTab(1); return; }
        QuarkApi.ShareParsed parsed;
        try { parsed = QuarkApi.parseShareUrl(raw, pwdInput.getText().toString()); }
        catch (Exception e) { Toast.makeText(this, e.getMessage(), Toast.LENGTH_LONG).show(); return; }

        dirCountLabel.setText("正在解析分享…");
        bg.submit(() -> {
            try {
                String ck = QuarkApi.refreshSession(acc.cookie);
                QuarkApi.TokenResult tr = QuarkApi.shareToken(ck, parsed.pwdId, parsed.passcode);
                QuarkApi.DetailResult dr = QuarkApi.shareDetail(tr.cookie, parsed.pwdId, tr.token, "0");
                acc.cookie = dr.cookie; acc.status = "ok"; store.save(accounts);
                sharePwdId = parsed.pwdId; sharePasscode = parsed.passcode; shareStoken = tr.token; sharePdirFid = "0";
                dirStack.clear(); dirStack.add(new String[]{"0", "夸克网盘"});
                showFiles(dr.files, "夸克网盘", "夸克网盘");
                log("分享解析成功，根目录 " + dr.files.size() + " 项");
            } catch (Exception e) {
                log("解析失败：" + e.getMessage());
                ui.post(() -> {
                    dirCountLabel.setText("解析失败");
                    Toast.makeText(this, "解析失败：" + e.getMessage(), Toast.LENGTH_LONG).show();
                });
            }
        });
    }

    private void toggleAllChecks(boolean check) {
        checkedFids.clear();
        if (check) {
            for (QuarkApi.ShareFile f : currentFiles) checkedFids.add(f.fid);
        }
        renderFileRows();
        updateSelHint();
    }

    private void updateSelHint() {
        int dirs = 0, files = 0;
        long bytes = 0;
        for (QuarkApi.ShareFile f : currentFiles) {
            if (!checkedFids.contains(f.fid)) continue;
            if (f.isDir) dirs++;
            else { files++; bytes += f.size; }
        }
        if (dirs == 0 && files == 0) {
            selFileLabel.setText("勾选文件或文件夹后点下载（点文件夹行可进入查看）");
        } else if (dirs > 0) {
            selFileLabel.setText("已选 " + dirs + " 个文件夹 + " + files + " 个文件（自动递归子目录）");
        } else {
            selFileLabel.setText("已选 " + files + " 个文件 · 共 " + DownloadEngine.human(bytes));
        }
    }

    private void showFiles(List<QuarkApi.ShareFile> files, String title, String path) {
        ui.post(() -> {
            currentFiles = files;
            checkedFids.clear();
            allCheckedFlag = false;
            dirTitleLabel.setText(title);
            dirCountLabel.setText("共 " + files.size() + " 项");
            pathLabel.setText("📁 " + path);
            renderFileRows();
            updateSelHint();
        });
    }

    private void renderFileRows() {
        fileContainer.removeAllViews();
        if (sharePwdId == null) {
            LinearLayout card = new LinearLayout(this);
            card.setOrientation(LinearLayout.HORIZONTAL);
            card.setGravity(Gravity.CENTER_VERTICAL);
            card.setBackground(roundBg(COL_CARD, 14, 0));
            card.setPadding(dp(14), dp(16), dp(14), dp(16));
            ImageView img = new ImageView(this);
            img.setImageResource(R.mipmap.ic_launcher);
            LinearLayout.LayoutParams ilp = new LinearLayout.LayoutParams(dp(44), dp(44));
            ilp.rightMargin = dp(12);
            card.addView(img, ilp);
            TextView tv = new TextView(this);
            tv.setText("在上方粘贴夸克分享链接点「解析分享」，即可浏览文件并勾选多任务并行下载");
            tv.setTextSize(13);
            tv.setTextColor(COL_MUTED);
            card.addView(tv, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
            fileContainer.addView(card);
            return;
        }
        if (currentFiles.isEmpty()) {
            TextView tv = new TextView(this);
            tv.setText("（当前目录为空）");
            tv.setTextColor(COL_MUTED);
            tv.setPadding(dp(4), dp(12), dp(4), dp(12));
            fileContainer.addView(tv);
            return;
        }
        for (QuarkApi.ShareFile f : currentFiles) {
            LinearLayout row = new LinearLayout(this);
            row.setOrientation(LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setPadding(dp(8), dp(10), dp(12), dp(10));
            boolean checked = checkedFids.contains(f.fid);
            row.setBackground(roundBg(checked ? COL_CARD_CHECKED : COL_CARD, 14, checked ? Color.parseColor("#93B4F8") : 0));
            LinearLayout.LayoutParams rp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            rp.bottomMargin = dp(8);
            row.setLayoutParams(rp);

            CheckBox cb = new CheckBox(this);
            cb.setChecked(checked);
            cb.setOnCheckedChangeListener((btn, isChecked) -> {
                if (isChecked) checkedFids.add(f.fid);
                else checkedFids.remove(f.fid);
                row.setBackground(roundBg(isChecked ? COL_CARD_CHECKED : COL_CARD, 14, isChecked ? Color.parseColor("#93B4F8") : 0));
                updateSelHint();
            });
            row.addView(cb);

            TextView circle = makeCircleIcon(f.isDir ? "📁" : "📄", f.isDir ? COL_CIRCLE_BLUE : COL_CIRCLE_GRAY, COL_TEXT);
            LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(dp(38), dp(38));
            clp.leftMargin = dp(2);
            clp.rightMargin = dp(12);
            row.addView(circle, clp);

            LinearLayout info = new LinearLayout(this);
            info.setOrientation(LinearLayout.VERTICAL);
            TextView name = new TextView(this);
            name.setText(f.fileName);
            name.setTextSize(14);
            name.setTextColor(COL_TEXT);
            name.setSingleLine(true);
            name.setEllipsize(TextUtils.TruncateAt.END);
            TextView sub = new TextView(this);
            sub.setText(f.isDir ? "文件夹" : DownloadEngine.human(f.size));
            sub.setTextSize(12);
            sub.setTextColor(COL_MUTED);
            info.addView(name);
            info.addView(sub);
            info.setOnClickListener(v -> {
                if (f.isDir) enterDir(f);
                else cb.setChecked(!cb.isChecked());
            });
            row.addView(info, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

            TextView right = new TextView(this);
            right.setText(f.isDir ? "›" : "⋮");
            right.setTextSize(20);
            right.setTextColor(COL_MUTED);
            right.setPadding(dp(8), 0, dp(2), 0);
            right.setOnClickListener(v -> { if (f.isDir) enterDir(f); else cb.setChecked(!cb.isChecked()); });
            row.addView(right);

            fileContainer.addView(row);
        }
    }

    private void enterDir(QuarkApi.ShareFile dir) {
        if (sharePwdId == null || shareStoken == null) return;
        AccountStore.Account acc = pickAccount();
        if (acc == null) return;
        bg.submit(() -> {
            try {
                String ck = QuarkApi.refreshSession(acc.cookie);
                QuarkApi.DetailResult dr = QuarkApi.shareDetail(ck, sharePwdId, shareStoken, dir.fid);
                acc.cookie = dr.cookie; store.save(accounts);
                dirStack.add(new String[]{dir.fid, dir.fileName});
                sharePdirFid = dir.fid;
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < dirStack.size(); i++) { if (i > 0) sb.append(" / "); sb.append(dirStack.get(i)[1]); }
                showFiles(dr.files, dir.fileName, sb.toString());
            } catch (Exception e) { log("进入目录失败：" + e.getMessage()); }
        });
    }

    private void goUp() {
        if (dirStack.size() <= 1 || sharePwdId == null || shareStoken == null) return;
        AccountStore.Account acc = pickAccount();
        if (acc == null) return;
        dirStack.remove(dirStack.size() - 1);
        String[] top = dirStack.get(dirStack.size() - 1);
        bg.submit(() -> {
            try {
                String ck = QuarkApi.refreshSession(acc.cookie);
                QuarkApi.DetailResult dr = QuarkApi.shareDetail(ck, sharePwdId, shareStoken, top[0]);
                acc.cookie = dr.cookie; store.save(accounts);
                sharePdirFid = top[0];
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < dirStack.size(); i++) { if (i > 0) sb.append(" / "); sb.append(dirStack.get(i)[1]); }
                showFiles(dr.files, top[1], sb.toString());
            } catch (Exception e) { log("返回上级失败：" + e.getMessage()); }
        });
    }

    private void enqueueSelected(boolean allInDir) {
        if (sharePwdId == null || shareStoken == null) { Toast.makeText(this, "请先解析分享链接", Toast.LENGTH_SHORT).show(); return; }
        AccountStore.Account acc = pickAccount();
        if (acc == null) { Toast.makeText(this, "请先添加账号", Toast.LENGTH_SHORT).show(); selectTab(1); return; }
        List<QuarkApi.ShareFile> targets = new ArrayList<>();
        for (QuarkApi.ShareFile f : currentFiles) {
            if (allInDir || checkedFids.contains(f.fid)) targets.add(f);
        }
        if (targets.isEmpty()) { Toast.makeText(this, "请先勾选至少一个文件或文件夹", Toast.LENGTH_SHORT).show(); return; }

        dlSelBtn.setEnabled(false); dlAllBtn.setEnabled(false);
        selFileLabel.setText("正在递归扫描文件夹结构…");

        bg.submit(() -> {
            try {
                String ck = QuarkApi.refreshSession(acc.cookie);
                DownloadEngine.ExpandResult er = DownloadEngine.expandSelection(
                        ck, sharePwdId, sharePasscode, shareStoken, sharePdirFid, targets,
                        new DownloadEngine.TaskCallback() {
                            @Override public void onLog(String msg) { log(msg); }
                            @Override public void onTaskUpdate(DownloadEngine.TaskItem item) {}
                            @Override public void onLiveBytes(long deltaBytes) {}
                        });
                acc.cookie = er.cookie; store.save(accounts);
                if (er.items.isEmpty()) {
                    ui.post(() -> Toast.makeText(this, "所选文件夹下没有文件", Toast.LENGTH_SHORT).show());
                    return;
                }
                int added = 0;
                synchronized (queue) {
                    for (DownloadEngine.TaskItem item : er.items) {
                        boolean dup = false;
                        for (DownloadEngine.TaskItem q : queue) {
                            if (q.fid.equals(item.fid) && !q.isCompleted()) { dup = true; break; }
                        }
                        if (!dup) { queue.add(item); added++; }
                    }
                }
                log("已加入下载队列：" + added + " 个文件");
                renderQueueList();
                ui.post(() -> {
                    selectTab(2);
                    startQueueIfNeeded();
                });
            } catch (Exception e) {
                log("扫描入队失败：" + e.getMessage());
                ui.post(() -> Toast.makeText(this, "扫描失败：" + e.getMessage(), Toast.LENGTH_LONG).show());
            } finally {
                ui.post(() -> { dlSelBtn.setEnabled(true); dlAllBtn.setEnabled(true); updateSelHint(); });
            }
        });
    }

    private void renderQueueList() {
        ui.post(() -> {
            queueContainer.removeAllViews();
            queueRowViews.clear();
            List<DownloadEngine.TaskItem> snap;
            synchronized (queue) { snap = new ArrayList<>(queue); }
            if (snap.isEmpty()) {
                LinearLayout empty = new LinearLayout(this);
                empty.setOrientation(LinearLayout.HORIZONTAL);
                empty.setGravity(Gravity.CENTER_VERTICAL);
                empty.setBackground(roundBg(COL_CARD, 14, 0));
                empty.setPadding(dp(14), dp(16), dp(14), dp(16));
                TextView tv = new TextView(this);
                tv.setText("暂无下载任务，前往底部「解析」页勾选文件或文件夹即可一键并行下载");
                tv.setTextSize(13);
                tv.setTextColor(COL_MUTED);
                empty.addView(tv);
                queueContainer.addView(empty);
                return;
            }
            for (DownloadEngine.TaskItem t : snap) {
                LinearLayout row = new LinearLayout(this);
                row.setOrientation(LinearLayout.HORIZONTAL);
                row.setGravity(Gravity.CENTER_VERTICAL);
                row.setBackground(roundBg(COL_CARD, 14, 0));
                row.setPadding(dp(12), dp(12), dp(14), dp(12));
                LinearLayout.LayoutParams rp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                rp.bottomMargin = dp(8);
                row.setLayoutParams(rp);

                TextView circle = makeCircleIcon("📄", COL_CIRCLE_BLUE, COL_BLUE_TEXT);
                LinearLayout.LayoutParams clp = new LinearLayout.LayoutParams(dp(38), dp(38));
                clp.rightMargin = dp(12);
                row.addView(circle, clp);

                LinearLayout mid = new LinearLayout(this);
                mid.setOrientation(LinearLayout.VERTICAL);
                TextView title = new TextView(this);
                title.setText(t.displayPath());
                title.setTextSize(13.5f);
                title.setTextColor(COL_TEXT);
                title.setSingleLine(true);
                title.setEllipsize(TextUtils.TruncateAt.MIDDLE);
                TextView info = new TextView(this);
                info.setTextSize(12);
                info.setTextColor(COL_MUTED);
                mid.addView(title);
                mid.addView(info);
                row.addView(mid, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

                TextView st = new TextView(this);
                st.setTextSize(12);
                st.setTypeface(null, Typeface.BOLD);
                st.setPadding(dp(8), 0, 0, 0);
                row.addView(st);

                queueRowViews.put(t.id, new TextView[]{info, st});
                updateQueueRow(t);
                row.setOnClickListener(v -> {
                    boolean running = "下载中".equals(t.status) || "取直链".equals(t.status) || "合并中".equals(t.status);
                    if (running) {
                        new AlertDialog.Builder(this).setTitle(t.fileName).setMessage("停止此单个任务？（已下分片保留可续传）")
                                .setPositiveButton("停止该任务", (d, w) -> { t.taskCancelled.set(true); log("[单任务停止] " + t.displayPath()); })
                                .setNegativeButton("取消", null).show();
                    } else if ("❌ 失败".equals(t.status) || "⏸ 已停止".equals(t.status)) {
                        new AlertDialog.Builder(this).setTitle(t.fileName).setMessage("重新将此任务加入并行下载？")
                                .setPositiveButton("立即重试", (d, w) -> {
                                    t.taskCancelled.set(false);
                                    t.status = "排队中";
                                    updateQueueRow(t);
                                    startQueueIfNeeded();
                                }).setNegativeButton("取消", null).show();
                    }
                });
                queueContainer.addView(row);
            }
        });
    }

    private void updateQueueRow(DownloadEngine.TaskItem t) {
        ui.post(() -> {
            TextView[] pair = queueRowViews.get(t.id);
            if (pair == null) return;
            double pct = t.totalBytes > 0 ? Math.min(100.0, t.downloadedBytes * 100.0 / t.totalBytes) : (t.isCompleted() ? 100.0 : 0.0);
            String spd = t.speedBps > 100 ? (" · " + DownloadEngine.human(t.speedBps) + "/s") : "";
            pair[0].setText(String.format(Locale.US, "%s · %.1f%%%s", DownloadEngine.human(t.totalBytes), pct, spd));
            pair[1].setText(t.status);
            if ("✅ 完成".equals(t.status)) pair[1].setTextColor(Color.parseColor("#16A34A"));
            else if ("❌ 失败".equals(t.status)) pair[1].setTextColor(Color.parseColor("#DC2626"));
            else if ("下载中".equals(t.status)) pair[1].setTextColor(COL_PRIMARY);
            else pair[1].setTextColor(COL_MUTED);
        });
    }

    private void sendService(String action, String title, String text, int progress) {
        try {
            Intent i = new Intent(this, DownloadService.class);
            i.setAction(action);
            i.putExtra("title", title);
            i.putExtra("text", text);
            i.putExtra("progress", progress);
            if (DownloadService.ACTION_START.equals(action) && Build.VERSION.SDK_INT >= 26) startForegroundService(i);
            else startService(i);
        } catch (Exception ignored) {}
    }

    private void startQueueIfNeeded() {
        if (queueRunning) return;
        if (accounts.isEmpty()) { Toast.makeText(this, "请先到「账号」页添加账号", Toast.LENGTH_SHORT).show(); selectTab(1); return; }
        boolean hasTodo = false;
        synchronized (queue) {
            for (DownloadEngine.TaskItem t : queue) { if (!t.isCompleted()) { hasTodo = true; break; } }
        }
        if (!hasTodo) return;

        int maxPar = 2, perConn = 4; double chunkMb = 4.0;
        try { maxPar = Math.max(1, Math.min(4, Integer.parseInt(parallelInput.getText().toString().trim()))); } catch (Exception ignored) {}
        try { perConn = Math.max(1, Math.min(12, Integer.parseInt(connInput.getText().toString().trim()))); } catch (Exception ignored) {}
        try { chunkMb = Math.max(1.0, Math.min(32.0, Double.parseDouble(chunkInput.getText().toString().trim()))); } catch (Exception ignored) {}

        final int fPar = maxPar, fPer = perConn; final double fChunk = chunkMb;
        queueRunning = true;
        queueCancelled = new AtomicBoolean(false);
        startQueueBtn.setEnabled(false);
        stopQueueBtn.setEnabled(true);
        sendService(DownloadService.ACTION_START, "ZZA夸克下载器", "多任务并行下载中…", 0);

        bg.submit(() -> {
            try {
                Map<String, AccountStore.Account> uniq = new LinkedHashMap<>();
                for (AccountStore.Account a : accounts) {
                    if (a.cookie == null || a.cookie.isEmpty()) continue;
                    String key = QuarkApi.cookieUid(a.cookie);
                    if (key.isEmpty()) key = a.cookie;
                    AccountStore.Account prev = uniq.get(key);
                    if (prev == null || a.cookie.length() > prev.cookie.length()) uniq.put(key, a);
                }
                List<AccountStore.Account> uniqueAccs = new ArrayList<>(uniq.values());
                log("启动动态多任务并行池：" + uniqueAccs.size() + " 账号 · " + fPar + " 任务并行 · 每号 " + fPer + " 线程");

                ConcurrentHashMap<String, String> stokenCache = new ConcurrentHashMap<>();
                ConcurrentHashMap<String, Map<String, String>> dirCache = new ConcurrentHashMap<>();
                ConcurrentHashMap<String, String> accCookies = new ConcurrentHashMap<>();
                ConcurrentHashMap<String, Object> accLocks = new ConcurrentHashMap<>();
                for (AccountStore.Account a : uniqueAccs) {
                    accCookies.put(a.id, a.cookie);
                    accLocks.put(a.id, new Object());
                }
                Set<String> badAccs = ConcurrentHashMap.newKeySet();
                AtomicBoolean speedTested = new AtomicBoolean(false);

                final int[] activeWorkers = {0};
                ExecutorService workerPool = Executors.newFixedThreadPool(fPar);
                List<Future<?>> workerFuts = new ArrayList<>();
                for (int w = 0; w < fPar; w++) {
                    workerFuts.add(workerPool.submit(() -> {
                        while (!queueCancelled.get()) {
                            DownloadEngine.TaskItem task = null;
                            boolean doneAll = false;
                            synchronized (queue) {
                                for (DownloadEngine.TaskItem t : queue) {
                                    if ("排队中".equals(t.status) || "⏸ 已停止".equals(t.status)) {
                                        t.taskCancelled.set(false);
                                        t.status = "取直链";
                                        activeWorkers[0]++;
                                        task = t;
                                        break;
                                    }
                                }
                                if (task == null && activeWorkers[0] == 0) doneAll = true;
                            }
                            if (doneAll) break;
                            if (task == null) {
                                try { Thread.sleep(300); } catch (InterruptedException e) { break; }
                                continue;
                            }

                            final DownloadEngine.TaskItem curTask = task;
                            updateQueueRow(curTask);
                            AtomicBoolean combinedCancel = new AtomicBoolean(false);
                            Thread cancelBridge = new Thread(() -> {
                                while (!combinedCancel.get()) {
                                    if (queueCancelled.get() || curTask.taskCancelled.get()) {
                                        combinedCancel.set(true);
                                        break;
                                    }
                                    try { Thread.sleep(150); } catch (InterruptedException e) { break; }
                                }
                            });
                            cancelBridge.start();

                            try {
                                List<DownloadEngine.Lane> lanes = new ArrayList<>();
                                for (AccountStore.Account acc : uniqueAccs) {
                                    if (combinedCancel.get()) throw new DownloadEngine.CancelledException();
                                    if (badAccs.contains(acc.id)) continue;
                                    synchronized (accLocks.get(acc.id)) {
                                        try {
                                            String ck = accCookies.get(acc.id);
                                            String stKey = acc.id + ":" + curTask.pwdId;
                                            String stoken = stokenCache.get(stKey);
                                            if (stoken == null) {
                                                ck = QuarkApi.refreshSession(ck);
                                                QuarkApi.TokenResult tr = QuarkApi.shareToken(ck, curTask.pwdId, curTask.passcode);
                                                stoken = tr.token; ck = tr.cookie;
                                                stokenCache.put(stKey, stoken);
                                            }
                                            String dKey = acc.id + ":" + curTask.pwdId + ":" + curTask.pdirFid;
                                            Map<String, String> fidMap = dirCache.get(dKey);
                                            if (fidMap == null) {
                                                QuarkApi.DetailResult dr = QuarkApi.shareDetail(ck, curTask.pwdId, stoken, curTask.pdirFid);
                                                ck = dr.cookie;
                                                fidMap = new HashMap<>();
                                                for (QuarkApi.ShareFile sf : dr.files) fidMap.put(sf.fid, sf.shareFidToken);
                                                dirCache.put(dKey, fidMap);
                                            }
                                            String ftok = fidMap.get(curTask.fid);
                                            if (ftok == null) continue;
                                            QuarkApi.DownloadLink link = QuarkApi.shareDownloadLink(ck, curTask.pwdId, stoken, curTask.fid, ftok);
                                            accCookies.put(acc.id, link.cookie);
                                            acc.cookie = link.cookie; acc.status = "ok";
                                            DownloadEngine.Lane lane = new DownloadEngine.Lane();
                                            lane.name = acc.nickname; lane.url = link.url; lane.cookie = link.cookie;
                                            lanes.add(lane);
                                        } catch (Exception e) {
                                            log("[取链失败] " + acc.nickname + ": " + e.getMessage());
                                        }
                                    }
                                }
                                if (lanes.isEmpty()) throw new Exception("无可用账号直链");

                                if (lanes.size() > 1 && curTask.totalBytes >= 2 * 1024 * 1024 && speedTested.compareAndSet(false, true)) {
                                    log("执行批次 1 MiB 线路测速优选…");
                                    List<DownloadEngine.Lane> kept = new ArrayList<>();
                                    for (DownloadEngine.Lane l : lanes) {
                                        DownloadEngine.MeasureResult mr = DownloadEngine.measureLane(l, combinedCancel);
                                        log(String.format(Locale.US, "[测速] %s %.0f KiB/s (HTTP %d)", l.name, mr.speed / 1024.0, mr.code));
                                        if (mr.code == 206 && mr.size > 0 && mr.speed >= 50 * 1024) kept.add(l);
                                    }
                                    if (!kept.isEmpty() && kept.size() < lanes.size()) {
                                        Set<String> keepNames = new HashSet<>();
                                        for (DownloadEngine.Lane k : kept) keepNames.add(k.name);
                                        for (AccountStore.Account a : uniqueAccs) if (!keepNames.contains(a.nickname)) badAccs.add(a.id);
                                        lanes = kept;
                                    }
                                }

                                int perFileConn = Math.max(2, (fPer * lanes.size()) / Math.min(fPar, 2));
                                DownloadEngine.downloadFile(this, curTask, lanes, perFileConn, fChunk, combinedCancel, new DownloadEngine.TaskCallback() {
                                    @Override public void onLog(String msg) { log(msg); }
                                    @Override public void onTaskUpdate(DownloadEngine.TaskItem item) { updateQueueRow(item); }
                                    @Override public void onLiveBytes(long deltaBytes) { windowBytes.addAndGet(deltaBytes); }
                                });
                            } catch (DownloadEngine.CancelledException ce) {
                                curTask.status = "⏸ 已停止"; curTask.speedBps = 0; updateQueueRow(curTask);
                            } catch (Exception e) {
                                curTask.status = "❌ 失败"; curTask.errorMsg = e.getMessage(); curTask.speedBps = 0; updateQueueRow(curTask);
                                log("[失败] " + curTask.displayPath() + " — " + e.getMessage());
                            } finally {
                                combinedCancel.set(true);
                                cancelBridge.interrupt();
                                synchronized (queue) { activeWorkers[0]--; }
                            }
                        }
                    }));
                }

                for (Future<?> f : workerFuts) { try { f.get(); } catch (Exception ignored) {} }
                workerPool.shutdownNow();
                store.save(accounts);
                renderAccounts();
            } catch (Exception e) {
                log("队列异常：" + e.getMessage());
            } finally {
                sendService(DownloadService.ACTION_STOP, "", "", 0);
                ui.post(() -> {
                    queueRunning = false;
                    startQueueBtn.setEnabled(true);
                    stopQueueBtn.setEnabled(false);
                    statusLabel.setText("队列处理完成（已保存至 Download/QuarkDownloader/）");
                    Toast.makeText(this, "下载队列已完成！", Toast.LENGTH_SHORT).show();
                });
            }
        });
    }

    private void stopQueue() {
        if (queueCancelled != null) {
            log("正在暂停全部任务…");
            queueCancelled.set(true);
        }
    }

    private void retryFailed() {
        synchronized (queue) {
            for (DownloadEngine.TaskItem t : queue) {
                if ("❌ 失败".equals(t.status) || "⏸ 已停止".equals(t.status)) {
                    t.status = "排队中";
                    updateQueueRow(t);
                }
            }
        }
        startQueueIfNeeded();
    }

    private void clearCompleted() {
        synchronized (queue) {
            queue.removeIf(DownloadEngine.TaskItem::isCompleted);
        }
        renderQueueList();
    }
}
