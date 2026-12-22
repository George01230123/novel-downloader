using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Reflection;
using TomatoBiquga;
partial class Tests {
 static void WorkflowTests(){
  var offline=typeof(Runner).GetMethod("ExportCached",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic);
  Check(offline!=null,"offline export has a separate zero-network entry point");
  var root=Environment.CurrentDirectory;Directory.SetCurrentDirectory(Directory.CreateDirectory("workflow").FullName);
  try{
   var b=new BookInfo{Site="xbiquwk",Title="离线样本",Url="http://www.xbiquwk.com/1_212/"};
   for(int i=1;i<=5;i++)b.Chapters.Add(new ChapterInfo{Id=i.ToString(),Title="第"+i+"章"});
   var j=new Job{Book=b,To=3};j.Plan(b,false);
   for(int i=1;i<=3;i++)Store.Put(j,i.ToString(),"原始正文"+i+"\r\n  第二段");
   offline.Invoke(null,new object[]{j,(Action)delegate{}});
   Check(File.Exists(j.FileName)&&j.Done==3,"offline output from verified chapters");
   var bytes=File.ReadAllBytes(j.FileName);var path=j.FileName;
   File.Delete(path);offline.Invoke(null,new object[]{j,(Action)delegate{}});
   Check(bytes.SequenceEqual(File.ReadAllBytes(j.FileName)),"offline rebuild keeps content and range");
   var bad=Path.Combine(Store.ChapterFolder(j),Store.Hash("2")+".txt");File.WriteAllText(bad,"corrupt");
   try{offline.Invoke(null,new object[]{j,(Action)delegate{}});throw new Exception("damaged offline export accepted");}
   catch(TargetInvocationException e){Check(e.InnerException is InvalidDataException,"offline export rejects corrupt cache without fetching");}
   Check(bytes.SequenceEqual(File.ReadAllBytes(j.FileName)),"damaged offline export keeps previous output");
   Store.Save(new List<Job>{j});Store.Save(new List<Job>{j});var backup=File.ReadAllText("data/books.json.bak");
   File.WriteAllText("data/books.json","{externally damaged");Store.Save(new List<Job>{j});
   var observed=File.ReadAllText("data/books.json.bak");if(observed!=backup){File.WriteAllText("expected-shelf.json",backup);File.WriteAllText("observed-shelf.json",observed);}Check(observed==backup,"save never promotes broken primary over valid backup");
   var malformed="[{\"Book\":null,\"State\":null}]";File.WriteAllText("data/books.json",malformed);
   Check(Store.Load().Count==1&&Store.RecoveredFromBackup,"semantic broken shelf recovers valid backup");
   Store.Save(new List<Job>{j});
   var seed=Sources.Link(j.Book.Url);int calls=0;var site=new Fixture{Read=id=>{calls++;return "new";}};
   j.Stop=false;Store.Put(j,"2","原始正文2\r\n  第二段");
   j.PendingUpdates=10;Runner.RunSite(j,a=>a(),delegate{},site);
   Check(j.PendingUpdates==10,"resume original range retains known pending updates");
   Check(calls==0,"resume reuses stored catalog without chapter requests");
  }finally{Environment.CurrentDirectory=root;}
 }
}



