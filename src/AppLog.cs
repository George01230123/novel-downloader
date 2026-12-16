using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

static class AppLog
{
    static readonly object gate = new object ();
    static readonly Regex Url = new Regex("https?://[^\\s\"'<>]+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Secret = new Regex(@"(?i)\b(password|passwd|token|authorization|cookie|secret)\b\s*[:=]\s*[^\s,;]+", RegexOptions.Compiled);
    const long Limit = 1024 * 1024, TotalLimit = 8 * 1024 * 1024;
    static string HideUrl(Match m)
    {
        Uri u;
        if (!Uri.TryCreate(m.Value, UriKind.Absolute, out u))
            return "[网址已隐藏]";
        return u.Scheme + "://" + u.DnsSafeHost + (u.IsDefaultPort ? "" : ":" + u.Port) + "/[路径与参数已隐藏]";
    }

    static string Clean(string s)
    {
        if (String.IsNullOrEmpty(s))
            return "";
        s = Url.Replace(s, new MatchEvaluator(HideUrl));
        s = Secret.Replace(s, "$1=[已隐藏]");
        s = s.Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
        return s.Length > 1200 ? s.Substring(0, 1200) + "…" : s;
    }

    public static void Error(string stage, Exception ex)
    {
        try
        {
            var dir = Path.Combine("data", "logs");
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, "error-" + DateTime.Now.ToString("yyyyMMdd") + ".log");
            var type = ex == null ? "UnknownException" : ex.GetType().FullName;
            var message = ex == null ? "" : ex.Message;
            var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " [ERROR] " + Clean(stage) + " | " + type + ": " + Clean(message) + Environment.NewLine;
            lock (gate)
            {
                var bytes = Encoding.UTF8.GetByteCount(line);
                var current = File.Exists(path) ? new FileInfo(path).Length : 0;
                var total = Directory.GetFiles(dir, "error-*.log").Sum(x => new FileInfo(x).Length);
                if (current + bytes > Limit || total + bytes > TotalLimit)
                    return;
                File.AppendAllText(path, line, new UTF8Encoding(false));
            }
        }
        catch
        {
        }
    }

    public static string Latest()
    {
        try
        {
            var dir = Path.Combine("data", "logs");
            if (!Directory.Exists(dir))
                return null;
            return Directory.GetFiles(dir, "error-*.log").OrderByDescending(x => File.GetLastWriteTimeUtc(x)).FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }
}
