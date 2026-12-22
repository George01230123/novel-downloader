using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;

namespace TomatoBiquga
{
    /// <summary>
    /// 对接原版 TomatoNovelDownloader 的本地 Web API。
    ///
    /// 逆向得到的结论：
    /// - 原工具 `--server` 模式会在 127.0.0.1:18423 起一个 axum 服务（无需密码）
    /// - POST /api/jobs  {"book_id":"..."}  → 建下载任务，返回 {"id":1,"state":"queued"}
    /// - GET  /api/jobs                     → 任务列表（含 progress.saved_chapters / chapter_total）
    /// - GET  /api/history                  → 下载历史
    /// - GET  /api/status                   → 状态（含 save_dir / version / locked）
    /// 正文获取由第三方核心负责，可用性和完整性需要逐次验证。
    ///
    /// 注意：它的 CLI `--update <book_id>` 只能更新“已下载过”的书，
    /// 首次下载必须走 Web UI/TUI，所以这里统一走本地 API。
    /// </summary>
    public class TomatoCore
    {
        public const int DefaultPort = 18423;
        public string Host = "127.0.0.1";
        public int Port = DefaultPort;
        public string ExePath;
        public string DataDir;          // 为空则用 exe 所在目录
        public string ExpectedSaveDir;

        public void PrepareDataDirectory()
        {
            if (string.IsNullOrEmpty(DataDir) || string.IsNullOrEmpty(ExpectedSaveDir))
                throw new InvalidOperationException("番茄核心需要独立数据目录和保存目录。");
            Directory.CreateDirectory(DataDir);
            Directory.CreateDirectory(ExpectedSaveDir);
            string path = Path.Combine(DataDir, "config.yml");
            string text = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : "";
            var values = new Dictionary<string, string> {
                { "novel_format", "txt" }, { "use_official_api", "true" },
                { "auto_open_downloaded_files", "false" }, { "allow_overwrite_files", "false" },
                { "ask_format_after_download", "false" },
                { "save_path", "'" + Path.GetFullPath(ExpectedSaveDir).Replace("\\", "/").Replace("'", "''") + "'" }
            };
            foreach (var entry in values)
            {
                string pattern = @"(?m)^" + entry.Key + @":[^\r\n]*";
                string line = entry.Key + ": " + entry.Value;
                text = Regex.IsMatch(text, pattern) ? Regex.Replace(text, pattern, delegate { return line; }) :
                    text.TrimEnd() + "\n" + line + "\n";
            }
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, text, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temp, path, path + ".bak");
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        private Process _ownedProcess;  // 由本工具启动的服务进程（退出时清理）

        public string BaseUrl { get { return string.Format("http://{0}:{1}", Host, Port); } }
        private static void CheckCanceled(Func<bool> canceled)
        {
            if (canceled != null && canceled()) throw new OperationCanceledException();
        }

        private string Get(string path, int timeoutSec = 15, Func<bool> canceled = null)
        {
            return Request(path, null, timeoutSec * 1000, canceled);
        }

        // Abort also bounds a slow response body, not just connection/header waits.
        private string Request(string path, string json, int timeoutMs, Func<bool> canceled = null)
        {
            CheckCanceled(canceled);
            var req = (HttpWebRequest)WebRequest.Create(BaseUrl + path);
            req.Method = json == null ? "GET" : "POST";
            req.Timeout = Math.Max(1, timeoutMs);
            req.ReadWriteTimeout = Math.Max(1, timeoutMs);
            req.KeepAlive = false;
            req.Proxy = null;
            var watch = Stopwatch.StartNew();
            using (var timer = new Timer(delegate(object unused) {
                if ((canceled != null && canceled()) || watch.ElapsedMilliseconds >= timeoutMs) req.Abort();
            }, null, 0, 100))
            {
                try
                {
                    if (json != null)
                    {
                        req.ContentType = "application/json";
                        var bytes = Encoding.UTF8.GetBytes(json);
                        req.ContentLength = bytes.Length;
                        using (var s = req.GetRequestStream()) s.Write(bytes, 0, bytes.Length);
                    }
                    using (var resp = (HttpWebResponse)req.GetResponse())
                    using (var s = resp.GetResponseStream())
                    using (var sr = new StreamReader(s, Encoding.UTF8))
                    {
                        var text = sr.ReadToEnd();
                        CheckCanceled(canceled);
                        return text;
                    }
                }
                catch (WebException ex)
                {
                    if (ex.Response != null) ex.Response.Dispose();
                    CheckCanceled(canceled); throw;
                }
                catch (IOException) { CheckCanceled(canceled); throw; }
            }
        }

