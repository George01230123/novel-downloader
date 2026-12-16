using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using TomatoBiquga;

static class Sources
{
    static readonly object gate = new object ();
    static TomatoCore core;
    public static void Init()
    {
        var tmp = Directory.CreateDirectory("data/tmp").FullName;
        Environment.SetEnvironmentVariable("TMP", tmp);
        Environment.SetEnvironmentVariable("TEMP", tmp);
        System.Net.ServicePointManager.DefaultConnectionLimit = 8;
        Http.TimeoutSeconds = 15;
        Http.MaxRetries = 2;
        DirCache.CacheRoot = Path.GetFullPath("data/cache");
    }

    public static TomatoCore Start()
    {
        lock (gate)
        {
            if (core == null)
            {
                var data = Path.GetFullPath("data/tomato");
                Directory.CreateDirectory(data);
                int port = 0, saved;
                var file = Path.Combine(data, "port.txt");
                if (File.Exists(file) && int.TryParse(File.ReadAllText(file).Trim(), out saved) && saved > 1024 && saved < 65535)
                    port = saved;
                if (port == 0)
                {
                    var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
                    listener.Start();
                    port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                    listener.Stop();
                    Store.Atomic(file, port.ToString());
                }

                core = new TomatoCore
                {
                    Port = port,
                    ExePath = Path.GetFullPath("fanqie-core/TomatoNovelDownloader.exe"),
                    DataDir = data,
                    ExpectedSaveDir = Path.Combine(data, "books")
                };
            }

            if (!File.Exists(core.ExePath))
                throw new IOException("缺少 fanqie-core 目录，请解压完整便携包");
            if (!core.IsRunning())
                core.PrepareDataDirectory();
            core.EnsureRunning(null);
            return core;
        }
    }

    public static void Close()
    {
        lock (gate)
        {
            if (core != null)
                core.ShutdownIfOwned();
            core = null;
        }
    }

    public static string Name(BookInfo b)
    {
        return b.Site == "fanqie" ? "番茄小说" : "笔尖中文";
    }

    public static BookInfo Link(string text)
    {
        if (String.IsNullOrEmpty(text))
            return null;
        var m = Regex.Match(text, @"^(?:https?://)?(?:www\.)?xbiquwk\.com/([0-9]+_[0-9]+)/?(?:[?#].*)?$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var dir = "/" + m.Groups[1].Value + "/";
            return new BookInfo
            {
                Site = "xbiquwk",
                Dir = dir,
                Url = SiteRules.Xbiquwk().Base.TrimEnd('/') + dir
            };
        }

        if (!Regex.IsMatch(text, @"^(?:\d{6,25}|https?://(?:www\.)?fanqienovel\.com/.*)$", RegexOptions.IgnoreCase))
            return null;
        string id = FanqieSite.ExtractBookId(text);
        if (String.IsNullOrEmpty(id))
            return null;
        return new BookInfo
        {
            Site = "fanqie",
            BookId = id,
            Url = FanqieSite.Origin + "/page/" + id
        };
    }

    public static ISite Get(BookInfo b)
    {
        if (b.Site == "fanqie" && !Portable.HasCore)
            throw new IOException("番茄小说需要 Portable 完整包，已有记录会保留。");
        return b.Site == "fanqie" ? (ISite)new FanqieSite
        {
            ForceRefresh = true
        }

        : new RuleSite(SiteRules.Xbiquwk());
    }

    public static BookInfo Load(BookInfo b, ISite site)
    {
        if (Link(b.Url) == null)
            throw new InvalidDataException("暂不支持此书籍链接");
        var book = site.LoadBook(b, delegate
        {
        });
        book.Chapters.RemoveAll(c => c.IsVolume);
        if (book.Chapters.Count == 0)
            throw new InvalidDataException("目录为空，未核查");
        if (String.IsNullOrWhiteSpace(book.Author))
            book.Author = b.Author;
        if (book.Title.StartsWith("番茄书籍 ") && !String.IsNullOrWhiteSpace(b.Title))
            book.Title = b.Title;
        return book;
    }

    public static List<BookInfo> Search(string text, int source)
    {
        if (text.StartsWith("http", StringComparison.OrdinalIgnoreCase) || Regex.IsMatch(text, @"^\d{6,25}$|^(www\.)?xbiquwk\.com/"))
        {
            var b = Link(text);
            if (b == null)
                throw new InvalidDataException("请粘贴笔尖中文书籍页或番茄图书链接");
            return new List<BookInfo>
            {
                Load(b, Get(b))
            };
        }

        if (source == 1)
            return Start().SearchBooks(text);
        return new RuleSite(SiteRules.Xbiquwk()).Search(text, delegate
        {
        }).Where(b => Link(b.Url) != null).ToList();
    }
}

static class Runner
{
    public static int Workers = 4;
    public static void Run(Job j, Action<Action> ui, Action save)
    {
        RunSite(j, ui, save, Sources.Get(j.Book));
    }

