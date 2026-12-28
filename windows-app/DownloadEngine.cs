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

public class DownloadTaskItem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public string PwdId { get; set; } = "";
    public string Passcode { get; set; } = "";
    public string PdirFid { get; set; } = "0";
    public string Fid { get; set; } = "";
    public string FileName { get; set; } = "";
    public string RelativePath { get; set; } = ""; // e.g. "DLC/pack.zip"
    public string OutPath { get; set; } = "";
    public long TotalBytes { get; set; }
    public long DownloadedBytes { get; set; }
    public double SpeedBps { get; set; }
    public string Status { get; set; } = "排队中"; // 排队中 / 取直链 / 下载中 / 合并中 / ✅ 完成 / ⏸ 已停止 / ❌ 失败
    public string ErrorMsg { get; set; } = "";
    public CancellationTokenSource? TaskCts { get; set; }
    public bool IsCompleted => Status == "✅ 完成";
    public bool IsRunning => Status is "取直链" or "下载中" or "合并中";
}

public static class DownloadEngine
{
    private static readonly string CurlPath = File.Exists(@"C:\Windows\System32\curl.exe")
        ? @"C:\Windows\System32\curl.exe"
        : "curl.exe";

    public static string HumanSize(double n)
    {
        if (n < 0) n = 0;
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        int i = 0;
        while (n >= 1024 && i < units.Length - 1) { n /= 1024.0; i++; }
        return i == 0 ? $"{(long)n} B" : $"{n:F1} {units[i]}";
    }

    public static string SanitizeSegment(string name)
    {
        name = (name ?? "").Replace('\\', '/').Split('/').Last();
        name = Regex.Replace(name, @"[<>:""/\\|?*\x00-\x1f]", "_").Trim(' ', '.');
        return string.IsNullOrEmpty(name) ? "unnamed" : name;
    }

