using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Forms;
using System.Threading;
using System.Threading.Tasks;
using TomatoBiquga;

partial class Window {
 readonly string applicationRoot=Path.GetFullPath(Environment.CurrentDirectory);
 readonly ComboBox shelfMode=Combo("全部","有更新","未完成","有异常","已完成");
 readonly ProgressBar progressBar=new ProgressBar{Dock=DockStyle.Fill,Height=12,Maximum=1000};
 readonly CheckBox cleanOption=new CheckBox{Text="基础净化",AutoSize=true,Checked=true};
 readonly CheckBox indentOption=new CheckBox{Text="段首缩进",AutoSize=true};
 volatile bool operationStop;
 bool queueBlocked;
 bool Available(){if(active!=null||InterlockedCheck()||closing||queueBlocked){Note("请等待当前任务或检查结束，也可先停止。");return false;}return true;}
 List<Job> ShelfSelection(){return shelf.SelectedItems.Cast<ListViewItem>().Select(x=>x.Tag as Job).Where(x=>x!=null).Distinct().ToList();}
 List<Job> ShelfVisible(){return jobs.Where(MatchesShelf).ToList();}
 bool MatchesShelf(Job j){
  if(j==null||j.Book==null)return false;
  string term=filter.Text.Trim();if(term.Length>0&&(j.Book.Title??"").IndexOf(term,StringComparison.OrdinalIgnoreCase)<0&&(j.Book.Author??"").IndexOf(term,StringComparison.OrdinalIgnoreCase)<0)return false;
  string state=j.State??"";bool complete=state.StartsWith("全本完成")||state.StartsWith("所选范围完成")||state.StartsWith("离线导出完成");
  switch(shelfMode.SelectedIndex){case 1:return j.PendingUpdates>0;case 2:return !complete;case 3:return state.Contains("失败")||state.Contains("缺 ")||state.Contains("疑似")||state.Contains("待核查");case 4:return complete;default:return true;}
 }
 void Details(Job j){
  if(j==null){Note("请先选择一本小说。");return;}
  string text=j.Book.Title+"\r\n"+j.State+"\r\n输出："+j.FileName+"\r\n上次检查："+j.CheckedAt+"\r\n已知新增："+j.PendingUpdates+"\r\n\r\n"+"以下为原始缓存质量提示；基础净化仅影响导出的 TXT。\r\n"+(j.QualityDetails??"尚未生成本次质量报告。可先校验缓存。")+"\r\n\r\n最近记录\r\n"+String.Join("\r\n",j.Events??new string[0]);
  ShowText("任务详情与质量报告",text);
 }
 void ShowText(string title,string text){
  var d=new Form{Text=title,Width=820,Height=580,StartPosition=FormStartPosition.CenterParent,Font=Font};
  d.Controls.Add(new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Both,WordWrap=false,Text=text});d.Show(this);
 }
 void LocalExport(){
  var j=tasks.Pick<Job>();if(j==null){Note("请先在下载任务中选择一本书。");return;}
  if(!Available()||!ConfirmFolder(j))return;
  active=j;j.Stop=false;j.StartedTicks=0;j.State="离线导出中";bool indent=indentOption.Checked,clean=cleanOption.Checked;
  Task.Run(()=>{
   try{Store.UpgradeLegacy(j);j.Indent=indent;j.CleanText=clean;Runner.ExportCached(j,()=>Invoke(new Action(()=>{if(!Save())throw new IOException("任务状态保存失败");})));}
   catch(OperationCanceledException){j.State="已停止 · 可继续";}
   catch(Exception e){AppLog.Error("离线导出",e);j.State="失败 · "+e.Message;}
   finally{BeginInvoke(new Action(()=>{active=null;j.Stop=false;bool ok=Save();RefreshLists();Note(j.State);if(closing)Finish();}));}
  });
 }
 void CheckMany(bool all){
  if(!Available())return;
  var selected=all?ShelfVisible():ShelfSelection();if(selected.Count==0){Note("请先选中书籍，或调整筛选后检查全部。");return;}
  var work=selected.Where(j=>!j.Legacy&&j.Snapshot!=null&&j.State!="等待中").Select(j=>new CheckRequest{Job=j,Seed=Sources.Link(j.Book.Url),Snapshot=j.Snapshot}).Where(x=>x.Seed!=null).ToArray();
  if(work.Length==0){Note("所选书籍尚无可比较目录，请先建立下载范围。");return;}
  foreach(var x in work){x.Seed.Title=x.Job.Book.Title;x.Seed.Author=x.Job.Book.Author;}
  operationStop=false;Interlocked.Increment(ref busy);checkedJob=null;checkedBook=null;
  Note("正在逐本检查 "+work.Length+" 本，只读取目录…");
  Task.Run(()=>{
   int finished=0,changed=0,failed=0;
   Http.RequestCanceled=()=>operationStop||closing;
   try{foreach(var x in work){
    if(operationStop||closing)break;
    try{
     var fresh=Sources.Load(x.Seed,Sources.Get(x.Seed));int count=CountNew(x.Snapshot,fresh);
     Invoke(new Action(()=>{
      if(!jobs.Contains(x.Job)||x.Job.Snapshot!=x.Snapshot)return;
      x.Job.PendingUpdates=count;x.Job.CheckedAt=DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
      x.Job.Remember("检查目录：新增 "+count+" 项");if(!Save())throw new IOException("书架保存失败");
      checkedJob=x.Job;checkedBook=fresh;checkedAt=System.Diagnostics.Stopwatch.GetTimestamp();
      RefreshLists();Note(x.Job.Book.Title+"："+(count==0?"暂无新增章节。":"新增 "+count+" 项。"));
     }));if(count>0)changed++;
    }catch(OperationCanceledException){break;}
    catch(Exception ex){failed++;AppLog.Error("批量检查",ex);var error=Friendly(ex);Invoke(new Action(()=>{x.Job.Remember("检查失败："+error);Note(x.Job.Book.Title+"："+error);}));}
    finished++;
   }}finally{
    Http.RequestCanceled=null;BeginInvoke(new Action(()=>{
     Interlocked.Decrement(ref busy);RefreshLists();
     Note("目录检查 "+finished+" / "+work.Length+" 本 · 有新增 "+changed+" · 失败 "+failed+(operationStop?" · 已停止":""));
     if(!Save()){closing=false;return;}if(closing)Finish();
    }));
   }
  });
 }
 class CheckRequest{public Job Job;public BookInfo Seed;public string[] Snapshot;}
 void DownloadMany(){
  if(!Available())return;
  var selected=ShelfSelection();if(selected.Count==0)selected=ShelfVisible().Where(x=>x.PendingUpdates>0).ToList();
  int added=0;foreach(var j in selected.Where(x=>!x.Legacy&&x.PendingUpdates>0)){
   j.Extend=true;j.Full=false;j.Hidden=false;j.State="等待中";added++;
  }
  if(added==0){Note("暂无已知新增，请先检查目录。");return;}
  if(!Save())return;RefreshLists();ShowPage(1);Note("已加入 "+added+" 本更新任务。");StartNext();
 }
 static string Friendly(Exception ex){
  var e=ex.GetBaseException();if(e is UnauthorizedAccessException)return "没有写入权限，请使用可写目录";
  if(e is IOException)return "文件或磁盘操作失败："+e.Message;
  if(e is System.Net.WebException)return "网络请求失败，可稍后继续："+e.Message;
  return e.Message;
 }
 void MaintenancePanel(){
  if(!Available())return;
  var d=new Form{Text="空间、备份与恢复",Font=Font,Width=760,Height=520,StartPosition=FormStartPosition.CenterParent};
  var content=new TextBox{Dock=DockStyle.Fill,Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Text="点击统计空间查看本目录占用。备份包含本目录 data 和 下载；外部保存目录请另行备份。恢复会新建副本，不替换当前书架。"};
  Action<Action> run=action=>{
   if(!Available())return;operationStop=false;Interlocked.Increment(ref busy);
   Task.Run(()=>{string message="操作完成";try{action();}catch(OperationCanceledException){message="操作已取消";}catch(Exception e){message=Friendly(e);}
    BeginInvoke(new Action(()=>{Interlocked.Decrement(ref busy);Note(message);if(closing)Finish();}));});
  };
  var measure=Btn("统计空间",110,()=>run(()=>{var s=Maintenance.Measure(applicationRoot,()=>operationStop||closing);Invoke(new Action(()=>{if(!d.IsDisposed)content.Text=s.Details();}));}));
  var backup=Btn("备份书架",110,()=>{
   if(!Available()||!Save())return;
   using(var pick=new SaveFileDialog{RestoreDirectory=true,Filter="ZIP 备份|*.zip",FileName="小说备份-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".zip",OverwritePrompt=true}){
    if(pick.ShowDialog(d)!=DialogResult.OK)return;string dest=pick.FileName;
    Sources.CloseForMaintenance();run(()=>{Maintenance.Backup(applicationRoot,dest,()=>operationStop||closing);Invoke(new Action(()=>{if(!d.IsDisposed)content.Text="备份完成：\r\n"+dest+"\r\n外部输出路径不在此备份中。";}));});
   }
  });
  var restore=Btn("恢复到副本",120,()=>{
   if(!Available())return;string archive,dest;
   using(var pick=new OpenFileDialog{RestoreDirectory=true,Filter="ZIP 备份|*.zip"}){if(pick.ShowDialog(d)!=DialogResult.OK)return;archive=pick.FileName;}
   using(var pick=new FolderBrowserDialog{Description="选择父文件夹，将在下面新建独立恢复目录"}){if(pick.ShowDialog(d)!=DialogResult.OK)return;dest=Path.Combine(pick.SelectedPath,"小说恢复-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"));}
   run(()=>{Maintenance.RestoreCopy(archive,dest,()=>operationStop||closing);Invoke(new Action(()=>{if(!d.IsDisposed)content.Text="数据恢复至：\r\n"+dest+"\r\n确认后可复制完整程序到此目录。当前书架未切换。";}));});
  });
  var clean=Btn("清理临时文件",130,()=>{
   if(!Available())return;if(MessageBox.Show(d,"仅删除 data/tmp 中超过 24 小时的普通文件。继续？","清理临时文件",MessageBoxButtons.YesNo)!=DialogResult.Yes)return;
   Sources.Close();run(()=>{int n=Maintenance.CleanTemporary(applicationRoot,()=>operationStop||closing);Invoke(new Action(()=>{if(!d.IsDisposed)content.Text="已清理 "+n+" 个过期临时文件。章节和恢复备份均保留。";}));});
  });
  d.Controls.Add(Stack(Row(measure,backup,restore,clean),content));d.Show(this);
 }
}