    internal static void RunSite(Job j, Action<Action> ui, Action save, ISite site, BookInfo recent = null, Func<bool> confirmLegacy = null)
    {
        Http.RequestCanceled = () => j.Stop;
        try
        {
            if (j.Stop)
                throw new OperationCanceledException();
            j.State = "校验缓存";
            Store.UpgradeLegacy(j);
            if (Store.Unindexed(j) && confirmLegacy != null)
            {
                bool approved = false;
                ui(() =>
                {
                    if (!j.Stop)
                        approved = confirmLegacy();
                });
                if (!approved || j.Stop)
                    throw new OperationCanceledException();
            }

            j.State = "读取目录";
            var book = recent ?? (j.Book != null && j.Book.Site == "fanqie" && j.Book.Chapters.Count > 0 && !j.Extend ? j.Book : Sources.Load(j.Book, site));
            if (j.Stop)
                throw new OperationCanceledException();
            if (recent != null && new Job
            {
                Book = recent
            }.Key != j.Key)
                throw new InvalidDataException("书籍与缓存目录不匹配");
            ui(() =>
            {
                j.Plan(book, j.Extend);
                j.State = "校验缓存";
                j.Done = 0;
                save();
            });
            var missing = new HashSet<string>(j.Missing());
            j.Done = j.Target.Length - missing.Count;
            if (j.Stop)
                throw new OperationCanceledException();
            j.State = "下载中";
            j.InitialDone = j.Done;
            Interlocked.Exchange(ref j.StartedTicks, System.Diagnostics.Stopwatch.GetTimestamp());
            bool fetched = missing.Count > 0;
            var marker = Path.Combine(Store.ChapterFolder(j), "repair.pending");
            if (fetched && !String.IsNullOrEmpty(j.Digest) && Store.PreviouslySaved(j, missing))
                Store.Atomic(marker, "Preserve prior output until recovery completes");
            bool repairing = File.Exists(marker);
            if (fetched)
            {
                if (book.Site == "fanqie")
                    Tomato(j, missing);
                else
                    Ordinary(j, site, missing);
            }

            if (j.Stop)
                throw new OperationCanceledException();
            var left = fetched ? j.Missing() : new string[0];
            j.Done = j.Target.Length - left.Length;
            if (left.Length > 0)
            {
                var gaps = new HashSet<string>(left);
                throw new InvalidDataException("缺 " + left.Length + " 章（序号 " + String.Join("、", book.Chapters.Select((c, i) => gaps.Contains(c.Id) ? (i + 1).ToString() : null).Where(x => x != null).Take(6)) + "），可重试");
            }

            j.State = "正在导出";
            bool separate = Store.Export(j, repairing);
            j.State = j.Target.Length == j.Total ? "全本完成" : "所选范围完成";
            if (repairing)
            {
                File.Delete(marker);
                j.State += " · 已修复缓存";
            }

            if (j.Review != null)
                j.State += " · " + j.Review;
            if (separate)
                j.State += " · 另存为 " + Path.GetFileName(j.FileName);
        }
        finally
        {
            Http.RequestCanceled = null;
        }
    }

    static void Ordinary(Job j, ISite site, HashSet<string> missing)
    {
        for (int pass = 0; pass < 2 && !j.Stop; pass++)
        {
            if (pass > 0)
            {
                if (j.Done == j.Target.Length)
                    break;
                missing = new HashSet<string>(j.Missing());
            }

            var pending = j.Book.Chapters.Where(c => missing.Contains(c.Id)).ToArray();
            try
            {
                Parallel.ForEach(pending, new ParallelOptions { MaxDegreeOfParallelism = Workers }, (c, state) =>
                {
                    if (j.Stop)
                    {
                        state.Stop();
                        return;
                    }

                    Http.RequestCanceled = () => j.Stop;
                    try
                    {
                        var text = site.LoadChapter(j.Book, c, null);
                        if (j.Stop)
                            return;
                        if (String.IsNullOrWhiteSpace(text))
                            return;
                        text = TextCleaner.CleanBody(text);
                        if (String.IsNullOrWhiteSpace(text))
                            return;
                        if (j.Stop)
                            return;
                        if (Store.Put(j, c.Id, text))
                            Interlocked.Increment(ref j.Done);
                    }
                    finally
                    {
                        Http.RequestCanceled = null;
                    }
                });
            }
            catch (AggregateException e)
            {
                var errors = e.Flatten().InnerExceptions;
                if (j.Stop && errors.All(x => x is OperationCanceledException))
                    throw new OperationCanceledException();
                throw new IOException(errors.First(x => !(x is OperationCanceledException) || !j.Stop).Message, e);
            }
        }
    }

    internal static IEnumerable<Tuple<int, int>> MissingRanges(BookInfo book, HashSet<string> missing)
    {
        var ch = book.Chapters;
        for (int i = 0; i < ch.Count; i++)
        {
            if (!missing.Contains(ch[i].Id))
                continue;
            int first = i;
            while (i + 1 < ch.Count && missing.Contains(ch[i + 1].Id))
                i++;
            yield return Tuple.Create(first + 1, i + 1);
        }
    }

    static void Tomato(Job j, HashSet<string> missing)
    {
        var core = Sources.Start();
        string id = j.Book.BookId;
        Action sync = () =>
        {
            var saved = TomatoCore.ReadSavedChapters(core.ExpectedSaveDir, id);
            foreach (var key in missing.ToArray())
            {
                string text;
                if (saved.TryGetValue(key, out text) && !String.IsNullOrWhiteSpace(Store.PlainText(j, text)))
                {
                    if (Store.Put(j, key, text))
                        missing.Remove(key);
                }
            }

            j.Done = j.Target.Length - missing.Count;
        };
        sync();
        if (missing.Count == 0)
            return;
        foreach (var range in MissingRanges(j.Book, missing))
        {
            if (j.Stop)
                return;
            var job = core.SubmitJob(id, null, range.Item1, range.Item2);
            try
            {
                var r = core.WaitJob(job, s =>
                {
                    j.State = "番茄下载中 · 核心已保存 " + s.SavedChapters;
                }, () => j.Stop, 43200);
                if (r.State != "done" && !j.Stop)
                    throw new IOException("番茄核心：" + r.State + " " + r.Message);
            }
            finally
            {
                sync();
            }
        }
    }
}
