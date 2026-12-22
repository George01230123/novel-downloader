using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;

partial class Tests {
 static void MaintenanceWrite(string root,string relative,string text){
  string path=Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar));
  Directory.CreateDirectory(Path.GetDirectoryName(path));File.WriteAllText(path,text);
 }
 static void MaintenanceThrows<T>(Action action,string label) where T:Exception {
  bool failed=false;try{action();}catch(T){failed=true;}Check(failed,label);
 }
 static void MaintenanceZip(string path,params string[] entries){
  using(var file=new FileStream(path,FileMode.CreateNew))using(var zip=new ZipArchive(file,ZipArchiveMode.Create))
   for(int i=0;i<entries.Length;i+=2)using(var writer=new StreamWriter(zip.CreateEntry(entries[i]).Open()))writer.Write(entries[i+1]);
 }
 static void MaintenanceJunction(string path,string target){
  var start=new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System),"cmd.exe"),
   "/d /c mklink /J \""+path+"\" \""+target+"\""){
   UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true
  };
  using(var process=System.Diagnostics.Process.Start(start)){
   string output=process.StandardOutput.ReadToEnd()+process.StandardError.ReadToEnd();process.WaitForExit();
   if(process.ExitCode!=0)throw new IOException("无法创建隔离测试 junction："+output);
  }
 }
 static void MaintenanceReparseTests(string run){
  string area=Path.Combine(run,"reparse"),root=Path.Combine(area,"source"),outside=Path.Combine(area,"outside");
  MaintenanceWrite(root,"data/books.json","[]");MaintenanceWrite(root,"data/tmp/recent","recent");
  MaintenanceWrite(outside,"old.tmp","outside sentinel");
  string old=Path.Combine(outside,"old.tmp");File.SetLastWriteTimeUtc(old,DateTime.UtcNow.AddDays(-2));
  string tmpLink=Path.Combine(root,"data/tmp/link"),dataLink=Path.Combine(root,"data/link"),parentLink=Path.Combine(area,"parent-link");
  MaintenanceJunction(tmpLink,outside);MaintenanceJunction(dataLink,outside);MaintenanceJunction(parentLink,outside);
  try{
   Check(Maintenance.Measure(root,null).Files==2,"maintenance measure skips directory junctions");
   string archive=Path.Combine(area,"safe.zip");Maintenance.Backup(root,archive,null);
   using(var file=File.OpenRead(archive))using(var zip=new ZipArchive(file,ZipArchiveMode.Read))
    Check(!zip.Entries.Any(e=>e.FullName.Contains("/link/")),"maintenance backup skips directory junctions");
   Check(Maintenance.CleanTemporary(root,null)==0&&File.ReadAllText(old)=="outside sentinel","maintenance clean skips junctions under tmp");
   MaintenanceThrows<IOException>(()=>Maintenance.RestoreCopy(archive,Path.Combine(parentLink,"restore"),null),"maintenance restore refuses junction parent");
   MaintenanceThrows<IOException>(()=>Maintenance.Backup(root,Path.Combine(parentLink,"backup.zip"),null),"maintenance backup refuses junction destination parent");
   Directory.Delete(tmpLink);File.Delete(Path.Combine(root,"data/tmp/recent"));Directory.Delete(Path.Combine(root,"data/tmp"));MaintenanceJunction(tmpLink=Path.Combine(root,"data/tmp"),outside);
   Check(Maintenance.CleanTemporary(root,null)==0&&File.Exists(old),"maintenance clean skips reparse tmp itself");
   Directory.Delete(tmpLink);Directory.Delete(dataLink);File.Delete(Path.Combine(root,"data/books.json"));Directory.Delete(Path.Combine(root,"data"));
   MaintenanceJunction(dataLink=Path.Combine(root,"data"),outside);
   Check(Maintenance.CleanTemporary(root,null)==0&&File.Exists(old),"maintenance clean skips reparse data itself");
  }finally{
   // Unlink only; never recursively delete a junction target.
   foreach(string link in new[]{tmpLink,dataLink,parentLink})if(Directory.Exists(link)&&(File.GetAttributes(link)&FileAttributes.ReparsePoint)!=0)Directory.Delete(link);
  }
 }
 // Called by the main test thread; fixtures and archives stay beneath the approved work tree.
 static void MaintenanceTests(){
  // The existing runner changes CurrentDirectory; anchor fixtures to the source tree instead.
  string project=AppDomain.CurrentDomain.BaseDirectory;
  while(!File.Exists(Path.Combine(project,"src","Maintenance.cs"))){
   var parent=Directory.GetParent(project.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar));
   if(parent==null)throw new DirectoryNotFoundException("未找到维护测试源码根目录");project=parent.FullName;
  }
  string work=Path.Combine(project,"work","v3.0","maintenance");
  Directory.CreateDirectory(work);string run=Path.Combine(work,"tests-"+Guid.NewGuid().ToString("N"));
  Directory.CreateDirectory(run);string root=Path.Combine(run,"source");Directory.CreateDirectory(root);
  string outside=Path.Combine(run,"external.txt");File.WriteAllText(outside,"external sentinel");
  var jobs=new List<Job>{new Job{Folder=run,FileName=outside}};
  MaintenanceWrite(root,"data/books.json",new JavaScriptSerializer().Serialize(jobs));
  MaintenanceWrite(root,"data/books.json.bak","[]");
  MaintenanceWrite(root,"下载/书.txt","download");
  MaintenanceWrite(root,"data/chapters/book/chapter.txt","chapter");
  MaintenanceWrite(root,"data/chapters/book/checksums.v1","digest");
  MaintenanceWrite(root,"data/recovery/old.txt","recovery");
  MaintenanceWrite(root,"data/tmp/old.tmp","old");
  MaintenanceWrite(root,"data/tmp/recent.tmp","recent");
  MaintenanceWrite(root,"data/tmp/nested/old.tmp","nested");
  MaintenanceWrite(root,"data/logs/error.log","log");
  MaintenanceWrite(root,"data/tomato/logs/core.log","tomato log");
  MaintenanceWrite(root,"data/tomato/cache/keep","cache");
  MaintenanceWrite(root,"data/cache/keep","cache");
  MaintenanceWrite(root,"fanqie-core/TomatoNovelDownloader.exe","core");
  MaintenanceWrite(root,"data/tomato/stray.EXE","binary");
  MaintenanceWrite(root,"下载/core/native.dll","binary");
  MaintenanceWrite(root,"NovelLite.exe","app");
  MaintenanceWrite(root,"readme.txt","other");
  string old=Path.GetFullPath(Path.Combine(root,"data/tmp/old.tmp")),nested=Path.GetFullPath(Path.Combine(root,"data/tmp/nested/old.tmp"));
  File.SetLastWriteTimeUtc(old,DateTime.UtcNow.AddHours(-25));File.SetLastWriteTimeUtc(nested,DateTime.UtcNow.AddDays(-2));
  var before=Directory.GetFiles(root,"*",SearchOption.AllDirectories).ToDictionary(p=>p,p=>File.ReadAllBytes(p));
  var usage=Maintenance.Measure(root,null);
  Check(usage.Files==before.Count,"maintenance measure counts every ordinary file");
  Check(usage.Downloads==new FileInfo(Path.Combine(root,"下载/书.txt")).Length&&
   usage.Chapters==new FileInfo(Path.Combine(root,"data/chapters/book/chapter.txt")).Length+new FileInfo(Path.Combine(root,"data/chapters/book/checksums.v1")).Length,
   "maintenance classifies downloads and chapter digests");
  Check(usage.Downloads+usage.Chapters+usage.Core+usage.Recovery+usage.Temporary+usage.Logs+usage.Other==before.Sum(p=>(long)p.Value.Length),"maintenance categories account for all bytes");
  Check(usage.Core>0&&usage.Recovery>0&&usage.Temporary>0&&usage.Logs>0&&usage.Other>0&&usage.Details().Contains("字节"),"maintenance space details include all categories");
  Check(before.All(p=>p.Value.SequenceEqual(File.ReadAllBytes(p.Key))),"maintenance measure is read only");
  MaintenanceThrows<OperationCanceledException>(()=>Maintenance.Measure(root,()=>true),"maintenance measure cancellation");
  int polls=0;MaintenanceThrows<OperationCanceledException>(()=>Maintenance.Measure(root,()=>++polls>5),"maintenance measure cancels during traversal");
  string archive=Path.Combine(run,"portable.zip");
  Check(Maintenance.Backup(root,archive,null)==archive,"maintenance backup returns ZIP path");
  using(var file=File.OpenRead(archive))using(var zip=new ZipArchive(file,ZipArchiveMode.Read)){
   var names=zip.Entries.Select(e=>e.FullName).ToArray();
   Check(names.All(n=>n.StartsWith("data/")||n.StartsWith("下载/")),"maintenance ZIP has only portable roots");
   Check(names.Contains("data/chapters/book/checksums.v1")&&!names.Any(n=>n.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)||n.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)),"maintenance ZIP contains digests and excludes executables");
   Check(!names.Contains("external.txt"),"maintenance backup never collects configured external paths");
  }
  byte[] archiveBytes=File.ReadAllBytes(archive);
  MaintenanceThrows<IOException>(()=>Maintenance.Backup(root,archive,null),"maintenance backup never overwrites existing ZIP");
  Check(archiveBytes.SequenceEqual(File.ReadAllBytes(archive)),"maintenance existing ZIP preserved");
  string racedZip=Path.Combine(run,"raced.zip");bool raced=false;
  MaintenanceThrows<IOException>(()=>Maintenance.Backup(root,racedZip,delegate{
   if(!raced)foreach(string temp in Directory.GetFiles(run,".maintenance-*.tmp")){
    try{using(var probe=new FileStream(temp,FileMode.Open,FileAccess.Read,FileShare.None)){} }
    catch(IOException){continue;}
    File.WriteAllText(racedZip,"racing sentinel");raced=true;break;
   }
   return false;
  }),"maintenance backup handles destination created before commit");
  Check(raced&&File.ReadAllText(racedZip)=="racing sentinel"&&Directory.GetFiles(run,".maintenance-*.tmp").Length==0,"maintenance racing ZIP is preserved and own temporary removed");
  MaintenanceThrows<IOException>(()=>Maintenance.Backup(root,Path.Combine(root,"data","self.zip"),null),"maintenance rejects backup inside source data");
  string canceledZip=Path.Combine(run,"canceled.zip");polls=0;
  MaintenanceThrows<OperationCanceledException>(()=>Maintenance.Backup(root,canceledZip,()=>++polls>8),"maintenance backup cancellation during work");
  Check(!File.Exists(canceledZip)&&Directory.GetFiles(run,".maintenance-*.tmp").Length==0,"maintenance canceled backup removes own temporary ZIP");
  string locked=Path.Combine(root,"data/chapters/book/chapter.txt");
  using(var held=new FileStream(locked,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
   MaintenanceThrows<IOException>(()=>Maintenance.Backup(root,Path.Combine(run,"failed.zip"),null),"maintenance backup IO failure");
  Check(!File.Exists(Path.Combine(run,"failed.zip"))&&Directory.GetFiles(run,".maintenance-*.tmp").Length==0,"maintenance failed backup removes own temporary ZIP");
  string restored=Path.Combine(run,"restored");
  Check(Maintenance.RestoreCopy(archive,restored,null)==restored,"maintenance restores into new copy");
  Check(File.ReadAllText(Path.Combine(restored,"data/chapters/book/checksums.v1"))=="digest"&&File.ReadAllText(outside)=="external sentinel","maintenance round trip preserves digests and external sentinel");
  MaintenanceThrows<IOException>(()=>Maintenance.RestoreCopy(archive,restored,null),"maintenance restore rejects existing directory");
  string occupied=Path.Combine(run,"occupied");File.WriteAllText(occupied,"sentinel");
  MaintenanceThrows<IOException>(()=>Maintenance.RestoreCopy(archive,occupied,null),"maintenance restore rejects existing file");
  string racedRestore=Path.Combine(run,"raced-restore");bool racedDirectory=false;
  MaintenanceThrows<IOException>(()=>Maintenance.RestoreCopy(archive,racedRestore,delegate{
   if(!racedDirectory&&Directory.GetDirectories(run,".maintenance-restore-*").Any(p=>File.Exists(Path.Combine(p,"data/books.json")))){
    Directory.CreateDirectory(racedRestore);File.WriteAllText(Path.Combine(racedRestore,"sentinel"),"keep");racedDirectory=true;
   }
   return false;
  }),"maintenance restore handles destination created before commit");
  Check(racedDirectory&&File.ReadAllText(Path.Combine(racedRestore,"sentinel"))=="keep","maintenance racing restore target preserved");
  string canceledRestore=Path.Combine(run,"canceled-restore");polls=0;
  MaintenanceThrows<OperationCanceledException>(()=>Maintenance.RestoreCopy(archive,canceledRestore,()=>++polls>65),"maintenance restore cancellation during extraction");
  Check(!Directory.Exists(canceledRestore)&&Directory.GetDirectories(run,".maintenance-restore-*").Length==0,"maintenance canceled restore removes staging directory");
  string fallback=Path.Combine(run,"fallback.zip");MaintenanceZip(fallback,"data/books.json","{broken","data/books.json.bak","[]");
  Maintenance.RestoreCopy(fallback,Path.Combine(run,"fallback"),null);
  Check(File.ReadAllText(Path.Combine(run,"fallback/data/books.json"))=="{broken","maintenance valid backup shelf suffices without Store.Load repair");
  int number=0;
  foreach(string bad in new[]{"../escape","/data/escape","C:/escape","data/../escape","data/./escape","data//escape","data\\escape","data/escape:ads","data/name. ","data/NUL.txt","data/COM1.txt","other/file","data/run.EXE"}){
   string badZip=Path.Combine(run,"bad-path-"+(number++)+".zip"),dest=badZip+"-restore";
   MaintenanceZip(badZip,"data/books.json","[]",bad,"sentinel");
   MaintenanceThrows<InvalidDataException>(()=>Maintenance.RestoreCopy(badZip,dest,null),"maintenance rejects ZIP path "+bad);
   Check(!Directory.Exists(dest),"maintenance rejected ZIP leaves no destination");
  }
  foreach(string shelf in new[]{"null","{}","[","[1]","[null]"}){
   string badZip=Path.Combine(run,"bad-shelf-"+(number++)+".zip");MaintenanceZip(badZip,"data/books.json",shelf);
   MaintenanceThrows<InvalidDataException>(()=>Maintenance.RestoreCopy(badZip,badZip+"-restore",null),"maintenance rejects invalid List<Job> shelf "+shelf);
  }
  foreach(string[] entries in new[]{new[]{"data/books.json","[]","DATA/BOOKS.JSON","[]"},new[]{"data/books.json","[]","data/file","x","data/file/child","x"},new[]{"下载/book.txt","x"}}){
   string badZip=Path.Combine(run,"bad-layout-"+(number++)+".zip");MaintenanceZip(badZip,entries);
   MaintenanceThrows<InvalidDataException>(()=>Maintenance.RestoreCopy(badZip,badZip+"-restore",null),"maintenance rejects duplicate, conflicting or missing shelf layout");
  }
  string linkZip=Path.Combine(run,"symlink.zip");
  using(var file=new FileStream(linkZip,FileMode.CreateNew))using(var zip=new ZipArchive(file,ZipArchiveMode.Create)){
   using(var writer=new StreamWriter(zip.CreateEntry("data/books.json").Open()))writer.Write("[]");
   var entry=zip.CreateEntry("data/link");entry.ExternalAttributes=unchecked((int)0xa1ff0000);
   using(var writer=new StreamWriter(entry.Open()))writer.Write("outside");
  }
  MaintenanceThrows<InvalidDataException>(()=>Maintenance.RestoreCopy(linkZip,linkZip+"-restore",null),"maintenance rejects ZIP symlink");
  // Patch central-directory declarations only; no large allocation or disk expansion required.
  string bomb=Path.Combine(run,"bomb.zip");MaintenanceZip(bomb,"data/books.json","[]","data/big","x");
  byte[] bytes=File.ReadAllBytes(bomb);
  for(int i=0;i<=bytes.Length-46;i++)if(BitConverter.ToUInt32(bytes,i)==0x02014b50){Array.Copy(BitConverter.GetBytes((uint)1073741825),0,bytes,i+24,4);break;}
  File.WriteAllBytes(bomb,bytes);
  MaintenanceThrows<InvalidDataException>(()=>Maintenance.RestoreCopy(bomb,bomb+"-restore",null),"maintenance rejects oversized declared ZIP entry before extraction");
  string totalBomb=Path.Combine(run,"total-bomb.zip");var bombEntries=new List<string>{"data/books.json","[]"};
  for(int i=0;i<9;i++){bombEntries.Add("data/big"+i);bombEntries.Add("x");}
  MaintenanceZip(totalBomb,bombEntries.ToArray());bytes=File.ReadAllBytes(totalBomb);int central=0;
  for(int i=0;i<=bytes.Length-46;i++)if(BitConverter.ToUInt32(bytes,i)==0x02014b50&&central++>0)Array.Copy(BitConverter.GetBytes((uint)1073741824),0,bytes,i+24,4);
  File.WriteAllBytes(totalBomb,bytes);
  MaintenanceThrows<InvalidDataException>(()=>Maintenance.RestoreCopy(totalBomb,totalBomb+"-restore",null),"maintenance rejects excessive total declared ZIP output");
  string shortZip=Path.Combine(run,"false-length.zip");MaintenanceZip(shortZip,"data/books.json","[]","data/payload","actual payload");
  bytes=File.ReadAllBytes(shortZip);central=0;
  for(int i=0;i<=bytes.Length-46;i++)if(BitConverter.ToUInt32(bytes,i)==0x02014b50&&central++>0)Array.Copy(BitConverter.GetBytes((uint)0),0,bytes,i+24,4);
  File.WriteAllBytes(shortZip,bytes);
  MaintenanceThrows<InvalidDataException>(()=>Maintenance.RestoreCopy(shortZip,shortZip+"-restore",null),"maintenance checks actual streamed output against declaration");
  MaintenanceThrows<OperationCanceledException>(()=>Maintenance.CleanTemporary(root,()=>true),"maintenance clean cancellation before mutation");
  Check(File.Exists(old),"maintenance canceled clean preserves old temporary file");
  Check(Maintenance.CleanTemporary(root,null)==2,"maintenance cleans only ordinary temporary files at least 24 hours old");
  Check(File.Exists(Path.Combine(root,"data/tmp/recent.tmp"))&&before.Where(p=>!p.Key.Equals(old)&&!p.Key.Equals(nested)).All(p=>File.Exists(p.Key)&&p.Value.SequenceEqual(File.ReadAllBytes(p.Key))),"maintenance clean preserves recent files and all protected trees");
  Check(Maintenance.CleanTemporary(root,null)==0,"maintenance clean is idempotent");
  Check(Directory.GetDirectories(run,".maintenance-restore-*").Length==0,"maintenance all rejected restores clean their staging directories");
  MaintenanceReparseTests(run);
  Console.WriteLine("Maintenance fixtures: "+run);
 }
}
