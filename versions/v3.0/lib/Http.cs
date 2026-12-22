using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace TomatoBiquga
{
    /// <summary>
    /// HTTP 取数层。
    ///
    /// 为什么不用 .NET 自带的 HttpClient/WebRequest：
    /// biquga.com 只提供 TLS 1.3 且会拒绝 .NET(Schannel via SslStream) 的握手，
    /// .NET Framework 4.8 与 .NET 10 都试过，一律 “Received an unexpected EOF”。
    /// 而 Windows 自带的 curl.exe（Win10 1803+ 系统内置）能正常访问，
    /// 所以这里用 curl.exe 作为取数后端，工具本身保持免安装、零依赖。
    /// curl 不可用时自动回退到 .NET 原生请求（番茄等站点原生可用）。
    /// </summary>
    public static class Http
    {
        public static string UserAgent =
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

        public static int TimeoutSeconds = 25;
        public static int MaxRetries = 3;
        public static int MinDelayMs = 120;
        public static int MaxDelayMs = 500;

        /// <summary>
        /// HTTP 代理（空 = 不用代理）。直接交给 curl.exe 的 -x，
        /// 所以 http / https / socks5 三种写法都能用，不用自己实现协议。
        /// </summary>
        public static string Proxy = "";

        /// <summary>Cookie 请求头（空 = 不带）。整串原样发送，不做解析。</summary>
        public static string Cookie = "";
        [ThreadStatic] internal static Func<bool> RequestCanceled;

        /// <summary>
        /// 重试退避上限（毫秒）。指数退避 500 → 1000 → 2000…，封顶在这里，
        /// 免得一个站点抽风时把整本书卡死。
        /// </summary>
        public static int MaxBackoffMs = 20000;

        /// <summary>
        /// 触发「冷却」的正文特征（小写匹配）。站点限流时往往**返回 200 但正文
        /// 是一句警告**（见 docs/同类工具调研.md 4.1：有的站并发 1 也会被限流并把
        /// 正文替换成警告语），所以光看状态码不够，还要认这些特征词。
        /// </summary>
        public static string[] RateLimitMarkers = new string[]
        {
            "访问太频繁", "访问过于频繁", "请求过于频繁", "操作太频繁",
            "请稍后重试", "请30秒后", "请稍候再试", "访问速度过快",
            "too many requests", "rate limit",
        };

        private sealed class ThrottleState
        {
            public int Hits;
            public int ConsecutiveOk;
            public DateTime CooldownUntilUtc;
        }

        private static readonly object _throttleLock = new object();
        private static readonly Dictionary<string, ThrottleState> _throttleByHost =
            new Dictionary<string, ThrottleState>(StringComparer.OrdinalIgnoreCase);

        [ThreadStatic] private static int _requestStatusCode;
        [ThreadStatic] private static int _requestRetryAfterSeconds;
        private static int _lastObservedStatusCode;
        private static int _lastObservedRetryAfterSeconds;

        /// <summary>最近一次请求用的是哪个后端（用于日志展示）</summary>
        public static string LastBackend = "";

        /// <summary>当前线程最近一次收到的 HTTP 状态码（0 = 未知/非 HTTP 后端）</summary>
        [ThreadStatic]
        public static int LastStatusCode;

        /// <summary>最近一次 curl 实际执行的参数（诊断用；不含 URL 里的敏感查询串不处理）</summary>
        public static string LastCurlArgs;

        /// <summary>上一次请求的分段耗时（毫秒）。慢的时候用来说清"慢在哪一段"。</summary>
        public static double LastDnsMs, LastConnectMs, LastTlsMs, LastFirstByteMs, LastTotalMs;

        /// <summary>
        /// 慢请求回调（总耗时超过 <see cref="SlowRequestThresholdMs"/> 时调用一次）。
        ///
        /// 为什么要这个钩子：Http 这一层没有日志器，而"哪一章慢、慢在哪"必须进日志
        /// 才可能被用户看到。由下载器（或探针）挂一个 Action 上来即可，不挂就什么都不做。
        /// </summary>
        public static Action<string> SlowRequestLogger;

        /// <summary>超过这个毫秒数才算"慢"（默认 2 秒；实测正常 0.3~0.9 秒）</summary>
        public static int SlowRequestThresholdMs = 2000;

        /// <summary>
        /// 把 curl 的 `-w` 输出拆成阶段耗时。
        /// 格式：`<状态码>|<dns>|<connect>|<appconnect>|<starttransfer>|<total>`
        /// （老 curl 不认这些变量，会原样吐字面量 —— 这时全部按 0 处理，不报错。）
        /// </summary>
        internal static void ParsePhases(string stdout)
        {
            LastDnsMs = LastConnectMs = LastTlsMs = LastFirstByteMs = LastTotalMs = 0;
            try
            {
                if (string.IsNullOrEmpty(stdout)) return;
                string s = stdout.Trim();
                string[] parts = s.Split('|');
                if (parts.Length < 6) return;
                double dns, conn, tls, first, total;
                if (!double.TryParse(parts[1], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out dns)) return;
                if (!double.TryParse(parts[2], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out conn)) return;
                if (!double.TryParse(parts[3], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out tls)) return;
                if (!double.TryParse(parts[4], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out first)) return;
                if (!double.TryParse(parts[5], System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out total)) return;
                LastDnsMs = dns * 1000; LastConnectMs = conn * 1000; LastTlsMs = tls * 1000;
                LastFirstByteMs = first * 1000; LastTotalMs = total * 1000;
            }
            catch { }
        }

        /// <summary>`-w` 输出里"状态码"那一段（`|` 之前）。老格式没有 `|` 就返回整串。</summary>
        internal static string PhasesCodePart(string stdout)
        {
            if (string.IsNullOrEmpty(stdout)) return "";
            int bar = stdout.IndexOf('|');
            return bar > 0 ? stdout.Substring(0, bar) : stdout;
        }

        /// <summary>人话版的阶段耗时，用于日志</summary>
        public static string DescribePhases()
        {
            if (LastTotalMs <= 0) return "";
            return string.Format("DNS {0:F0} / 连接 {1:F0} / TLS {2:F0} / 首字节 {3:F0} / 总 {4:F0} ms",
                LastDnsMs, LastConnectMs, LastTlsMs, LastFirstByteMs, LastTotalMs);
        }

        private static readonly Random Rnd = new Random();

        /// <summary>
        /// Random 不是线程安全的：多个下载线程同时 Rnd.Next() 会让它内部状态坏掉、
        /// 之后**永远返回 0**（.NET Framework 的已知行为），于是"随机间隔"变成固定值、
        /// 抖动退化成 0 —— 并发下载正是最容易踩到它的场景。所有取随机数都走这里。
        /// </summary>
        private static int NextRandom(int maxExclusive)
        {
            lock (Rnd)
                return Rnd.Next(maxExclusive);
        }
        private static string _curlPath;
        private static bool _curlChecked;

        /// <summary>
        /// 应用用户设置里的请求间隔。注意 MinDelayMs 必须 ≥1：
        /// Polite() 里是 Rnd.Next(MaxDelay-MinDelay)，差值为 0 会抛 ArgumentOutOfRange。
        /// </summary>
        public static void Configure(int minDelayMs, int maxDelayMs)
        {
            if (minDelayMs < 1) minDelayMs = 1;
            if (maxDelayMs < minDelayMs) maxDelayMs = minDelayMs;
            MinDelayMs = minDelayMs;
            MaxDelayMs = maxDelayMs;
        }

        /// <summary>
        /// curl.exe 的路径（找不到就是 null，请求会走 .NET 回退）。
        ///
        /// ★ 这里必须"先探好路径、最后才置 _curlChecked"：
        /// 原来的写法是**先置位再探测**，于是并发抓取时（下载/目录页并发）
        /// 只要线程 A 刚置完位就被切走，B~Z 就会看到"已检查过但路径还是 null"，
        /// 直接判定 curl 不可用 → 全部走 .NET 回退；而 biquga 恰恰**拒绝 .NET 的
        /// TLS 握手**，每个请求要白等 25 秒超时才算完 —— 表现就是"并发了反而更慢"。
        /// 这个竞态是并发下载实测抓出来的（6 个线程同时取路径，5 个拿到 null）。
        /// </summary>
        public static string CurlPath
        {
            get
            {
                if (!_curlChecked)
                {
                    lock (CurlLock)
                    {
                        if (!_curlChecked)
                        {
                            string found = null;
                            foreach (var p in new[]
                            {
                                Path.Combine(Environment.SystemDirectory, "curl.exe"),
                                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "curl.exe"),
                            })
                            {
                                if (File.Exists(p)) { found = p; break; }
                            }
                            _curlPath = found;
                            _curlChecked = true;      // ★ 最后才置位：置位就意味着上面的值已经可见
                        }
                    }
                }
                return _curlPath;
            }
        }

        private static readonly object CurlLock = new object();

        public static bool CurlAvailable { get { return CurlPath != null; } }

        // ============================================================
        //  录制 / 回放（照着 Scrapling 的 Development Mode 学的）
        //
        //  为什么需要：调站点规则时必须反复抓真实页面，而站点会限流 ——
        //  实测有一次两个站同时把我拒了（"这两个站现在都在拒我的请求"），
        //  当天就再也验不了任何规则。
        //  录制一次真实响应，之后改解析逻辑用回放反复试，**一次都不用打站点**。
        //
        //  用法（两个都留空 = 正常联网，行为完全不变）：
        //    Http.RecordDir = @"D:\rec";   // 抓到的响应存进去
        //    Http.ReplayDir = @"D:\rec";   // 只读这里，命中就不联网
        //  回放未命中时：默认**回落到真实联网**并记一行日志（宽松模式）——
        //  免得"漏录一个页面"变成"整条流程直接失败"。
        //  SetReplayStrict(true) 可以改成严格模式（未命中就抛错），用于基准测试。
        // ============================================================

        /// <summary>录制目录。空 = 不录制。</summary>
        public static string RecordDir = "";
        /// <summary>回放目录。空 = 不回放（正常联网）。</summary>
        public static string ReplayDir = "";
        /// <summary>回放未命中时是否抛错（默认 false：回落到真实联网）</summary>
        public static bool ReplayStrict;

        /// <summary>本次进程里回放命中的次数（自测/探针用来看回放是否真的生效）</summary>
        public static int ReplayHits { get { return _replayHits; } }
        private static int _replayHits;
        /// <summary>回放未命中的次数</summary>
        public static int ReplayMisses { get { return _replayMisses; } }
        private static int _replayMisses;

        private static readonly object _recLock = new object();

        /// <summary>缓存键：方法 + URL + 请求体 的 SHA-256（前 16 字节，够用且文件名短）</summary>
        internal static string CacheKey(string method, string url, string body)
        {
            string raw = (method ?? "GET") + "\n" + (url ?? "") + "\n" + (body ?? "");
            try
            {
                using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    byte[] h = sha.ComputeHash(Encoding.UTF8.GetBytes(raw));
                    var sb = new StringBuilder(32);
                    for (int i = 0; i < 16; i++) sb.Append(h[i].ToString("x2"));
                    return sb.ToString();
                }
            }
            catch
            {
                // 极端情况下退回一个稳定的弱键（不能因为哈希库出问题就不抓了）
                return (raw.GetHashCode() & 0x7fffffff).ToString("x8");
            }
        }

        /// <summary>
        /// 回放：命中就返回内容（字符串），未命中返回 null。
        /// meta 文件（.meta）第一行是状态码，正文在 .body 里。
        /// </summary>
        internal static byte[] TryReplay(string method, string url, string body)
        {
            if (string.IsNullOrEmpty(ReplayDir)) return null;
            string key = CacheKey(method, url, body);
            string f = Path.Combine(ReplayDir, key + ".body");
            try
            {
                if (File.Exists(f))
                {
                    System.Threading.Interlocked.Increment(ref _replayHits);
                    LastBackend = "回放";
                    SetRequestMetadata(ReadCachedStatus(Path.Combine(ReplayDir, key + ".meta")), 0);
                    return File.ReadAllBytes(f);
                }
            }
            catch { }
            System.Threading.Interlocked.Increment(ref _replayMisses);
            if (ReplayStrict)
                throw new Exception("回放缓存里没有这个请求（严格模式）：" + method + " " + Shorten(url));
            return null;
        }

        private static int ReadCachedStatus(string metaPath)
        {
            try
            {
                if (!File.Exists(metaPath)) return 200;
                string first = File.ReadAllLines(metaPath)[0].Trim();
                int code;
                return int.TryParse(first, out code) ? code : 200;
            }
            catch { return 200; }
        }

        /// <summary>录制：把响应写盘（body + meta）。失败只忽略 —— 录制是辅助功能。</summary>
        internal static void SaveRecord(string method, string url, string body, byte[] data)
        {
            if (string.IsNullOrEmpty(RecordDir) || data == null) return;
            try
            {
                lock (_recLock)
                {
                    if (!Directory.Exists(RecordDir)) Directory.CreateDirectory(RecordDir);
                    string key = CacheKey(method, url, body);
                    string bp = Path.Combine(RecordDir, key + ".body");
                    // 已经录过的不覆盖：同一 URL 第一次的结果才是当时真实看到的
                    if (!File.Exists(bp)) File.WriteAllBytes(bp, data);
                    string mp = Path.Combine(RecordDir, key + ".meta");
                    if (!File.Exists(mp))
                        File.WriteAllText(mp,
                            LastStatusCode + "\n" + (method ?? "GET") + "\n" + (url ?? "") + "\n",
                            new UTF8Encoding(false));
                }
            }
            catch { }
        }

        /// <summary>
        /// 录制一段**已解码的文本**：按 UTF-8 存盘，回放时也按 UTF-8 取回。
        ///
        /// ★ 为什么不存原始字节：原始字节要靠页面里的 charset 才能解回文字，
        ///   而两个站的 charset 声明经常不可靠（实测有声明 gbk 实际 utf-8 的）。
        ///   我们真正要复用的是"解析层看到的那份文本"，直接存 UTF-8 最稳：
        ///   回放时不需要再猜一次编码，也就不会"录的时候正常、回放时乱码"。
        /// </summary>
        internal static void SaveRecordText(string method, string url, string body, string text)
        {
            if (string.IsNullOrEmpty(RecordDir) || text == null) return;
            SaveRecord(method, url, body, Encoding.UTF8.GetBytes(text));
        }

        /// <summary>抓一个页面（自动重试）</summary>
        public static string Get(string url, string referer = null)
        {
            return Request(url, null, referer);
        }

        /// <summary>提交表单</summary>
        public static string Post(string url, string body, string referer = null)
        {
            return Request(url, body, referer);
        }

        /// <summary>
        /// 取 GitHub API 的 JSON（检查更新用）。
        /// 单独开一个方法的原因：api.github.com **会拒绝没有 User-Agent 的请求**（403），
        /// 而且要求 Accept 带上版本号。走普通 Request 的话，用户只要在站点配置里
        /// 把 UA 清空就会莫名其妙 403，排查起来很费劲。
        /// </summary>
        public static string GetForApi(string url)
        {
            Exception last = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (CurlAvailable) return FetchWithCurl(url, null, null, ApiUserAgent, ApiAccept);
                    return FetchWithDotNet(url, null, null, ApiUserAgent, ApiAccept);
                }
                catch (Exception ex)
                {
                    last = ex;
                    if (attempt == 0) Thread.Sleep(500);
                }
            }
            throw new Exception(last == null ? "请求失败" : last.Message);
        }

        private const string ApiUserAgent = "novel-downloader-update-check";
        private const string ApiAccept = "application/vnd.github+json";

        /// <summary>
        /// 带自定义超时的 GET（探测本地服务用，例如 Ollama 的 /api/tags）。
        ///
        /// 为什么单独一个：探测要**快**（3~5 秒就够），而全局 TimeoutSeconds 是给抓书页
        /// 用的（25 秒）。拿 25 秒的超时去问"Ollama 在不在"会让界面白等。
        /// 同样**不重试** —— 探测失败就是不在，重试只是浪费时间。
        /// </summary>
        public static string GetWithTimeout(string url, int timeoutSeconds)
        {
            int oldTimeout = TimeoutSeconds;
            int oldRetries = MaxRetries;
            try
            {
                TimeoutSeconds = Math.Max(1, timeoutSeconds);
                MaxRetries = 1;
                if (CurlAvailable) return FetchWithCurl(url, null, null);
                return FetchWithDotNet(url, null, null);
            }
            finally
            {
                TimeoutSeconds = oldTimeout;
                MaxRetries = oldRetries;
            }
        }

        /// <summary>
        /// 发一个 JSON POST（AI 接口用）。
        ///
        /// 为什么单独开：普通 Post() 硬编码了
        /// `Content-Type: application/x-www-form-urlencoded`，也没有自定义头的口子，
        /// 而 AI 接口（OpenAI 兼容 / Ollama）都要求 JSON body，
        /// 云端还要 `Authorization: Bearer ...`。
        ///
        /// 注意两个后端都要走一遍：这里的 header 参数是给 curl 用的，
        /// .NET 回退那条路也要把同样的头带上，否则一换后端就 401。
        /// </summary>
        public static string PostJson(string url, string jsonBody, Dictionary<string, string> headers,
            int timeoutSeconds = 0)
        {
            int oldTimeout = TimeoutSeconds;
            int oldRetries = MaxRetries;
            try
            {
                // AI 调用常常要几十秒（尤其本地小模型），而且**不要自动重试** ——
                // 重试会让一次慢请求变成三次慢请求，用户会以为程序卡死。
                if (timeoutSeconds > 0) TimeoutSeconds = timeoutSeconds;
                MaxRetries = 1;

                try
                {
                    if (CurlAvailable) return FetchWithCurl(url, jsonBody, null, null, "application/json", headers);
                    return FetchWithDotNet(url, jsonBody, null, null, "application/json", headers);
                }
                catch (Exception ex)
                {
                    // 后端回退：curl 不通时试 .NET（本地 Ollama 有时候 curl 会有代理干扰）
                    if (CurlAvailable)
                    {
                        try { return FetchWithDotNet(url, jsonBody, null, null, "application/json", headers); }
                        catch { }
                    }
                    throw new Exception("AI 接口请求失败：" + ex.Message);
                }
            }
            finally
            {
                TimeoutSeconds = oldTimeout;
                MaxRetries = oldRetries;
            }
        }

        /// <summary>
        /// 抓二进制内容（封面图片用）。
        /// 为什么单独开一个：Request 走的是 Decode()（按 charset 解成字符串），
        /// 图片按那条路会被 UTF-8 解码毁掉字节。
        /// 失败返回 null —— 封面抓不到不该让整本书下载失败。
        /// </summary>
        public static byte[] GetBytes(string url, string referer = null)
        {
            // 回放优先：封面这类二进制同样支持录制/回放
            try
            {
                byte[] cached = TryReplay("GET", url, null);
                if (cached != null && cached.Length > 0) return cached;
            }
            catch (Exception) { throw; }

            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    byte[] data;
                    if (CurlAvailable) data = FetchBytesWithCurl(url, referer);
                    else data = FetchBytesWithDotNet(url, referer);
                    if (data != null && data.Length > 0)
                    {
                        SaveRecord("GET", url, null, data);      // 录制原始字节
                        return data;
                    }
                }
                catch { }
                if (attempt == 0) Thread.Sleep(300);
            }
            return null;
        }

        private static byte[] FetchBytesWithCurl(string url, string referer)
        {
            var tmp = Path.Combine(Path.GetTempPath(), "tb_img_" + Guid.NewGuid().ToString("N") + ".bin");
            try
            {
                var args = new StringBuilder();
                args.Append("-s -L --max-time ").Append(TimeoutSeconds);
                args.Append(" -A \"").Append(UserAgent).Append('"');
                if (!string.IsNullOrEmpty(referer))
                    args.Append(" -H \"Referer: ").Append(referer).Append('"');
                if (!string.IsNullOrEmpty(Cookie))
                    args.Append(" -b \"").Append(Cookie.Replace("\"", "\\\"")).Append('"');
                if (!string.IsNullOrEmpty(Proxy))
                    args.Append(" -x \"").Append(Proxy).Append('"');
                args.Append(" -o \"").Append(tmp).Append('"');
                args.Append(" \"").Append(url).Append('"');

                var psi = new ProcessStartInfo(CurlPath, args.ToString())
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                using (var p = Process.Start(psi))
                {
                    p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    if (!p.WaitForExit((TimeoutSeconds + 15) * 1000))
                    {
                        try { p.Kill(); } catch { }
                        return null;
                    }
                    if (p.ExitCode != 0) return null;
                }
                if (!File.Exists(tmp)) return null;
                return File.ReadAllBytes(tmp);
            }
            catch { return null; }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        private static byte[] FetchBytesWithDotNet(string url, string referer)
        {
            try
            {
                var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
                req.UserAgent = UserAgent;
                req.Timeout = TimeoutSeconds * 1000;
                req.ReadWriteTimeout = TimeoutSeconds * 1000;
                req.KeepAlive = false;
                req.AllowAutoRedirect = true;
                if (!string.IsNullOrEmpty(referer)) req.Referer = referer;
                if (!string.IsNullOrEmpty(Cookie)) req.Headers["Cookie"] = Cookie;
                if (!string.IsNullOrEmpty(Proxy))
                {
                    var pu = ParseHttpProxy(Proxy);
                    if (pu != null) req.Proxy = new System.Net.WebProxy(pu);
                }
                using (var resp = (System.Net.HttpWebResponse)req.GetResponse())
                using (var s = resp.GetResponseStream())
                using (var ms = new MemoryStream())
                {
                    var buf = new byte[16384];
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                    return ms.ToArray();
                }
            }
            catch { return null; }
        }

        private static string Request(string url, string body, string referer)
        {
            // ★ 回放优先：命中就直接用录好的响应，**一个字节都不联网**。
            //   放在重试循环外面：回放要么命中（成功返回），要么未命中（继续联网）。
            //   未命中在宽松模式下**不抛错**，落到下面的真实请求 ——
            //   免得"漏录一个页面"变成"整条流程失败"。
            byte[] replayed = null;
            try { replayed = TryReplay(body == null ? "GET" : "POST", url, body); }
            catch (Exception) { throw; }        // 严格模式：把"缓存里没有"如实抛给调用方
            if (replayed != null)
            {
                // 录制存的是 UTF-8 文本（见 SaveRecordText），所以这里直接按 UTF-8 解，
                // 不再走 Decode() 的 charset 探测 —— 那会再猜一次编码，可能猜错。
                string text = Encoding.UTF8.GetString(replayed);
                if (!string.IsNullOrEmpty(text)) return text;
                // 录制内容解不出文字（空的/坏文件）→ 当未命中，继续联网
            }

            Exception last = null;
            for (int attempt = 0; attempt < MaxRetries; attempt++)
            {
                if (RequestCanceled != null && RequestCanceled()) throw new OperationCanceledException();
                WaitForHost(url, RequestCanceled);
                try
                {
                    // ★ 每轮开始先把状态码清成"未知"。
                    //   否则上一轮留下的状态码会漏到这一轮：比如第 1 次是 502、
                    //   第 2 次其实成功了，判据读到的却还是 502，于是把一个正常响应
                    //   当成错误丢掉。状态码是"逐次"的，不是"粘住"的。
                    SetRequestMetadata(0, 0);

                    string text;
                    if (CurlAvailable)
                    {
                        text = FetchWithCurl(url, body, referer);
                        LastBackend = "curl";
                    }
                    else
                    {
                        text = FetchWithDotNet(url, body, referer);
                        LastBackend = ".NET";
                    }
                    // 状态码先判：429/502/503 是"服务器现在不行"，要退避重试；
                    // ★ 502 是实测加的：笔趣阁的源站会间歇性回 nginx 502
                    //   （实测 20 次里出现过、也出现过连续 502），
                    //   它**不是**限流（别降并发），但确实该重试。
                    int statusCode = CurrentRequestStatusCode;
                    if (IsRetryableStatus(statusCode))
                    {
                        if (IsThrottleStatus(statusCode)) NoteThrottle(url);
                        if (statusCode == 502)
                            throw new TransientStatusException("网关暂时不可用（HTTP 502）");
                        throw new ThrottledException(string.Format("站点限流（HTTP {0}）", statusCode));
                    }
                    if (statusCode == 403)
                    {
                        NoteThrottle(url);
                        throw new ThrottledException("被站点拒绝（HTTP 403，可能需要 Cookie 或代理）");
                    }

                    // 再看正文：限流页常常是 200 + 一句警告
                    if (LooksRateLimited(text))
                    {
                        NoteThrottle(url);
                        throw new ThrottledException(string.Format("站点限流（正文特征是「{0}」）", FirstMarker(text)));
                    }
                    if (string.IsNullOrEmpty(text)) throw new Exception("返回内容为空");

                    NoteSuccess(url);
                    // 录制（只在 RecordDir 非空时生效；失败静默忽略）
                    SaveRecordText(body == null ? "GET" : "POST", url, body, text);
                    return text;
                }
                catch (Exception ex)
                {
                    if (ex is OperationCanceledException || (RequestCanceled != null && RequestCanceled()))
                        throw new OperationCanceledException();
                    if (!(ex is ThrottledException) && !(ex is TransientStatusException))
                    {
                        int failedStatusCode = CurrentRequestStatusCode;
                        if (failedStatusCode == 502)
                            ex = new TransientStatusException("网关暂时不可用（HTTP 502）");
                        else if (failedStatusCode == 403 || IsThrottleStatus(failedStatusCode))
                        {
                            NoteThrottle(url);
                            ex = new ThrottledException(string.Format("站点限流（HTTP {0}）", failedStatusCode));
                        }
                    }
                    last = ex;
                    // curl 失败时尝试原生后端（限流不适用：换后端解决不了限流）
                    //
                    // ★ 但**已知拒绝 .NET 握手的站点**要跳过这次回退：
                    //   biquga 就是（Http.cs 顶部注释写了它只收 TLS 1.3 且会把
                    //   Schannel 的握手拒掉）。对这类站点回退是**稳输**的，
                    //   而且每次要白等满 25 秒超时（TimeOutSeconds），
                    //   再乘上重试次数 —— 一个 502 就能白等一分多钟。
                    //   判据按"主机"记：别的域名没这个毛病，不该被连累。
                    if (CurlAvailable && attempt == 0 && !(ex is ThrottledException)
                        && !(ex is TransientStatusException)
                        && !SchannelRejectedHost(url))
                    {
                        try
                        {
                            var t = FetchWithDotNet(url, body, referer);
                            if (!string.IsNullOrEmpty(t)) { LastBackend = ".NET(回退)"; return t; }
                        }
                        catch (Exception ex2)
                        {
                            if (ex2 is OperationCanceledException || (RequestCanceled != null && RequestCanceled())) throw new OperationCanceledException();
                            // ★ 这里必须**保留原来的 curl 错误**，不能只用 ex2 覆盖。
                            // curl 的失败原因是有诊断价值的（退出码 → TLS/DNS/超时），
                            // 而 .NET 回退失败往往只是一句笼统的"连接被意外关闭"。
                            // 早先直接 last = ex2，结果站点探活只能报出"请求失败"，
                            // 完全帮不到用户。现在两个都留着。
                            last = new Exception(ex.Message + "；换用内置 .NET 请求也失败：" + ex2.Message);
                            NoteSchannelRejected(url, ex2.Message);
                        }
                    }
                    if (attempt < MaxRetries - 1) SleepBackoff(attempt, ex is ThrottledException);

                    // ★ 限流**最多等一次就放弃**（不再连睡 3 轮）。
                    //
                    //   以前"限流也重试 3 次"：2 秒 + 4 秒 + 8 秒（限流起点就是 2 秒，
                    //   有 Retry-After 时更长，上限 20 秒）—— 一章最坏睡 14~40 秒。
                    //   而批量抓取一次 32 章，一批撞上限流就把整批拖成几分钟。
                    //   用户看到的就是"**有时候突然特别慢**"（实测计时也印证：
                    //   https 站单章 0.65~0.9 秒里有 0.3~0.6 秒是 TLS 握手，
                    //   再加上限流退避，慢得莫名其妙）。
                    //
                    //   为什么"快放弃"更好：
                    //     · 站点限流时原地重试正是它想惩罚的行为（这条早就写在 SleepBackoff 注释里）；
                    //     · 降并发已经由 AdaptiveWorkers 负责（限流计数会让后续批次变窄）；
                    //     · 这一章进"缺失章节报告"，用户点「补齐缺章」就能补回来 ——
                    //       比让整批慢 10 倍划算得多。
                    if (ex is ThrottledException)
                    {
                        last = ex;
                        break;
                    }

                    // ★ 超时不重试：重试一个已经超时的站点 = 再等一个超时。
                    //   30 秒 × 3 次 = 90 秒白等（用户看到的就是"卡住然后弹窗"）。
                    if (ex is TimeoutLikeException)
                    {
                        last = ex;
                        break;
                    }
                }
            }
            // ★ 超时不再报"已重试 N 次"——那会误导用户以为程序很努力，
            //   其实是白等了 N 个超时周期。如实说清楚。
            string reason = last == null ? "未知错误" : last.Message;
            if (last is TimeoutLikeException)
                throw new Exception(Shorten(url) + "\n  " + reason);
            throw new Exception(string.Format("请求失败（已重试 {0} 次）：{1}\n  {2}",
                MaxRetries, Shorten(url), reason));
        }

        // ---------------------------------------------------------- 退避与限速自适应

        /// <summary>
        /// curl 非零退出码 → 人话异常。
        ///
        /// ★ 为什么需要：用户报过一个弹窗，上面写着
        ///   「请求失败（已重试 3 次）：https://www.biquga.com/search.html curl 退出码 28」。
        ///   "退出码 28" 对用户毫无意义 —— 那是 curl 的 `OPERATION TIMEDOUT`，
        ///   真实含义是**站点在超时时间内没有响应**（笔趣阁 PC 版实测单次 4.7~13 秒，
        ///   慢的时候直接超 30 秒）。
        ///
        /// ★ 超时**不重试**：重试一个已经超时的站点，等于再等一个超时 ——
        ///   30 秒 × 3 次 = 90 秒白等，然后才弹窗。用户体感就是"卡死"。
        ///   所以超时直接失败，由调用方决定要不要换个源。
        /// </summary>
        internal static Exception CurlFailure(int exitCode, string stderr)
        {
            string detail = string.IsNullOrEmpty(stderr) ? "" : "：" + stderr.Trim();
            switch (exitCode)
            {
                case 28:
                    return new TimeoutLikeException(
                        "请求超时 —— 站点在 " + TimeoutSeconds + " 秒内没有响应（站点太慢或网络不通）" + detail);
                case 6:
                    return new Exception("域名解析失败（DNS 查不到这个站）" + detail);
                case 7:
                    return new Exception("连不上站点（连接被拒绝/被墙）" + detail);
                case 35:
                    return new Exception("TLS 握手失败（站点可能只收特定 TLS 版本）" + detail);
                case 56:
                    return new Exception("接收数据中断（连接被重置）" + detail);
                default:
                    return new Exception("请求失败（curl 退出码 " + exitCode + "）" + detail);
            }
        }

        /// <summary>"超时"这一类失败：**不值得重试**（重试只是再等一次超时）。</summary>
        public class TimeoutLikeException : Exception
        {
            public TimeoutLikeException(string msg) : base(msg) { }
        }

        /// <summary>站点限流专用异常：让调用方能区分「限流」和「网络坏了」。</summary>
        public class ThrottledException : Exception
        {
            public ThrottledException(string msg) : base(msg) { }
        }

        private class TransientStatusException : Exception
        {
            public TransientStatusException(string msg) : base(msg) { }
        }

        /// <summary>
        /// 这个状态码是不是"服务器现在不行，值得退避重试"。
        ///
        /// · 429 太频繁 —— 站点明确要求慢下来
        /// · 502 网关错误 —— 实测笔趣阁源站会间歇性回这个（nginx 502）
        /// · 503 服务不可用 —— 通常是临时过载
        ///
        /// **403 故意不算**：那是"站点不让你来"（要 Cookie / 要代理），
        /// 重试只会白等，而且会被当成攻击。它走 ThrottledException 那条路。
        /// 做成独立方法是为了能离线单测 —— 这个判据以前只在真实网络下才走到。
        /// </summary>
        internal static bool IsRetryableStatus(int code)
        {
            return code == 429 || code == 502 || code == 503;
        }

        internal static bool IsThrottleStatus(int code)
        {
            return code == 403 || code == 429 || code == 503;
        }

        /// <summary>
        /// 已知会拒绝 .NET(Schannel) TLS 握手的主机。
        ///
        /// 为什么要记：`FetchWithDotNet` 回退对这类站点是**稳输**的，
        /// 而且每次要等满 25 秒超时。实测 biquga 就是这样 ——
        /// 一个 502 触发的回退，白等 25 秒，再乘 3 次重试。
        /// 按主机记，别的域名不受影响。
        /// </summary>
        private static readonly HashSet<string> _schannelRejected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly object _schannelLock = new object();

        private static bool SchannelRejectedHost(string url)
        {
            string host = HostOf(url);
            if (host == null) return false;
            lock (_schannelLock) return _schannelRejected.Contains(host);
        }

        /// <summary>
        /// 记下"这个主机的 .NET 回退也失败了"，下次就别再试。
        /// 只在错误信息确实指向 TLS/协议层时才记 —— 普通超时不该被当成
        /// "永远别用 .NET"，那会让回退机制彻底失效。
        /// </summary>
        private static void NoteSchannelRejected(string url, string err)
        {
            if (string.IsNullOrEmpty(err)) return;
            string e = err.ToLowerInvariant();
            bool tlsLike = e.Contains("handshake") || e.Contains("schannel") || e.Contains("ssl")
                        || e.Contains("tls") || e.Contains("eof") || e.Contains("protocol");
            if (!tlsLike) return;
            string host = HostOf(url);
            if (host == null) return;
            lock (_schannelLock) _schannelRejected.Add(host);
        }

        /// <summary>仅供离线单测：把一个主机标记成"拒绝 Schannel"</summary>
        internal static void NoteSchannelRejectedForTest(string url, string err)
        {
            NoteSchannelRejected(url, err);
        }

        /// <summary>仅供离线单测：查询某个主机是否已被标记</summary>
        internal static bool SchannelRejectedForTest(string url)
        {
            return SchannelRejectedHost(url);
        }

        private static string HostOf(string url)
        {
            try
            {
                if (string.IsNullOrEmpty(url)) return null;
                var u = new Uri(url, UriKind.Absolute);
                return u.Host;
            }
            catch { return null; }
        }

        /// <summary>
        /// 指数退避 + 抖动。限流场景退避更狠（起点 2 秒），因为「立刻重试」
        /// 正是站点想惩罚的行为。
        /// 固定 500ms 重试对限流完全无效 —— 这是本轮改动的主要动机。
        ///
        /// ★ 站点给了 `Retry-After` 就**听它的**（照 Scrapling 的 AutoThrottle）：
        ///   以前我们完全无视这个头，一律按 2s/4s/8s 指数退避 ——
        ///   站点说"120 秒后再来"，我们 2 秒就砸回去，于是被罚到更狠（限流升级）。
        ///   现在优先用它的秒数，但**上限仍是 MaxBackoffMs**：
        ///   真遇到"等一小时"就别干等了，让上层把并发降下来更重要。
        /// </summary>
        private static void SleepBackoff(int attempt, bool throttled)
        {
            long ms;
            int ra = throttled ? CurrentRequestRetryAfterSeconds : 0;
            if (ra > 0)
            {
                ms = (long)Math.Min(ra, MaxBackoffMs / 1000) * 1000L;
                if (ms < 1000) ms = 1000;
            }
            else
            {
                ms = throttled ? 2000L << attempt : 500L << attempt;
                if (ms > MaxBackoffMs) ms = MaxBackoffMs;
            }
            // 抖动：避免多个并发线程退避后同时回来（惊群）
            ms += NextRandom((int)Math.Max(1, ms / 4));
            long remaining = Math.Min(ms, int.MaxValue);
            while (remaining > 0)
            {
                if (RequestCanceled != null && RequestCanceled()) throw new OperationCanceledException();
                int step = (int)Math.Min(50, remaining);
                Thread.Sleep(step);
                remaining -= step;
            }
        }

        /// <summary>
        /// 解析 `Retry-After`：既可能是秒数（"120"），也可能是 HTTP 日期
        /// （"Wed, 21 Oct 2015 07:28:00 GMT"，RFC 7231 允许两种）。
        /// 解析不出就返回 0（= 没有这个头，走默认指数退避）。
        /// 纯函数，便于离线断言。
        /// </summary>
        internal static int ParseRetryAfter(string value)
        {
            if (string.IsNullOrEmpty(value)) return 0;
            string v = value.Trim();
            if (v.Length == 0) return 0;

            // 形式一：纯秒数（可能有前导 0 / 空白）
            int sec;
            if (int.TryParse(v, System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out sec))
                return sec < 0 ? 0 : sec;

            // 形式二：HTTP 日期 → 算到现在的秒数
            DateTime when;
            if (DateTime.TryParse(v, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal |
                    System.Globalization.DateTimeStyles.AssumeUniversal, out when))
            {
                double d = (when.ToUniversalTime() - DateTime.UtcNow).TotalSeconds;
                if (d <= 0) return 0;                 // 已经过期 = 立刻可重试
                if (d > 86400) d = 86400;             // 荒谬的大值直接夹住
                return (int)Math.Ceiling(d);
            }
            return 0;
        }

        /// <summary>
        /// 从响应头里取 `Retry-After`（大小写不敏感，允许 "Retry-After: 120" 这种）。
        /// 找不到返回 0。
        /// </summary>
        internal static int ExtractRetryAfter(string headerText)
        {
            if (string.IsNullOrEmpty(headerText)) return 0;
            foreach (string raw in headerText.Split('\n'))
            {
                string line = raw.Trim();
                int colon = line.IndexOf(':');
                if (colon <= 0) continue;
                string name = line.Substring(0, colon).Trim();
                if (!string.Equals(name, "Retry-After", StringComparison.OrdinalIgnoreCase)) continue;
                return ParseRetryAfter(line.Substring(colon + 1));
            }
            return 0;
        }

        /// <summary>正文是否像限流页。只匹配短文本，避免把小说正文误判。</summary>
        private static bool LooksRateLimited(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length > 2000) return false;
            var low = text.ToLowerInvariant();
            foreach (var m in RateLimitMarkers)
            {
                if (!string.IsNullOrEmpty(m) && low.IndexOf(m.ToLowerInvariant(), StringComparison.Ordinal) >= 0)
                    return true;
            }
            return false;
        }

        /// <summary>找出命中的那个特征词（给日志用，让用户知道发生了什么）</summary>
        private static string FirstMarker(string text)
        {
            var low = text.ToLowerInvariant();
            foreach (var m in RateLimitMarkers)
            {
                if (!string.IsNullOrEmpty(m) && low.IndexOf(m.ToLowerInvariant(), StringComparison.Ordinal) >= 0)
                    return m;
            }
            return "未知";
        }

        internal static void NoteThrottle()
        {
            NoteThrottle(null);
        }

        internal static void NoteThrottle(string url)
        {
            lock (_throttleLock)
            {
                var state = StateForHost(url, true);
                if (state.Hits < 1000) state.Hits++;
                state.ConsecutiveOk = 0;
                int seconds = CurrentRequestRetryAfterSeconds;
                if (seconds > 0)
                {
                    var until = DateTime.UtcNow.AddSeconds(Math.Min(seconds, 86400));
                    if (until > state.CooldownUntilUtc) state.CooldownUntilUtc = until;
                }
            }
        }

        internal static void WaitForHost(string url, Func<bool> canceled)
        {
            while (true)
            {
                if (canceled != null && canceled()) throw new OperationCanceledException();
                double remaining;
                lock (_throttleLock)
                {
                    var state = StateForHost(url, false);
                    remaining = state == null ? 0 : (state.CooldownUntilUtc - DateTime.UtcNow).TotalMilliseconds;
                }
                if (remaining <= 0) return;
                Thread.Sleep((int)Math.Max(1, Math.Min(remaining, 50)));
            }
        }

        /// <summary>
        /// 成功一次。**加迟滞**（照 Scrapling 的 AutoThrottle）：
        /// 连续成功 <see cref="RecoverAfterSuccesses"/> 次才把限流计数减 1。
        ///
        /// ★ 原来是一成功就减 1 —— 于是并发数在两个值之间**来回抖**：
        ///   限流→降、成功→升、再限流→再降…… 而站点看到的是"这个 IP 一直在试探"，
        ///   反而更容易被升级限制。加迟滞之后，只有"确实稳定下来了"才恢复。
        /// </summary>
        internal static void NoteSuccess()
        {
            NoteSuccess(null);
        }

        internal static void NoteSuccess(string url)
        {
            lock (_throttleLock)
            {
                var state = StateForHost(url, false);
                if (state == null || state.Hits <= 0) return;
                state.ConsecutiveOk++;
                if (state.ConsecutiveOk < RecoverAfterSuccesses) return;
                state.ConsecutiveOk = 0;
                state.Hits--;
            }
        }

        /// <summary>连续成功多少次才允许把并发恢复一档（迟滞阈值）</summary>
        internal const int RecoverAfterSuccesses = 5;

        /// <summary>当前线程上一次响应里的 Retry-After 秒数（0 = 没有）</summary>
        [ThreadStatic]
        public static int LastRetryAfterSeconds;

        public static int LastObservedStatusCode
        {
            get { return System.Threading.Interlocked.CompareExchange(ref _lastObservedStatusCode, 0, 0); }
        }

        public static int LastObservedRetryAfterSeconds
        {
            get { return System.Threading.Interlocked.CompareExchange(ref _lastObservedRetryAfterSeconds, 0, 0); }
        }

        internal static int CurrentRequestStatusCode { get { return _requestStatusCode; } }
        internal static int CurrentRequestRetryAfterSeconds { get { return _requestRetryAfterSeconds; } }

        internal static void SetRequestMetadata(int statusCode, int retryAfterSeconds)
        {
            _requestStatusCode = statusCode;
            _requestRetryAfterSeconds = retryAfterSeconds;
            LastStatusCode = statusCode;
            LastRetryAfterSeconds = retryAfterSeconds;
            System.Threading.Interlocked.Exchange(ref _lastObservedStatusCode, statusCode);
            System.Threading.Interlocked.Exchange(ref _lastObservedRetryAfterSeconds, retryAfterSeconds);
        }

        /// <summary>各主机当前的限流档位总和（用于诊断）。</summary>
        public static int ThrottleHits
        {
            get
            {
                lock (_throttleLock)
                {
                    int total = 0;
                    foreach (var state in _throttleByHost.Values) total += state.Hits;
                    return total;
                }
            }
        }

        /// <summary>清空所有站点的限流状态；下载任务之间会自动保留并按域名隔离。</summary>
        public static void ResetThrottle()
        {
            lock (_throttleLock) _throttleByHost.Clear();
            SetRequestMetadata(0, 0);
        }

        private static ThrottleState StateForHost(string url, bool create)
        {
            string key = HostKey(url);
            ThrottleState state;
            if (_throttleByHost.TryGetValue(key, out state)) return state;
            if (!create) return null;
            state = new ThrottleState();
            _throttleByHost[key] = state;
            return state;
        }

        private static string HostKey(string url)
        {
            try { return new Uri(url, UriKind.Absolute).Host; }
            catch { return "(unknown)"; }
        }

        /// <summary>
        /// 按限流情况收缩并发：每命中 2 次限流减 1 线程，最低降到 1。
        /// 站点被限流时「降并发」比「加重试」有用得多。
        /// </summary>
        public static int AdaptiveWorkers(int configured)
        {
            return AdaptiveWorkers(configured, null);
        }

        /// <summary>按目标主机的限流状态收缩并发，其他站点保持原速度。</summary>
        public static int AdaptiveWorkers(int configured, string url)
        {
            int hits;
            lock (_throttleLock)
            {
                var state = StateForHost(url, false);
                hits = state == null ? 0 : state.Hits;
            }
            int w = configured - (hits / 2);
            if (w < 1) w = 1;
            if (w > configured) w = configured;
            return w;
        }

        // ---------------------------------------------------------- curl 后端

        private static string FetchWithCurl(string url, string body, string referer,
            string userAgent = null, string accept = null,
            Dictionary<string, string> extraHeaders = null)
        {
            var tmp = Path.Combine(Path.GetTempPath(), "tb_" + Guid.NewGuid().ToString("N") + ".html");
            try
            {
                var args = new StringBuilder();
                args.Append("-s -L --max-time ").Append(TimeoutSeconds);
                args.Append(" --compressed");
                args.Append(" -A \"").Append(string.IsNullOrEmpty(userAgent) ? UserAgent : userAgent).Append('"');
                args.Append(" -H \"Accept-Language: zh-CN,zh;q=0.9\"");
                if (!string.IsNullOrEmpty(accept))
                    args.Append(" -H \"Accept: ").Append(accept).Append('"');
                if (!string.IsNullOrEmpty(referer))
                    args.Append(" -H \"Referer: ").Append(referer).Append('"');
                if (!string.IsNullOrEmpty(Cookie))
                    args.Append(" -b \"").Append(Cookie.Replace("\"", "\\\"")).Append('"');
                if (!string.IsNullOrEmpty(Proxy))
                    args.Append(" -x \"").Append(Proxy).Append('"');
                // 自定义头（AI 接口的 Authorization 等）
                bool jsonBody = false;
                if (extraHeaders != null)
                {
                    foreach (var kv in extraHeaders)
                    {
                        if (string.IsNullOrEmpty(kv.Key)) continue;
                        if (string.Equals(kv.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                        {
                            jsonBody = kv.Value != null &&
                                       kv.Value.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0;
                            continue;   // Content-Type 交给下面 body 分支统一处理
                        }
                        args.Append(" -H \"").Append(kv.Key).Append(": ")
                            .Append((kv.Value ?? "").Replace("\"", "\\\"")).Append('"');
                    }
                }
                if (body != null)
                {
                    args.Append(" -X POST -H \"Content-Type: ")
                        .Append(jsonBody ? "application/json" : "application/x-www-form-urlencoded")
                        .Append('"');
                    args.Append(" --data-binary \"").Append(body.Replace("\"", "\\\"")).Append('"');
                }
                args.Append(" -o \"").Append(tmp).Append('"');
                // ★ 响应头也存一份：要读 `Retry-After`（站点让你等多久）。
                //   以前完全不读这个头，一律按 2s/4s/8s 指数退避 ——
                //   站点说"120 秒后再来"，我们 2 秒就砸回去，于是被罚得更狠。
                string hdr = tmp + ".hdr";
                args.Append(" -D \"").Append(hdr).Append('"');
                // 状态码走 -w（curl 把它写到 stdout），响应体走 -o（写进文件）。
                // ★ 绝不可以用 `> 文件` 这种 shell 重定向：UseShellExecute=false 时
                //   ProcessStartInfo 是**直接启动 curl.exe**，不经过 cmd.exe，
                //   `>` 会被当成 curl 的参数 → curl 退出码 3（URL 格式错误），
                //   所有请求全部失败。这个错犯过一次，被联网实测抓出来（见 docs）。
                LastCurlArgs = args.ToString();
                // ★ 顺带把**分段计时**也带回来：慢的时候能说清慢在 DNS / 连接 / TLS /
                //   首字节 / 传输哪一段，而不是只报一个总数。用 `|` 分隔，状态码仍在最前面，
                //   所以 ParseHttpCode 的"取最后一段数字"逻辑不受影响（见下面的拆分）。
                args.Append(" -w \"%{http_code}|%{time_namelookup}|%{time_connect}|%{time_appconnect}|%{time_starttransfer}|%{time_total}\"");
                args.Append(" \"").Append(url).Append('"');

                var psi = new ProcessStartInfo(CurlPath, args.ToString())
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                };
                var output = new StringBuilder();
                var outputGate = new object();
                int processCode = HttpBatch.RunProcess(psi.FileName, psi.Arguments,
                    (int)Math.Min(int.MaxValue, ((long)Math.Max(1, TimeoutSeconds) + 15) * 1000),
                    RequestCanceled, delegate(string line) { lock (outputGate) output.Append(line); }, false);
                if (RequestCanceled != null && RequestCanceled()) throw new OperationCanceledException();
                if (processCode != 0) throw CurlFailure(processCode, "");
                string stdout = output.ToString();

                if (!File.Exists(tmp)) throw new Exception("curl 没有产生输出文件");
                ParsePhases(stdout);            // 先拆阶段计时（同时把状态码算出来）
                int statusCode = ParseHttpCode(PhasesCodePart(stdout));

                // ★ 慢请求：主动记一行"慢在哪一段"。
                //   没有这一行，用户只能说"有时候很慢"，我只能靠手工 curl 复盘（这次就是这么查的）。
                //   回调由上层挂（下载器挂到界面日志），Http 自己不依赖 UI。
                if (LastTotalMs >= SlowRequestThresholdMs && SlowRequestLogger != null)
                {
                    try { SlowRequestLogger(Shorten(url) + " —— " + DescribePhases()); }
                    catch { }
                }
                // 读响应头里的 Retry-After（读不到就保持 0）
                int retryAfterSeconds = 0;
                try
                {
                    if (File.Exists(hdr))
                        retryAfterSeconds = ExtractRetryAfter(File.ReadAllText(hdr));
                }
                catch { }
                SetRequestMetadata(statusCode, retryAfterSeconds);
                var bytes = File.ReadAllBytes(tmp);
                if (bytes.Length == 0) throw new Exception("curl 返回空内容");
                return Decode(bytes);
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                try { if (File.Exists(tmp + ".hdr")) File.Delete(tmp + ".hdr"); } catch { }
            }
        }

        /// <summary>
        /// 从 curl 的 stdout 里解出 HTTP 状态码。
        ///
        /// curl 的 `-w "%{http_code}"` 把状态码写到 stdout，响应体则由 `-o` 写进文件，
        /// 所以正常情况下 stdout 就是裸的 "200"。
        /// 但要容忍两种意外（都实测见过）：
        ///   · 跟随重定向时可能出现多段数字，例如 "200000000" —— 取**最后一段**三位数；
        ///   · 老 curl 不认 %{http_code} 时会原样吐出字面量，这时按"未知(0)"处理。
        /// 解不出来一律返回 0（未知），绝不因为状态码解析失败就让请求失败 ——
        /// 状态码只是"锦上添花"的判断依据，正文才是结果。
        /// </summary>
        internal static int ParseHttpCode(string stdout)
        {
            if (string.IsNullOrEmpty(stdout)) return 0;
            var s = stdout.Trim();
            if (s.Length == 0) return 0;

            // 从右往左找第一段连续数字，取它最后三位（重定向链会拼在一起）
            int end = -1;
            for (int i = s.Length - 1; i >= 0; i--)
                if (char.IsDigit(s[i])) { end = i; break; }
            if (end < 0) return 0;
            int start = end;
            while (start > 0 && char.IsDigit(s[start - 1])) start--;

            var run = s.Substring(start, end - start + 1);
            // 三段以上的数字串（重定向拼接）：取最后三位
            if (run.Length > 3) run = run.Substring(run.Length - 3);

            int code;
            if (int.TryParse(run, out code) && code >= 100 && code < 600) return code;
            return 0;
        }

        // ---------------------------------------------------------- 原生后端

        private static string FetchWithDotNet(string url, string body, string referer,
            string userAgent = null, string accept = null,
            Dictionary<string, string> extraHeaders = null)
        {
            SetRequestMetadata(0, 0);
            var req = (System.Net.HttpWebRequest)System.Net.WebRequest.Create(url);
            req.Method = body == null ? "GET" : "POST";
            req.UserAgent = string.IsNullOrEmpty(userAgent) ? UserAgent : userAgent;
            req.Timeout = TimeoutSeconds * 1000;
            req.ReadWriteTimeout = TimeoutSeconds * 1000;
            req.AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate;
            req.Accept = string.IsNullOrEmpty(accept)
                ? "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8"
                : accept;
            req.Headers["Accept-Language"] = "zh-CN,zh;q=0.9";
            req.KeepAlive = false;
            req.AllowAutoRedirect = true;
            if (!string.IsNullOrEmpty(referer)) req.Referer = referer;
            if (!string.IsNullOrEmpty(Cookie)) req.Headers["Cookie"] = Cookie;

            // 自定义头（AI 接口的 Authorization 等）
            bool jsonBody = false;
            if (extraHeaders != null)
            {
                foreach (var kv in extraHeaders)
                {
                    if (string.IsNullOrEmpty(kv.Key)) continue;
                    if (string.Equals(kv.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                    {
                        jsonBody = kv.Value != null &&
                                   kv.Value.IndexOf("json", StringComparison.OrdinalIgnoreCase) >= 0;
                        continue;   // 交给下面的 body 分支
                    }
                    try { req.Headers[kv.Key] = kv.Value ?? ""; }
                    catch { /* 受限头（如 Host）设不进去就跳过，不能让整次请求失败 */ }
                }
            }

            // 代理：http/https 走 WebProxy；socks 只有 curl 后端支持（.NET 4.8 原生不支持
            // SOCKS），这种情况下静默忽略，由 curl 后端承担 —— 不要在这里抛异常，
            // 否则用户开了 SOCKS 代理反而连直连都用不了。
            if (!string.IsNullOrEmpty(Proxy))
            {
                var pu = ParseHttpProxy(Proxy);
                if (pu != null) req.Proxy = new System.Net.WebProxy(pu);
            }

            // Capture the worker's thread-local predicate before entering the timer callback.
            var canceled = RequestCanceled;
            if (canceled != null && canceled()) throw new OperationCanceledException();
            using (var cancelWatch = canceled == null ? null : new System.Threading.Timer(delegate(object unused) {
                if (canceled()) req.Abort();
            }, null, 50, 50))
            {
            if (body != null)
            {
                var b = Encoding.UTF8.GetBytes(body);
                req.ContentType = jsonBody
                    ? "application/json; charset=UTF-8"
                    : "application/x-www-form-urlencoded; charset=UTF-8";
                req.ContentLength = b.Length;
                using (var s = req.GetRequestStream()) s.Write(b, 0, b.Length);
            }
            try
            {
                using (var resp = (System.Net.HttpWebResponse)req.GetResponse())
                using (var s = resp.GetResponseStream())
                using (var ms = new MemoryStream())
                {
                    SetRequestMetadata((int)resp.StatusCode,
                        ParseRetryAfter(resp.Headers[System.Net.HttpResponseHeader.RetryAfter]));
                    var buf = new byte[16384];
                    int n;
                    while ((n = s.Read(buf, 0, buf.Length)) > 0) ms.Write(buf, 0, n);
                    return Decode(ms.ToArray(), resp.ContentType);
                }
            }
            catch (System.Net.WebException we)
            {
                if (canceled != null && canceled()) throw new OperationCanceledException();
                // 4xx/5xx 在 .NET 里是异常，但状态码是有价值的信息（429/503 要冷却）
                var hr = we.Response as System.Net.HttpWebResponse;
                if (hr != null)
                    SetRequestMetadata((int)hr.StatusCode,
                        ParseRetryAfter(hr.Headers[System.Net.HttpResponseHeader.RetryAfter]));
                throw;
            }
            }
        }

        /// <summary>
        /// 把用户填的代理串转成 WebProxy。只接受 http/https —— SOCKS 交给 curl。
        /// 支持 "127.0.0.1:7890" 这种不带协议的简写（按 http 处理）。
        /// </summary>
        private static Uri ParseHttpProxy(string proxy)
        {
            try
            {
                var s = proxy.Trim();
                if (s.IndexOf("://", StringComparison.Ordinal) < 0) s = "http://" + s;
                if (s.StartsWith("socks", StringComparison.OrdinalIgnoreCase)) return null;
                var u = new Uri(s);
                if (u.Scheme != "http" && u.Scheme != "https") return null;
                return u;
            }
            catch { return null; }
        }

        // ---------------------------------------------------------- 编码

        internal static string ObserveBatchResponse(string url, int status, int retryAfter, int exitCode, string text)
        {
            SetRequestMetadata(status, retryAfter);
            if (status == 403 || IsThrottleStatus(status) || LooksRateLimited(text))
            {
                NoteThrottle(url);
                return "站点限流或拒绝访问（HTTP " + status + "）";
            }
            if (exitCode != 0) return "传输未完整结束（curl " + exitCode + "）";
            if (status < 200 || status >= 300) return "HTTP " + status;
            if (string.IsNullOrEmpty(text)) return "返回内容为空";
            NoteSuccess(url);
            return null;
        }

        internal static string Decode(byte[] raw, string contentType = null)
        {
            string enc = null;
            if (!string.IsNullOrEmpty(contentType))
            {
                var m = Regex.Match(contentType, @"charset=([\w\-]+)", RegexOptions.IgnoreCase);
                if (m.Success) enc = m.Groups[1].Value;
            }
            if (enc == null)
            {
                var head = Encoding.ASCII.GetString(raw, 0, Math.Min(3072, raw.Length));
                var m = Regex.Match(head, @"charset\s*=\s*[""']?([\w\-]+)", RegexOptions.IgnoreCase);
                if (m.Success) enc = m.Groups[1].Value;
            }
            if (string.IsNullOrEmpty(enc)) enc = "utf-8";
            if (Regex.IsMatch(enc, "^gb(2312|k|18030)$", RegexOptions.IgnoreCase))
            {
                try { return Encoding.GetEncoding(enc).GetString(raw); }
                catch { }
            }
            return Encoding.UTF8.GetString(raw);
        }

        private static string Shorten(string s)
        {
            return s != null && s.Length > 90 ? s.Substring(0, 90) + "..." : s;
        }

        public static void Polite()
        {
            Thread.Sleep(MinDelayMs + NextRandom(Math.Max(1, MaxDelayMs - MinDelayMs)));
        }

        // ---------------------------------------------------------- HTML 工具

        public static string HtmlDecode(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = Regex.Replace(s, @"&#x([0-9a-fA-F]+);", m => char.ConvertFromUtf32(Convert.ToInt32(m.Groups[1].Value, 16)));
            s = Regex.Replace(s, @"&#(\d+);", m => char.ConvertFromUtf32(int.Parse(m.Groups[1].Value)));
            s = s.Replace("&nbsp;", " ").Replace("&lt;", "<").Replace("&gt;", ">")
                 .Replace("&quot;", "\"").Replace("&apos;", "'").Replace("&mdash;", "—")
                 .Replace("&ndash;", "–").Replace("&hellip;", "…").Replace("&amp;", "&");
            return s;
        }

        public static string StripTags(string html)
        {
            if (html == null) return "";
            html = Regex.Replace(html, @"<script[\s\S]*?</script>", "", RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<style[\s\S]*?</style>", "", RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"</(p|div|li|h\d)>", "\n", RegexOptions.IgnoreCase);
            html = Regex.Replace(html, @"<[^>]+>", "");
            return HtmlDecode(html);
        }

        public static string SafeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "未命名";
            var sb = new StringBuilder();
            foreach (var c in name)
            {
                if ("\\/:*?\"<>|\r\n\t".IndexOf(c) >= 0) sb.Append('_');
                else sb.Append(c);
            }
            var s = Regex.Replace(sb.ToString(), @"\s+", " ").Trim().TrimEnd('.', ' ');
            if (s.Length > 80) s = s.Substring(0, 80);
            return s.Length == 0 ? "未命名" : s;
        }
    }
}
