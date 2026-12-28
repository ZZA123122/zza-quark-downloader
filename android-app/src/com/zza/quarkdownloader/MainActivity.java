package com.zza.quarkdownloader;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.text.InputType;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Date;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.Semaphore;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicLong;

public class MainActivity extends Activity {
    private static final int REQ_LOGIN = 1001;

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

    // 多任务并行队列
    private final List<DownloadEngine.TaskItem> queue = new ArrayList<>();
    private final Map<String, TextView[]> queueRowViews = new HashMap<>(); // [subInfo, status]
    private AtomicBoolean queueCancelled = null;
    private volatile boolean queueRunning = false;
    private final AtomicLong windowBytes = new AtomicLong(0);
    private double globalSpeedBps = 0;

    // UI
    private TextView headerStats;
    private LinearLayout accContainer;
    private EditText urlInput;
    private EditText pwdInput;
    private TextView pathLabel;
    private LinearLayout fileContainer;
    private EditText parallelInput;
    private EditText connInput;
    private EditText chunkInput;
    private TextView selFileLabel;
    private Button dlSelBtn;
    private Button dlAllBtn;
    private Button startQueueBtn;
    private Button stopQueueBtn;
    private ProgressBar progressBar;
    private TextView statusLabel;
    private LinearLayout queueContainer;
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
        renderQueueList();
        ui.postDelayed(speedTick, 500);
        log("v3.0 就绪 · 支持勾选文件夹递归下载 + 多任务多线程并发！");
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

    private LinearLayout makeCard(String title) {
        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setBackground(roundBg(Color.WHITE, 12, Color.parseColor("#E2E8F0")));
        card.setPadding(dp(14), dp(12), dp(14), dp(12));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.bottomMargin = dp(12);
        card.setLayoutParams(lp);

        TextView tv = new TextView(this);
        tv.setText(title);
        tv.setTextSize(15);
        tv.setTypeface(null, Typeface.BOLD);
        tv.setTextColor(Color.parseColor("#0F172A"));
        tv.setPadding(0, 0, 0, dp(8));
        card.addView(tv);
        return card;
    }

    private Button makeBtn(String text, String style, View.OnClickListener listener) {
        Button b = new Button(this);
        b.setText(text);
        b.setAllCaps(false);
        b.setSingleLine(true);
        b.setGravity(Gravity.CENTER);
        b.setTextSize(12.5f);
        b.setPadding(dp(10), dp(7), dp(10), dp(7));
        b.setMinHeight(dp(38));
        b.setMinimumHeight(dp(38));
        if ("primary".equals(style)) {
            b.setTextColor(Color.WHITE);
            b.setBackground(roundBg(Color.parseColor("#2563EB"), 8, 0));
        } else if ("success".equals(style)) {
            b.setTextColor(Color.WHITE);
            b.setBackground(roundBg(Color.parseColor("#16A34A"), 8, 0));
        } else if ("danger".equals(style)) {
            b.setTextColor(Color.parseColor("#B91C1C"));
            b.setBackground(roundBg(Color.parseColor("#FEF2F2"), 8, Color.parseColor("#FCA5A5")));
        } else {
            b.setTextColor(Color.parseColor("#1E293B"));
            b.setBackground(roundBg(Color.parseColor("#F1F5F9"), 8, Color.parseColor("#CBD5E1")));
        }
        b.setOnClickListener(listener);
        return b;
    }

    private EditText makeNumInput(String def) {
        EditText et = new EditText(this);
        et.setText(def);
        et.setInputType(InputType.TYPE_CLASS_NUMBER);
        et.setTextSize(13);
        et.setGravity(Gravity.CENTER);
        et.setBackground(roundBg(Color.parseColor("#F8FAFC"), 6, Color.parseColor("#CBD5E1")));
        et.setPadding(dp(6), dp(4), dp(6), dp(4));
        return et;
    }

