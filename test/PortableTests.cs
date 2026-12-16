using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using TomatoBiquga;

partial class Tests
{
    static void TestPortable()
    {
        var root = Environment.CurrentDirectory;
        Directory.CreateDirectory("origin");
        Directory.SetCurrentDirectory("origin");
        try
        {
            var b = new BookInfo
            {
                Title = "移 动",
                Site = "xbiquwk",
                Url = "https://www.xbiquwk.com/1_22/"
            };
            b.Chapters.Add(new ChapterInfo { Id = "1", Title = "1" });
            var j = new Job
            {
                Book = b,
                Folder = Path.GetFullPath(@"藏书\科幻"),
                Done = 1
            };
            var jobs = new List<Job>
            {
                j
            };
            j.Plan(b, false);
            Portable.Normalize(j);
            Check(j.Folder == @"藏书\科幻" && !Portable.Local(@"..\origin-copy") && !Portable.Local(@"..\external"), "nested portable paths and sibling boundary");
            Store.Put(j, "1", "测试正文");
            Store.Export(j);
            j.FileName = Path.GetFullPath(j.FileName);
            Portable.Normalize(j);
            Check(!Path.IsPathRooted(j.FileName), "portable export filename");
            Store.Save(jobs);
            File.WriteAllText(@"藏书\科幻\private.txt", "unrelated");
            foreach (var name in new[]
            {
                "LICENSE",
                "README.md",
                "NOTICE.md"
            })
                File.WriteAllText(name, "sample");
            Portable.Backup("shelf.json", jobs, 0);
            var imported = new List<Job>();
            Store.Import("shelf.json", imported);
            Check(imported.Count == 1 && imported[0].Legacy, "metadata import");
            Portable.Backup("resume.zip", jobs, 1);
            using (var z = ZipFile.OpenRead("resume.zip"))
                Check(z.GetEntry("data/books.json") != null && z.GetEntry("小说下载器.exe") == null, "resume only");
            Portable.Backup("move.zip", jobs, 2);
            ZipFile.ExtractToDirectory("move.zip", "../restore");
            Directory.SetCurrentDirectory("../restore");
            var moved = Store.Load().Single();
            Check(File.Exists(moved.FileName) && moved.Missing().Length == 0 && !File.Exists(@"藏书\科幻\private.txt"), "restore without unrelated files");
            var txt = File.ReadAllBytes(moved.FileName);
            File.AppendAllText(moved.FileName, "!");
            try
            {
                Portable.ClearBook(moved);
                throw new Exception("unsafe cleanup");
            }
            catch (IOException)
            {
            }

            Check(moved.Missing().Length == 0, "edited TXT prevents cleanup");
            File.WriteAllBytes(moved.FileName, txt);
            Portable.ClearBook(moved);
            Check(moved.Missing().Length == 1 && File.Exists(moved.FileName), "explicit cleanup keeps TXT");
            Directory.CreateDirectory("data/tmp");
            var tmp = "data/tmp/tb_" + Guid.NewGuid().ToString("N") + ".html";
            File.WriteAllText(tmp, "");
            File.SetLastWriteTimeUtc(tmp, DateTime.UtcNow.AddDays(-2));
            File.WriteAllText("data/tmp/private.txt", "");
            Check(Portable.Clean() == 1 && File.Exists("data/tmp/private.txt"), "only expired network leftovers");
        }
        finally
        {
            Directory.SetCurrentDirectory(root);
        }
    }
}
