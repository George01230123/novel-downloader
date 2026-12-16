using System.IO.Compression;
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections.Generic;
using System.Security.Cryptography;

// One append-only digest journal per book. A missing or torn entry never authorizes data.
static partial class Store
{
    static readonly object journalLock = new object ();
    static readonly UTF8Encoding strictUtf8 = new UTF8Encoding(false, true);
    static string IndexFile(string dir)
    {
        return Path.Combine(dir, "checksums.v1");
    }

    static string DigestBytes(byte[] bytes)
    {
        using (var hash = SHA256.Create())
            return Convert.ToBase64String(hash.ComputeHash(bytes));
    }

    static Dictionary<string, string> Index(string dir)
    {
        var entries = new Dictionary<string, string>();
        var path = IndexFile(dir);
        lock (journalLock)
        {
            if (File.Exists(path))
                foreach (var row in File.ReadLines(path))
                {
                    if (row.Length == 77 && row[32] == ' ')
                        entries[row.Substring(0, 32)] = row.Substring(33);
                }
        }

        return entries;
    }

    static bool Usable(string text)
    {
        if (String.IsNullOrWhiteSpace(text) || text.IndexOf('\0') >= 0 || text.IndexOf('\ufffd') >= 0)
            return false;
        var t = text.Trim();
        if (t.Length > 160)
            return true;
        return t != "请登录后阅读" && t != "本章需要付费阅读" && t != "章节加载失败" && t != "访问过于频繁，请稍后再试";
    }

    static string ReadChecked(Job j, string dir, string id, Dictionary<string, string> index, ZipArchive pack)
    {
        var key = Hash(id);
        string expected;
        if (!index.TryGetValue(key, out expected))
            return null;
        try
        {
            var file = Path.Combine(dir, key + ".txt");
            var bytes = File.Exists(file) ? File.ReadAllBytes(file) : Bytes(pack == null ? null : pack.GetEntry(key + ".txt"));
            if (bytes == null)
                return null;
            if (DigestBytes(bytes) != expected)
                return null;
            var text = PlainText(j, strictUtf8.GetString(bytes));
            return Usable(text) ? text : null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    // A legacy cache can be trusted only if the entire reconstructed TXT matches its previous export digest.
    internal static bool UpgradeLegacy(Job j)
    {
        if (j.Target == null || j.Target.Length == 0 || String.IsNullOrEmpty(j.Digest))
            return false;
        var dir = ChapterFolder(j);
        if (File.Exists(IndexFile(dir)) || !Directory.Exists(dir))
            return false;
        var map = j.Book.Chapters.ToDictionary(c => c.Id);
        var rows = new StringBuilder();
        try
        {
            using (var sha = SHA256.Create())
            using (var stream = new CryptoStream(Stream.Null, sha, CryptoStreamMode.Write))
            {
                using (var w = new StreamWriter(stream, new UTF8Encoding(true), 4096, true))
                {
                    w.WriteLine(j.Book.Title + "\r\n作者：" + j.Book.Author);
                    foreach (var id in j.Target)
                    {
                        if (j.Stop)
                            throw new OperationCanceledException();
                        if (!map.ContainsKey(id))
                            return false;
                        var raw = File.ReadAllBytes(ChapterPath(dir, id));
                        var body = PlainText(j, strictUtf8.GetString(raw));
                        if (!Usable(body))
                            return false;
                        rows.AppendLine(Hash(id) + " " + DigestBytes(raw));
                        w.WriteLine();
                        w.WriteLine(map[id].Title);
                        w.WriteLine(body.Trim());
                    }
                }

                stream.FlushFinalBlock();
                if (Convert.ToBase64String(sha.Hash) != j.Digest)
                    return false;
            }
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        Atomic(IndexFile(dir), rows.ToString());
        return true;
    }

    internal static bool PreviouslySaved(Job j, IEnumerable<string> missing)
    {
        var dir = ChapterFolder(j);
        var index = Index(dir);
        return missing.Any(id => index.ContainsKey(Hash(id)) || File.Exists(ChapterPath(dir, id)));
    }

    internal static bool Unindexed(Job j)
    {
        var dir = ChapterFolder(j);
        return Directory.Exists(dir) && !File.Exists(IndexFile(dir)) && Directory.EnumerateFiles(dir, "*.txt").Any();
    }

    internal static string[] Scan(Job j)
    {
        return Scan(j, false, null);
    }

    internal static string[] Scan(Job j, out string review)
    {
        var repeated = new List<string>();
        var gaps = Scan(j, true, repeated);
        review = ReviewText(repeated);
        return gaps;
    }

    static string ReviewText(List<string> repeated)
    {
        return repeated.Count == 0 ? null : "疑似重复 " + repeated.Count + " 对 · 目录 " + String.Join("、", repeated.Take(6)) + (repeated.Count > 6 ? " 等" : "") + "，均已保留";
    }

    static string[] Scan(Job j, bool audit, List<string> repeated)
    {
        var dir = ChapterFolder(j);
        var index = Index(dir);
        var gaps = new List<string>();
        var positions = audit ? j.Book.Chapters.Select((c, i) => new { c.Id, Number = i + 1 }).ToDictionary(x => x.Id, x => x.Number) : null;
        string prev = null;
        int prevNo = 0;
        using (var pack = OpenPack(dir))
            foreach (var id in j.Target)
            {
                if (j.Stop)
                    throw new OperationCanceledException();
                var text = ReadChecked(j, dir, id, index, pack);
                if (text == null)
                {
                    gaps.Add(id);
                    prev = null;
                    continue;
                }

                if (audit)
                {
                    text = text.Trim();
                    int no = positions[id];
                    if (prev == text)
                        repeated.Add(prevNo + "/" + no);
                    prev = text;
                    prevNo = no;
                }
            }

        return gaps.ToArray();
    }

    public static bool Has(Job j, string id)
    {
        var dir = ChapterFolder(j);
        using (var pack = OpenPack(dir))
            return ReadChecked(j, dir, id, Index(dir), pack) != null;
    }

    public static bool Put(Job j, string id, string text)
    {
        if (!Usable(PlainText(j, text)))
            return false;
        var dir = ChapterFolder(j);
        var key = Hash(id);
        var path = Path.Combine(dir, key + ".txt");
        var digest = DigestBytes(strictUtf8.GetBytes(text));
        if (File.Exists(path))
        {
            var archive = Directory.CreateDirectory(Path.Combine("data", "recovery", "chapters", Hash(j.Key)));
            File.Copy(path, Path.Combine(archive.FullName, key + "-" + Guid.NewGuid().ToString("N") + ".txt"), false);
        }

        Atomic(path, text);
        lock (journalLock)
        {
            File.AppendAllText(IndexFile(dir), "\n" + key + " " + digest + "\n", strictUtf8);
        }

        return true;
    }
}