    /// <summary>
    /// 递归展开选中的文件与文件夹，返回扁平任务清单（保留相对子目录路径）。
    /// </summary>
    public static async Task<(List<DownloadTaskItem> items, string updatedCookie)> ExpandSelectionAsync(
        string cookie,
        string pwdId,
        string passcode,
        string stoken,
        string currentPdirFid,
        List<ShareFileItem> selectedItems,
        string outRootDir,
        Action<string> log,
        CancellationToken ct)
    {
        var result = new List<DownloadTaskItem>();
        string curCookie = cookie;

        async Task WalkFolderAsync(string dirFid, string relPrefix)
        {
            ct.ThrowIfCancellationRequested();
            var (children, ck2) = await QuarkApi.ShareDetailAsync(curCookie, pwdId, stoken, dirFid, ct);
            curCookie = ck2;
            foreach (var child in children)
            {
                ct.ThrowIfCancellationRequested();
                string safe = SanitizeSegment(child.FileName);
                string rel = string.IsNullOrEmpty(relPrefix) ? safe : Path.Combine(relPrefix, safe);
                if (child.IsDir)
                {
                    log($"[扫描目录] 📁 {rel}");
                    await WalkFolderAsync(child.Fid, rel);
                }
                else
                {
                    result.Add(new DownloadTaskItem
                    {
                        PwdId = pwdId,
                        Passcode = passcode,
                        PdirFid = dirFid,
                        Fid = child.Fid,
                        FileName = safe,
                        RelativePath = rel,
                        OutPath = Path.Combine(outRootDir, rel),
                        TotalBytes = child.Size
                    });
                }
            }
        }

        foreach (var item in selectedItems)
        {
            ct.ThrowIfCancellationRequested();
            string safe = SanitizeSegment(item.FileName);
            if (item.IsDir)
            {
                log($"[扫描目录] 📁 {safe}");
                await WalkFolderAsync(item.Fid, safe);
            }
            else
            {
                result.Add(new DownloadTaskItem
                {
                    PwdId = pwdId,
                    Passcode = passcode,
                    PdirFid = currentPdirFid,
                    Fid = item.Fid,
                    FileName = safe,
                    RelativePath = safe,
                    OutPath = Path.Combine(outRootDir, safe),
                    TotalBytes = item.Size
                });
            }
        }

        return (result, curCookie);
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
                if (msg.Length > 140) msg = msg[..140];
                log($"[probe] {lane.Name} HTTP {code}（{attempt}/{retries}）{msg}，{wait:F1}s 后重试");
                await Task.Delay(TimeSpan.FromSeconds(wait), ct);
                continue;
            }
            throw new Exception($"意外响应 HTTP {code}");
        }
        throw new Exception($"探测重试 {retries} 次失败（最后 HTTP {lastCode}）");
    }

    private static async Task<(int idx, long bytes, double dt, bool skipped)> FetchChunkAsync(
        int idx, long start, long end, string outPath, List<DownloadLane> lanes,
        ConcurrentDictionary<int, string> activeTmps,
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
            activeTmps[idx] = tmp;

            try
            {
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
                last = $"{lane.Name} HTTP {code}，{got}/{expected} B";
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
            finally
            {
                activeTmps.TryRemove(idx, out _);
            }

            if (attempt < retries)
            {
                double wait = Math.Min(45.0, Math.Pow(1.6, attempt - 1) * (1 + Random.Shared.NextDouble() * 0.5));
                await Task.Delay(TimeSpan.FromSeconds(wait), ct);
            }
        }
        throw new Exception($"分段 {idx} 失败：{last}");
    }

    /// <summary>
    /// 下载单个文件（支持多线程 Range 分片 + 300ms 实时字节级进度与瞬时速度上报 + 小文件快速直下）。
    /// </summary>
    public static async Task DownloadFileAsync(
        DownloadTaskItem task,
        List<DownloadLane> lanes,
        int connections,
        double chunkMb,
        Action<string> log,
        Action<DownloadTaskItem> onTaskUpdate,
        Action<long> onLiveDeltaBytes,
        CancellationToken ct,
        int retries = 6,
        int timeoutSec = 600)
    {
        string? parentDir = Path.GetDirectoryName(task.OutPath);
        if (!string.IsNullOrEmpty(parentDir)) Directory.CreateDirectory(parentDir);

        // 探测文件大小并筛选可用线路
        var valid = new List<DownloadLane>();
        var totals = new HashSet<long>();
        foreach (var lane in lanes)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                long sz = await ProbeLaneAsync(lane, lanes.Count > 1 ? Math.Min(retries, 3) : retries, log, ct);
                valid.Add(lane);
                totals.Add(sz);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                log($"[probe] {task.FileName} / {lane.Name}: {ex.Message}");
            }
        }
        if (valid.Count == 0)
            throw new Exception("所有线路探测均失败（412/403）");
        if (totals.Count > 1)
            throw new Exception("各线路文件大小不一致");
        long total = totals.First();
        task.TotalBytes = total;

        // 0 字节空文件直接创建完成
        if (total == 0)
        {
            await File.WriteAllBytesAsync(task.OutPath, [], ct);
            task.DownloadedBytes = 0;
            task.SpeedBps = 0;
            task.Status = "✅ 完成";
            onTaskUpdate(task);
            return;
        }

        // 若目标文件已存在且大小完全匹配，直接秒过（断点续传整文件复用）
        if (File.Exists(task.OutPath) && new FileInfo(task.OutPath).Length == total)
        {
            task.DownloadedBytes = total;
            task.SpeedBps = 0;
            task.Status = "✅ 完成";
            log($"[跳过] 已存在完整文件：{task.RelativePath}");
            onTaskUpdate(task);
            return;
        }

        long chunk = Math.Max(1024 * 1024, (long)(chunkMb * 1024 * 1024));
        var ranges = new List<(int idx, long start, long end)>();
        int idxCounter = 0;
        for (long s = 0; s < total; s += chunk)
            ranges.Add((idxCounter++, s, Math.Min(s + chunk, total) - 1));
        int n = ranges.Count;

        // 单段小文件无需开多余线程
        int fileConns = Math.Min(Math.Max(1, connections), n);
        task.Status = "下载中";
        onTaskUpdate(task);

        long completedBytes = 0;
        var activeTmps = new ConcurrentDictionary<int, string>();
        using var innerCts = CancellationTokenSource.CreateLinkedTokenSource(ct);

        // 300ms 实时字节采样器：实时统计所有正在写入的 .tmp 字节，驱动丝滑进度条与瞬时速度！
        long prevLiveTotal = 0;
        var swSample = Stopwatch.StartNew();
        var samplerTask = Task.Run(async () =>
        {
            while (!innerCts.Token.IsCancellationRequested)
            {
                try { await Task.Delay(300, innerCts.Token); }
                catch { break; }
                long inFlight = 0;
                foreach (var kv in activeTmps)
                {
                    try
                    {
                        var fi = new FileInfo(kv.Value);
                        if (fi.Exists) inFlight += fi.Length;
                    }
                    catch { }
                }
                long curTotal = Math.Min(total, Interlocked.Read(ref completedBytes) + inFlight);
                long delta = Math.Max(0, curTotal - prevLiveTotal);
                double dt = Math.Max(0.1, swSample.Elapsed.TotalSeconds);
                swSample.Restart();
                prevLiveTotal = curTotal;

                task.DownloadedBytes = curTotal;
                // 平滑指数移动平均瞬时速度
                double inst = delta / dt;
                task.SpeedBps = task.SpeedBps <= 0 ? inst : (task.SpeedBps * 0.55 + inst * 0.45);
                if (delta > 0) onLiveDeltaBytes(delta);
                onTaskUpdate(task);
            }
        });

        using var sem = new SemaphoreSlim(fileConns);
        var chunkTasks = new List<Task>();
        try
        {
            foreach (var r in ranges)
            {
                await sem.WaitAsync(innerCts.Token);
                chunkTasks.Add(Task.Run(async () =>
                {
                    try
                    {
                        var (_, nbytes, _, _) = await FetchChunkAsync(
                            r.idx, r.start, r.end, task.OutPath, valid, activeTmps, retries, timeoutSec, innerCts.Token);
                        Interlocked.Add(ref completedBytes, nbytes);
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
            await Task.WhenAll(chunkTasks);
        }
        finally
        {
            innerCts.Cancel();
            try { await samplerTask; } catch { }
        }

        ct.ThrowIfCancellationRequested();

        // 只有 1 个分片时直接原子改名，免拷贝合并（小文件极速！）
        if (n == 1)
        {
            string onlyPart = $"{task.OutPath}.part00000";
            if (new FileInfo(onlyPart).Length != total)
                throw new Exception("单段校验大小不符");
            File.Move(onlyPart, task.OutPath, true);
        }
        else
        {
            task.Status = "合并中";
            task.SpeedBps = 0;
            onTaskUpdate(task);

            string merge = task.OutPath + ".merging";
            if (File.Exists(merge)) File.Delete(merge);
            var buf = new byte[4 * 1024 * 1024];
            await using (var fo = new FileStream(merge, FileMode.Create, FileAccess.Write, FileShare.None, buf.Length))
            {
                for (int i = 0; i < n; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    await using var fi = new FileStream($"{task.OutPath}.part{i:D5}", FileMode.Open, FileAccess.Read, FileShare.Read, buf.Length);
                    await fi.CopyToAsync(fo, buf.Length, ct);
                }
            }
            long gotSize = new FileInfo(merge).Length;
            if (gotSize != total)
                throw new Exception($"合并大小校验失败：{gotSize} != {total}");
            File.Move(merge, task.OutPath, true);
            for (int i = 0; i < n; i++)
            {
                try { File.Delete($"{task.OutPath}.part{i:D5}"); } catch { }
            }
        }

        task.DownloadedBytes = total;
        task.SpeedBps = 0;
        task.Status = "✅ 完成";
        onTaskUpdate(task);
        log($"[完成] {task.RelativePath} ({HumanSize(total)})");
    }
}
