using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Security.Cryptography;
using TomatoBiquga;
partial class Tests {
 static string BodySum(string body){using(var sha=SHA256.Create())return Convert.ToBase64String(sha.ComputeHash(new UTF8Encoding(false).GetBytes(body)));}
 static void RecoveryTests(){
  var book=new BookInfo{Site="xbiquwk",Title="提交恢复",Url="http://www.xbiquwk.com/1_404/"};book.Chapters.Add(new ChapterInfo{Id="1",Title="第1章"});
  var j=new Job{Book=book};j.Plan(book,false);Store.Put(j,"1","原来正文");
  var dir=Store.ChapterFolder(j);var key=Store.Hash("1");var index=Path.Combine(dir,"checksums.v1");
  File.AppendAllText(index,"\n"+key+" invalid-line\n");
  Check(j.Missing().Length==1,"malformed latest journal entry invalidates previous digest");
  var pending=Path.Combine(dir,key+".pending");
  Store.Atomic(pending,BodySum("新正文"));Store.Atomic(Path.Combine(dir,key+".txt"),"新正文");
  Check(j.Missing().Length==0&&!File.Exists(pending),"interrupted body commit repairs journal before use");
  Store.Atomic(pending,BodySum("另一段"));
  Check(j.Missing().Length==1,"pending body mismatch is never trusted");
  Store.Put(j,"1","再次下载");
  Check(j.Missing().Length==0&&!File.Exists(pending),"retry completes abandoned commit");
  var saved=j.FileName;Store.Export(j);saved=j.FileName;var original=File.ReadAllBytes(saved);
  using(var hold=new FileStream(saved,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
   bool failed=false;try{Store.Export(j);}catch(IOException){failed=true;}Check(failed,"locked output fails without overwriting");
  }
  Check(original.SequenceEqual(File.ReadAllBytes(saved))&&Directory.GetFiles(j.Folder,"*.tmp").Length==0,"locked output preserves original and removes scratch");
 }
 static void Stress(){
  var book=new BookInfo{Site="xbiquwk",Title="五千章压力",Url="http://www.xbiquwk.com/1_5000/"};
  for(int i=1;i<=5000;i++)book.Chapters.Add(new ChapterInfo{Id=i.ToString(),Title="第"+i+"章"});
  var j=new Job{Book=book};var site=new Fixture{Read=id=>id+new string('文',1200)};var clock=System.Diagnostics.Stopwatch.StartNew();
  Runner.RunSite(j,a=>a(),delegate{},site);long fresh=clock.ElapsedMilliseconds;
  clock.Restart();Runner.ExportCached(j,delegate{});long cached=clock.ElapsedMilliseconds;
  clock.Restart();var report=Store.Analyze(j);long audit=clock.ElapsedMilliseconds;
  Check(j.Done==5000&&report.Valid==5000&&report.Missing==0,"5000 chapter stress export and quality complete");
  var old=File.ReadAllBytes(j.FileName);j.Stop=true;bool canceled=false;
  try{Runner.ExportCached(j,delegate{});}catch(OperationCanceledException){canceled=true;}
  Check(canceled&&old.SequenceEqual(File.ReadAllBytes(j.FileName)),"large cached export cancellation keeps output");
  Console.WriteLine("STRESS chapters=5000 fresh_ms="+fresh+" offline_ms="+cached+" audit_ms="+audit+" peak_MiB="+(System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64/1048576)+" files="+Directory.GetFiles(Store.ChapterFolder(j)).Length);
 }
}
