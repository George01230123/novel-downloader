using System;
using System.Collections.Generic;
using TomatoBiquga;

partial class Tests {
 static BookInfo QualityBook(params string[] titles) {
  var book = new BookInfo();
  for (int i = 0; i < titles.Length; i++) book.Chapters.Add(new ChapterInfo { Id = "q" + i, Title = titles[i] });
  return book;
 }
 static string[] QualityIds(BookInfo book) {
  var ids = new List<string>();
  foreach (var chapter in book.Chapters) ids.Add(chapter.Id);
  return ids.ToArray();
 }
 static QualityReport QualityRun(BookInfo book, params string[] texts) {
  var bodies = new Dictionary<string, string>();
  for (int i = 0; i < texts.Length; i++) bodies.Add(book.Chapters[i].Id, texts[i]);
  return Quality.Analyze(book, QualityIds(book), id => bodies[id], null);
 }
 static int QualityCount(QualityReport report, string kind) {
  int count = 0;
  foreach (var issue in report.Issues) if (issue.Kind == kind) count++;
  return count;
 }
 static bool QualityAt(QualityReport report, string kind, int number, int related) {
  foreach (var issue in report.Issues)
   if (issue.Kind == kind && issue.Number == number && issue.Related == related) return true;
  return false;
 }
 static void QualityTests() {
  var book = QualityBook("同名", "同名", "第三章", "第四章");
  var r = QualityRun(book, " \t甲 乙\r\n 丙 \r\n", "另一篇正文", "甲 乙\n丙", "甲  乙\n丙");
  Check(QualityCount(r, "Duplicate") == 1 && QualityAt(r, "Duplicate", 3, 1), "quality nonadjacent duplicate with normalized lines and spaces");
  Check(r.Valid == 4 && r.Missing == 0 && r.Total == 4, "quality duplicates remain valid; same titles do not imply duplicates");
  Check(r.Characters == 14, "quality counts nonwhitespace characters including retained duplicates");
  Check(r.Summary.Contains("4") && r.Details().Contains("目录 3 / 1") && r.Details().Contains("均已保留"), "quality readable report with catalogue positions");
  r = QualityRun(book, "重复正文", "不同正文", "重复正文", "重复正文");
  Check(QualityCount(r, "Duplicate") == 2 && QualityAt(r, "Duplicate", 3, 1) && QualityAt(r, "Duplicate", 4, 1), "quality all duplicates refer to first occurrence");

  r = QualityRun(QualityBook("第一章", "第二章", "第三章", "第四章"), null, " \t\r\n　", "章节加载失败", "真实正文");
  Check(r.Total == 4 && r.Missing == 1 && r.Valid == 1 && QualityCount(r, "Invalid") == 2, "quality missing and invalid bodies counted separately");
  Check(Quality.IsClearlyInvalid(null) && Quality.IsClearlyInvalid("　\r\n ") && Quality.IsClearlyInvalid("章节加载失败。"), "quality definite empty and exact error pages");
  Check(Quality.IsClearlyInvalid("<html><body>502 Bad Gateway</body></html>"), "quality complete tiny HTML error document");
  Check(!Quality.IsClearlyInvalid("<p>加载失败</p>") && !Quality.IsClearlyInvalid("他说：章节加载失败。随后继续赶路。"), "quality preserves markup fragments and quoted errors");
  Check(!Quality.IsClearlyInvalid("失败") && !Quality.IsClearlyInvalid("完") && !Quality.IsClearlyInvalid(new string('文', 500) + "章节加载失败"), "quality conservative invalid detection for short and long narrative");

  r = QualityRun(QualityBook("第一章", "第二章", "第三章", "第四章"), "若 a < b 且 c > d，就出发。", "<p>故事段落</p>", "正文。最新网址请收藏本站。", "屏幕显示章节加载失败，主角关掉了屏幕。");
  Check(!QualityAt(r, "Html", 1, 0) && QualityAt(r, "Html", 2, 0), "quality literal less-than preserved; real markup warned");
  Check(QualityCount(r, "Advertisement") == 1 && QualityCount(r, "LoadError") == 1 && r.Valid == 4, "quality residues warn without rejecting prose");

  book = QualityBook("序", "公告", "后记", "第一章", "第二章", "第三章", "第四章", "第五章", "第六章", "第七章", "第八章", "第九章");
  var texts = new string[12];
  for (int i = 0; i < texts.Length; i++) texts[i] = i < 4 ? "短文" + i : new string((char)('甲' + i), 1200);
  r = QualityRun(book, texts);
  Check(QualityCount(r, "Short") == 1 && QualityAt(r, "Short", 4, 0), "quality adequate samples flag short prose but exclude preface notices and epilogue");
  r = QualityRun(QualityBook("第一章", "第二章", "第三章"), "短", new string('甲', 1200), new string('乙', 1200));
  Check(QualityCount(r, "Short") == 0, "quality insufficient sample does not flag short chapter");
  r = QualityRun(QualityBook("第一章", "第二章", "第三章", "第四章", "第五章", "第六章", "第七章", "第八章"), "甲", "乙", "丙", "丁", "戊", "己", "庚", "辛");
  Check(QualityCount(r, "Short") == 0, "quality consistently short book does not trigger warnings");

  book = QualityBook("第一章 起", "第三章 续", "第四章 终");
  r = QualityRun(book, "甲", "乙", "丙");
  Check(QualityCount(r, "NumberGap") == 1 && QualityAt(r, "NumberGap", 2, 1), "quality contiguous targets detect Chinese chapter number gap");
  book = QualityBook("第１节", "第３节", "第4章", "第8节");
  r = QualityRun(book, "甲", "乙", "丙", "丁");
  Check(QualityCount(r, "NumberGap") == 1, "quality fullwidth numbers supported and chapter-section transitions ignored");
  book = QualityBook("第一千零一章", "第一千零三章", "第1004章");
  r = QualityRun(book, "甲", "乙", "丙");
  Check(QualityCount(r, "NumberGap") == 1 && QualityAt(r, "NumberGap", 2, 1), "quality Chinese thousands and Arabic numbering share chapter type");
  book = QualityBook("第98章", "第99章", "第1章", "第2章");
  r = QualityRun(book, "甲", "乙", "丙", "丁");
  Check(QualityCount(r, "NumberGap") == 0, "quality volume numbering reset is not missing chapters");
  book = QualityBook("第一卷 第十章", "第二卷 第三十章", "第二卷 第三十一章");
  r = QualityRun(book, "甲", "乙", "丙");
  Check(QualityCount(r, "NumberGap") == 0, "quality explicit volume change suppresses forward gap");
  book = QualityBook("第十章", "第二卷", "第三十章"); book.Chapters[1].IsVolume = true;
  r = QualityRun(book, "甲", "卷", "乙");
  Check(QualityCount(r, "NumberGap") == 0, "quality volume marker breaks numbering sequence");
  book = QualityBook("第一章", "序言", "第三章");
  r = QualityRun(book, "甲", "序", "乙");
  Check(QualityCount(r, "NumberGap") == 0, "quality nonnumbered title breaks numbering sequence");
  book = QualityBook("第一章", "第二章", "第三章", "第五章");
  int reads = 0;
  r = Quality.Analyze(book, new[] { "q0", "q2" }, id => { reads++; return id; }, null);
  Check(reads == 2 && QualityCount(r, "NumberGap") == 0, "quality disjoint selected targets do not imply missing chapters");
  r = Quality.Analyze(book, new[] { "q2", "q0" }, id => id, null);
  Check(QualityCount(r, "NumberGap") == 0, "quality reversed targets do not imply missing chapters");
  r = Quality.Analyze(book, new[] { "q2", "q3" }, id => id, null);
  Check(QualityAt(r, "NumberGap", 4, 3), "quality subset report uses full catalogue positions");

  bool stopped = false; reads = 0;
  try { Quality.Analyze(book, QualityIds(book), id => { reads++; return "正文"; }, () => true); }
  catch (OperationCanceledException) { stopped = true; }
  Check(stopped && reads == 0, "quality cancellation before read");
  stopped = false;
  try { Quality.Analyze(book, QualityIds(book), id => { reads++; return "正文"; }, () => reads > 0); }
  catch (OperationCanceledException) { stopped = true; }
  Check(stopped && reads == 1, "quality cancellation immediately after callback; no next read");
  r = Quality.Analyze(book, new string[0], id => { throw new Exception("unexpected read"); }, null);
  Check(r.Total == 0 && r.Valid == 0 && r.Issues.Count == 0, "quality empty selection");
  bool propagated = false;
  try { Quality.Analyze(book, new[] { "q0" }, id => { throw new InvalidOperationException("read failed"); }, null); }
  catch (InvalidOperationException) { propagated = true; }
  Check(propagated, "quality callback failures are not silently treated as missing");

  string source = " 开头  \r\n\r\n　第二段\r末段\n";
  string normalized = " 开头  \r\n\r\n　第二段\r\n末段\r\n";
  Check(Quality.Format(source, false) == normalized, "quality format only normalizes newline with indent disabled");
  string formatted = Quality.Format(source, true);
  Check(formatted == "　　开头  \r\n\r\n　　第二段\r\n　　末段\r\n", "quality indent retains paragraphs blank lines trailing spaces and final newline");
  Check(Quality.Format(formatted, true) == formatted, "quality format indentation is idempotent");
  Check(Quality.Format(null, true) == "" && Quality.Format("\n\n", true) == "\r\n\r\n", "quality format empty input and blank paragraphs");
  Check(Quality.Format("<p>文字</p>\na < b", false) == "<p>文字</p>\r\na < b", "quality format retains HTML and literal angle brackets");
 }
}
