using System;
using System.IO;
using System.Linq;
using System.Text;
partial class Tests {
 static void ExportOptionsTests(){
  var b=new TomatoBiquga.BookInfo{Site="xbiquwk",Title="净化测试",Url="http://www.xbiquwk.com/1_4400/"};b.Chapters.Add(new TomatoBiquga.ChapterInfo{Id="1",Title="第1章"});
  var j=new Job{Book=b};j.Plan(b,false);string raw="这是完整的正文段落。\r\n请收藏本站，最新网址https://example.test\r\n这是第二段。";Store.Put(j,"1",raw);
  var field=typeof(Job).GetField("CleanText");Check(field!=null,"export cleaning is an explicit reversible setting");field.SetValue(j,true);Runner.ExportCached(j,delegate{});
  Check(!File.ReadAllText(j.FileName).Contains("请收藏本站")&&Store.CheckedReader(j)("1")==raw,"clean output preserves original cached text");
  field.SetValue(j,false);Runner.ExportCached(j,delegate{});Check(File.ReadAllText(j.FileName).Contains("请收藏本站"),"unchecking cleaning recovers original line offline");
 }
}