    private void buildUi() {
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(Color.parseColor("#F1F5F9"));
        root.setFitsSystemWindows(true);
        getWindow().setStatusBarColor(Color.parseColor("#172554"));

        // 顶部 Header + 实时仪表盘
        LinearLayout header = new LinearLayout(this);
        header.setOrientation(LinearLayout.VERTICAL);
        header.setBackgroundColor(Color.parseColor("#172554"));
        header.setPadding(dp(16), dp(14), dp(16), dp(14));
        TextView title = new TextView(this);
        title.setText("ZZA夸克下载器 · 多任务并行版");
        title.setTextColor(Color.WHITE);
        title.setTextSize(18);
        title.setTypeface(null, Typeface.BOLD);
        headerStats = new TextView(this);
        headerStats.setText("总速度：0.0 B/s  ·  队列：0/0  ·  边下边加多任务并行");
        headerStats.setTextColor(Color.parseColor("#93C5FD"));
        headerStats.setTextSize(12);
        headerStats.setPadding(0, dp(3), 0, 0);
        header.addView(title);
        header.addView(headerStats);
        root.addView(header);

        ScrollView scroll = new ScrollView(this);
        LinearLayout body = new LinearLayout(this);
        body.setOrientation(LinearLayout.VERTICAL);
        body.setPadding(dp(12), dp(12), dp(12), dp(24));
        scroll.addView(body);
        root.addView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));

        // ① 账号池
        LinearLayout cardAcc = makeCard("① 账号池（长按可移除 · 多号叠加 11+ MiB/s）");
        accContainer = new LinearLayout(this);
        accContainer.setOrientation(LinearLayout.VERTICAL);
        cardAcc.addView(accContainer);

        LinearLayout accBtns = new LinearLayout(this);
        accBtns.setOrientation(LinearLayout.HORIZONTAL);
        accBtns.setPadding(0, dp(8), 0, 0);
        Button btnLogin = makeBtn("内置登录添加", "primary", v -> startActivityForResult(new Intent(this, LoginActivity.class), REQ_LOGIN));
        Button btnManual = makeBtn("粘贴 Cookie", "default", v -> showManualCookieDialog());
        Button btnRefresh = makeBtn("刷新状态", "default", v -> refreshAccounts());
        LinearLayout.LayoutParams bp1 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        bp1.rightMargin = dp(6);
        accBtns.addView(btnLogin, bp1);
        LinearLayout.LayoutParams bp2 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        bp2.rightMargin = dp(6);
        accBtns.addView(btnManual, bp2);
        accBtns.addView(btnRefresh, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        cardAcc.addView(accBtns);
        body.addView(cardAcc);

        // ② 分享浏览（支持勾选文件夹 & 批量多选）
        LinearLayout cardShare = makeCard("② 分享浏览（勾选框可多选文件或整文件夹递归下载）");
        urlInput = new EditText(this);
        urlInput.setHint("粘贴 https://pan.quark.cn/s/... 或整段分享口令");
        urlInput.setTextSize(13);
        urlInput.setBackground(roundBg(Color.parseColor("#F8FAFC"), 8, Color.parseColor("#CBD5E1")));
        urlInput.setPadding(dp(10), dp(8), dp(10), dp(8));
        cardShare.addView(urlInput);

        LinearLayout pwdRow = new LinearLayout(this);
        pwdRow.setOrientation(LinearLayout.HORIZONTAL);
        pwdRow.setPadding(0, dp(8), 0, 0);
        pwdRow.setGravity(Gravity.CENTER_VERTICAL);
        pwdInput = new EditText(this);
        pwdInput.setHint("提取码（可选）");
        pwdInput.setTextSize(13);
        pwdInput.setBackground(roundBg(Color.parseColor("#F8FAFC"), 8, Color.parseColor("#CBD5E1")));
        pwdInput.setPadding(dp(10), dp(8), dp(10), dp(8));
        LinearLayout.LayoutParams lpPwd = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        lpPwd.rightMargin = dp(8);
        pwdRow.addView(pwdInput, lpPwd);
        pwdRow.addView(makeBtn("解析分享", "primary", v -> parseShare()));
        cardShare.addView(pwdRow);

        LinearLayout navRow = new LinearLayout(this);
        navRow.setOrientation(LinearLayout.HORIZONTAL);
        navRow.setPadding(0, dp(10), 0, dp(6));
        navRow.setGravity(Gravity.CENTER_VERTICAL);
        pathLabel = new TextView(this);
        pathLabel.setText("根目录");
        pathLabel.setTextSize(12.5f);
        pathLabel.setTextColor(Color.parseColor("#475569"));
        navRow.addView(pathLabel, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        Button bAll = makeBtn("全选", "default", v -> toggleAllChecks(true));
        Button bNone = makeBtn("取消", "default", v -> toggleAllChecks(false));
        Button bUp = makeBtn("上一级", "default", v -> goUp());
        LinearLayout.LayoutParams np = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        np.rightMargin = dp(4);
        navRow.addView(bAll, np);
        LinearLayout.LayoutParams np2 = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        np2.rightMargin = dp(4);
        navRow.addView(bNone, np2);
        navRow.addView(bUp);
        cardShare.addView(navRow);

        fileContainer = new LinearLayout(this);
        fileContainer.setOrientation(LinearLayout.VERTICAL);
        cardShare.addView(fileContainer);

        selFileLabel = new TextView(this);
        selFileLabel.setText("勾选文件或文件夹后点击下方下载（点目录名可进入）");
        selFileLabel.setTextSize(12.5f);
        selFileLabel.setTextColor(Color.parseColor("#1E40AF"));
        selFileLabel.setPadding(0, dp(8), 0, dp(8));
        cardShare.addView(selFileLabel);

        LinearLayout enqBtns = new LinearLayout(this);
        enqBtns.setOrientation(LinearLayout.HORIZONTAL);
        dlSelBtn = makeBtn("下载所选（含文件夹）", "primary", v -> enqueueSelected(false));
        dlAllBtn = makeBtn("下载当前全部", "success", v -> enqueueSelected(true));
        LinearLayout.LayoutParams ep1 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1.35f);
        ep1.rightMargin = dp(8);
        enqBtns.addView(dlSelBtn, ep1);
        enqBtns.addView(dlAllBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        cardShare.addView(enqBtns);
        body.addView(cardShare);

        // ③ 多任务并行队列 & 并发参数
        LinearLayout cardQueue = makeCard("③ 多任务并发下载队列（点击单个任务可停止/重试）");
        LinearLayout paramRow = new LinearLayout(this);
        paramRow.setOrientation(LinearLayout.HORIZONTAL);
        paramRow.setGravity(Gravity.CENTER_VERTICAL);

        TextView l0 = new TextView(this); l0.setText("并行任务:"); l0.setTextSize(12);
        parallelInput = makeNumInput("2");
        TextView l1 = new TextView(this); l1.setText("  每号线程:"); l1.setTextSize(12);
        connInput = makeNumInput("4");
        TextView l2 = new TextView(this); l2.setText("  每段MiB:"); l2.setTextSize(12);
        chunkInput = makeNumInput("4");

        paramRow.addView(l0);
        paramRow.addView(parallelInput, new LinearLayout.LayoutParams(dp(44), ViewGroup.LayoutParams.WRAP_CONTENT));
        paramRow.addView(l1);
        paramRow.addView(connInput, new LinearLayout.LayoutParams(dp(44), ViewGroup.LayoutParams.WRAP_CONTENT));
        paramRow.addView(l2);
        paramRow.addView(chunkInput, new LinearLayout.LayoutParams(dp(44), ViewGroup.LayoutParams.WRAP_CONTENT));
        cardQueue.addView(paramRow);

        LinearLayout qBtns = new LinearLayout(this);
        qBtns.setOrientation(LinearLayout.HORIZONTAL);
        qBtns.setPadding(0, dp(8), 0, 0);
        startQueueBtn = makeBtn("继续队列", "primary", v -> startQueueIfNeeded());
        stopQueueBtn = makeBtn("暂停全部", "danger", v -> stopQueue());
        stopQueueBtn.setEnabled(false);
        Button retryBtn = makeBtn("重试失败", "default", v -> retryFailed());
        Button clearBtn = makeBtn("清已完成", "default", v -> clearCompleted());
        LinearLayout.LayoutParams qp1 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f); qp1.rightMargin = dp(4);
        LinearLayout.LayoutParams qp2 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f); qp2.rightMargin = dp(4);
        LinearLayout.LayoutParams qp3 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f); qp3.rightMargin = dp(4);
        qBtns.addView(startQueueBtn, qp1);
        qBtns.addView(stopQueueBtn, qp2);
        qBtns.addView(retryBtn, qp3);
        qBtns.addView(clearBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        cardQueue.addView(qBtns);

        progressBar = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        progressBar.setMax(1000);
        LinearLayout.LayoutParams lpProg = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(10));
        lpProg.topMargin = dp(10);
        cardQueue.addView(progressBar, lpProg);

        statusLabel = new TextView(this);
        statusLabel.setText("队列空闲");
        statusLabel.setTextSize(12);
        statusLabel.setTextColor(Color.parseColor("#475569"));
        statusLabel.setPadding(0, dp(4), 0, dp(8));
        cardQueue.addView(statusLabel);

        queueContainer = new LinearLayout(this);
        queueContainer.setOrientation(LinearLayout.VERTICAL);
        cardQueue.addView(queueContainer);
        body.addView(cardQueue);

        // ④ 日志
        LinearLayout cardLog = makeCard("④ 实时运行日志");
        logScroll = new ScrollView(this);
        logScroll.setBackground(roundBg(Color.parseColor("#0F172A"), 8, 0));
        logScroll.setPadding(dp(10), dp(8), dp(10), dp(8));
        logView = new TextView(this);
        logView.setTextColor(Color.parseColor("#E2E8F0"));
        logView.setTextSize(11);
        logView.setTypeface(Typeface.MONOSPACE);
        logScroll.addView(logView);
        cardLog.addView(logScroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(190)));
        body.addView(cardLog);

        setContentView(root);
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
        headerStats.setText("总速度：" + spdStr + "  ·  队列：" + done + "/" + total);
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

    private void renderAccounts() {
        ui.post(() -> {
            accContainer.removeAllViews();
            if (accounts.isEmpty()) {
                TextView empty = new TextView(this);
                empty.setText("暂无账号，点下方“内置登录添加”或“粘贴 Cookie”");
                empty.setTextSize(13);
                empty.setTextColor(Color.parseColor("#64748B"));
                accContainer.addView(empty);
                return;
            }
            for (AccountStore.Account a : accounts) {
                LinearLayout row = new LinearLayout(this);
                row.setOrientation(LinearLayout.HORIZONTAL);
                row.setBackground(roundBg(Color.parseColor("#F8FAFC"), 8, Color.parseColor("#E2E8F0")));
                row.setPadding(dp(10), dp(8), dp(10), dp(8));
                LinearLayout.LayoutParams rp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                rp.bottomMargin = dp(6);
                row.setLayoutParams(rp);

                TextView nick = new TextView(this);
                nick.setText(a.nickname);
                nick.setTextSize(14);
                nick.setTextColor(Color.parseColor("#0F172A"));
                row.addView(nick, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

                TextView st = new TextView(this);
                boolean ok = "ok".equals(a.status);
                st.setText(ok ? "✅ 可用" : "❌ 失效");
                st.setTextSize(12);
                st.setTextColor(ok ? Color.parseColor("#16A34A") : Color.parseColor("#DC2626"));
                row.addView(st);

                row.setOnLongClickListener(v -> {
                    new AlertDialog.Builder(this).setTitle("移除账号").setMessage("确定移除 " + a.nickname + "？")
                            .setPositiveButton("移除", (d, w) -> { accounts.remove(a); store.save(accounts); renderAccounts(); })
                            .setNegativeButton("取消", null).show();
                    return true;
                });
                accContainer.addView(row);
            }
        });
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
        new AlertDialog.Builder(this).setTitle("手动粘贴 Cookie").setView(et)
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
        if (acc == null) { Toast.makeText(this, "请先添加一个夸克账号", Toast.LENGTH_SHORT).show(); return; }
        QuarkApi.ShareParsed parsed;
        try { parsed = QuarkApi.parseShareUrl(raw, pwdInput.getText().toString()); }
        catch (Exception e) { Toast.makeText(this, e.getMessage(), Toast.LENGTH_LONG).show(); return; }

        bg.submit(() -> {
            try {
                String ck = QuarkApi.refreshSession(acc.cookie);
                QuarkApi.TokenResult tr = QuarkApi.shareToken(ck, parsed.pwdId, parsed.passcode);
                QuarkApi.DetailResult dr = QuarkApi.shareDetail(tr.cookie, parsed.pwdId, tr.token, "0");
                acc.cookie = dr.cookie; acc.status = "ok"; store.save(accounts);
                sharePwdId = parsed.pwdId; sharePasscode = parsed.passcode; shareStoken = tr.token; sharePdirFid = "0";
                dirStack.clear(); dirStack.add(new String[]{"0", "根目录"});
                showFiles(dr.files, "根目录");
                log("分享解析成功，根目录 " + dr.files.size() + " 项");
            } catch (Exception e) {
                log("解析失败：" + e.getMessage());
                ui.post(() -> Toast.makeText(this, "解析失败：" + e.getMessage(), Toast.LENGTH_LONG).show());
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
            selFileLabel.setText("勾选文件或文件夹后点下载（点文件夹名可进入查看）");
        } else if (dirs > 0) {
            selFileLabel.setText("已选 " + dirs + " 个文件夹 + " + files + " 个文件（自动递归子目录）");
        } else {
            selFileLabel.setText("已选 " + files + " 个文件 · 共 " + DownloadEngine.human(bytes));
        }
    }

    private void showFiles(List<QuarkApi.ShareFile> files, String path) {
        ui.post(() -> {
            currentFiles = files;
            checkedFids.clear();
            pathLabel.setText(path + " (" + files.size() + ")");
            renderFileRows();
            updateSelHint();
        });
    }

    private void renderFileRows() {
        fileContainer.removeAllViews();
        if (currentFiles.isEmpty()) {
            TextView tv = new TextView(this);
            tv.setText("（空目录）");
            tv.setTextColor(Color.parseColor("#64748B"));
            fileContainer.addView(tv);
            return;
        }
        for (QuarkApi.ShareFile f : currentFiles) {
            LinearLayout row = new LinearLayout(this);
            row.setOrientation(LinearLayout.HORIZONTAL);
            row.setGravity(Gravity.CENTER_VERTICAL);
            row.setPadding(dp(6), dp(6), dp(10), dp(6));
            boolean checked = checkedFids.contains(f.fid);
            row.setBackground(roundBg(
                    Color.parseColor(checked ? "#EFF6FF" : "#F8FAFC"),
                    8,
                    Color.parseColor(checked ? "#2563EB" : "#E2E8F0")));
            LinearLayout.LayoutParams rp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
            rp.bottomMargin = dp(6);
            row.setLayoutParams(rp);

            CheckBox cb = new CheckBox(this);
            cb.setChecked(checked);
            cb.setOnCheckedChangeListener((btn, isChecked) -> {
                if (isChecked) checkedFids.add(f.fid);
                else checkedFids.remove(f.fid);
                row.setBackground(roundBg(
                        Color.parseColor(isChecked ? "#EFF6FF" : "#F8FAFC"),
                        8,
                        Color.parseColor(isChecked ? "#2563EB" : "#E2E8F0")));
                updateSelHint();
            });
            row.addView(cb);

            TextView name = new TextView(this);
            name.setText((f.isDir ? "📁 " : "📄 ") + f.fileName);
            name.setTextSize(13);
            name.setTextColor(Color.parseColor("#0F172A"));
            name.setPadding(dp(4), dp(4), dp(8), dp(4));
            name.setOnClickListener(v -> {
                if (f.isDir) enterDir(f);
                else cb.setChecked(!cb.isChecked());
            });
            row.addView(name, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

            TextView sz = new TextView(this);
            sz.setText(f.isDir ? "打开 >" : DownloadEngine.human(f.size));
            sz.setTextSize(12);
            sz.setTextColor(Color.parseColor(f.isDir ? "#2563EB" : "#64748B"));
            sz.setOnClickListener(v -> { if (f.isDir) enterDir(f); else cb.setChecked(!cb.isChecked()); });
            row.addView(sz);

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
                for (int i = 0; i < dirStack.size(); i++) { if (i > 0) sb.append("/"); sb.append(dirStack.get(i)[1]); }
                showFiles(dr.files, sb.toString());
            } catch (Exception e) { log("进入目录失败：" + e.getMessage()); }
        });
    }

    private void goUp() {
        if (dirStack.size() <= 1 || sharePwdId == null || shareStoken == null) return;
        AccountStore.Account acc = pickAccount();
        if (acc == null) return;
        dirStack.remove(dirStack.size() - 1);
        String fid = dirStack.get(dirStack.size() - 1)[0];
        bg.submit(() -> {
            try {
                String ck = QuarkApi.refreshSession(acc.cookie);
                QuarkApi.DetailResult dr = QuarkApi.shareDetail(ck, sharePwdId, shareStoken, fid);
                acc.cookie = dr.cookie; store.save(accounts);
                sharePdirFid = fid;
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < dirStack.size(); i++) { if (i > 0) sb.append("/"); sb.append(dirStack.get(i)[1]); }
                showFiles(dr.files, sb.toString());
            } catch (Exception e) { log("返回上级失败：" + e.getMessage()); }
        });
    }

    private void enqueueSelected(boolean allInDir) {
        if (sharePwdId == null || shareStoken == null) { Toast.makeText(this, "请先解析分享链接", Toast.LENGTH_SHORT).show(); return; }
        AccountStore.Account acc = pickAccount();
        if (acc == null) { Toast.makeText(this, "请先添加账号", Toast.LENGTH_SHORT).show(); return; }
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
                ui.post(this::startQueueIfNeeded);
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
                TextView tv = new TextView(this);
                tv.setText("暂无下载任务，在上方勾选文件或文件夹即可一键加入并发队列");
                tv.setTextSize(12.5f);
                tv.setTextColor(Color.parseColor("#64748B"));
                queueContainer.addView(tv);
                return;
            }
            for (DownloadEngine.TaskItem t : snap) {
                LinearLayout row = new LinearLayout(this);
                row.setOrientation(LinearLayout.VERTICAL);
                row.setBackground(roundBg(Color.parseColor("#F8FAFC"), 8, Color.parseColor("#E2E8F0")));
                row.setPadding(dp(10), dp(8), dp(10), dp(8));
                LinearLayout.LayoutParams rp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                rp.bottomMargin = dp(6);
                row.setLayoutParams(rp);

                TextView title = new TextView(this);
                title.setText(t.displayPath());
                title.setTextSize(13);
                title.setTextColor(Color.parseColor("#0F172A"));
                title.setSingleLine(true);
                row.addView(title);

                LinearLayout sub = new LinearLayout(this);
                sub.setOrientation(LinearLayout.HORIZONTAL);
                sub.setPadding(0, dp(3), 0, 0);
                TextView info = new TextView(this);
                info.setTextSize(11.5f);
                info.setTextColor(Color.parseColor("#475569"));
                TextView st = new TextView(this);
                st.setTextSize(11.5f);
                st.setTypeface(null, Typeface.BOLD);
                sub.addView(info, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
                sub.addView(st);
                row.addView(sub);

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
            else if ("下载中".equals(t.status)) pair[1].setTextColor(Color.parseColor("#2563EB"));
            else pair[1].setTextColor(Color.parseColor("#64748B"));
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
        if (accounts.isEmpty()) { Toast.makeText(this, "请先添加账号", Toast.LENGTH_SHORT).show(); return; }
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

                // 动态多任务并行消费者池：支持边下边解析新链接、随时追加新任务立刻并行开跑！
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
