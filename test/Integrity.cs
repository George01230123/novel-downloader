using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using TomatoBiquga;

partial class Tests
{
    static void Integrity()
    {
        var b = new BookInfo
        {
            Site = "xbiquwk",
            Title = "校验样本",
            Url = "http://www.xbiquwk.com/1_99/"
        };
        foreach (var id in new[]
        {
            "a",
            "b",
            "c"
        })
            b.Chapters.Add(new ChapterInfo { Id = id, Title = "同名" });
        var j = new Job
        {
            Book = b
        };
        j.Plan(b, false);
        Runner.Workers = 2;
        string[] body =
        {
            "第一段真实样本",
            "第二段真实样本",
            "第三段真实样本"
        };
        for (int i = 0; i < 3; i++)
            Store.Put(j, j.Target[i], body[i]);
        Store.Export(j);
        var index = Path.Combine(Store.ChapterFolder(j), "checksums.v1");
        File.Move(index, index + ".old");
        Check(Store.Unindexed(j) && Store.UpgradeLegacy(j) && j.Missing().Length == 0, "verified migration of old cache");
        var path = Path.Combine(Store.ChapterFolder(j), Store.Hash("b") + ".txt");
        var output = File.ReadAllBytes(j.FileName);
        File.WriteAllText(path, "不应进入输出的异常内容");
        File.Move(index, index + ".second");
        Check(!Store.UpgradeLegacy(j) && !File.Exists(index), "reject unverified legacy cache");
        bool canceled = false;
        try
        {
            Runner.RunSite(j, a => a(), delegate
            {
            }, null, b, () => false);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }

        Check(canceled && output.SequenceEqual(File.ReadAllBytes(j.FileName)), "decline legacy recovery without modifying TXT");
        File.Move(index + ".second", index);
        Check(j.Missing().SequenceEqual(new[] { "b" }), "nonempty corrupt cache detected");
        try
        {
            Store.Export(j);
            throw new Exception("bad export");
        }
        catch (InvalidDataException)
        {
        }

        Check(output.SequenceEqual(File.ReadAllBytes(j.FileName)), "export rechecks and protects previous TXT");
        var fixture = new Fixture();
        Action run = () => Runner.RunSite(j, a => a(), delegate
        {
        }, fixture, b);
        fixture.Read = id =>
        {
            throw new IOException("offline");
        };
        try
        {
            run();
            throw new Exception();
        }
        catch (IOException)
        {
        }

        Check(j.Done == 2 && File.ReadAllText(path).Contains("异常内容") && output.SequenceEqual(File.ReadAllBytes(j.FileName)), "failed repair preserves both originals and correct count");
        int n = 0;
        fixture.Read = id =>
        {
            if (id != "b")
                throw new Exception("wrong chapter");
            n++;
            return body[1];
        };
        run();
        Check(n == 1 && j.Done == 3 && output.SequenceEqual(File.ReadAllBytes(j.FileName)), "repair only damaged chapter");
        Check(Directory.GetFiles("data/recovery", "*.txt", SearchOption.AllDirectories).Any(f => File.ReadAllText(f).Contains("异常内容")), "bad chapter archived");
        File.WriteAllText(path, " \t\n");
        run();
        Check(n == 2 && j.Done == 3 && j.Missing().Length == 0, "whitespace recovered in one retry");
        File.WriteAllBytes(path, new byte[] { 255, 255, 255 });
        run();
        Check(n == 3, "invalid UTF8 recovered");
        Check(!j.State.Contains("重复"), "same titles distinct text retained");
        var original = j.FileName;
        File.WriteAllText(path, " ");
        fixture.Read = id => body[0];
        run();
        string review;
        Check(Store.Scan(j, out review).Length == 0 && review.Contains("1/2"), "offline audit reports duplicate positions");
        Check(original != j.FileName && output.SequenceEqual(File.ReadAllBytes(original)), "changed recovery writes alternate copy");
        Check(j.State.Contains("重复") && File.ReadAllText(j.FileName).Split(new[] { body[0] }, StringSplitOptions.None).Length == 3, "identical adjacent chapters flagged and retained");
    }
}
