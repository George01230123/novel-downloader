using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Security.Cryptography;
using TomatoBiquga;

public class Job
{
    public BookInfo Book;
    public int Naming, GroupBy;
    public long LastCheck;
    public bool SkipUpdates;
    [ScriptIgnore]
    public int NewCount;
    public int From = 1, To, Done, Total;
    public string Folder = "下载", FileName, Digest, State = "待开始";
    public string[] Target, Snapshot;
    public bool Legacy, Hidden, Extend, Full;
    [ScriptIgnore]
    public volatile bool Stop;
    [ScriptIgnore]
    public string Key
    {
        get
        {
            return Book.Site + ":" + (Book.Site == "fanqie" ? Book.BookId : new Uri(Book.Url).AbsolutePath.TrimEnd('/'));
        }
    }

    public void Plan(BookInfo b, bool extend)
    {
        var ids = b.Chapters.Select(c => c.Id).ToArray();
        var all = new HashSet<string>(ids);
        if (ids.Length == 0 || all.Count != ids.Length || ids.Any(String.IsNullOrWhiteSpace))
            throw new InvalidDataException("目录为空或章节标识重复，未下载");
        if (Target == null || Full)
        {
            int end = Full || To == 0 ? ids.Length : To;
            int start = Full ? 1 : From;
            if (start < 1 || start > end || end > ids.Length)
                throw new InvalidDataException("范围越界，目录共 " + ids.Length + " 章");
            Target = ids.Skip(start - 1).Take(end - start + 1).ToArray();
            Snapshot = ids;
            if (Full)
            {
                From = 1;
                To = 0;
            }
        }
        else
        {
            var wanted = new HashSet<string>(Target);
            if (!wanted.IsSubsetOf(all))
                throw new InvalidDataException("原目录有章节消失，请核对后再操作");
            if (extend)
            {
                wanted.UnionWith(ids.Except(Snapshot));
                Target = ids.Where(wanted.Contains).ToArray();
                Snapshot = ids;
            }
        }

        Book = b;
        Total = ids.Length;
        Legacy = Full = Extend = false;
    }

    [ScriptIgnore]
    public int InitialDone;
    [ScriptIgnore]
    public long StartedTicks;
    [ScriptIgnore]
    public string Review;
    public string[] Missing()
    {
        return Store.Scan(this);
    }
}

static partial class Store
{
    static JavaScriptSerializer Json()
    {
        return new JavaScriptSerializer
        {
            MaxJsonLength = int.MaxValue
        };
    }

