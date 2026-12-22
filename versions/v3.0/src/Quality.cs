using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using TomatoBiquga;

public class QualityIssue {
 public string Kind, Message;
 // One-based catalogue positions; Related is zero when there is no related chapter.
 public int Number, Related;
}

public class QualityReport {
 public int Total, Valid, Missing, Invalid;
 // Non-whitespace UTF-16 characters in usable bodies, including duplicates.
 public long Characters;
 public List<QualityIssue> Issues = new List<QualityIssue>();
 public string Summary { get { return "共 " + Total + " 章，可用 " + Valid + " 章，缺失 " + Missing + " 章，异常 " + Invalid + " 章，正文 " + Characters + " 字符，提示 " + Issues.Count + " 项"; } }
 public string Details() {
  var b = new StringBuilder(Summary);
  foreach (var issue in Issues) {
   b.Append("\r\n目录 ").Append(issue.Number);
   if (issue.Related > 0) b.Append(" / ").Append(issue.Related);
   b.Append("：").Append(issue.Message);
  }
  return b.ToString();
 }
}

// Pure analysis: read supplies Store.PlainText output, null means missing.
// Cancellation throws OperationCanceledException; no partial report is returned.
public static class Quality {
 static readonly Regex Html = new Regex(@"</?(?:html|head|body|title|script|style|div|p|br|a|span|iframe|h[1-6])(?:\s+[^<>]*|\s*/?)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
 static readonly Regex Ads = new Regex(@"加入书签|最新网址|手机用户请|下载.{0,12}(?:APP|客户端)|(?:请|欢迎).{0,8}(?:收藏本站|访问本站)|天才一秒记住", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
 static readonly Regex Errors = new Regex(@"章节加载失败|加载失败|正文加载中|请登录后阅读|本章需要付费阅读|访问过于频繁|502\s+Bad Gateway|503\s+Service Unavailable|404\s+Not Found", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
 static readonly Regex Special = new Regex(@"公告|通知|请假|感言|后记|後記|序章|序言|前言|楔子|尾声|番外|(?:^|[\s：:])序(?:$|[\s：:])", RegexOptions.CultureInvariant);
 static readonly Regex Heading = new Regex(@"^\s*(?:(?<volume>第[0-9０-９零〇一二两三四五六七八九十百千万]+卷)\s*[:：、.\-]?\s*)?第(?<n>[0-9０-９零〇一二两三四五六七八九十百千万]+)(?<unit>章|节)(?=$|[^0-9０-９零〇一二两三四五六七八九十百千万章节])", RegexOptions.CultureInvariant);
 sealed class Sample { public int Number, Length; }
 sealed class Position { public int Index; public ChapterInfo Chapter; }
 static void Cancel(Func<bool> canceled) { if (canceled != null && canceled()) throw new OperationCanceledException(); }
 static void Add(QualityReport r, string kind, int number, int related, string message) {
  r.Issues.Add(new QualityIssue { Kind = kind, Number = number, Related = related, Message = message });
 }
 static string Lines(string text) { return (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n'); }
 static string Normalize(string text) {
  var lines = Lines(text).Split('\n');
  for (int i = 0; i < lines.Length; i++) lines[i] = lines[i].Trim();
  return String.Join("\n", lines).Trim();
 }
 static int Length(string text) {
  int count = 0;
  foreach (char c in text) if (!Char.IsWhiteSpace(c)) count++;
  return count;
 }
 public static bool IsClearlyInvalid(string text) {
  if (String.IsNullOrWhiteSpace(text)) return true;
  if (text.Length > 256) return false;
  // Exact page messages only: quoted errors and narrative around them survive.
  string t = text.Trim().TrimEnd('。', '.', '！', '!').TrimEnd();
  string[] pages = { "章节加载失败", "加载失败", "正文加载中", "请登录后阅读", "本章需要付费阅读", "访问过于频繁，请稍后再试", "章节加载失败，请稍后重试", "加载失败，请稍后重试", "正文加载中，请稍候", "404 Not Found", "502 Bad Gateway", "503 Service Unavailable" };
  foreach (string page in pages) if (String.Equals(t, page, StringComparison.OrdinalIgnoreCase)) return true;
  // Only a complete tiny HTML document with a known error as its entire visible text.
  if (Regex.IsMatch(t, @"\A(?:<!doctype\s+html>\s*)?<html(?:\s[^<>]*)?>[\s\S]*</html>\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) {
   string visible = Html.Replace(t, "").Trim();
   foreach (string page in pages) if (String.Equals(visible, page, StringComparison.OrdinalIgnoreCase)) return true;
  }
  return false;
 }
 public static string Format(string text, bool indent) {
  var lines = Lines(text).Split('\n');
  if (indent) for (int i = 0; i < lines.Length; i++) {
   if (!String.IsNullOrWhiteSpace(lines[i])) lines[i] = "　　" + lines[i].TrimStart(' ', '\t', '　');
  }
  return String.Join("\r\n", lines);
 }
 static bool Numeral(string value, out int number) {
  value = value.Normalize(NormalizationForm.FormKC);
  if (Int32.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number)) return number > 0;
  long total = 0, section = 0, digit = 0;
  foreach (char c in value) {
   int d = "零一二三四五六七八九".IndexOf(c);
   if (c == '〇') d = 0; if (c == '两') d = 2;
   if (d >= 0) { digit = d; continue; }
   int unit = c == '十' ? 10 : c == '百' ? 100 : c == '千' ? 1000 : c == '万' ? 10000 : 0;
   if (unit == 0) { number = 0; return false; }
   if (unit == 10000) { total += (section + digit) * unit; section = digit = 0; }
   else { section += (digit == 0 ? 1 : digit) * unit; digit = 0; }
  }
  long result = total + section + digit;
  number = result <= Int32.MaxValue ? (int)result : 0;
  return number > 0;
 }
 public static QualityReport Analyze(BookInfo book, string[] target, Func<string, string> read, Func<bool> canceled) {
  if (book == null) throw new ArgumentNullException("book");
  if (target == null) throw new ArgumentNullException("target");
  if (read == null) throw new ArgumentNullException("read");
  Cancel(canceled);
  var positions = new Dictionary<string, Position>();
  for (int i = 0; i < book.Chapters.Count; i++) {
   Cancel(canceled);
   var chapter = book.Chapters[i];
   if (chapter != null && chapter.Id != null) positions[chapter.Id] = new Position { Index = i, Chapter = chapter };
  }
  var report = new QualityReport { Total = target.Length };
  var hashes = new Dictionary<string, int>();
  var samples = new List<Sample>();
  int previousIndex = -2, previousNumber = 0, previousPosition = 0;
  string previousUnit = null, previousVolume = null;
  using (var sha = SHA256.Create()) foreach (string id in target) {
   Cancel(canceled);
   Position pos;
   if (id == null || !positions.TryGetValue(id, out pos)) throw new ArgumentException("目标章节不在目录中", "target");
   int number = pos.Index + 1, parsed = 0;
   string title = pos.Chapter.Title ?? "";
   Match heading = Heading.Match(title);
   bool numbered = !pos.Chapter.IsVolume && heading.Success && Numeral(heading.Groups["n"].Value, out parsed);
   string unit = heading.Groups["unit"].Value, volume = heading.Groups["volume"].Value;
   if (numbered && previousIndex + 1 == pos.Index && previousUnit == unit && previousVolume == volume && (long)parsed > (long)previousNumber + 1)
    Add(report, "NumberGap", number, previousPosition, "章节号由 " + previousNumber + " 跳至 " + parsed + "，请核对目录（仅提示）");
   previousIndex = pos.Index; previousNumber = parsed; previousPosition = number;
   previousUnit = numbered ? unit : null; previousVolume = numbered ? volume : null;
   string text = read(id);
   Cancel(canceled);
   if (text == null) { report.Missing++; Add(report, "Missing", number, 0, "正文缺失"); continue; }
   if (IsClearlyInvalid(text)) { report.Invalid++; Add(report, "Invalid", number, 0, "空正文或明确的短错误页"); continue; }
   text = Normalize(text);
   int length = Length(text);
   report.Valid++; report.Characters += length;
   string hash = Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
   Cancel(canceled);
   int related;
   if (hashes.TryGetValue(hash, out related)) Add(report, "Duplicate", number, related, "正文与目录 " + related + " 相同，均已保留");
   else hashes.Add(hash, number);
   bool html = Html.IsMatch(text), ad = Ads.IsMatch(text), error = Errors.IsMatch(text);
   if (html) Add(report, "Html", number, 0, "疑似 HTML 标签残留，正文已保留");
   if (ad) Add(report, "Advertisement", number, 0, "疑似广告残留，正文已保留");
   if (Regex.IsMatch(text,@"本章未完[，,。]?|请点击下一页|下页继续阅读")) Add(report,"Truncated",number,0,"疑似分页或截断提示，请核对，正文已保留");
   if (error) Add(report, "LoadError", number, 0, "疑似加载错误残留，正文已保留");
   if (!pos.Chapter.IsVolume && !Special.IsMatch(title.Trim()) && !html && !ad && !error)
    samples.Add(new Sample { Number = number, Length = length });
  }
  Cancel(canceled);
  if (samples.Count >= 8) {
   var lengths = new List<int>();
   foreach (var sample in samples) { Cancel(canceled); lengths.Add(sample.Length); }
   lengths.Sort();
   int median = lengths[lengths.Count / 2];
   if (median >= 800) foreach (var sample in samples) {
    Cancel(canceled);
    if (sample.Length < 300 && sample.Length < median / 5)
     Add(report, "Short", sample.Number, 0, "正文偏短（" + sample.Length + " 字符；普通章节中位数 " + median + "），请核对，正文已保留");
   }
  }
  Cancel(canceled);
  return report;
 }
}

