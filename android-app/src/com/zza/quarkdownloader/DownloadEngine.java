package com.zza.quarkdownloader;

import android.content.ContentValues;
import android.content.Context;
import android.net.Uri;
import android.os.Build;
import android.os.Environment;
import android.provider.MediaStore;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Locale;
import java.util.Random;
import java.util.Set;
import java.util.UUID;
import java.util.concurrent.Callable;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.Future;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicLong;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

public class DownloadEngine {
    public static class Lane {
        public String name;
        public String url;
        public String cookie;
        public String ua = QuarkApi.CLIENT_UA;
        public String referer = "https://pan.quark.cn/";
    }

    public static class TaskItem {
        public final String id = UUID.randomUUID().toString().substring(0, 8);
        public String pwdId;
        public String passcode;
        public String pdirFid;
        public String fid;
        public String fileName;
        public String relativeDir; // e.g. "" or "合集/子目录"
        public long totalBytes;
        public volatile long downloadedBytes;
        public volatile double speedBps;
        public volatile String status = "排队中";
        public volatile String errorMsg = "";
        public final AtomicBoolean taskCancelled = new AtomicBoolean(false);

        public String displayPath() {
            return (relativeDir == null || relativeDir.isEmpty()) ? fileName : (relativeDir + "/" + fileName);
        }

        public boolean isCompleted() {
            return "✅ 完成".equals(status);
        }
    }

    public static class ExpandResult {
        public final List<TaskItem> items;
        public final String cookie;
        public ExpandResult(List<TaskItem> items, String cookie) {
            this.items = items;
            this.cookie = cookie;
        }
    }

    public static class MeasureResult {
        public final Lane lane;
        public final int code;
        public final long size;
        public final double speed;
        public MeasureResult(Lane lane, int code, long size, double speed) {
            this.lane = lane; this.code = code; this.size = size; this.speed = speed;
        }
    }

    public interface TaskCallback {
        void onLog(String msg);
        void onTaskUpdate(TaskItem item);
        void onLiveBytes(long deltaBytes);
    }

    public static class CancelledException extends Exception {
        public CancelledException() { super("用户已停止"); }
    }

    public static String human(double n) {
        if (n < 0) n = 0;
        String[] u = {"B", "KiB", "MiB", "GiB", "TiB"};
        int i = 0;
        while (n >= 1024.0 && i < u.length - 1) { n /= 1024.0; i++; }
        return i == 0 ? String.format(Locale.US, "%d B", (long) n) : String.format(Locale.US, "%.1f %s", n, u[i]);
    }

    public static String sanitizeName(String name) {
        if (name == null) return "unnamed";
        String n = name.replace('\\', '/');
        int idx = n.lastIndexOf('/');
        if (idx >= 0) n = n.substring(idx + 1);
        n = n.replaceAll("[<>:\"/\\\\|?*\\x00-\\x1f]", "_").trim();
        while (n.endsWith(".")) n = n.substring(0, n.length() - 1).trim();
        return n.isEmpty() ? "unnamed" : n;
    }

    /** 递归展开选中的文件与文件夹，保留相对目录层级。 */
    public static ExpandResult expandSelection(
            String cookie, String pwdId, String passcode, String stoken, String currentPdirFid,
            List<QuarkApi.ShareFile> selected, TaskCallback cb) throws Exception {
        List<TaskItem> out = new ArrayList<>();
        String[] ckHolder = {cookie};
        walk(ckHolder, pwdId, passcode, stoken, currentPdirFid, "", selected, out, cb);
        return new ExpandResult(out, ckHolder[0]);
    }

    private static void walk(
            String[] ckHolder, String pwdId, String passcode, String stoken, String parentFid,
            String relDir, List<QuarkApi.ShareFile> items, List<TaskItem> out, TaskCallback cb) throws Exception {
        for (QuarkApi.ShareFile f : items) {
            String safe = sanitizeName(f.fileName);
            if (f.isDir) {
                String subDir = relDir.isEmpty() ? safe : (relDir + "/" + safe);
                cb.onLog("[扫描目录] 📁 " + subDir);
                QuarkApi.DetailResult dr = QuarkApi.shareDetail(ckHolder[0], pwdId, stoken, f.fid);
                ckHolder[0] = dr.cookie;
                walk(ckHolder, pwdId, passcode, stoken, f.fid, subDir, dr.files, out, cb);
            } else {
                TaskItem t = new TaskItem();
                t.pwdId = pwdId;
                t.passcode = passcode;
                t.pdirFid = parentFid;
                t.fid = f.fid;
                t.fileName = safe;
                t.relativeDir = relDir;
                t.totalBytes = f.size;
                out.add(t);
            }
        }
    }

