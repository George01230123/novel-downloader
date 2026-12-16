using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using TomatoBiquga;

partial class Tests
{
    class Fixture : ISite
    {
        public string Name
        {
            get
            {
                return "fixture";
            }
        }

        public List<BookInfo> Search(string s, Action<string> log)
        {
            throw new NotSupportedException();
        }

        public BookInfo LoadBook(BookInfo b, Action<string> log)
        {
            return b;
        }

        public Func<string, string> Read;
        public string LoadChapter(BookInfo b, ChapterInfo c, Action<string> log)
        {
            return Read(c.Id);
        }
    }

    static void Stability()
    {
        var fan = new Job
        {
            Book = new BookInfo
            {
                Site = "fanqie"
            }
        };
        Check(Store.PlainText(fan, "<p>甲&amp;乙</p>\n<p>丙<br/>丁</p>") == "甲&乙\r\n丙\r\n丁", "paragraphs and breaks to TXT");
        Check(String.IsNullOrWhiteSpace(Store.PlainText(fan, "<p>&nbsp;</p>")) && Store.PlainText(fan, "甲<乙>") == "甲<乙>", "blank markup and literal brackets");
        var root = Environment.CurrentDirectory;
        Directory.SetCurrentDirectory(Directory.CreateDirectory("原目录 A").FullName);
        var b = new BookInfo
        {
            Site = "xbiquwk",
            Title = "迁移测试",
            Url = "http://www.xbiquwk.com/1_2/"
        };
        foreach (string id in new[]
        {
            "1",
            "2",
            "3"
        })
            b.Chapters.Add(new ChapterInfo { Id = id, Title = "章节" + id });
        Check(Window.CountNew(new[] { "1", "2" }, b) == 1, "compare catalog without downloading");
        try
        {
            Window.CountNew(new[] { "1", "4" }, b);
            throw new Exception();
        }
        catch (InvalidDataException)
        {
            Check(true, "reject incomplete catalog");
        }

        var spans = Runner.MissingRanges(b, new HashSet<string> { "1", "3" }).ToArray();
        Check(spans.Length == 2 && spans[0].Item2 == 1 && spans[1].Item1 == 3, "skip saved middle chapter in core requests");
        Check(Runner.MissingRanges(b, new HashSet<string> { "1", "2", "3" }).Single().Item2 == 3, "merge adjacent missing chapters");
        var j = new Job
        {
            Book = b
        };
        var site = new Fixture();
        int calls = 0;
        Action save = () => Store.Save(new List<Job> { j });
        Action run = () => Runner.RunSite(j, a => a(), save, site);
        Runner.Workers = 1;
        site.Read = id =>
        {
            calls++;
            if (id == "2")
            {
                j.Stop = true;
                throw new OperationCanceledException();
            }

            return "正文内容" + id;
        };
        try
        {
            run();
            throw new Exception("stop ignored");
        }
        catch (OperationCanceledException)
        {
        }

        Check(calls == 2 && j.Done == 1 && !Store.Has(j, "2") && !Store.Has(j, "3"), "cancel during request stops subsequent work");
        save();
        var from = Environment.CurrentDirectory;
        var to = Directory.CreateDirectory(Path.Combine(root, "新目录 B")).FullName;
        foreach (var p in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, p.Substring(from.Length + 1));
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            File.Copy(p, target);
        }

        Directory.SetCurrentDirectory(to);
        j = Store.Load().Single();
        calls = 0;
        site.Read = id =>
        {
            calls++;
            return "正文内容" + id;
        };
        run();
        Check(calls == 2 && j.Done == 3 && !Path.IsPathRooted(j.FileName) && !Directory.Exists(Path.Combine(from, "下载")), "resume only missing chapters in moved folder");
        var txt = File.ReadAllText(j.FileName);
        Check(txt.Split(new[] { "正文内容" }, StringSplitOptions.None).Length == 4 && txt.IndexOf("正文内容1") < txt.IndexOf("正文内容2") && txt.IndexOf("正文内容2") < txt.IndexOf("正文内容3"), "ordered output without duplicate chapters");
        var stamp = DateTime.UtcNow.AddHours(-2);
        File.SetLastWriteTimeUtc(j.FileName, stamp);
        stamp = File.GetLastWriteTimeUtc(j.FileName);
        j.Extend = true;
        Runner.RunSite(j, a => a(), save, null, b);
        Check(calls == 2 && File.GetLastWriteTimeUtc(j.FileName) == stamp, "reuse checked catalog and preserve unchanged TXT timestamp");
        j.InitialDone = 1;
        j.StartedTicks = System.Diagnostics.Stopwatch.GetTimestamp() - 60L * System.Diagnostics.Stopwatch.Frequency;
        Check(Window.ProgressText(j).Contains("100%") && Window.ProgressText(j).Contains("章/分"), "progress includes percent and session speed");
        var file = j.FileName;
        File.AppendAllText(file, "手改");
        var before = File.ReadAllBytes(file);
        run();
        Check(j.State.Contains("另存为") && File.ReadAllBytes(file).SequenceEqual(before) && file != j.FileName, "edited TXT unchanged and alternate name visible");
        file = j.FileName;
        j.Stop = true;
        try
        {
            j.Missing();
            throw new Exception();
        }
        catch (OperationCanceledException)
        {
            Check(true, "cancel cache scan");
        }

        try
        {
            Store.Export(j);
            throw new Exception();
        }
        catch (OperationCanceledException)
        {
        }

        Check(File.ReadAllText(file) == txt && Directory.GetFiles("下载", "*.tmp").Length == 0, "cancel export preserves original and removes scratch");
        j.Stop = false;
        j.Folder = Path.GetFullPath("失效的外部目录");
        try
        {
            Store.Export(j);
            throw new Exception();
        }
        catch (DirectoryNotFoundException)
        {
        }

        Check(!Directory.Exists(j.Folder), "missing custom output not recreated");
        j.Folder = "下载";
        b = j.Book;
        b.Chapters.Add(new ChapterInfo { Id = "4", Title = "章节4" });
        j.Extend = true;
        site.Read = id => "   ";
        try
        {
            run();
            throw new Exception();
        }
        catch (InvalidDataException)
        {
        }

        Check(j.Missing().Single() == "4" && File.ReadAllText(file) == txt, "empty response never replaces TXT");
        site.Read = id =>
        {
            throw new IOException("模拟断网");
        };
        try
        {
            run();
            throw new Exception();
        }
        catch (IOException e)
        {
            Check(e.Message == "模拟断网" && j.Missing().Length == 1, "network failure remains resumable");
        }

        site.Read = id => "正文内容" + id;
        run();
        Check(j.Done == 4 && File.ReadAllText(file).Contains("正文内容4"), "resume after network failure");
        var blocked = Path.GetFullPath("不可写");
        File.WriteAllText(blocked, "占位");
        try
        {
            Store.Atomic(Path.Combine(blocked, "file"), "text");
            throw new Exception();
        }
        catch (IOException)
        {
        }

        Check(File.ReadAllText(blocked) == "占位", "write failure preserves existing file");
        save();
        using (var window = new Window())
        {
            typeof(Window).GetMethod("ClearFinished", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).Invoke(window, null);
            var kept = Store.Load();
            Check(kept.Count == 1 && kept[0].Hidden && File.Exists(file), "clear finished hides task but retains shelf and TXT");
        }

        Environment.CurrentDirectory = root;
    }
}