        private string PostJson(string path, string json, int timeoutSec = 30)
        {
            return Request(path, json, timeoutSec * 1000);
        }

        private static Dictionary<string, object> Parse(string json)
        {
            var ser = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
            return ser.Deserialize<Dictionary<string, object>>(json);
        }

        private static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            if (d != null && d.TryGetValue(key, out v) && v != null) return Convert.ToString(v);
            return "";
        }

        // ------------------------------------------------------------ 状态

        /// <summary>服务是否已经在跑</summary>
        public bool IsRunning()
        {
            return IsRunning(null);
        }

        private bool IsRunning(Func<bool> canceled)
        {
            try
            {
                var d = Parse(Get("/api/status", 5, canceled));
                return d != null && d.ContainsKey("version");
            }
            catch (OperationCanceledException) { throw; }
            catch { return false; }
        }

        public string StatusJson()
        {
            try { return Get("/api/status", 8); }
            catch (Exception ex) { return "读取失败：" + ex.Message; }
        }

        /// <summary>确保服务在跑：没跑就用原工具 exe 起一个（记下来，退出时清理）</summary>
        public void EnsureRunning(Action<string> log)
        {
            EnsureRunning(log, null);
        }

        public void EnsureRunning(Action<string> log, Func<bool> canceled = null)
        {
            CheckCanceled(canceled);
            if (IsRunning(canceled))
            {
                ValidateService(canceled);
                CheckCanceled(canceled);
                if (log != null) log("已检测到番茄核心服务在运行（" + BaseUrl + "）");
                return;
            }
            CheckCanceled(canceled);
            if (string.IsNullOrEmpty(ExePath) || !File.Exists(ExePath))
                throw new Exception("没找到原版 TomatoNovelDownloader 的 exe。请点「设置官方工具路径」指定它。");

            if (log != null) log("正在启动第三方番茄核心服务：" + ExePath);
            var workDir = string.IsNullOrEmpty(DataDir) ? Path.GetDirectoryName(ExePath) : DataDir;
            Directory.CreateDirectory(workDir);
            var psi = new ProcessStartInfo(ExePath, "--server --data-dir " + QuoteArgument(Path.GetFullPath(workDir)))
            {
                WorkingDirectory = workDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            psi.EnvironmentVariables["TOMATO_WEB_ADDR"] = Host + ":" + Port;
            CheckCanceled(canceled);
            _ownedProcess = Process.Start(psi);
            try
            {
            // 把输出读掉，避免管道写满卡住子进程
            try { _ownedProcess.BeginOutputReadLine(); _ownedProcess.BeginErrorReadLine(); } catch { }

            for (int i = 0; i < 40; i++)   // 最多等 20 秒
            {
                for (int tick = 0; tick < 5; tick++)
                {
                    CheckCanceled(canceled);
                    Thread.Sleep(100);
                }
                CheckCanceled(canceled);
                if (_ownedProcess.HasExited)
                    throw new Exception("官方工具启动后立即退出了（ExitCode=" + _ownedProcess.ExitCode +
                        "）。可能端口被占用，或它需要交互式界面。");
                if (IsRunning(canceled))
                {
                    ValidateService(canceled);
                    CheckCanceled(canceled);
                    if (log != null) log("服务已就绪（" + BaseUrl + "）");
                    return;
                }
            }
            throw new Exception("等待官方工具服务超时（20 秒）。可以手动运行它 --server 模式后在设置里填端口。");
            }
            catch { ShutdownIfOwned(); throw; }
        }

        internal static string QuoteArgument(string value)
        {
            // Windows命令行：引号前及末尾的反斜杠必须翻倍。
            var result = new StringBuilder("\"");
            int slashes = 0;
            foreach (char c in value)
            {
                if (c == '\\') { slashes++; continue; }
                result.Append('\\', c == '"' ? slashes * 2 + 1 : slashes);
                result.Append(c);
                slashes = 0;
            }
            result.Append('\\', slashes * 2);
            return result.Append('"').ToString();
        }

        private void ValidateService(Func<bool> canceled = null)
        {
            var status = Parse(Get("/api/status", 5, canceled));
            object locked;
            if (status.TryGetValue("locked", out locked) && Convert.ToBoolean(locked))
                throw new Exception("番茄核心服务已加锁，请使用独立端口或先在核心界面处理。");
            if (string.IsNullOrEmpty(Str(status, "version")) || string.IsNullOrEmpty(Str(status, "save_dir")))
                throw new Exception("端口上的服务不符合番茄核心接口。");
            if (!string.IsNullOrEmpty(ExpectedSaveDir) && !string.Equals(
                Path.GetFullPath(Str(status, "save_dir")).TrimEnd('\\', '/'),
                Path.GetFullPath(ExpectedSaveDir).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                throw new Exception("番茄核心保存目录与当前任务不同，拒绝向该服务提交任务。");
        }

        /// <summary>关掉由本工具启动的服务（用户自己开的不动）</summary>
        public void ShutdownIfOwnedChecked()
        {
            if (_ownedProcess == null) return;
            if (!_ownedProcess.HasExited) { _ownedProcess.Kill(); if (!_ownedProcess.WaitForExit(3000)) throw new IOException("核心进程尚未退出，已取消备份或清理。"); }
            _ownedProcess.Dispose(); _ownedProcess = null;
        }

        public void ShutdownIfOwned()
        {
            try
            {
                if (_ownedProcess != null && !_ownedProcess.HasExited)
                {
                    _ownedProcess.Kill();
                    _ownedProcess.WaitForExit(3000);
                }
            }
            catch { }
            finally { if (_ownedProcess != null) _ownedProcess.Dispose(); _ownedProcess = null; }
        }

        // ------------------------------------------------------------ 下载

        /// <summary>将勾选映射到不含分卷行的连续章节序号。</summary>
        public static bool TryGetChapterRange(List<ChapterInfo> all, List<ChapterInfo> selected, out int start, out int end)
        {
            start = end = 0;
            if (all == null || selected == null || selected.Count == 0) return false;
            var ids = new HashSet<string>();
            foreach (var chapter in selected)
                if (chapter == null || chapter.IsVolume || string.IsNullOrEmpty(chapter.Id) || !ids.Add(chapter.Id)) return false;
            int position = 0, count = 0;
            foreach (var chapter in all)
            {
                if (chapter == null || chapter.IsVolume) continue;
                position++;
                if (!ids.Contains(chapter.Id)) continue;
                if (start == 0) start = position;
                end = position;
                count++;
            }
            return count == ids.Count && end - start + 1 == count;
        }

        /// <summary>通过核心查询书名，保留番茄书籍ID与来源。</summary>
        public List<BookInfo> SearchBooks(string keyword)
        {
            var result = new List<BookInfo>();
            var root = Parse(Get("/api/search?q=" + Uri.EscapeDataString((keyword ?? "").Trim()), 60));
            object raw;
            var items = root != null && root.TryGetValue("items", out raw) ? raw as System.Collections.IEnumerable : null;
            if (items == null) throw new Exception("番茄核心搜索响应缺少结果列表。");
            var seen = new HashSet<string>();
            foreach (var item in items)
            {
                var row = item as Dictionary<string, object>;
                string id = Str(row, "book_id"), title = Str(row, "title");
                if (!Regex.IsMatch(id, @"^\d{6,25}$") || string.IsNullOrWhiteSpace(title) || !seen.Add(id)) continue;
                result.Add(new BookInfo { Site = "fanqie", BookId = id, Title = title,
                    Author = Str(row, "author"), Url = FanqieSite.Origin + "/page/" + id });
            }
            return result;
        }

        /// <summary>提交下载任务，返回任务 id</summary>
        public long SubmitJob(string bookId, Action<string> log)
        {
            return SubmitJob(bookId, log, null, null);
        }

        public long SubmitJob(string bookId, Action<string> log, Func<bool> canceled)
        {
            return SubmitJob(bookId, log, null, null, canceled);
        }

        public long SubmitJob(string bookId, Action<string> log, int? rangeStart, int? rangeEnd)
        {
            return SubmitJob(bookId, log, rangeStart, rangeEnd, null);
        }

        public long SubmitJob(string bookId, Action<string> log, int? rangeStart, int? rangeEnd, Func<bool> canceled = null)
        {
            CheckCanceled(canceled);
            if (string.IsNullOrEmpty(bookId)) throw new Exception("book_id 为空");
            if (rangeStart.HasValue != rangeEnd.HasValue ||
                (rangeStart.HasValue && (rangeStart.Value < 1 || rangeEnd.Value < rangeStart.Value)))
                throw new ArgumentException("章节范围必须为从1开始的连续闭区间。");
            // 核心在范围超出目录时会回退整本，必须先阻止这一情况。
            if (rangeEnd.HasValue)
            {
                CheckCanceled(canceled);
                var preview = Parse(Get("/api/preview/" + Uri.EscapeDataString(bookId), 60, canceled));
                CheckCanceled(canceled);
                object total;
                if (preview == null || !preview.TryGetValue("chapter_count", out total) || total == null ||
                    Convert.ToInt32(total) < rangeEnd.Value)
                    throw new Exception("核心目录少于所选章节范围，请刷新目录后重试，未提交下载任务。");
            }
            var payload = new Dictionary<string, object> { { "book_id", bookId } };
            if (rangeStart.HasValue) { payload["range_start"] = rangeStart.Value; payload["range_end"] = rangeEnd.Value; }
            var body = new JavaScriptSerializer().Serialize(payload);
            CheckCanceled(canceled);
            // Once submitted, retain the returned id even if cancellation races the POST.
            var resp = PostJson("/api/jobs", body);
            var d = Parse(resp);
            if (d == null || !d.ContainsKey("id"))
                throw new Exception("提交任务失败，返回：" + resp);
            long id = Convert.ToInt64(d["id"]);
            if (log != null) log(string.Format("已提交下载任务 #{0}（book_id={1}）", id, bookId));
            return id;
        }

        public class JobState
        {
            public long Id;
            public string State = "";       // queued / running / done / failed / canceled
            public string Title = "";
            public string Author = "";
            public string Message = "";
            public int SavedChapters;
            public int TotalChapters;
            public bool Exists;
        }

        /// <summary>查某个任务的状态</summary>
        public JobState GetJob(long id)
        {
            return GetJob(id, 15000);
        }

        private JobState GetJob(long id, int timeoutMs, Func<bool> canceled = null)
        {
            var d = Parse(Request("/api/jobs", null, timeoutMs, canceled));
            var items = d != null && d.ContainsKey("items") ? d["items"] as System.Collections.IList : null;
            if (items == null) throw new InvalidDataException("核心任务响应缺少有效 items 列表，不能确认任务已停止。");
            foreach (var it in items)
            {
                var job = it as Dictionary<string, object>;
                if (job == null) throw new InvalidDataException("核心任务列表包含无效任务。");
                object idv;
                if (!job.TryGetValue("id", out idv) || idv == null) throw new InvalidDataException("核心任务缺少 id。");
                if (Convert.ToInt64(idv) != id) continue;

                var st = new JobState
                {
                    Id = id,
                    Exists = true,
                    State = Str(job, "state"),
                    Title = Str(job, "title"),
                    Author = Str(job, "author"),
                    Message = Str(job, "message"),
                };
                object progv;
                if (job.TryGetValue("progress", out progv))
                {
                    var prog = progv as Dictionary<string, object>;
                    if (prog != null)
                    {
                        object v;
                        if (prog.TryGetValue("saved_chapters", out v) && v != null) st.SavedChapters = Convert.ToInt32(v);
                        if (prog.TryGetValue("chapter_total", out v) && v != null) st.TotalChapters = Convert.ToInt32(v);
                    }
                }
                return st;
            }
            return new JobState { Id = id, Exists = false };
        }

        public void CancelJob(long id)
        {
            PostJson("/api/jobs/" + id + "/cancel", "{}", 5);
        }

        public JobState WaitJob(long id, Action<JobState> onProgress, Func<bool> canceled, int timeoutSeconds = 3600)
        {
            var sw = Stopwatch.StartNew();
            int errors = 0;
            while (sw.Elapsed.TotalSeconds < timeoutSeconds)
            {
                if (canceled != null && canceled())
                {
                    return CancelAndConfirm(id, onProgress);
                }
                JobState st;
                try { st = GetJob(id, 15000, canceled); }
                catch (OperationCanceledException) { return CancelAndConfirm(id, onProgress); }
                catch (WebException)
                {
                    if (++errors >= 3) throw new Exception("连续三次读取番茄任务失败，请检查核心服务。");
                    Pause(canceled); continue;
                }
                errors = 0;

                if (onProgress != null) onProgress(st);
                if (!st.Exists) return st;
                if (st.State == "done" || st.State == "failed" || st.State == "canceled") return st;
                Pause(canceled);
            }
            return CancelAndConfirm(id, onProgress);
        }

        // One total budget, including the cancel POST and all polling I/O.
        private JobState CancelAndConfirm(long id, Action<JobState> onProgress)
        {
            var watch = Stopwatch.StartNew();
            Exception lastError = null;
            try { Request("/api/jobs/" + id + "/cancel", "{}", 5000); }
            catch (Exception ex) { lastError = ex; }
            while (watch.ElapsedMilliseconds < 8000)
            {
                JobState state = null;
                try { state = GetJob(id, (int)Math.Max(1, 8000 - watch.ElapsedMilliseconds)); }
                catch (Exception ex) { lastError = ex; }
                if (state != null && watch.ElapsedMilliseconds < 8000)
                {
                    if (onProgress != null) onProgress(state);
                    if (!state.Exists || state.State == "done" || state.State == "failed" || state.State == "canceled")
                        return state;
                }
                int delay = (int)Math.Min(100, Math.Max(0, 8000 - watch.ElapsedMilliseconds));
                if (delay > 0) Thread.Sleep(delay);
            }
            throw new IOException("番茄核心任务 #" + id + " 尚未确认停止，请暂停队列并检查核心状态。", lastError);
        }

        private static void Pause(Func<bool> canceled)
        {
            for (int i = 0; i < 15 && (canceled == null || !canceled()); i++) Thread.Sleep(100);
        }

        /// <summary>取服务端 save_dir（输出文件就在这个目录）</summary>
        public string GetSaveDir()
        {
            try
            {
                var d = Parse(Get("/api/status", 8));
                var s = Str(d, "save_dir");
                if (!string.IsNullOrEmpty(s)) return s;
            }
            catch { }
            if (!string.IsNullOrEmpty(DataDir)) return DataDir;
            if (!string.IsNullOrEmpty(ExePath)) return Path.GetDirectoryName(ExePath);
            return null;
        }

        /// <summary>读取核心目录中的正文章节数，用于书架记录和范围下载后的完整性校验。</summary>
        public int GetChapterCount(string bookId)
        {
            if (string.IsNullOrEmpty(bookId)) return 0;
            var d = Parse(Get("/api/preview/" + Uri.EscapeDataString(bookId), 60));
            object value;
            if (d != null && d.TryGetValue("chapter_count", out value) && value != null)
                return Convert.ToInt32(value);
            return 0;
        }

        public static Dictionary<string, string> ReadSavedChapters(string saveDir, string bookId)
        {
            var chapters = new Dictionary<string, string>();
            if (string.IsNullOrEmpty(saveDir) || !Regex.IsMatch(bookId ?? "", @"^\d{6,25}$")) return chapters;
            string folder = Path.Combine(saveDir, bookId);
            string status = Path.Combine(folder, "status.json");
            if (File.Exists(status))
            {
                try
                {
                var root = Parse(File.ReadAllText(status, Encoding.UTF8));
                object raw;
                var rows = root != null && root.TryGetValue("downloaded", out raw) ? raw as Dictionary<string, object> : null;
                if (rows != null) foreach (var row in rows)
                {
                    var pair = row.Value as System.Collections.IList;
                    if (pair != null && pair.Count >= 2 && !string.IsNullOrWhiteSpace(Convert.ToString(pair[1])))
                        chapters[row.Key] = Convert.ToString(pair[1]);
                }
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            string journal = Path.Combine(folder, "downloaded_chapters.jsonl");
            if (File.Exists(journal)) foreach (string line in File.ReadLines(journal, Encoding.UTF8))
            {
                try
                {
                    var row = Parse(line);
                    if (!string.IsNullOrEmpty(Str(row, "id")) && !string.IsNullOrWhiteSpace(Str(row, "content")))
                        chapters[Str(row, "id")] = Str(row, "content");
                }
                catch (ArgumentException) { /* 崩溃留下的不完整日志行不能算成功章节。 */ }
                catch (InvalidOperationException) { }
            }
            return chapters;
        }

        /// <summary>仅匹配准确书名的非空TXT/EPUB，未匹配时不猜测其他文件。</summary>
        public string FindOutputFile(string title, string saveDir)
        {
            try
            {
                if (string.IsNullOrEmpty(saveDir) || !Directory.Exists(saveDir)) return null;

                // 优先精确同名的
                if (!string.IsNullOrEmpty(title))
                {
                    foreach (string ext in new[] { ".txt", ".epub" })
                    {
                        var exact = Path.Combine(saveDir, Http.SafeFileName(title) + ext);
                        if (File.Exists(exact) && new FileInfo(exact).Length > 0) return exact;
                    }
                }
                return null;
            }
            catch { return null; }
        }
    }
}
