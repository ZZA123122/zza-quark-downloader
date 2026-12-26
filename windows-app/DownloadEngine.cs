using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace QuarkPoolDownloader;

public class DownloadLane
{
    public string Name { get; set; } = "";
    public string Url { get; set; } = "";
    public string Cookie { get; set; } = "";
    public string Ua { get; set; } = QuarkApi.ClientUa;
    public string Referer { get; set; } = "https://pan.quark.cn/";
}

public static class DownloadEngine
{
    private static readonly string CurlPath = File.Exists(@"C:\Windows\System32\curl.exe")
        ? @"C:\Windows\System32\curl.exe"
        : "curl.exe";

    public static string HumanSize(double n)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        int i = 0;
        while (n >= 1024 && i < units.Length - 1) { n /= 1024.0; i++; }
        return i == 0 ? $"{(long)n} B" : $"{n:F1} {units[i]}";
    }

    private static async Task<(int exitCode, string stdout, string stderr)> RunCurlAsync(
        IEnumerable<string> args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var psi = new ProcessStartInfo
        {
            FileName = CurlPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        using var proc = new Process { StartInfo = psi };
        proc.Start();
        using var reg = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(true); } catch { }
        });

        var outTask = proc.StandardOutput.ReadToEndAsync();
        var errTask = proc.StandardError.ReadToEndAsync();
        await proc.WaitForExitAsync(ct);
        return (proc.ExitCode, await outTask, await errTask);
    }

    private static List<string> BaseArgs(DownloadLane lane) =>
    [
        "-sS", "-L", "-A", lane.Ua, "-e", lane.Referer, "-H", "Accept: */*", "-b", lane.Cookie
    ];

    public static async Task<(string code, long size, double speed)> MeasureLaneAsync(DownloadLane lane, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var args = BaseArgs(lane);
            args.AddRange(["-r", "0-1048575", "-o", "NUL", "-w", "%{http_code} %{size_download}",
                "--connect-timeout", "15", "--max-time", "12", lane.Url]);
            var (_, stdout, _) = await RunCurlAsync(args, ct);
            var parts = stdout.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string code = parts.Length > 0 ? parts[0] : "0";
            long size = parts.Length > 1 && long.TryParse(parts[1], out var s) ? s : 0;
            return (code, size, size / Math.Max(0.001, sw.Elapsed.TotalSeconds));
        }
        catch (OperationCanceledException) { throw; }
        catch { return ("0", 0, 0); }
    }

    private static async Task<long> ProbeLaneAsync(DownloadLane lane, int retries, Action<string> log, CancellationToken ct)
    {
        int lastCode = 0;
        for (int attempt = 1; attempt <= retries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var args = BaseArgs(lane);
            args.AddRange(["-r", "0-0", "-D", "-", "-o", "NUL", "--connect-timeout", "15", "--max-time", "45", lane.Url]);
            var (_, stdout, stderr) = await RunCurlAsync(args, ct);
            var mStatus = Regex.Match(stdout, @"HTTP/\S+\s+(\d{3})");
            int code = mStatus.Success ? int.Parse(mStatus.Groups[1].Value) : 0;
            lastCode = code;
            if (code == 206)
            {
                var mRange = Regex.Match(stdout, @"content-range:\s*bytes\s+0-0/(\d+)", RegexOptions.IgnoreCase);
                if (!mRange.Success) throw new Exception("返回 206 但缺 Content-Range");
                return long.Parse(mRange.Groups[1].Value);
            }
            if (code is 412 or 403 or 429 or 500 or 502 or 503 or 504 or 0)
            {
                double wait = Math.Min(30.0, Math.Pow(1.6, attempt - 1) * (1 + Random.Shared.NextDouble() * 0.5));
                string msg = code == 0 ? stderr.Trim() : "";
                if (msg.Length > 160) msg = msg[..160];
                log($"[probe] {lane.Name} HTTP {code}（第 {attempt}/{retries} 次）{msg}，{wait:F1}s 后重试");
                await Task.Delay(TimeSpan.FromSeconds(wait), ct);
                continue;
            }
            throw new Exception($"意外响应 HTTP {code}");
        }
        throw new Exception($"重试 {retries} 次仍失败（最后 HTTP {lastCode}）");
    }

    private static async Task<(int idx, long bytes, double dt, bool skipped)> FetchChunkAsync(
        int idx, long start, long end, string outPath, List<DownloadLane> lanes,
        int retries, int timeoutSec, CancellationToken ct)
    {
        string part = $"{outPath}.part{idx:D5}";
        long expected = end - start + 1;
        if (File.Exists(part) && new FileInfo(part).Length == expected)
            return (idx, expected, 0.0, true);

        string last = "";
        for (int attempt = 1; attempt <= retries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var lane = lanes[(idx + attempt - 1) % lanes.Count];
            string tmp = part + ".tmp";
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }

            var args = BaseArgs(lane);
            args.AddRange(["-r", $"{start}-{end}", "-o", tmp, "-w", "%{http_code}",
                "--connect-timeout", "15", "--max-time", timeoutSec.ToString(), lane.Url]);
            var sw = Stopwatch.StartNew();
            var (_, stdout, _) = await RunCurlAsync(args, ct);
            double dt = sw.Elapsed.TotalSeconds;
            string trim = stdout.Trim();
            string code = trim.Length >= 3 ? trim[^3..] : trim;

            bool ok = File.Exists(tmp) && new FileInfo(tmp).Length == expected && code == "206";
            if (ok && expected <= 16384)
            {
                string head = (await File.ReadAllTextAsync(tmp, ct)).ToLowerInvariant();
                if (head.Contains("<!doctype") || head.Contains("412 precondition") || head.Contains("<html"))
                    ok = false;
            }
            if (ok)
            {
                File.Move(tmp, part, true);
                return (idx, expected, dt, false);
            }
            long got = File.Exists(tmp) ? new FileInfo(tmp).Length : 0;
            last = $"{lane.Name} HTTP {code}，{got} 字节（期望 {expected}）";
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            if (attempt < retries)
            {
                double wait = Math.Min(60.0, Math.Pow(1.6, attempt - 1) * (1 + Random.Shared.NextDouble() * 0.5));
                await Task.Delay(TimeSpan.FromSeconds(wait), ct);
            }
        }
        throw new Exception($"分段 {idx} 重试 {retries} 次仍失败：{last}");
    }

    public static async Task RunAsync(
        List<DownloadLane> lanes,
        string outPath,
        int connections,
        double chunkMb,
        Action<string> log,
        Action<double, string> onProgress,
        CancellationToken ct,
        int retries = 6,
        int timeoutSec = 600)
    {
        var valid = new List<DownloadLane>();
        var totals = new HashSet<long>();
        foreach (var lane in lanes)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                long sz = await ProbeLaneAsync(lane, lanes.Count > 1 ? Math.Min(retries, 4) : retries, log, ct);
                valid.Add(lane);
                totals.Add(sz);
                log($"[probe] {lane.Name}: 206 OK，文件大小 {HumanSize(sz)}（{sz} 字节）");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                log($"[probe] {lane.Name}: 不可用 — {ex.Message}");
            }
        }
        if (valid.Count == 0)
            throw new Exception("所有线路都失败（412/403 等），请重新登录账号后再试");
        if (totals.Count > 1)
            throw new Exception("各线路文件大小不一致，不能混拼，停止");
        long total = totals.First();
        if (total <= 0) throw new Exception("文件大小为 0");

        long chunk = Math.Max(1, (long)(chunkMb * 1024 * 1024));
        var ranges = new List<(int idx, long start, long end)>();
        int idxCounter = 0;
        for (long s = 0; s < total; s += chunk)
            ranges.Add((idxCounter++, s, Math.Min(s + chunk, total) - 1));
        int n = ranges.Count;

        log($"[dl] 目标 {HumanSize(total)}，{n} 段 × {chunkMb:G} MiB，{connections} 并发，{valid.Count} 路账号，输出 {outPath}");
        var sw = Stopwatch.StartNew();
        long done = 0;

        using var sem = new SemaphoreSlim(Math.Max(1, connections));
        using var innerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var tasks = new List<Task>();

        foreach (var r in ranges)
        {
            await sem.WaitAsync(innerCts.Token);
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    var (idx, nbytes, dt, skipped) = await FetchChunkAsync(
                        r.idx, r.start, r.end, outPath, valid, retries, timeoutSec, innerCts.Token);
                    long curDone = Interlocked.Add(ref done, nbytes);
                    double el = Math.Max(0.001, sw.Elapsed.TotalSeconds);
                    double pct = curDone * 100.0 / total;
                    double avg = curDone / el;
                    string tag = skipped ? "已存在" : $"{HumanSize(dt > 0 ? nbytes / dt : nbytes)}/s";
                    log($"[dl] {idx + 1}/{n} 段完成 {pct:F1}%  均速 {HumanSize(avg)}/s  本段 {tag}");
                    onProgress(pct, $"{HumanSize(avg)}/s");
                }
                catch
                {
                    innerCts.Cancel();
                    throw;
                }
                finally
                {
                    sem.Release();
                }
            }, innerCts.Token));
        }

        await Task.WhenAll(tasks);
        ct.ThrowIfCancellationRequested();

        log($"[merge] 正在合并 {n} 个分片…");
        string merge = outPath + ".merging";
        if (File.Exists(merge)) File.Delete(merge);
        var buf = new byte[4 * 1024 * 1024];
        await using (var fo = new FileStream(merge, FileMode.Create, FileAccess.Write, FileShare.None, buf.Length))
        {
            for (int i = 0; i < n; i++)
            {
                ct.ThrowIfCancellationRequested();
                await using var fi = new FileStream($"{outPath}.part{i:D5}", FileMode.Open, FileAccess.Read, FileShare.Read, buf.Length);
                await fi.CopyToAsync(fo, buf.Length, ct);
            }
        }
        long gotSize = new FileInfo(merge).Length;
        if (gotSize != total)
            throw new Exception($"合并后大小 {gotSize} != {total}，保留 {merge} 与分片供排查");
        File.Move(merge, outPath, true);
        for (int i = 0; i < n; i++)
        {
            try { File.Delete($"{outPath}.part{i:D5}"); } catch { }
        }
        double totalSec = Math.Max(0.001, sw.Elapsed.TotalSeconds);
        log($"[done] {outPath}  {HumanSize(total)}  用时 {totalSec:F0}s  平均 {HumanSize(total / totalSec)}/s");
        onProgress(100.0, $"平均 {HumanSize(total / totalSec)}/s");
    }
}
