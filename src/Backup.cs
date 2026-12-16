using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using System.Security.Cryptography;

static partial class Portable
{
    public class Info
    {
        public int Format, Books, Mode;
        public string Version, Time;
        public string[] Skipped;
        public Dictionary<string, string> Hashes;
    }

    const string Record = "backup.v1.json";
    static JavaScriptSerializer Codec()
    {
        return new JavaScriptSerializer
        {
            MaxJsonLength = int.MaxValue
        };
    }

    static void AddChecked(ZipArchive zip, string path, string name, Dictionary<string, string> hashes)
    {
        using (var f = File.OpenRead(path))
        using (var sha = SHA256.Create())
        {
            hashes.Add(name, Convert.ToBase64String(sha.ComputeHash(f)));
            f.Position = 0;
            using (var output = zip.CreateEntry(name, CompressionLevel.Fastest).Open())
                f.CopyTo(output);
        }
    }

    static void Manifest(ZipArchive zip, Dictionary<string, string> hashes, int count, int mode, List<string> missing)
    {
        var info = new Info
        {
            Format = 1,
            Time = DateTime.Now.ToString("s"),
            Books = count,
            Mode = mode,
            Version = typeof(Portable).Assembly.GetName().Version.ToString(),
            Skipped = missing.ToArray(),
            Hashes = hashes
        };
        using (var w = new StreamWriter(zip.CreateEntry(Record).Open()))
            w.Write(Codec().Serialize(info));
    }

    public static string Verify(string path, string output)
    {
        using (var zip = ZipFile.OpenRead(path))
        {
            var record = zip.GetEntry(Record);
            if (record == null)
                throw new InvalidDataException("缺少新版校验清单。旧版备份请手动解压到新目录。");
            Info info;
            using (var r = new StreamReader(record.Open()))
                info = Codec().Deserialize<Info>(r.ReadToEnd());
            if (info.Format != 1 || info.Hashes.Count + 1 != zip.Entries.Count || !info.Hashes.ContainsKey("data/books.json"))
                throw new InvalidDataException("清单不完整");
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var root = output == null ? null : Path.GetFullPath(output).TrimEnd('\\') + "\\";
            if (root != null && (Directory.Exists(root) || File.Exists(output)))
                throw new IOException("请选择全新的目录。");
            foreach (var e in zip.Entries)
            {
                var n = e.FullName;
                if (!seen.Add(n) || n.Contains("\\") || n.Contains(":") || n.Split('/').Any(x => x.Length == 0 || x.EndsWith(".") || x.EndsWith(" ")))
                    throw new InvalidDataException("条目路径无效");
                if (n == Record)
                    continue;
                using (var input = e.Open())
                using (var sha = SHA256.Create())
                    if (!info.Hashes.ContainsKey(n) || Convert.ToBase64String(sha.ComputeHash(input)) != info.Hashes[n])
                        throw new InvalidDataException("备份校验失败 " + n);
            }

            if (root != null)
            {
                foreach (var e in zip.Entries)
                {
                    if (e.FullName == Record)
                        continue;
                    var target = Path.GetFullPath(Path.Combine(root, e.FullName));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException();
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    e.ExtractToFile(target, false);
                    if (Store.Sum(target) != info.Hashes[e.FullName])
                        throw new IOException("恢复后校验失败，请勿使用此目录。");
                }
            }

            return String.Format("校验通过 · v{0} · {1} · {2} 本 · {3} 个文件\r\n{4}\r\n未包含 TXT {5} 本 {6}", info.Version, info.Time, info.Books, info.Hashes.Count, info.Mode == 1 ? "续传备份，恢复后请将程序放在 data 旁。" : "便携迁移包", info.Skipped.Length, String.Join("、", info.Skipped));
        }
    }
}
