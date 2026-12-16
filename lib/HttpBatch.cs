using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace TomatoBiquga
{
    /// <summary>有界复用 curl 连接，每个传输使用独立文件和带索引的完成记录。</summary>
    public static class HttpBatch
    {
        public const int BatchSize = 32;

        public sealed class Result
        {
            public string Url;
            public int StatusCode;
            public int RetryAfterSeconds;
            public int ExitCode = -1;
            public string Headers;
            public string Text;
            public string Error;
            public double ElapsedSeconds;
            public bool Success { get { return Error == null && ExitCode == 0 && !string.IsNullOrEmpty(Text); } }
        }

        public static Dictionary<string, string> Fetch(string[] urls, string referer)
        {
            var texts = new Dictionary<string, string>();
            foreach (var pair in FetchResults(urls, referer, null, null))
                if (pair.Value.Success) texts[pair.Key] = pair.Value.Text;
            return texts;
        }

        // completed 在每个 URL 完成时调用，不必等待整批；回调串行执行。
        public static Dictionary<string, Result> FetchResults(string[] urls, string referer,
            Func<bool> canceled, Action<Result> completed, int parallelism = 1)
        {
            var results = new Dictionary<string, Result>();
            if (urls == null || urls.Length == 0) return results;
            canceled = canceled ?? delegate { return false; };
            // 保持严格回放不联网；没有 curl 时保守退回单章，不伪造成功。
            if (!string.IsNullOrEmpty(Http.ReplayDir))
            {
                foreach (string url in urls)
                {
                    if (canceled()) break;
                    var result = new Result { Url = url };
                    try { result.Text = Http.Get(url, referer); result.ExitCode = 0; }
                    catch (Exception ex) { result.Error = ex.Message; }
                    results[url] = result;
                    if (completed != null) completed(result);
                }
                return results;
            }
            if (string.IsNullOrEmpty(Http.CurlPath)) return results;
            foreach (string url in urls) Http.WaitForHost(url, canceled);

            string folder = Path.Combine(Path.GetTempPath(), "novel-batch-" + Guid.NewGuid().ToString("N"));
            var gate = new object();
            try
            {
                Directory.CreateDirectory(folder);
                var args = new StringBuilder();
                parallelism = Math.Max(1, Math.Min(parallelism, 16));
                if (parallelism > 1) args.Append(" --parallel --parallel-max ").Append(parallelism);
                // 每个 transfer 独立 -o/-D/-w，并用固定索引验证映射，不依赖完成顺序。
                for (int i = 0; i < urls.Length; i++)
                {
                    if (i > 0) args.Append(" --next ");
                    args.Append(" -sS -N -L --compressed --max-time ").Append(Math.Max(1, Http.TimeoutSeconds));
                    args.Append(" -A ").Append(Quote(Http.UserAgent));
                    if (!string.IsNullOrEmpty(referer)) args.Append(" -e ").Append(Quote(referer));
                    if (!string.IsNullOrEmpty(Http.Cookie)) args.Append(" -b ").Append(Quote(Http.Cookie));
                    if (!string.IsNullOrEmpty(Http.Proxy)) args.Append(" -x ").Append(Quote(Http.Proxy));
                    args.Append(" -o ").Append(Quote(Path.Combine(folder, i + ".body")));
                    args.Append(" -D ").Append(Quote(Path.Combine(folder, i + ".headers")));
                    // stderr 不受 stdout 的块缓冲影响，避免完成记录等整批结束才交付。
                    args.Append(" -w ").Append(Quote("%{stderr}" + i + "|%{http_code}|%{exitcode}|%{time_total}\\n"));
                    args.Append(" --url ").Append(Quote(urls[i]));
                }
                RunProcess(Http.CurlPath, args.ToString(),
                    (int)Math.Min(int.MaxValue, ((long)Math.Max(1, Http.TimeoutSeconds) * urls.Length + 15) * 1000),
                    canceled, delegate(string line)
                    {
                        string[] fields = line.Split('|');
                        int index, status, exit;
                        if (fields.Length != 4 || !int.TryParse(fields[0], out index) || index < 0 || index >= urls.Length)
                            return;
                        var result = new Result { Url = urls[index] };
                        int.TryParse(fields[1], out status);
                        result.StatusCode = status;
                        // 旧 curl 不支持 %{exitcode} 时不能证明传输完整，交给单章路径处理。
                        result.ExitCode = int.TryParse(fields[2], out exit) ? exit : -1;
                        double elapsed;
                        double.TryParse(fields[3], System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out elapsed);
                        result.ElapsedSeconds = elapsed;
                        try
                        {
                            string hp = Path.Combine(folder, index + ".headers");
                            result.Headers = File.Exists(hp) ? DirCache.ReadAllTextShared(hp) : "";
                            result.RetryAfterSeconds = Http.ExtractRetryAfter(result.Headers);
                            var contentType = Regex.Matches(result.Headers, @"(?im)^Content-Type:\s*([^\r\n]+)");
                            string type = contentType.Count == 0 ? null : contentType[contentType.Count - 1].Groups[1].Value;
                            string body = Path.Combine(folder, index + ".body");
                            if (File.Exists(body)) result.Text = DecodeText(ReadSharedBytes(body), type);
                            result.Error = Http.ObserveBatchResponse(result.Url, status, result.RetryAfterSeconds,
                                result.ExitCode, result.Text);
                            if (result.Success) Http.SaveRecordText("GET", result.Url, null, result.Text);
                        }
                        catch (Exception ex) { result.Error = ex.Message; }
                        lock (gate) results[result.Url] = result;
                        if (completed != null) completed(result);
                    });
            }
            catch (Exception ex)
            {
                foreach (string url in urls)
                    if (!results.ContainsKey(url)) results[url] = new Result { Url = url, Error = ex.Message };
            }
            finally
            {
                // RunProcess 在返回之前终止/等待自己启动的进程并排空输出，之后才可删除文件。
                try { if (Directory.Exists(folder)) Directory.Delete(folder, true); } catch { }
            }
            foreach (string url in urls)
                if (!results.ContainsKey(url)) results[url] = new Result { Url = url, Error = "未收到完整的传输结果" };
            return results;
        }

        internal static string DecodeText(byte[] raw, string contentType = null)
        {
            if (raw == null || raw.Length == 0) return null;
            return Http.Decode(raw, contentType).TrimStart('\uFEFF');
        }

        private static byte[] ReadSharedBytes(string path)
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var copy = new MemoryStream())
                    { stream.CopyTo(copy); return copy.ToArray(); }
                }
                catch (IOException) { if (attempt >= 4) throw; System.Threading.Thread.Sleep(30); }
            }
        }

        internal static string Quote(string value)
        {
            // Windows CommandLineToArgvW 规则；禁用换行，避免意外注入请求头。
            value = (value ?? "").Replace("\r", "").Replace("\n", "");
            return "\"" + Regex.Replace(value, "(\\\\*)\"", "$1$1\\\"").TrimEnd('\\') +
                new string('\\', (value.Length - value.TrimEnd('\\').Length) * 2) + "\"";
        }

        internal static int RunProcess(string executable, string arguments, int timeoutMs,
            Func<bool> canceled, Action<string> onLine, bool stderrRecords = true)
        {
            var psi = new ProcessStartInfo(executable, arguments)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            };
            using (var process = Process.Start(psi))
            {
                // 两根管道同时排空；不要在执行超时前同步 ReadToEnd。
                var stderr = System.Threading.Tasks.Task.Run(delegate
                {
                    string line;
                    while ((line = process.StandardError.ReadLine()) != null)
                        if (stderrRecords && onLine != null) { try { onLine(line); } catch { } }
                });
                var stdout = System.Threading.Tasks.Task.Run(delegate
                {
                    string line;
                    while ((line = process.StandardOutput.ReadLine()) != null)
                        if (onLine != null) { try { onLine(line); } catch { } }
                });
                var watch = Stopwatch.StartNew();
                bool stopped = false;
                try
                {
                    while (!process.WaitForExit(50))
                    {
                        if ((canceled != null && canceled()) || watch.ElapsedMilliseconds >= timeoutMs)
                        {
                            stopped = true;
                            process.Kill();
                            break;
                        }
                    }
                    process.WaitForExit();
                    System.Threading.Tasks.Task.WaitAll(stdout, stderr);
                    return stopped ? -1 : process.ExitCode;
                }
                finally
                {
                    if (!process.HasExited) { try { process.Kill(); process.WaitForExit(); } catch { } }
                }
            }
        }
    }
}