    public static string Hash(string s)
    {
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(s))).Replace("-", "").Substring(0, 32);
    }

    internal static string Sum(string p)
    {
        using (var sha = SHA256.Create())
        using (var f = File.OpenRead(p))
            return Convert.ToBase64String(sha.ComputeHash(f));
    }

    internal static string ChapterFolder(Job j)
    {
        return Path.Combine("data", "chapters", Hash(j.Key));
    }

    static string ChapterPath(string dir, string id)
    {
        return Path.Combine(dir, Hash(id) + ".txt");
    }

    internal static string PlainText(Job j, string text)
    {
        if (j.Book.Site != "fanqie" || String.IsNullOrWhiteSpace(text))
            return text;
        // Only unwrap known paragraph markup; preserve literal angle brackets in stories.
        var body = text.Trim();
        if (!body.StartsWith("<p>", StringComparison.OrdinalIgnoreCase) || !body.EndsWith("</p>", StringComparison.OrdinalIgnoreCase))
            return text;
        body = System.Text.RegularExpressions.Regex.Replace(body, @"</p>\s*<p>", "\r\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        body = System.Text.RegularExpressions.Regex.Replace(body.Substring(3, body.Length - 7), @"<br\s*/?>", "\r\n", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return System.Net.WebUtility.HtmlDecode(body).Replace('\u00a0', ' ');
    }

    public static void Atomic(string path, string data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
        var tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, data, new UTF8Encoding(false));
            if (File.Exists(path))
                File.Replace(tmp, path, null);
            else
                File.Move(tmp, path);
        }
        finally
        {
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }

    const string DB = "data/books.json", BACKUP = DB + ".bak";
    static bool recoveryPending, damagedDatabase;
    public static bool RecoveredFromBackup { get; private set; }

    static List<Job> ReadJobs(string path)
    {
        var rows = Json().Deserialize<List<Job>>(File.ReadAllText(path));
        if (rows == null)
            throw new InvalidDataException("书架文件不是有效的任务列表");
        return rows;
    }

    public static List<Job> Load()
    {
        RecoveredFromBackup = false;
        recoveryPending = damagedDatabase = false;
        if (!File.Exists(DB) && !File.Exists(BACKUP))
            return new List<Job>();
        Exception primary = null;
        if (File.Exists(DB))
        {
            try
            {
                return ReadJobs(DB);
            }
            catch (Exception ex)
            {
                primary = ex;
                AppLog.Error("读取书架", ex);
            }
        }

        if (File.Exists(BACKUP))
        {
            try
            {
                var rows = ReadJobs(BACKUP);
                RecoveredFromBackup = true;
                recoveryPending = true;
                damagedDatabase = File.Exists(DB);
                return rows;
            }
            catch (Exception ex)
            {
                AppLog.Error("读取书架备份", ex);
                throw new InvalidDataException("书架文件与自动备份都无法读取；原文件已保留，请勿删除 data 文件夹。", new AggregateException(primary ?? new FileNotFoundException("书架主文件不存在", DB), ex));
            }
        }

        throw new InvalidDataException("书架数据无法读取且没有可用备份；原文件已保留，请先复制 data 文件夹再处理。", primary);
    }

    public static void Save(List<Job> jobs)
    {
        if (jobs == null)
            throw new ArgumentNullException("jobs");
        var serialized = Json().Serialize(jobs);
        if (recoveryPending)
        {
            if (damagedDatabase && File.Exists(DB))
            {
                var dir = Path.Combine("data", "recovery");
                Directory.CreateDirectory(dir);
                var archive = Path.Combine(dir, "books-corrupt-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + "-" + Guid.NewGuid().ToString("N") + ".json");
                File.Copy(DB, archive, false);
            }
        }
        else if (File.Exists(DB))
            Atomic(BACKUP, File.ReadAllText(DB));
        Atomic(DB, serialized);
        recoveryPending = damagedDatabase = false;
    }

    public class LegacyRow
    {
        public string Title { get; set; }
        public string Author { get; set; }
        public string Url { get; set; }
    }

    public class LegacyRoot
    {
        public LegacyRow[] books { get; set; }
    }

    public static int Import(string path, List<Job> list)
    {
        var rows = Json().Deserialize<LegacyRoot>(File.ReadAllText(path)).books;
        if (rows == null)
            throw new InvalidDataException("未找到旧书架 books 列表");
        var keys = new HashSet<string>(list.Select(x => x.Key));
        var add = new List<Job>();
        foreach (var row in rows)
        {
            if (row == null)
                continue;
            var b = Sources.Link(row.Url);
            if (b == null)
                continue;
            b.Title = row.Title;
            b.Author = row.Author;
            var j = new Job
            {
                Book = b,
                Legacy = true,
                Hidden = true,
                State = "旧书 · 范围未知"
            };
            if (keys.Add(j.Key))
                add.Add(j);
        }

        list.AddRange(add);
        return rows.Length;
    }

    public static void EnsureFolder(string folder)
    {
        if (!Path.IsPathRooted(folder) && Portable.Local(folder))
            Directory.CreateDirectory(folder);
        else if (!Directory.Exists(folder))
            throw new DirectoryNotFoundException("保存目录不可用，请重新选择：" + folder);
    }

    public static bool Export(Job j, bool repairing = false)
    {
        EnsureFolder(j.Folder);
        var title = ExportTitle(j);
        if (title.Length > 90)
            title = title.Substring(0, 90);
        var stem = Path.Combine(j.Folder, title);
        var dest = stem + ".txt";
        bool replace = false;
        if (!String.IsNullOrEmpty(j.FileName) && File.Exists(j.FileName) && Path.GetDirectoryName(Path.GetFullPath(j.FileName)) == Path.GetFullPath(j.Folder).TrimEnd('\\') && Sum(j.FileName) == j.Digest)
        {
            dest = j.FileName;
            replace = true;
        }

        bool alternate = !replace && (File.Exists(dest) || !String.IsNullOrEmpty(j.FileName));
        if (!replace)
            for (int n = 2; File.Exists(dest); n++)
                dest = stem + " (" + n + ").txt";
        var tmp = Path.Combine(j.Folder, Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            var map = j.Book.Chapters.ToDictionary(c => c.Id);
            var dir = ChapterFolder(j);
            var index = Index(dir);
            var positions = j.Book.Chapters.Select((c, i) => new { c.Id, Number = i + 1 }).ToDictionary(x => x.Id, x => x.Number);
            var repeated = new List<string>();
            string previous = null;
            int prevNo = 0;
            j.Review = null;
            using (var pack = OpenPack(dir))
            using (var w = new StreamWriter(tmp, false, new UTF8Encoding(true)))
            {
                w.WriteLine(j.Book.Title + "\r\n作者：" + j.Book.Author);
                foreach (var id in j.Target)
                {
                    if (j.Stop)
                        throw new OperationCanceledException();
                    var text = ReadChecked(j, dir, id, index, pack);
                    if (text == null)
                    {
                        j.Done = j.Target.Length - j.Missing().Length;
                        throw new InvalidDataException("缓存缺失或校验失败，请重试；原文件未替换");
                    }

                    text = text.Trim();
                    int number = positions[id];
                    if (previous == text)
                        repeated.Add(prevNo + "/" + number);
                    previous = text;
                    prevNo = number;
                    w.WriteLine();
                    w.WriteLine(map[id].Title);
                    w.WriteLine(text);
                }
            }

            var digest = Sum(tmp);
            if (j.Stop)
                throw new OperationCanceledException();
            if (replace)
            {
                if (Sum(dest) != j.Digest)
                    throw new IOException("目标文件已变更");
                if (j.Stop)
                    throw new OperationCanceledException();
                if (digest != j.Digest)
                {
                    if (repairing)
                    {
                        // New content may differ from the previously exported book; keep both copies.
                        dest = stem + ".txt";
                        for (int n = 2; File.Exists(dest); n++)
                            dest = stem + " (" + n + ").txt";
                        File.Move(tmp, dest);
                        alternate = true;
                    }
                    else
                        File.Replace(tmp, dest, null);
                }
            }
            else
                File.Move(tmp, dest);
            j.FileName = dest;
            j.Digest = digest;
            j.Review = ReviewText(repeated);
            return alternate;
        }
        finally
        {
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }
}
