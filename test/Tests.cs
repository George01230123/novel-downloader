using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using TomatoBiquga;

partial class Tests
{
    static void Check(bool b, string label)
    {
        if (!b)
            throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    static void TestInvalidShelf()
    {
        Directory.CreateDirectory("data");
        File.WriteAllText("data/books.json", "{primary broken");
        File.WriteAllText("data/books.json.bak", "{backup broken");
        bool stopped = false;
        try
        {
            Store.Load();
        }
        catch (InvalidDataException ex)
        {
            stopped = ex.Message.Contains("原文件已保留");
        }

        Check(stopped, "refuse startup when shelf and backup are both unreadable");
        Check(File.ReadAllText("data/books.json") == "{primary broken" && File.ReadAllText("data/books.json.bak") == "{backup broken", "preserve both unreadable shelf files");
    }

    static void TestLog()
    {
        var logger = typeof(Tests).Assembly.GetType("AppLog");
        Check(logger != null, "diagnostic logger available");
        var error = logger.GetMethod("Error", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        error.Invoke(null, new object[] { "搜索", new IOException("failed https://example.test/book?id=secret-token") });
        var logs = Directory.GetFiles("data/logs", "error-*.log");
        Check(logs.Length == 1, "diagnostic log created");
        var latest = logger.GetMethod("Latest", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, null) as string;
        Check(!String.IsNullOrEmpty(latest) && File.Exists(latest), "latest diagnostic log path is available to UI");
        var log = File.ReadAllText(logs[0]);
        Check(log.Contains("搜索") && log.Contains("IOException"), "diagnostic log includes stage and exception type");
        Check(!log.Contains("secret-token") && log.Contains("example.test"), "diagnostic log redacts URL path and query");
    }

    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            Execute(args);
            return Environment.ExitCode;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return 1;
        }
    }

    static void Execute(string[] args)
    {
        // Never execute destructive fixtures in the caller's working directory.
        var root = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "runs", "v2.3.0", Guid.NewGuid().ToString("N"));
        if (Directory.Exists(root))
            throw new IOException("测试目录已存在");
        Directory.CreateDirectory(root);
        Directory.SetCurrentDirectory(root);
        if (Directory.GetFileSystemEntries(root).Length != 0)
            throw new IOException("测试目录必须为空");
        Console.WriteLine("Sandbox: " + root);
        if (args.Length == 1 && args[0] == "bench")
        {
            Bench();
            return;
        }

        if (args.Length > 0 && (args[0] == "core" || args[0] == "fan"))
        {
            var core = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "fanqie-core"));
            Directory.CreateDirectory("fanqie-core");
            foreach (var n in new[]
            {
                "TomatoNovelDownloader.exe",
                "LICENSE-upstream.txt"
            })
                File.Copy(Path.Combine(core, n), Path.Combine("fanqie-core", n));
        }

        if (args.Length > 0)
        {
            if (args[0] == "log")
            {
                TestLog();
                return;
            }

            if (args[0] == "invalid-shelf")
            {
                TestInvalidShelf();
                return;
            }

            if (args[0] != "core" && args[0] != "fan" && args[0] != "ordinary")
                throw new ArgumentException("未知测试参数");
            Probe.Run(args[0]);
            return;
        }

        TestPortable();
        var fixture = new List<Dictionary<string, object>>();
        for (int i = 0; i < 115; i++)
            fixture.Add(new Dictionary<string, object> { { "site", "xbiquwk" }, { "key", "/1_" + (10000 + i) + "/" }, { "title", "书架测试" + i }, { "author", "作者测试" }, { "url", "http://www.xbiquwk.com/1_" + (10000 + i) + "/" }, { "file", Path.GetFullPath("sentinel.txt") } });
        File.WriteAllText("legacy.json", new JavaScriptSerializer().Serialize(new Dictionary<string, object> { { "version", 1 }, { "books", fixture } }));
        var b = new BookInfo
        {
            Site = "xbiquwk",
            Title = "测试",
            Url = "http://www.xbiquwk.com/1_1/"
        };
        for (int i = 1; i <= 102; i++)
            b.Chapters.Add(new ChapterInfo { Id = i.ToString(), Title = "第" + i + "章" });
        Directory.CreateDirectory("out");
        Job j = new Job
        {
            Book = b,
            From = 1,
            To = 100,
            Folder = "out"
        };
        j.Plan(b, false);
        Check(j.Target.Length == 100, "range");
        try
        {
            new Job
            {
                From = 3,
                To = 103
            }.Plan(b, false);
            throw new Exception();
        }
        catch (InvalidDataException)
        {
            Check(true, "reject overflow");
        }

        Store.Save(new List<Job> { j });
        j.State = "最新快照";
        Store.Save(new List<Job> { j });
        var expectedBackup = File.ReadAllText("data/books.json.bak");
        File.WriteAllText("data/books.json", "{broken json");
        var recovered = Store.Load();
        Check(recovered.Count == 1 && recovered[0].State != "最新快照", "recover corrupt shelf from previous snapshot");
        var recoveryFlag = typeof(Tests).Assembly.GetType("Store").GetProperty("RecoveredFromBackup", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Check(recoveryFlag != null && (bool)recoveryFlag.GetValue(null, null), "report that backup recovery occurred");
        j = recovered.First();
        Store.Save(recovered);
        var damaged = Directory.GetFiles("data/recovery", "books-corrupt-*.json");
        Check(damaged.Length == 1 && File.ReadAllText(damaged[0]) == "{broken json", "preserve damaged shelf before repair");
        Check(File.ReadAllText("data/books.json.bak") == expectedBackup, "preserve good backup during recovery save");
        j = Store.Load().First();
        Check(j.Missing().Length == 100, "read restored shelf after recovery");
        for (int i = 1; i <= 100; i++)
            if (i != 83)
                Store.Put(j, i.ToString(), "正文" + i);
        Store.Save(new List<Job> { j });
        j = Store.Load().First();
        Check(j.Missing().Single() == "83", "restart + gap");
        try
        {
            Store.Export(j);
            throw new Exception();
        }
        catch (InvalidDataException)
        {
            Check(true, "no partial export");
        }

        Store.Put(j, "83", "正文83");
        Directory.CreateDirectory("out");
        File.WriteAllText("out/测试.txt", "原文");
        Store.Export(j);
        Check(File.ReadAllText("out/测试.txt") == "原文" && !File.ReadAllText(j.FileName).Contains("正文101") && File.ReadAllText(j.FileName).Contains("正文83"), "safe export");
        b.Chapters.Add(new ChapterInfo { Id = "103", Title = "新增" });
        j.Plan(b, false);
        Check(j.Target.Length == 100, "no scope creep");
        j.Plan(b, true);
        Check(j.Target.Length == 101 && j.Target.Last() == "103", "only new");
        Store.Put(j, "103", "新增");
        var old = j.FileName;
        File.AppendAllText(old, "手动编辑");
        Store.Export(j);
        Check(old != j.FileName && File.ReadAllText(old).EndsWith("手动编辑"), "external edit protected");
        var list = new List<Job>();
        Store.Import("legacy.json", list);
        Store.Import("legacy.json", list);
        Check(list.Count == 115 && list.All(x => x.FileName == null), "115 synthetic legacy records, idempotent, paths isolated");
        Stability();
        Integrity();
        TestLog();
    }
}
