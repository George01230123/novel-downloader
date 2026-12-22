using System;
using System.IO;
using System.IO.Compression;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

public class SpaceUsage {
 public long Downloads,Chapters,Core,Recovery,Temporary,Logs,Other;
 public int Files;
 public string Details(){
  return String.Format(CultureInfo.InvariantCulture,
   "下载：{0:N0} 字节\r\n章节及摘要：{1:N0} 字节\r\n核心：{2:N0} 字节\r\n恢复副本：{3:N0} 字节\r\n临时文件：{4:N0} 字节\r\n日志：{5:N0} 字节\r\n其他：{6:N0} 字节\r\n文件：{7:N0}",
   Downloads,Chapters,Core,Recovery,Temporary,Logs,Other,Files);
 }
}

public static class Maintenance {
 // Bound both declared and actual output. Limits are deliberately independent of compression ratio.
 const int MaxEntries=100000,MaxShelfBytes=32*1024*1024;
 const long MaxFileBytes=1024L*1024*1024,MaxTotalBytes=8L*1024*1024*1024;
 static void Cancel(Func<bool> canceled){if(canceled!=null&&canceled())throw new OperationCanceledException();}
 static bool IsLink(string path){return (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;}
 static bool Exists(string path){
  try{File.GetAttributes(path);return true;}
  catch(FileNotFoundException){return false;}
  catch(DirectoryNotFoundException){return false;}
 }
 static string Full(string path){
  if(String.IsNullOrWhiteSpace(path))throw new ArgumentException("路径不能为空", "path");
  string full=Path.GetFullPath(path);string drive=Path.GetPathRoot(full);
  return full.Length>drive.Length?full.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar):full;
 }
 // Check ancestors too: a normal child of a junction is still outside the requested tree.
 static void NoLinks(string path){
  for(string p=Full(path);!String.IsNullOrEmpty(p);p=Path.GetDirectoryName(p))
   if(Exists(p)&&IsLink(p))throw new IOException("路径包含重解析点："+p);
 }
 static string Root(string root){
  root=Full(root);NoLinks(root);
  if(!Directory.Exists(root))throw new DirectoryNotFoundException(root);
  return root;
 }
 static bool Under(string path,string directory){
  return path.Equals(directory,StringComparison.OrdinalIgnoreCase)||
   path.StartsWith(directory.TrimEnd('\\','/')+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
 }
 // Yield only ordinary files. Each directory is rechecked before enumeration.
 static IEnumerable<string> FilesIn(string directory,Func<bool> canceled){
  var pending=new Stack<string>();pending.Push(directory);
  while(pending.Count>0){
   Cancel(canceled);string dir=pending.Pop();NoLinks(dir);
   foreach(string p in Directory.EnumerateFileSystemEntries(dir)){
    Cancel(canceled);var a=File.GetAttributes(p);
    if((a&FileAttributes.ReparsePoint)!=0)continue;
    if((a&FileAttributes.Directory)!=0)pending.Push(p);else yield return p;
   }
  }
 }
 static bool Prefix(string path,string prefix){return path.StartsWith(prefix+"/",StringComparison.OrdinalIgnoreCase);}
 static bool Binary(string path){
  string ext=Path.GetExtension(path).ToLowerInvariant();
  return ext==".exe"||ext==".dll"||ext==".com"||ext==".sys"||ext==".so"||ext==".dylib"||ext==".pdb"||ext==".msi";
 }
 static bool CorePath(string path){
  foreach(string part in path.Split('/'))
   if(part.Equals("fanqie-core",StringComparison.OrdinalIgnoreCase)||part.Equals("core",StringComparison.OrdinalIgnoreCase))return true;
  return Binary(path);
 }
 public static SpaceUsage Measure(string root,Func<bool> canceled){
  Cancel(canceled);root=Root(root);var usage=new SpaceUsage();
  foreach(string file in FilesIn(root,canceled)){
   string rel=file.Substring(root.TrimEnd('\\','/').Length+1).Replace('\\','/');long size=new FileInfo(file).Length;
   checked{
    usage.Files++;
    if(Prefix(rel,"下载")&&!CorePath(rel))usage.Downloads+=size;
    else if(Prefix(rel,"data/chapters"))usage.Chapters+=size;
    else if(Prefix(rel,"data/recovery"))usage.Recovery+=size;
    else if(Prefix(rel,"data/tmp"))usage.Temporary+=size;
    else if(Prefix(rel,"logs")||Prefix(rel,"data/logs")||
     (Prefix(rel,"data")&&rel.IndexOf("/logs/",StringComparison.OrdinalIgnoreCase)>=0))usage.Logs+=size;
    else if(CorePath(rel)||Prefix(rel,"data/tomato"))usage.Core+=size;
    else usage.Other+=size;
   }
  }
  Cancel(canceled);return usage;
 }
 static string ParentForNew(string destination){
  if(Exists(destination))throw new IOException("目标已存在："+destination);
  string parent=Path.GetDirectoryName(destination);
  if(String.IsNullOrEmpty(parent)||!Directory.Exists(parent))throw new DirectoryNotFoundException("目标父目录不存在");
  NoLinks(parent);return parent;
 }
 static long Copy(Stream input,Stream output,long limit,Func<bool> canceled){
  byte[] buffer=new byte[65536];long count=0;
  while(true){Cancel(canceled);int read=input.Read(buffer,0,buffer.Length);if(read==0)break;
   if(read>limit-count)throw new InvalidDataException("解压大小超过限制或声明长度");
   output.Write(buffer,0,read);count+=read;
  }
  Cancel(canceled);return count;
 }
 public static string Backup(string root,string destination,Func<bool> canceled){
  Cancel(canceled);root=Root(root);destination=Full(destination);
  if(!Path.GetExtension(destination).Equals(".zip",StringComparison.OrdinalIgnoreCase))throw new ArgumentException("备份目标必须为完整 ZIP 路径");
  string parent=ParentForNew(destination);
  foreach(string name in new[]{"data","下载"})
   if(Under(destination,Path.Combine(root,name)))throw new IOException("备份目标不能位于备份源内");
  string tmp=Path.Combine(parent,".maintenance-"+Guid.NewGuid().ToString("N")+".tmp");bool owned=false;
  try{
   using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
    owned=true;
    using(var zip=new ZipArchive(output,ZipArchiveMode.Create,false)){
     foreach(string name in new[]{"data","下载"}){
      Cancel(canceled);string dir=Path.Combine(root,name);
      if(!Directory.Exists(dir)||IsLink(dir))continue;
      zip.CreateEntry(name+"/");
      foreach(string file in FilesIn(dir,canceled)){
       string rel=name+"/"+file.Substring(dir.Length+1).Replace('\\','/');
       if(CorePath(rel))continue;
       // Use the same path rules in both directions so every backup is portable to Windows.
       ZipPath(rel);NoLinks(file);var entry=zip.CreateEntry(rel,CompressionLevel.Optimal);
       using(var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
       using(var target=entry.Open())Copy(input,target,Int64.MaxValue,canceled);
      }
     }
    }
   }
   Cancel(canceled);NoLinks(parent);File.Move(tmp,destination);owned=false;return destination;
  }finally{if(owned&&File.Exists(tmp))File.Delete(tmp);}
 }
 // ZIP uses '/', never OS-dependent rooted path interpretation. Reject Windows aliases and ADS.
 static string ZipPath(string name){
  if(String.IsNullOrEmpty(name)||name.IndexOf('\\')>=0||name[0]=='/'||name.IndexOf(':')>=0)
   throw new InvalidDataException("ZIP 路径非法");
  string rel=name.EndsWith("/",StringComparison.Ordinal)?name.Substring(0,name.Length-1):name;
  string[] parts=rel.Split('/');
  if(parts.Length>64||rel.Length>1024||
   !(parts[0].Equals("data",StringComparison.OrdinalIgnoreCase)||parts[0]=="下载")||
   (parts.Length==1&&!name.EndsWith("/",StringComparison.Ordinal)))throw new InvalidDataException("ZIP 仅允许 data/ 和 下载/");
  foreach(string part in parts){
   if(part.Length==0||part=="."||part==".."||part.EndsWith(".",StringComparison.Ordinal)||part.EndsWith(" ",StringComparison.Ordinal)||
    part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)throw new InvalidDataException("ZIP 路径非法");
   string stem=part.Split('.')[0].ToUpperInvariant();
   if(stem=="CON"||stem=="PRN"||stem=="AUX"||stem=="NUL"||
    (stem.Length==4&&(stem.StartsWith("COM",StringComparison.Ordinal)||stem.StartsWith("LPT",StringComparison.Ordinal))&&
     ("123456789\u00b9\u00b2\u00b3".IndexOf(stem[3])>=0)))throw new InvalidDataException("ZIP 含设备路径");
  }
  if(CorePath(rel))throw new InvalidDataException("ZIP 含核心二进制");
  return rel;
 }
 static void ValidateZip(ZipArchive zip,Func<bool> canceled){
  if(zip.Entries.Count>MaxEntries)throw new InvalidDataException("ZIP 条目过多");
  long total=0;var paths=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
  foreach(var entry in zip.Entries){
   Cancel(canceled);string rel=ZipPath(entry.FullName);bool directory=entry.FullName.EndsWith("/",StringComparison.Ordinal);
   int unixType=(entry.ExternalAttributes>>16)&0xf000;
   if(unixType!=0&&unixType!=(directory?0x4000:0x8000))throw new InvalidDataException("ZIP 含链接或特殊文件");
   if((entry.ExternalAttributes&(int)FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("ZIP 含重解析点");
   if(paths.ContainsKey(rel))throw new InvalidDataException("ZIP 路径重复");paths.Add(rel,directory);
   long length=entry.Length;
   if(length<0||length>MaxFileBytes||length>MaxTotalBytes-total||
    (directory&&length!=0)||
    ((rel.Equals("data/books.json",StringComparison.OrdinalIgnoreCase)||rel.Equals("data/books.json.bak",StringComparison.OrdinalIgnoreCase))&&length>MaxShelfBytes))
    throw new InvalidDataException("ZIP 解压大小超过限制");
   total+=length;
  }
  foreach(var pair in paths){
   Cancel(canceled);string rel=pair.Key;int slash=rel.LastIndexOf('/');
   while(slash>=0){rel=rel.Substring(0,slash);bool directory;
    if(paths.TryGetValue(rel,out directory)&&!directory)throw new InvalidDataException("ZIP 文件与目录冲突");
    slash=rel.LastIndexOf('/');
   }
  }
 }
 static bool ValidShelf(string path,Func<bool> canceled){
  Cancel(canceled);if(!File.Exists(path))return false;
  if(new FileInfo(path).Length>MaxShelfBytes)return false;
  string text=File.ReadAllText(path);Cancel(canceled);
  if(!text.TrimStart().StartsWith("[",StringComparison.Ordinal))return false;
  try{
   var rows=Store.DecodeJobs(text);
   Cancel(canceled);return rows!=null;
  }catch(ArgumentException){return false;}catch(InvalidOperationException){return false;}catch(InvalidDataException){return false;}
 }
 // Remove only the directory we created. Never follow a link during failure cleanup.
 static void RemoveStage(string path){
  if(!Directory.Exists(path))return;
  if(IsLink(path)){Directory.Delete(path);return;}
  foreach(string child in Directory.EnumerateFileSystemEntries(path)){
   var a=File.GetAttributes(child);
   if((a&FileAttributes.Directory)!=0){
    if((a&FileAttributes.ReparsePoint)!=0)Directory.Delete(child);else RemoveStage(child);
   }else File.Delete(child);
  }
  Directory.Delete(path);
 }
 public static string RestoreCopy(string archive,string destination,Func<bool> canceled){
  Cancel(canceled);archive=Full(archive);NoLinks(archive);destination=Full(destination);
  string parent=ParentForNew(destination);
  string stage=Path.Combine(parent,".maintenance-restore-"+Guid.NewGuid().ToString("N"));bool owned=false;
  try{
   using(var input=new FileStream(archive,FileMode.Open,FileAccess.Read,FileShare.Read))
   using(var zip=new ZipArchive(input,ZipArchiveMode.Read,false)){
    ValidateZip(zip,canceled);Cancel(canceled);
    if(Exists(stage))throw new IOException("暂存目录已存在");
    Directory.CreateDirectory(stage);owned=true;
    foreach(var entry in zip.Entries){
     Cancel(canceled);string rel=ZipPath(entry.FullName);
     string target=Full(Path.Combine(stage,rel.Replace('/',Path.DirectorySeparatorChar)));
     if(!Under(target,stage))throw new InvalidDataException("ZIP 路径越界");
     NoLinks(target);
     if(entry.FullName.EndsWith("/",StringComparison.Ordinal)){Directory.CreateDirectory(target);continue;}
     Directory.CreateDirectory(Path.GetDirectoryName(target));
     using(var source=entry.Open())using(var output=new FileStream(target,FileMode.CreateNew,FileAccess.Write,FileShare.None))
      if(Copy(source,output,entry.Length,canceled)!=entry.Length)throw new InvalidDataException("ZIP 条目长度不符");
    }
   }
   if(!ValidShelf(Path.Combine(stage,"data","books.json"),canceled)&&
    !ValidShelf(Path.Combine(stage,"data","books.json.bak"),canceled))throw new InvalidDataException("备份没有有效的 List<Job> 书架");
   Cancel(canceled);NoLinks(parent);ParentForNew(destination);
   Directory.Move(stage,destination);owned=false;return destination;
  }finally{if(owned)RemoveStage(stage);}
 }
 // UI must confirm on its main thread that no downloads or core process are running.
 public static int CleanTemporary(string root,Func<bool> canceled){
  Cancel(canceled);root=Root(root);string data=Path.Combine(root,"data"),tmp=Path.Combine(data,"tmp");
  if(!Directory.Exists(data)||IsLink(data)||!Directory.Exists(tmp)||IsLink(tmp))return 0;
  DateTime cutoff=DateTime.UtcNow.AddHours(-24);int count=0;
  foreach(string file in FilesIn(tmp,canceled)){
   Cancel(canceled);NoLinks(file);var info=new FileInfo(file);
   if(info.LastWriteTimeUtc>cutoff)continue;
   // Recheck at the mutation boundary; no cache, chapters, recovery or log tree is enumerated.
   NoLinks(file);if(File.GetLastWriteTimeUtc(file)>cutoff)continue;
   File.Delete(file);count++;
  }
  Cancel(canceled);return count;
 }
}
