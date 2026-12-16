using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.IO.Compression;
using System.Web.Script.Serialization;

static class Portable
{
    const string Core = @"fanqie-core\TomatoNovelDownloader.exe";
    public static bool HasCore
    {
        get
        {
            return File.Exists(Core);
        }
    }

    public static string Relative(string path)
    {
        var root = Path.GetFullPath(".").TrimEnd('\\');
        var full = Path.GetFullPath(path);
        if (full.TrimEnd('\\').Equals(root, StringComparison.OrdinalIgnoreCase))
            return ".";
        if (!full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase))
            return full;
        var name = full.Substring(root.Length + 1).TrimEnd('\\');
        var current = root;
        foreach (var part in name.Split('\\'))
        {
            current = Path.Combine(current + "\\", part);
            if ((Directory.Exists(current) || File.Exists(current)) && Linked(current))
                return full;
        }

        return name;
    }

    static bool Linked(string path)
    {
        return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
    }

    public static bool Local(string path)
    {
        return !String.IsNullOrWhiteSpace(path) && !Path.IsPathRooted(Relative(path));
    }

    public static void Normalize(Job j)
    {
        j.Folder = Relative(String.IsNullOrWhiteSpace(j.Folder) ? "下载" : j.Folder);
        if (!String.IsNullOrWhiteSpace(j.FileName))
            j.FileName = Relative(j.FileName);
    }

    public static IEnumerable<string> Files(string dir)
    {
        if (!Directory.Exists(dir))
            yield break;
        if (!Local(dir))
            throw new IOException("数据目录包含链接，请单独备份：" + dir);
        foreach (var f in Directory.EnumerateFiles(dir))
            if (!Linked(f))
                yield return f;
        foreach (var sub in Directory.EnumerateDirectories(dir))
            foreach (var f in Files(sub))
                yield return f;
    }

    public static int Clean()
    {
        int count = 0;
        if (Directory.Exists("data/tmp") && Local("data/tmp"))
            foreach (var f in Directory.EnumerateFiles("data/tmp", "tb_*"))
            {
                if (!Linked(f) && System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f), @"^tb_(?:img_)?[a-f0-9]{32}\.(html|bin)$") && File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1))
                {
                    File.Delete(f);
                    count++;
                }
            }

        return count;
    }

    public static void ClearBook(Job j)
    {
        if (j.Target == null || j.Target.Length == 0 || j.Done != j.Target.Length || !File.Exists(j.FileName) || Store.Sum(j.FileName) != j.Digest || j.Missing().Length != 0)
            throw new IOException("仅能清理已完整导出、TXT 未改动且缓存校验通过的任务。");
        var dir = Store.ChapterFolder(j);
        if (!Local(dir))
            throw new IOException("无法清理链接目录");
        foreach (var id in j.Target)
            File.Delete(Path.Combine(dir, Store.Hash(id) + ".txt"));
        j.Done = 0;
        j.State = "已清理缓存 · TXT 保留";
    }

    public static void Backup(string destination, List<Job> jobs, int mode)
    {
        var tmp = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write))
            {
                if (mode == 0)
                {
                    var json = new JavaScriptSerializer
                    {
                        MaxJsonLength = int.MaxValue
                    };
                    var data = json.Serialize(new { books = jobs.Select(j => new { j.Book.Title, j.Book.Author, j.Book.Url, j.From, j.To, j.Done, j.Total, j.Target }).ToArray() });
                    using (var writer = new StreamWriter(stream))
                        writer.Write(data);
                }
                else
                    using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                    {
                        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        Action<string> add = path =>
                        {
                            var name = Relative(path);
                            if (Path.IsPathRooted(name)) throw new IOException("请单独备份外部链接文件。");
                            if (!seen.Add(name))
                                return;
                            if (Path.GetFullPath(path).Equals(Path.GetFullPath(tmp), StringComparison.OrdinalIgnoreCase))
                                return;
                            zip.CreateEntryFromFile(path, name.Replace('\\', '/'), CompressionLevel.Fastest);
                        };
                        add("data/books.json");
                        foreach (var p in new[]
                        {
                            "data/options.txt",
                            "data/books.json.bak"
                        })
                            if (File.Exists(p))
                                add(p);
                        foreach (var folder in new[]
                        {
                            "data/chapters",
                            "data/tomato",
                            "data/recovery"
                        })
                            foreach (var p in Files(folder))
                                add(p);
                        if (mode == 2)
                        {
                            zip.CreateEntryFromFile(System.Reflection.Assembly.GetEntryAssembly().Location, "小说下载器.exe");
                            foreach (var p in new[]
                            {
                                "LICENSE",
                                "NOTICE.md",
                                "README.md"
                            })
                                add(p);
                            if (HasCore)
                            {
                                add(Core);
                                add(@"fanqie-core\LICENSE-upstream.txt");
                            }

                            foreach (var j in jobs)
                                if (Local(j.FileName) && j.FileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                                    add(j.FileName);
                        }
                    }
            }

            File.Move(tmp, destination);
        }
        finally
        {
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }
}
