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
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.ProgressBar;
import android.widget.ScrollView;
import android.widget.TextView;
import android.widget.Toast;

import java.text.SimpleDateFormat;
import java.util.ArrayList;
import java.util.Date;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.atomic.AtomicBoolean;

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
    private final List<String[]> dirStack = new ArrayList<>(); // [fid, name]
    private List<QuarkApi.ShareFile> currentFiles = new ArrayList<>();
    private QuarkApi.ShareFile selectedFile = null;

    private AtomicBoolean dlCancelled = null;
    private boolean dlActive = false;

    // UI
    private LinearLayout accContainer;
    private EditText urlInput;
    private EditText pwdInput;
    private TextView pathLabel;
    private LinearLayout fileContainer;
    private EditText connInput;
    private EditText chunkInput;
    private TextView selFileLabel;
    private Button startBtn;
    private Button stopBtn;
    private ProgressBar progressBar;
    private TextView statusLabel;
    private TextView logView;
    private ScrollView logScroll;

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
        log("就绪 · 文件将保存至系统 Download/QuarkDownloader/");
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

    private Button makeBtn(String text, boolean primary, View.OnClickListener listener) {
        Button b = new Button(this);
        b.setText(text);
        b.setAllCaps(false);
        b.setSingleLine(true);
        b.setGravity(Gravity.CENTER);
        b.setTextSize(13);
        b.setPadding(dp(12), dp(8), dp(12), dp(8));
        b.setMinHeight(dp(40));
        b.setMinimumHeight(dp(40));
        if (primary) {
            b.setTextColor(Color.WHITE);
            b.setBackground(roundBg(Color.parseColor("#2563EB"), 8, 0));
        } else {
            b.setTextColor(Color.parseColor("#1E293B"));
            b.setBackground(roundBg(Color.parseColor("#F1F5F9"), 8, Color.parseColor("#CBD5E1")));
        }
        b.setOnClickListener(listener);
        return b;
    }

    private void buildUi() {
        LinearLayout root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        root.setBackgroundColor(Color.parseColor("#F1F5F9"));
        root.setFitsSystemWindows(true);
        getWindow().setStatusBarColor(Color.parseColor("#1E40AF"));

        // 顶部 Header
        LinearLayout header = new LinearLayout(this);
        header.setOrientation(LinearLayout.VERTICAL);
        header.setBackgroundColor(Color.parseColor("#1D4ED8"));
        header.setPadding(dp(16), dp(14), dp(16), dp(14));
        TextView title = new TextView(this);
        title.setText("zza夸克下载器 · 手机版");
        title.setTextColor(Color.WHITE);
        title.setTextSize(19);
        title.setTypeface(null, Typeface.BOLD);
        TextView sub = new TextView(this);
        sub.setText("多账号加速令牌 · 1 MiB 测速优选 · 分片并发续传");
        sub.setTextColor(Color.parseColor("#DBEAFE"));
        sub.setTextSize(12);
        header.addView(title);
        header.addView(sub);
        root.addView(header);

        ScrollView scroll = new ScrollView(this);
        LinearLayout body = new LinearLayout(this);
        body.setOrientation(LinearLayout.VERTICAL);
        body.setPadding(dp(12), dp(12), dp(12), dp(20));
        scroll.addView(body);
        root.addView(scroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));

        // ① 账号池
        LinearLayout cardAcc = makeCard("① 账号池（长按账号可移除）");
        accContainer = new LinearLayout(this);
        accContainer.setOrientation(LinearLayout.VERTICAL);
        cardAcc.addView(accContainer);

        LinearLayout accBtns = new LinearLayout(this);
        accBtns.setOrientation(LinearLayout.HORIZONTAL);
        accBtns.setPadding(0, dp(8), 0, 0);
        Button btnLogin = makeBtn("内置登录添加", true, v -> startActivityForResult(new Intent(this, LoginActivity.class), REQ_LOGIN));
        Button btnManual = makeBtn("粘贴 Cookie", false, v -> showManualCookieDialog());
        Button btnRefresh = makeBtn("刷新状态", false, v -> refreshAccounts());
        LinearLayout.LayoutParams bp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        bp.rightMargin = dp(6);
        accBtns.addView(btnLogin, bp);
        LinearLayout.LayoutParams bp2 = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        bp2.rightMargin = dp(6);
        accBtns.addView(btnManual, bp2);
        accBtns.addView(btnRefresh, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        cardAcc.addView(accBtns);
        body.addView(cardAcc);

        // ② 分享解析
        LinearLayout cardShare = makeCard("② 分享链接（支持直接粘贴整段分享口令）");
        urlInput = new EditText(this);
        urlInput.setHint("粘贴 https://pan.quark.cn/s/... 或整段夸克分享文本");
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
        pwdRow.addView(makeBtn("解析分享", true, v -> parseShare()));
        cardShare.addView(pwdRow);

        LinearLayout navRow = new LinearLayout(this);
        navRow.setOrientation(LinearLayout.HORIZONTAL);
        navRow.setPadding(0, dp(10), 0, dp(6));
        navRow.setGravity(Gravity.CENTER_VERTICAL);
        pathLabel = new TextView(this);
        pathLabel.setText("根目录");
        pathLabel.setTextSize(13);
        pathLabel.setTextColor(Color.parseColor("#475569"));
        navRow.addView(pathLabel, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        navRow.addView(makeBtn("上一级", false, v -> goUp()));
        cardShare.addView(navRow);

        fileContainer = new LinearLayout(this);
        fileContainer.setOrientation(LinearLayout.VERTICAL);
        cardShare.addView(fileContainer);
        body.addView(cardShare);

        // ③ 下载控制
        LinearLayout cardDl = makeCard("③ 多账号并发下载");
        LinearLayout paramRow = new LinearLayout(this);
        paramRow.setOrientation(LinearLayout.HORIZONTAL);
        paramRow.setGravity(Gravity.CENTER_VERTICAL);

        TextView l1 = new TextView(this);
        l1.setText("每号连接：");
        l1.setTextSize(13);
        connInput = new EditText(this);
        connInput.setText("4");
        connInput.setInputType(InputType.TYPE_CLASS_NUMBER);
        connInput.setTextSize(13);
        connInput.setGravity(Gravity.CENTER);
        connInput.setBackground(roundBg(Color.parseColor("#F8FAFC"), 6, Color.parseColor("#CBD5E1")));
        connInput.setPadding(dp(8), dp(4), dp(8), dp(4));

        TextView l2 = new TextView(this);
        l2.setText("   每段 MiB：");
        l2.setTextSize(13);
        chunkInput = new EditText(this);
        chunkInput.setText("4");
        chunkInput.setInputType(InputType.TYPE_CLASS_NUMBER);
        chunkInput.setTextSize(13);
        chunkInput.setGravity(Gravity.CENTER);
        chunkInput.setBackground(roundBg(Color.parseColor("#F8FAFC"), 6, Color.parseColor("#CBD5E1")));
        chunkInput.setPadding(dp(8), dp(4), dp(8), dp(4));

        paramRow.addView(l1);
        paramRow.addView(connInput, new LinearLayout.LayoutParams(dp(56), ViewGroup.LayoutParams.WRAP_CONTENT));
        paramRow.addView(l2);
        paramRow.addView(chunkInput, new LinearLayout.LayoutParams(dp(56), ViewGroup.LayoutParams.WRAP_CONTENT));
        cardDl.addView(paramRow);

        selFileLabel = new TextView(this);
        selFileLabel.setText("未选择文件");
        selFileLabel.setTextSize(13);
        selFileLabel.setTextColor(Color.parseColor("#1E40AF"));
        selFileLabel.setPadding(0, dp(8), 0, dp(8));
        cardDl.addView(selFileLabel);

        LinearLayout dlBtns = new LinearLayout(this);
        dlBtns.setOrientation(LinearLayout.HORIZONTAL);
        startBtn = makeBtn("开始高速下载", true, v -> startDownload());
        stopBtn = makeBtn("停止", false, v -> stopDownload());
        stopBtn.setEnabled(false);
        LinearLayout.LayoutParams lpStart = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 2f);
        lpStart.rightMargin = dp(8);
        dlBtns.addView(startBtn, lpStart);
        dlBtns.addView(stopBtn, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        cardDl.addView(dlBtns);

        progressBar = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        progressBar.setMax(1000);
        progressBar.setProgress(0);
        LinearLayout.LayoutParams lpProg = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(10));
        lpProg.topMargin = dp(10);
        cardDl.addView(progressBar, lpProg);

        statusLabel = new TextView(this);
        statusLabel.setText("就绪");
        statusLabel.setTextSize(12);
        statusLabel.setTextColor(Color.parseColor("#475569"));
        statusLabel.setPadding(0, dp(4), 0, 0);
        cardDl.addView(statusLabel);
        body.addView(cardDl);

        // ④ 日志
        LinearLayout cardLog = makeCard("④ 运行日志");
        logScroll = new ScrollView(this);
        logScroll.setBackground(roundBg(Color.parseColor("#0F172A"), 8, 0));
        logScroll.setPadding(dp(10), dp(8), dp(10), dp(8));
        logView = new TextView(this);
        logView.setTextColor(Color.parseColor("#E2E8F0"));
        logView.setTextSize(11);
        logView.setTypeface(Typeface.MONOSPACE);
        logScroll.addView(logView);
        cardLog.addView(logScroll, new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, dp(220)));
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

    private void setStatus(String s) {
        ui.post(() -> statusLabel.setText(s));
    }

    private void renderAccounts() {
        ui.post(() -> {
            accContainer.removeAllViews();
            if (accounts.isEmpty()) {
                TextView empty = new TextView(this);
                empty.setText("暂无账号，请点下方“内置登录添加”或“粘贴 Cookie”");
                empty.setTextSize(13);
                empty.setTextColor(Color.parseColor("#64748B"));
                empty.setPadding(0, dp(4), 0, dp(4));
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
                    new AlertDialog.Builder(this)
                            .setTitle("移除账号")
                            .setMessage("确定从账号池移除 " + a.nickname + "？")
                            .setPositiveButton("移除", (d, w) -> {
                                accounts.remove(a);
                                store.save(accounts);
                                renderAccounts();
                                log("已移除账号：" + a.nickname);
                            })
                            .setNegativeButton("取消", null)
                            .show();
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
        new AlertDialog.Builder(this)
                .setTitle("手动粘贴 Cookie")
                .setView(et)
                .setPositiveButton("验证并添加", (d, w) -> {
                    String val = et.getText().toString().trim();
                    if (!val.isEmpty()) verifyAndSaveCookie(val, "（手动）");
                })
                .setNegativeButton("取消", null)
                .show();
    }

    private void verifyAndSaveCookie(String cookie, String tag) {
        setStatus("正在验证账号 Cookie…");
        bg.submit(() -> {
            try {
                QuarkApi.AccountResult ar = QuarkApi.accountInfo(cookie);
                String action = store.upsert(accounts, ar.nickname, ar.cookie);
                renderAccounts();
                log("账号" + action + tag + "：" + ar.nickname);
                ui.post(() -> Toast.makeText(this, "账号" + action + "：" + ar.nickname, Toast.LENGTH_SHORT).show());
            } catch (Exception e) {
                log("验证 Cookie 失败：" + e.getMessage());
                ui.post(() -> Toast.makeText(this, "Cookie 无效：" + e.getMessage(), Toast.LENGTH_LONG).show());
            } finally {
                setStatus("就绪");
            }
        });
    }

    private void refreshAccounts() {
        if (accounts.isEmpty()) return;
        setStatus("正在刷新账号状态…");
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
                    a.lastCheck = System.currentTimeMillis() / 1000L;
                    log("账号失效：" + a.nickname + " — " + e.getMessage());
                }
            }
            store.save(accounts);
            renderAccounts();
            setStatus("账号检查完成");
        });
    }

    private AccountStore.Account pickAccount() {
        for (AccountStore.Account a : accounts) {
            if ("ok".equals(a.status)) return a;
        }
        return accounts.isEmpty() ? null : accounts.get(0);
    }

    private void parseShare() {
        String raw = urlInput.getText().toString().trim();
        if (raw.isEmpty()) {
            Toast.makeText(this, "请先粘贴夸克分享链接", Toast.LENGTH_SHORT).show();
            return;
        }
        AccountStore.Account acc = pickAccount();
        if (acc == null) {
            Toast.makeText(this, "请先添加一个夸克账号", Toast.LENGTH_SHORT).show();
            return;
        }
        QuarkApi.ShareParsed parsed;
        try {
            parsed = QuarkApi.parseShareUrl(raw, pwdInput.getText().toString());
        } catch (Exception e) {
            Toast.makeText(this, e.getMessage(), Toast.LENGTH_LONG).show();
            return;
        }
        setStatus("正在解析分享…");
        bg.submit(() -> {
            try {
                String ck = QuarkApi.refreshSession(acc.cookie);
                QuarkApi.TokenResult tr = QuarkApi.shareToken(ck, parsed.pwdId, parsed.passcode);
                QuarkApi.DetailResult dr = QuarkApi.shareDetail(tr.cookie, parsed.pwdId, tr.token, "0");
                acc.cookie = dr.cookie;
                acc.status = "ok";
                store.save(accounts);
                sharePwdId = parsed.pwdId;
                sharePasscode = parsed.passcode;
                shareStoken = tr.token;
                sharePdirFid = "0";
                dirStack.clear();
                dirStack.add(new String[]{"0", "根目录"});
                showFiles(dr.files, "根目录");
                log("分享解析成功，根目录 " + dr.files.size() + " 项");
            } catch (Exception e) {
                log("解析失败：" + e.getMessage());
                ui.post(() -> Toast.makeText(this, "解析失败：" + e.getMessage(), Toast.LENGTH_LONG).show());
            } finally {
                setStatus("就绪");
            }
        });
    }

    private void showFiles(List<QuarkApi.ShareFile> files, String path) {
        ui.post(() -> {
            currentFiles = files;
            selectedFile = null;
            selFileLabel.setText("未选择文件");
            pathLabel.setText(path);
            fileContainer.removeAllViews();
            if (files.isEmpty()) {
                TextView tv = new TextView(this);
                tv.setText("（空目录）");
                tv.setTextColor(Color.parseColor("#64748B"));
                fileContainer.addView(tv);
                return;
            }
            for (QuarkApi.ShareFile f : files) {
                LinearLayout row = new LinearLayout(this);
                row.setOrientation(LinearLayout.HORIZONTAL);
                row.setPadding(dp(10), dp(10), dp(10), dp(10));
                row.setBackground(roundBg(Color.parseColor("#F8FAFC"), 8, Color.parseColor("#E2E8F0")));
                LinearLayout.LayoutParams rp = new LinearLayout.LayoutParams(ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                rp.bottomMargin = dp(6);
                row.setLayoutParams(rp);

                TextView name = new TextView(this);
                name.setText((f.isDir ? "📁 " : "📄 ") + f.fileName);
                name.setTextSize(13);
                name.setTextColor(Color.parseColor("#0F172A"));
                row.addView(name, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

                TextView sz = new TextView(this);
                sz.setText(f.isDir ? "进入 >" : DownloadEngine.human(f.size));
                sz.setTextSize(12);
                sz.setTextColor(Color.parseColor("#64748B"));
                row.addView(sz);

                row.setOnClickListener(v -> {
                    if (f.isDir) {
                        enterDir(f);
                    } else {
                        selectedFile = f;
                        selFileLabel.setText("已选：📄 " + f.fileName + "  (" + DownloadEngine.human(f.size) + ")");
                        for (int i = 0; i < fileContainer.getChildCount(); i++) {
                            fileContainer.getChildAt(i).setBackground(roundBg(Color.parseColor("#F8FAFC"), 8, Color.parseColor("#E2E8F0")));
                        }
                        row.setBackground(roundBg(Color.parseColor("#EFF6FF"), 8, Color.parseColor("#2563EB")));
                    }
                });
                fileContainer.addView(row);
            }
        });
    }

    private void enterDir(QuarkApi.ShareFile dir) {
        if (sharePwdId == null || shareStoken == null) return;
        AccountStore.Account acc = pickAccount();
        if (acc == null) return;
        setStatus("读取目录…");
        bg.submit(() -> {
            try {
                String ck = QuarkApi.refreshSession(acc.cookie);
                QuarkApi.DetailResult dr = QuarkApi.shareDetail(ck, sharePwdId, shareStoken, dir.fid);
                acc.cookie = dr.cookie;
                store.save(accounts);
                dirStack.add(new String[]{dir.fid, dir.fileName});
                sharePdirFid = dir.fid;
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < dirStack.size(); i++) {
                    if (i > 0) sb.append("/");
                    sb.append(dirStack.get(i)[1]);
                }
                showFiles(dr.files, sb.toString());
            } catch (Exception e) {
                log("进入目录失败：" + e.getMessage());
            } finally {
                setStatus("就绪");
            }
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
                acc.cookie = dr.cookie;
                store.save(accounts);
                sharePdirFid = fid;
                StringBuilder sb = new StringBuilder();
                for (int i = 0; i < dirStack.size(); i++) {
                    if (i > 0) sb.append("/");
                    sb.append(dirStack.get(i)[1]);
                }
                showFiles(dr.files, sb.toString());
            } catch (Exception e) {
                log("返回上级失败：" + e.getMessage());
            }
        });
    }

    private void sendService(String action, String title, String text, int progress) {
        try {
            Intent i = new Intent(this, DownloadService.class);
            i.setAction(action);
            i.putExtra("title", title);
            i.putExtra("text", text);
            i.putExtra("progress", progress);
            if (DownloadService.ACTION_START.equals(action) && Build.VERSION.SDK_INT >= 26) {
                startForegroundService(i);
            } else {
                startService(i);
            }
        } catch (Exception ignored) {
        }
    }

    private void startDownload() {
        if (dlActive) return;
        if (sharePwdId == null || selectedFile == null || selectedFile.isDir) {
            Toast.makeText(this, "请先解析分享并选中一个文件", Toast.LENGTH_SHORT).show();
            return;
        }
        if (accounts.isEmpty()) {
            Toast.makeText(this, "请先添加账号", Toast.LENGTH_SHORT).show();
            return;
        }
        int per = 4;
        double chunkMb = 4.0;
        try { per = Math.max(1, Math.min(12, Integer.parseInt(connInput.getText().toString().trim()))); } catch (Exception ignored) {}
        try { chunkMb = Math.max(1.0, Math.min(32.0, Double.parseDouble(chunkInput.getText().toString().trim()))); } catch (Exception ignored) {}

        final int fPer = per;
        final double fChunk = chunkMb;
        final String fPwdId = sharePwdId, fPass = sharePasscode, fPdir = sharePdirFid;
        final QuarkApi.ShareFile targetFile = selectedFile;
        final List<AccountStore.Account> snap = new ArrayList<>(accounts);

        dlActive = true;
        dlCancelled = new AtomicBoolean(false);
        startBtn.setEnabled(false);
        stopBtn.setEnabled(true);
        progressBar.setProgress(0);
        setStatus("正在为各账号申请加速令牌并取直链…");
        sendService(DownloadService.ACTION_START, "zza夸克下载器", "准备下载：" + targetFile.fileName, 0);

        bg.submit(() -> {
            try {
                // 按 __uid 去重
                Map<String, AccountStore.Account> uniq = new LinkedHashMap<>();
                for (AccountStore.Account a : snap) {
                    if (a.cookie == null || a.cookie.isEmpty()) continue;
                    String key = QuarkApi.cookieUid(a.cookie);
                    if (key.isEmpty()) key = a.cookie;
                    AccountStore.Account prev = uniq.get(key);
                    if (prev == null || a.cookie.length() > prev.cookie.length()) uniq.put(key, a);
                }
                List<AccountStore.Account> uniqueAccs = new ArrayList<>(uniq.values());
                log("参与下载的独立账号：" + uniqueAccs.size() + " 个");

                ExecutorService prepPool = Executors.newFixedThreadPool(Math.min(6, Math.max(1, uniqueAccs.size())));
                List<Future<DownloadEngine.Lane>> futs = new ArrayList<>();
                for (AccountStore.Account acc : uniqueAccs) {
                    futs.add(prepPool.submit(() -> {
                        String ck = QuarkApi.refreshSession(acc.cookie);
                        QuarkApi.TokenResult tr = QuarkApi.shareToken(ck, fPwdId, fPass);
                        QuarkApi.DetailResult dr = QuarkApi.shareDetail(tr.cookie, fPwdId, tr.token, fPdir);
                        QuarkApi.ShareFile found = null;
                        for (QuarkApi.ShareFile x : dr.files) {
                            if (targetFile.fid.equals(x.fid)) { found = x; break; }
                        }
                        if (found == null) throw new Exception("分享列表里找不到该文件");
                        QuarkApi.DownloadLink link = QuarkApi.shareDownloadLink(dr.cookie, fPwdId, tr.token, found.fid, found.shareFidToken);
                        acc.cookie = link.cookie;
                        acc.status = "ok";
                        acc.lastCheck = System.currentTimeMillis() / 1000L;
                        DownloadEngine.Lane lane = new DownloadEngine.Lane();
                        lane.name = acc.nickname;
                        lane.url = link.url;
                        lane.cookie = link.cookie;
                        log("直链 OK：" + lane.name);
                        return lane;
                    }));
                }
                List<DownloadEngine.Lane> lanes = new ArrayList<>();
                for (int i = 0; i < futs.size(); i++) {
                    try {
                        lanes.add(futs.get(i).get());
                    } catch (Exception e) {
                        Throwable c = e.getCause() != null ? e.getCause() : e;
                        log("直链失败：" + uniqueAccs.get(i).nickname + " — " + c.getMessage());
                    }
                }
                prepPool.shutdownNow();
                store.save(accounts);
                renderAccounts();

                if (lanes.isEmpty()) {
                    log("没有可用线路，下载未启动");
                    finishDl(false);
                    return;
                }

                // 1 MiB 线路测速
                if (lanes.size() > 1 && !dlCancelled.get()) {
                    log("对各线路做 1 MiB 测速…");
                    ExecutorService mPool = Executors.newFixedThreadPool(Math.min(6, lanes.size()));
                    List<Future<DownloadEngine.MeasureResult>> mf = new ArrayList<>();
                    for (DownloadEngine.Lane l : lanes) {
                        mf.add(mPool.submit(() -> DownloadEngine.measureLane(l, dlCancelled)));
                    }
                    List<DownloadEngine.MeasureResult> good = new ArrayList<>();
                    double top = 0;
                    for (Future<DownloadEngine.MeasureResult> f : mf) {
                        DownloadEngine.MeasureResult mr = f.get();
                        log(String.format(Locale.US, "线路测速：%s  %.0f KiB/s (HTTP %d)", mr.lane.name, mr.speed / 1024.0, mr.code));
                        if (mr.code == 206 && mr.size > 0) {
                            good.add(mr);
                            if (mr.speed > top) top = mr.speed;
                        }
                    }
                    mPool.shutdownNow();
                    if (!good.isEmpty()) {
                        List<DownloadEngine.Lane> kept = new ArrayList<>();
                        for (DownloadEngine.MeasureResult mr : good) {
                            if (mr.speed >= 50 * 1024) kept.add(mr.lane);
                        }
                        if (kept.isEmpty()) {
                            for (DownloadEngine.MeasureResult mr : good) {
                                if (mr.speed >= top * 0.5) kept.add(mr.lane);
                            }
                        }
                        if (kept.isEmpty()) kept.add(good.get(0).lane);
                        int dropped = lanes.size() - kept.size();
                        if (dropped > 0) log("跳过 " + dropped + " 条慢线路");
                        lanes = kept;
                    }
                }

                int totalConn = Math.max(1, fPer * lanes.size());
                setStatus("下载中（" + lanes.size() + " 个账号，" + totalConn + " 并发）");

                DownloadEngine.run(this, lanes, targetFile.fileName, totalConn, fChunk, dlCancelled, new DownloadEngine.Callback() {
                    private long lastNotif = 0;
                    @Override
                    public void onLog(String msg) { log(msg); }
                    @Override
                    public void onProgress(double pct, String speedText) {
                        ui.post(() -> {
                            progressBar.setProgress(Math.max(0, Math.min(1000, (int) (pct * 10))));
                            statusLabel.setText(String.format(Locale.US, "下载中  %.1f%%  %s", pct, speedText));
                        });
                        long now = System.currentTimeMillis();
                        if (now - lastNotif > 1000) {
                            lastNotif = now;
                            sendService(DownloadService.ACTION_UPDATE, targetFile.fileName,
                                    String.format(Locale.US, "%.1f%% · %s", pct, speedText), (int) pct);
                        }
                    }
                });
                finishDl(true);
            } catch (DownloadEngine.CancelledException ce) {
                log("下载已停止（已完成分片已保留，下次开始自动续传）");
                finishDl(false);
            } catch (Exception e) {
                log("下载失败：" + e.getMessage());
                finishDl(false);
            }
        });
    }

    private void stopDownload() {
        if (dlCancelled != null) {
            log("正在停止下载…");
            dlCancelled.set(true);
        }
    }

    private void finishDl(boolean ok) {
        sendService(DownloadService.ACTION_STOP, "", "", 0);
        ui.post(() -> {
            dlActive = false;
            dlCancelled = null;
            startBtn.setEnabled(true);
            stopBtn.setEnabled(false);
            if (ok) progressBar.setProgress(1000);
            statusLabel.setText(ok ? "完成（已保存到 Download/QuarkDownloader/）" : "已停止/失败");
            if (ok) Toast.makeText(this, "下载完成！已保存到 Download/QuarkDownloader/", Toast.LENGTH_LONG).show();
        });
    }
}
