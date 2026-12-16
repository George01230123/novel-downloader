using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Linq;

static partial class Store
{
    static string Packed(string dir)
    {
        return Path.Combine(dir, "chapters.v1.zip");
    }

    static ZipArchive OpenPack(string dir)
    {
        try
        {
            return File.Exists(Packed(dir)) ? ZipFile.OpenRead(Packed(dir)) : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    static byte[] Bytes(ZipArchiveEntry entry)
    {
        if (entry == null)
            return null;
        using (var input = entry.Open())
        using (var buffer = new MemoryStream())
        {
            input.CopyTo(buffer);
            return buffer.ToArray();
        }
    }

    // Publish a new archive only after reopening and verifying every entry.
    internal static int Compact(Job job)
    {
        var dir = ChapterFolder(job);
        if (!Portable.Local(dir) || job.Target == null || job.Done != job.Target.Length || job.Missing().Length != 0)
            throw new IOException("请先补齐并校验这本书。");
        var path = Packed(dir);
        var tmp = path + Guid.NewGuid().ToString("N") + ".tmp";
        var index = Index(dir);
        var loose = new List<string>();
        var expected = new Dictionary<string, string>();
        try
        {
            using (var old = OpenPack(dir))
            using (var dest = ZipFile.Open(tmp, ZipArchiveMode.Create))
            {
                if (File.Exists(path) && old == null)
                    throw new IOException("原归档损坏，请先保留副本。");
                foreach (var pair in index)
                {
                    if (!System.Text.RegularExpressions.Regex.IsMatch(pair.Key, "^[A-F0-9]{32}$"))
                        continue;
                    var name = pair.Key + ".txt";
                    var file = Path.Combine(dir, name);
                    bool exists = File.Exists(file);
                    var bytes = exists ? File.ReadAllBytes(file) : Bytes(old == null ? null : old.GetEntry(name));
                    if (bytes == null)
                        continue;
                    if (DigestBytes(bytes) != pair.Value)
                        throw new IOException("章节校验失败，已保留原缓存。");
                    using (var output = dest.CreateEntry(name).Open())
                        output.Write(bytes, 0, bytes.Length);
                    expected.Add(name, pair.Value);
                    if (exists)
                        loose.Add(file);
                }
            }

            using (var check = ZipFile.OpenRead(tmp))
                foreach (var pair in expected)
                    if (DigestBytes(Bytes(check.GetEntry(pair.Key))) != pair.Value)
                        throw new IOException("归档复核失败");
            if (File.Exists(path))
                File.Replace(tmp, path, null);
            else
                File.Move(tmp, path);
            foreach (var file in loose)
                if (Sum(file) == expected[Path.GetFileName(file)])
                    File.Delete(file);
            return loose.Count;
        }
        finally
        {
            if (File.Exists(tmp))
                File.Delete(tmp);
        }
    }

    public static void RecoverCleanup(Job j)
    {
        if (j.Target == null || j.Legacy)
            return;
        var marker = Path.Combine(ChapterFolder(j), "cleanup.pending");
        if (!File.Exists(marker) || !Portable.Local(marker))
            return;
        j.Done = j.Target.Length - j.Missing().Length;
        j.State = "清理中断 · 已核对缓存";
    }

    public static void UnpackForCleanup(Job j)
    {
        var dir = ChapterFolder(j);
        var path = Packed(dir);
        if (!File.Exists(path))
            return;
        var index = Index(dir);
        using (var zip = ZipFile.OpenRead(path))
        {
            foreach (var e in zip.Entries)
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(e.FullName, @"^[0-9A-F]{32}\.txt$"))
                    throw new IOException("归档条目异常");
                var file = Path.Combine(dir, e.FullName);
                var digest = index[e.FullName.Substring(0, 32)];
                if (!File.Exists(file))
                {
                    var bytes = Bytes(e);
                    if (DigestBytes(bytes) != digest)
                        throw new IOException("归档损坏，已停止清理。");
                    Atomic(file, strictUtf8.GetString(bytes));
                }

                if (Sum(file) != digest)
                    throw new IOException("请先修复缓存。");
            }
        }

        File.Delete(path);
    }
}