    private static HttpURLConnection openRangeConn(Lane lane, String rangeHeader, int connectTimeout, int readTimeout) throws Exception {
        String curUrl = lane.url;
        for (int hops = 0; hops < 6; hops++) {
            HttpURLConnection conn = (HttpURLConnection) new URL(curUrl).openConnection();
            conn.setInstanceFollowRedirects(false);
            conn.setConnectTimeout(connectTimeout);
            conn.setReadTimeout(readTimeout);
            conn.setRequestMethod("GET");
            conn.setRequestProperty("User-Agent", lane.ua);
            conn.setRequestProperty("Referer", lane.referer);
            conn.setRequestProperty("Accept", "*/*");
            conn.setRequestProperty("Cookie", lane.cookie);
            conn.setRequestProperty("Range", rangeHeader);
            int code = conn.getResponseCode();
            if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308) {
                String loc = conn.getHeaderField("Location");
                conn.disconnect();
                if (loc == null || loc.isEmpty()) throw new Exception("重定向缺少 Location");
                curUrl = new URL(new URL(curUrl), loc).toString();
                continue;
            }
            return conn;
        }
        throw new Exception("重定向次数过多");
    }

    public static MeasureResult measureLane(Lane lane, AtomicBoolean cancelled) {
        long t0 = System.nanoTime();
        HttpURLConnection conn = null;
        try {
            if (cancelled.get()) return new MeasureResult(lane, 0, 0, 0);
            conn = openRangeConn(lane, "bytes=0-1048575", 12000, 12000);
            int code = conn.getResponseCode();
            long got = 0;
            if (code == 206) {
                byte[] buf = new byte[32768];
                try (InputStream is = conn.getInputStream()) {
                    int r;
                    while ((r = is.read(buf)) != -1) {
                        if (cancelled.get()) break;
                        got += r;
                    }
                }
            }
            double sec = Math.max(0.001, (System.nanoTime() - t0) / 1e9);
            return new MeasureResult(lane, code, got, got / sec);
        } catch (Exception e) {
            return new MeasureResult(lane, 0, 0, 0);
        } finally {
            if (conn != null) conn.disconnect();
        }
    }

    private static void sleepCheck(double sec, AtomicBoolean cancelled) throws CancelledException {
        long end = System.currentTimeMillis() + (long) (sec * 1000);
        while (System.currentTimeMillis() < end) {
            if (cancelled.get()) throw new CancelledException();
            try { Thread.sleep(150); } catch (InterruptedException e) { throw new CancelledException(); }
        }
    }

    private static long probeLane(Lane lane, int retries, AtomicBoolean cancelled, TaskCallback cb) throws Exception {
        int lastCode = 0;
        Random rng = new Random();
        for (int attempt = 1; attempt <= retries; attempt++) {
            if (cancelled.get()) throw new CancelledException();
            HttpURLConnection conn = null;
            try {
                conn = openRangeConn(lane, "bytes=0-0", 15000, 30000);
                int code = conn.getResponseCode();
                lastCode = code;
                if (code == 206) {
                    String cr = conn.getHeaderField("Content-Range");
                    if (cr != null) {
                        Matcher m = Pattern.compile("bytes\\s+0-0/(\\d+)", Pattern.CASE_INSENSITIVE).matcher(cr);
                        if (m.find()) return Long.parseLong(m.group(1));
                    }
                    throw new Exception("返回 206 但缺 Content-Range");
                }
                if (code == 412 || code == 403 || code == 429 || code >= 500 || code == 0) {
                    double wait = Math.min(20.0, Math.pow(1.6, attempt - 1) * (1.0 + rng.nextDouble() * 0.5));
                    sleepCheck(wait, cancelled);
                    continue;
                }
                throw new Exception("意外响应 HTTP " + code);
            } catch (CancelledException ce) {
                throw ce;
            } catch (Exception e) {
                if (attempt >= retries) throw e;
                double wait = Math.min(20.0, Math.pow(1.6, attempt - 1) * (1.0 + rng.nextDouble() * 0.5));
                sleepCheck(wait, cancelled);
            } finally {
                if (conn != null) conn.disconnect();
            }
        }
        throw new Exception("探测失败（HTTP " + lastCode + "）");
    }

    private static void fetchChunk(
            int idx, long start, long end, File workDir, String partPrefix,
            List<Lane> lanes, int retries, AtomicBoolean cancelled,
            AtomicLong liveCounter, TaskCallback cb) throws Exception {
        File part = new File(workDir, String.format(Locale.US, "%s.part%05d", partPrefix, idx));
        long expected = end - start + 1;
        if (part.isFile() && part.length() == expected) {
            liveCounter.addAndGet(expected);
            return;
        }
        Random rng = new Random();
        String lastErr = "";
        for (int attempt = 1; attempt <= retries; attempt++) {
            if (cancelled.get()) throw new CancelledException();
            Lane lane = lanes.get((idx + attempt - 1) % lanes.size());
            File tmp = new File(part.getAbsolutePath() + ".tmp");
            if (tmp.exists()) tmp.delete();
            HttpURLConnection conn = null;
            long written = 0;
            try {
                conn = openRangeConn(lane, "bytes=" + start + "-" + end, 15000, 60000);
                int code = conn.getResponseCode();
                if (code == 206) {
                    byte[] buf = new byte[65536];
                    try (InputStream is = conn.getInputStream();
                         FileOutputStream fos = new FileOutputStream(tmp)) {
                        int r;
                        while ((r = is.read(buf)) != -1) {
                            if (cancelled.get()) throw new CancelledException();
                            fos.write(buf, 0, r);
                            written += r;
                            liveCounter.addAndGet(r);
                            cb.onLiveBytes(r);
                        }
                    }
                }
                boolean ok = code == 206 && tmp.isFile() && written == expected && tmp.length() == expected;
                if (ok && expected <= 16384) {
                    byte[] head = new byte[(int) expected];
                    try (FileInputStream fis = new FileInputStream(tmp)) { fis.read(head); }
                    String s = new String(head, StandardCharsets.UTF_8).toLowerCase(Locale.US);
                    if (s.contains("<!doctype") || s.contains("412 precondition") || s.contains("<html")) ok = false;
                }
                if (ok) {
                    if (!tmp.renameTo(part)) { part.delete(); tmp.renameTo(part); }
                    return;
                }
                if (written > 0) liveCounter.addAndGet(-written);
                lastErr = lane.name + " HTTP " + code + "，" + written + "/" + expected;
            } catch (CancelledException ce) {
                tmp.delete();
                throw ce;
            } catch (Exception e) {
                if (written > 0) liveCounter.addAndGet(-written);
                lastErr = lane.name + "：" + e.getMessage();
            } finally {
                if (conn != null) conn.disconnect();
            }
            if (tmp.exists()) tmp.delete();
            if (attempt < retries) {
                double wait = Math.min(35.0, Math.pow(1.6, attempt - 1) * (1.0 + rng.nextDouble() * 0.5));
                sleepCheck(wait, cancelled);
            }
        }
        throw new Exception("分段 " + idx + " 失败：" + lastErr);
    }

    public static String downloadFile(
            Context ctx,
            TaskItem task,
            List<Lane> lanes,
            int connections,
            double chunkMb,
            AtomicBoolean cancelled,
            TaskCallback cb) throws Exception {

        List<Lane> valid = new ArrayList<>();
        Set<Long> totals = new HashSet<>();
        int probeRetries = lanes.size() > 1 ? 3 : 5;
        for (Lane lane : lanes) {
            if (cancelled.get()) throw new CancelledException();
            try {
                long sz = probeLane(lane, probeRetries, cancelled, cb);
                valid.add(lane);
                totals.add(sz);
            } catch (CancelledException ce) {
                throw ce;
            } catch (Exception e) {
                cb.onLog("[probe] " + task.fileName + "/" + lane.name + ": " + e.getMessage());
            }
        }
        if (valid.isEmpty()) throw new Exception("所有线路不可用（412/403）");
        if (totals.size() > 1) throw new Exception("各线路文件大小不一致");
        long total = totals.iterator().next();
        task.totalBytes = total;
        if (total <= 0) {
            task.status = "✅ 完成";
            cb.onTaskUpdate(task);
            return task.displayPath();
        }

        File workDir = new File(ctx.getExternalFilesDir(Environment.DIRECTORY_DOWNLOADS), "parts");
        if (!workDir.exists()) workDir.mkdirs();
        String partPrefix = task.fid + "_" + sanitizeName(task.fileName);

        long chunk = Math.max(1024 * 1024L, (long) (chunkMb * 1024.0 * 1024.0));
        List<long[]> ranges = new ArrayList<>();
        for (long s = 0; s < total; s += chunk) {
            ranges.add(new long[]{s, Math.min(s + chunk, total) - 1});
        }
        int n = ranges.size();
        int fileConns = Math.min(Math.max(1, connections), n);

        task.status = "下载中";
        cb.onTaskUpdate(task);

        AtomicLong liveBytes = new AtomicLong(0);
        AtomicBoolean doneFlag = new AtomicBoolean(false);
        // 350ms 实时瞬时速度刷新线程
        Thread monitor = new Thread(() -> {
            long prev = 0;
            long prevTs = System.nanoTime();
            while (!doneFlag.get() && !cancelled.get()) {
                try { Thread.sleep(350); } catch (InterruptedException ignored) { break; }
                long cur = Math.min(total, liveBytes.get());
                long nowTs = System.nanoTime();
                double dt = Math.max(0.1, (nowTs - prevTs) / 1e9);
                double inst = Math.max(0, cur - prev) / dt;
                prev = cur;
                prevTs = nowTs;
                task.downloadedBytes = cur;
                task.speedBps = task.speedBps <= 0 ? inst : (task.speedBps * 0.5 + inst * 0.5);
                cb.onTaskUpdate(task);
            }
        });
        monitor.start();

        ExecutorService pool = Executors.newFixedThreadPool(fileConns);
        List<Future<Void>> futs = new ArrayList<>();
        try {
            for (int i = 0; i < n; i++) {
                final int idx = i;
                final long s = ranges.get(i)[0];
                final long e = ranges.get(i)[1];
                futs.add(pool.submit((Callable<Void>) () -> {
                    fetchChunk(idx, s, e, workDir, partPrefix, valid, 6, cancelled, liveBytes, cb);
                    return null;
                }));
            }
            for (Future<Void> f : futs) f.get();
        } catch (Exception e) {
            pool.shutdownNow();
            Throwable cause = e.getCause() != null ? e.getCause() : e;
            if (cause instanceof CancelledException) throw (CancelledException) cause;
            throw new Exception(cause.getMessage(), cause);
        } finally {
            doneFlag.set(true);
            monitor.interrupt();
            pool.shutdownNow();
        }

        if (cancelled.get()) throw new CancelledException();
        task.status = "合并中";
        task.speedBps = 0;
        cb.onTaskUpdate(task);

        String saved = mergeToDownloads(ctx, workDir, partPrefix, task.relativeDir, task.fileName, n, total, cancelled);
        for (int i = 0; i < n; i++) {
            new File(workDir, String.format(Locale.US, "%s.part%05d", partPrefix, i)).delete();
        }
        task.downloadedBytes = total;
        task.speedBps = 0;
        task.status = "✅ 完成";
        cb.onTaskUpdate(task);
        cb.onLog("[完成] " + saved + " (" + human(total) + ")");
        return saved;
    }

    private static String mergeToDownloads(
            Context ctx, File workDir, String partPrefix, String relDir, String safeName,
            int n, long expectedTotal, AtomicBoolean cancelled) throws Exception {
        byte[] buf = new byte[1024 * 1024];
        long written = 0;
        String subPath = (relDir == null || relDir.isEmpty())
                ? "QuarkDownloader"
                : ("QuarkDownloader/" + relDir);

        if (Build.VERSION.SDK_INT >= 29) {
            ContentValues cv = new ContentValues();
            cv.put(MediaStore.Downloads.DISPLAY_NAME, safeName);
            cv.put(MediaStore.Downloads.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS + "/" + subPath);
            cv.put(MediaStore.Downloads.IS_PENDING, 1);
            Uri uri = ctx.getContentResolver().insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, cv);
            if (uri == null) throw new Exception("无法在 Download/" + subPath + " 创建文件");
            try (OutputStream os = ctx.getContentResolver().openOutputStream(uri)) {
                if (os == null) throw new Exception("无法打开输出流");
                for (int i = 0; i < n; i++) {
                    if (cancelled.get()) throw new CancelledException();
                    File part = new File(workDir, String.format(Locale.US, "%s.part%05d", partPrefix, i));
                    try (FileInputStream fis = new FileInputStream(part)) {
                        int r;
                        while ((r = fis.read(buf)) != -1) {
                            os.write(buf, 0, r);
                            written += r;
                        }
                    }
                }
            } catch (Exception e) {
                ctx.getContentResolver().delete(uri, null, null);
                throw e;
            }
            if (written != expectedTotal) {
                ctx.getContentResolver().delete(uri, null, null);
                throw new Exception("合并校验失败：" + written + " != " + expectedTotal);
            }
            ContentValues doneCv = new ContentValues();
            doneCv.put(MediaStore.Downloads.IS_PENDING, 0);
            ctx.getContentResolver().update(uri, doneCv, null, null);
            return "Download/" + subPath + "/" + safeName;
        } else {
            File dir = new File(Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS), subPath);
            if (!dir.exists()) dir.mkdirs();
            File tmp = new File(dir, safeName + ".merging");
            File out = new File(dir, safeName);
            try (FileOutputStream fos = new FileOutputStream(tmp)) {
                for (int i = 0; i < n; i++) {
                    if (cancelled.get()) throw new CancelledException();
                    File part = new File(workDir, String.format(Locale.US, "%s.part%05d", partPrefix, i));
                    try (FileInputStream fis = new FileInputStream(part)) {
                        int r;
                        while ((r = fis.read(buf)) != -1) {
                            fos.write(buf, 0, r);
                            written += r;
                        }
                    }
                }
            }
            if (written != expectedTotal) throw new Exception("合并校验失败：" + written + " != " + expectedTotal);
            if (!tmp.renameTo(out)) { out.delete(); tmp.renameTo(out); }
            return out.getAbsolutePath();
        }
    }
}
