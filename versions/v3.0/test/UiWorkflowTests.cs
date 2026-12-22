using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Reflection;
using System.Diagnostics;
using System.Threading;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Web.Script.Serialization;
using TomatoBiquga;

partial class Tests {
 const BindingFlags UiPrivate=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
 static T UiField<T>(Window window,string name){return (T)typeof(Window).GetField(name,UiPrivate).GetValue(window);}
 static void UiSet(Window window,string name,object value){typeof(Window).GetField(name,UiPrivate).SetValue(window,value);}
 static object UiCall(Window window,string name,params object[] args){
  var method=typeof(Window).GetMethods(UiPrivate).Single(m=>m.Name==name&&m.GetParameters().Length==args.Length);
  try{return method.Invoke(window,args);}catch(TargetInvocationException ex){throw new Exception("UI method "+name+" failed",ex.InnerException);}
 }
 static void UiWait(Func<bool> done,string label){
  var watch=Stopwatch.StartNew();
  while(!done()){
   if(watch.ElapsedMilliseconds>=10000)throw new TimeoutException(label+" exceeded ten seconds");
   Application.DoEvents();Thread.Sleep(5);
  }
 }
 static Job UiJob(string title,string author,int id,string state,int updates){
  var book=new BookInfo{Site="xbiquwk",Title=title,Author=author,Url="http://www.xbiquwk.com/1_"+id+"/"};
  for(int i=1;i<=3;i++)book.Chapters.Add(new ChapterInfo{Id=i.ToString(),Title="第"+i+"章"});
  var job=new Job{Book=book,Folder="下载",To=2,State=state,PendingUpdates=updates};job.Plan(book,false);return job;
 }
 static void UiSelect(Grid grid,params Job[] jobs){
  foreach(ListViewItem item in grid.Items)item.Selected=false;
  foreach(Job job in jobs){var row=grid.Items.Cast<ListViewItem>().Single(x=>Object.ReferenceEquals(x.Tag,job));row.Selected=true;row.Focused=true;}
 }
 static void UiRows(Grid grid,IEnumerable<Job> expected,string label){
  Check(grid.Items.Cast<ListViewItem>().Select(x=>(Job)x.Tag).SequenceEqual(expected),label);
 }
 static List<Job> UiReadShelf(){return new JavaScriptSerializer().Deserialize<List<Job>>(File.ReadAllText("data/books.json"));}
 static IEnumerable<Control> UiControls(Control parent){
  foreach(Control child in parent.Controls){yield return child;foreach(Control nested in UiControls(child))yield return nested;}
 }
 // STA main-thread entry. The caller is the existing Tests sandbox, never the program entry point.
 static void UiWorkflowTests(){
  Check(Thread.CurrentThread.GetApartmentState()==ApartmentState.STA,"UI workflow executes on STA test main thread");
  string original=Environment.CurrentDirectory,area=Path.Combine(original,"uiworkflow");
  if(Directory.Exists(area)||File.Exists(area))throw new IOException("UI workflow fixture directory already exists");
  Directory.CreateDirectory(area);Window window=null;int workers=Runner.Workers;
  bool threadChecks=Control.CheckForIllegalCrossThreadCalls;
  try{
   Directory.SetCurrentDirectory(area);Control.CheckForIllegalCrossThreadCalls=true;
   var alpha=UiJob("离线甲","作者甲",87001,"已停止 · 可继续",0);
   var beta=UiJob("批量乙","作者乙",87002,"已停止 · 可继续",2);
   var gamma=UiJob("已完成丙","作者丙",87003,"全本完成",0);gamma.Hidden=true;
   var delta=UiJob("异常丁","作者丁",87004,"失败 · 合成错误",1);
   foreach(var job in new[]{alpha,beta,delta})for(int i=1;i<=2;i++)
    Check(Store.Put(job,i.ToString(),job.Book.Title+"正文"+i+"\r\n第二段"+new string((char)('甲'+i),200)),"UI fixture stores checked chapter "+job.Book.Title+"/"+i);
   Store.Save(new List<Job>{alpha,beta,gamma,delta});
   window=new Window{ShowInTaskbar=false,Opacity=0,StartPosition=FormStartPosition.Manual,Location=new Point(-20000,-20000)};
   window.Show();UiWait(()=>window.IsHandleCreated,"hidden window Show");
   var jobs=UiField<List<Job>>(window,"jobs");alpha=jobs[0];beta=jobs[1];gamma=jobs[2];delta=jobs[3];
   Grid tasks=UiField<Grid>(window,"tasks"),shelf=UiField<Grid>(window,"shelf");
   var filter=UiField<TextBox>(window,"filter");var mode=UiField<ComboBox>(window,"shelfMode");
   UiCall(window,"ShowPage",2);UiRows(shelf,jobs,"UI shelf initially shows synthetic jobs");
   filter.Text="作者乙";UiRows(shelf,new[]{beta},"UI author filter changes actual shelf rows");
   filter.Text="离线";UiRows(shelf,new[]{alpha},"UI title filter changes actual shelf rows");
   filter.Text="";mode.SelectedIndex=1;UiRows(shelf,new[]{beta,delta},"UI updates filter shows jobs with known updates");
   mode.SelectedIndex=3;UiRows(shelf,new[]{delta},"UI anomaly filter shows failed job");
   mode.SelectedIndex=4;UiRows(shelf,new[]{gamma},"UI completed filter includes hidden finished shelf job");
   mode.SelectedIndex=2;UiRows(shelf,new[]{alpha,beta,delta},"UI incomplete filter excludes completed job");
   mode.SelectedIndex=0;UiSelect(shelf,beta,delta);
   Check(((List<Job>)UiCall(window,"ShelfSelection")).SequenceEqual(new[]{beta,delta}),"UI bulk selection reads two actual selected ListView rows");
   UiCall(window,"ShowPage",1);UiSelect(tasks,alpha);
   byte[] shelfBefore=File.ReadAllBytes("data/books.json");int forms=Application.OpenForms.Count;
   UiSet(window,"busy",1);
   try{
    UiField<TextBox>(window,"query").Text="must not search while busy";
    UiCall(window,"LocalExport");UiCall(window,"Audit");UiCall(window,"CheckMany",false);UiCall(window,"CheckMany",true);
    UiCall(window,"DownloadMany");UiCall(window,"MaintenancePanel");UiCall(window,"Search");UiCall(window,"StartNext");
    UiCall(window,"LoadCatalog",alpha);UiCall(window,"Enqueue");UiCall(window,"Resume",tasks);
    Check(UiField<int>(window,"busy")==1&&UiField<Job>(window,"active")==null,"UI busy rejects export, audit, bulk, search, resume and maintenance reentry");
    Check(shelfBefore.SequenceEqual(File.ReadAllBytes("data/books.json"))&&!Directory.Exists("下载")&&Application.OpenForms.Count==forms,
     "UI blocked actions create no output, shelf writes or extra forms");
   }finally{UiSet(window,"busy",0);}
   UiField<CheckBox>(window,"indentOption").Checked=true;
   UiCall(window,"LocalExport");
   Check(Object.ReferenceEquals(UiField<Job>(window,"active"),alpha),"UI offline export reserves active job synchronously");
   UiCall(window,"LocalExport");UiCall(window,"Audit");UiCall(window,"CheckMany",true);UiCall(window,"DownloadMany");UiCall(window,"MaintenancePanel");
   Check(Object.ReferenceEquals(UiField<Job>(window,"active"),alpha)&&UiField<int>(window,"busy")==0&&Application.OpenForms.Count==forms,
    "UI active offline export rejects competing operations before pumping callbacks");
   UiWait(()=>UiField<Job>(window,"active")==null,"offline export completion");
   Check(alpha.State.StartsWith("离线导出完成")&&alpha.Done==2&&File.Exists(alpha.FileName),"UI offline export creates TXT and updates completed state");
   string exported=Path.GetFullPath(alpha.FileName);byte[] exportedBytes=File.ReadAllBytes(exported);string text=File.ReadAllText(exported);
   Check(exported.StartsWith(area+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)&&
    text.Contains("第1章")&&text.Contains("第2章")&&!text.Contains("第3章")&&text.Contains("\u3000\u3000"),"UI offline output stays in fixture and respects chapter range and indent option");
   var saved=UiReadShelf().Single(j=>j.Key==alpha.Key);
   Check(saved.FileName==alpha.FileName&&saved.Digest==alpha.Digest&&saved.State==alpha.State&&saved.Done==2&&saved.Indent&&alpha.Events.Length>0&&
    !String.IsNullOrWhiteSpace(alpha.QualityDetails),"UI offline export persists metadata and produces history and quality details");
   string corrupt=Path.Combine(Store.ChapterFolder(alpha),Store.Hash("2")+".txt");File.WriteAllText(corrupt,"tampered synthetic chapter");
   byte[] corruptBytes=File.ReadAllBytes(corrupt);UiCall(window,"ShowPage",1);UiSelect(tasks,alpha);UiCall(window,"Audit");
   Check(Object.ReferenceEquals(UiField<Job>(window,"active"),alpha),"UI audit reserves active job");
   UiCall(window,"LocalExport");UiCall(window,"Audit");
   Check(Object.ReferenceEquals(UiField<Job>(window,"active"),alpha),"UI audit prevents export and audit reentry");
   UiWait(()=>UiField<Job>(window,"active")==null,"audit completion");
   saved=UiReadShelf().Single(j=>j.Key==alpha.Key);
   Check(alpha.Done==1&&alpha.State.Contains("缺 1 章")&&saved.Done==1&&saved.State==alpha.State,"UI audit persists actual missing or damaged chapter count");
   Check(exportedBytes.SequenceEqual(File.ReadAllBytes(exported))&&corruptBytes.SequenceEqual(File.ReadAllBytes(corrupt)),"UI audit preserves output TXT and damaged cache bytes");
   UiSelect(tasks,alpha);UiCall(window,"LocalExport");UiWait(()=>UiField<Job>(window,"active")==null,"rejected damaged offline export");
   Check(alpha.State.StartsWith("失败")&&exportedBytes.SequenceEqual(File.ReadAllBytes(exported))&&Directory.GetFiles("下载","*.txt").Length==1,
    "UI damaged offline export fails without fetching or changing prior output");
   UiCall(window,"ShowPage",2);mode.SelectedIndex=1;UiSelect(shelf,beta,delta);
   // Pause the queue at the real page transition, after Save and before StartNext.
   // This tests bulk queue persistence without invoking a network downloader.
   Panel taskPage=UiField<Panel[]>(window,"pages")[1];bool paused=false;
   EventHandler pause=delegate{if(taskPage.Visible){paused=true;UiSet(window,"closing",true);}};
   taskPage.VisibleChanged+=pause;
   try{
    UiCall(window,"DownloadMany");
    Check(paused&&UiField<Job>(window,"active")==null&&beta.State=="等待中"&&delta.State=="等待中"&&beta.Extend&&delta.Extend&&!beta.Hidden&&!delta.Hidden,
     "UI bulk download queues both selected jobs with extend flags before queue launch");
    var queued=UiReadShelf();Check(queued.Count(j=>j.State=="等待中")==2&&queued.Where(j=>j.State=="等待中").All(j=>j.Extend),"UI bulk download persists both queued records");
   }finally{
    taskPage.VisibleChanged-=pause;foreach(var job in jobs.Where(j=>j.State=="等待中"))job.State="已停止 · 可继续";
    UiSet(window,"closing",false);
   }
   // Exercise the safe maintenance action only; no file picker or confirmation button is clicked.
   UiCall(window,"MaintenancePanel");var panel=window.OwnedForms.Single(f=>f.Text=="空间、备份与恢复");
   panel.ShowInTaskbar=false;panel.Opacity=0;
   var measure=UiControls(panel).OfType<Button>().Single(b=>b.Text=="统计空间");
   measure.PerformClick();Check(UiField<int>(window,"busy")==1,"UI space measure reserves busy synchronously");
      string optionPath=Path.Combine(area,"data","options.txt");bool hadOptions=File.Exists(optionPath);string oldOptions=hadOptions?File.ReadAllText(optionPath):null;
   bool oldHidden=gamma.Hidden;gamma.Hidden=false;
   UiCall(window,"Options");UiCall(window,"ClearFinished");
   Check((hadOptions?File.ReadAllText(optionPath)==oldOptions:!File.Exists(optionPath))&&!gamma.Hidden,"UI maintenance busy blocks settings and shelf mutations");gamma.Hidden=oldHidden;
   int open=Application.OpenForms.Count;measure.PerformClick();UiCall(window,"MaintenancePanel");
   Check(UiField<int>(window,"busy")==1&&Application.OpenForms.Count==open,"UI space measure blocks a second measure and panel reentry");
   panel.Close();UiWait(()=>UiField<int>(window,"busy")==0,"closed maintenance panel completion");
   Check(!window.IsDisposed&&UiField<Job>(window,"active")==null,"UI closing maintenance panel during work releases busy without disposing main window");
   UiCall(window,"MaintenancePanel");panel=window.OwnedForms.Single(f=>f.Text=="空间、备份与恢复");panel.ShowInTaskbar=false;panel.Opacity=0;
   UiControls(panel).OfType<Button>().Single(b=>b.Text=="统计空间").PerformClick();
   UiWait(()=>UiField<int>(window,"busy")==0,"space measure completion");
   Check(UiControls(panel).OfType<TextBox>().Single().Text==Maintenance.Measure(area,null).Details(),"UI space measure renders actual fixture usage on UI thread");
   panel.Close();
   UiCall(window,"MaintenancePanel");panel=window.OwnedForms.Single(f=>f.Text=="空间、备份与恢复");panel.ShowInTaskbar=false;panel.Opacity=0;
   UiControls(panel).OfType<Button>().Single(b=>b.Text=="统计空间").PerformClick();window.Close();
   Check(!window.IsDisposed&&UiField<bool>(window,"closing")&&UiField<bool>(window,"operationStop"),"UI main close requests cancellation while busy and keeps message pump alive");
   UiWait(()=>window.IsDisposed,"busy main window close");
   Check(UiField<int>(window,"busy")==0,"UI pending maintenance completes and main window closes without deadlock");
  }finally{
   try{
    if(window!=null&&!window.IsDisposed){
     UiSet(window,"operationStop",true);var active=UiField<Job>(window,"active");if(active!=null)active.Stop=true;
     UiWait(()=>UiField<Job>(window,"active")==null&&UiField<int>(window,"busy")==0,"UI workflow cleanup");
     foreach(var job in UiField<List<Job>>(window,"jobs").Where(j=>j.State=="等待中"))job.State="已停止 · 可继续";
     window.Close();window.Dispose();
    }
   }finally{Runner.Workers=workers;Control.CheckForIllegalCrossThreadCalls=threadChecks;Directory.SetCurrentDirectory(original);}
  }
  Check(Environment.CurrentDirectory==original,"UI workflow restores original test sandbox working directory");
 }
}

