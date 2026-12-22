using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using TomatoBiquga;

partial class Tests {
 // Only loopback sockets; no real core process and no filesystem fixtures.
 sealed class LifecycleRequest {
  public string Method,Path,Body;
  public int Status=200;
  public bool HoldBody;
 }
 sealed class LifecycleServer:IDisposable {
  readonly TcpListener listener=new TcpListener(IPAddress.Loopback,0);
  readonly Thread worker;
  readonly object gate=new object();
  readonly Func<LifecycleRequest,string> respond;
  TcpClient client;
  volatile bool closed;
  Exception error;
  public readonly ManualResetEvent StopSignal=new ManualResetEvent(false);
  public readonly ManualResetEvent HeadersSent=new ManualResetEvent(false);
  public int Submits,Previews,Cancels,Jobs,Statuses;
  public string LastSubmit;
  public readonly TomatoCore Core;
  public LifecycleServer(Func<LifecycleRequest,string> respond){
   this.respond=respond;listener.Start();
   Core=new TomatoCore{Host="127.0.0.1",Port=((IPEndPoint)listener.LocalEndpoint).Port};
   worker=new Thread(Serve){IsBackground=true};worker.Start();
  }
  void Serve(){
   try{
    while(!closed){
     var accepted=listener.AcceptTcpClient();
     lock(gate){if(closed){accepted.Close();return;}client=accepted;}
     try{
      using(accepted)using(var stream=accepted.GetStream()){
       stream.ReadTimeout=3000;stream.WriteTimeout=3000;
       using(var reader=new StreamReader(stream,Encoding.ASCII,false,1024,true)){
        string first=reader.ReadLine();if(first==null)continue;
        string[] parts=first.Split(' ');int length=0;string line;
        while(!String.IsNullOrEmpty(line=reader.ReadLine())){
         if(line.StartsWith("Content-Length:",StringComparison.OrdinalIgnoreCase))length=int.Parse(line.Substring(15).Trim());
         if(line.Equals("Expect: 100-continue",StringComparison.OrdinalIgnoreCase)){
          var interim=Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");stream.Write(interim,0,interim.Length);stream.Flush();
         }
        }
        var body=new char[length];int offset=0;
        while(offset<length){int count=reader.Read(body,offset,length-offset);if(count==0)throw new EndOfStreamException();offset+=count;}
        var request=new LifecycleRequest{Method=parts[0],Path=parts[1],Body=new string(body)};
        if(request.Path=="/api/jobs"&&request.Method=="POST"){Interlocked.Increment(ref Submits);LastSubmit=request.Body;}
        else if(request.Path=="/api/jobs")Interlocked.Increment(ref Jobs);
        else if(request.Path.EndsWith("/cancel",StringComparison.Ordinal))Interlocked.Increment(ref Cancels);
        else if(request.Path.StartsWith("/api/preview/",StringComparison.Ordinal))Interlocked.Increment(ref Previews);
        else if(request.Path=="/api/status")Interlocked.Increment(ref Statuses);
        byte[] payload=Encoding.UTF8.GetBytes(respond(request));
        byte[] headers=Encoding.ASCII.GetBytes("HTTP/1.1 "+request.Status+" Result\r\nContent-Type: application/json\r\nContent-Length: "+payload.Length+"\r\nConnection: close\r\n\r\n");
        if(!closed){
         stream.Write(headers,0,headers.Length);stream.Flush();
         if(request.HoldBody){HeadersSent.Set();StopSignal.WaitOne(12000);}
         if(!closed){stream.Write(payload,0,payload.Length);stream.Flush();}
        }
       }
      }
     }catch(IOException){if(!closed)throw;}
     finally{lock(gate){client=null;}}
    }
   }catch(Exception ex){if(!closed)error=ex;}
  }
  public void Dispose(){
   closed=true;StopSignal.Set();listener.Stop();lock(gate){if(client!=null)client.Close();}
   if(!worker.Join(3000))throw new Exception("loopback server did not stop");
   StopSignal.Dispose();HeadersSent.Dispose();if(error!=null)throw new Exception("loopback server failed",error);
  }
 }
 static string LifecycleState(string state){return "{\"items\":[{\"id\":7,\"state\":\""+state+"\"}]}";}
 static void LifecycleCanceled(Action action,string label){
  bool canceled=false;try{action();}catch(OperationCanceledException){canceled=true;}Check(canceled,label);
 }
 static void LifecycleUnconfirmed(TomatoCore core,string label){
  var watch=Stopwatch.StartNew();bool unconfirmed=false;
  try{core.WaitJob(7,null,()=>true);}catch(IOException ex){unconfirmed=ex.Message.Contains("尚未确认停止");}
  Check(unconfirmed,label+" throws explicit IOException");
  Check(watch.ElapsedMilliseconds>=7500&&watch.ElapsedMilliseconds<10000,label+" uses one eight-second budget");
 }
 static void CoreLifecycleTests(){
  // Compatible overloads still work against an already running fake service.
  using(var server=new LifecycleServer(r=>r.Path=="/api/status"?"{\"version\":\"test\",\"save_dir\":\"fake\"}":r.Path.StartsWith("/api/preview/")?"{\"chapter_count\":20}":"{\"id\":7}")){
   server.Core.EnsureRunning(null);server.Core.EnsureRunning(null,()=>false);
   Check(server.Statuses==4,"core lifecycle compatible EnsureRunning overloads");
   Check(server.Core.SubmitJob("123456",null)==7&&server.Core.SubmitJob("123456",null,()=>false)==7,
    "core lifecycle compatible whole-book submit overloads");
   Check(server.Core.SubmitJob("123456",null,1,2)==7&&server.Core.SubmitJob("123456",null,1,2,()=>false)==7,
    "core lifecycle compatible ranged submit overloads");
   Check(server.Submits==4&&server.Previews==2&&server.LastSubmit.Contains("\"range_start\":1")&&server.LastSubmit.Contains("\"range_end\":2"),
    "core lifecycle keeps range payload");
  }
  using(var server=new LifecycleServer(r=>{throw new Exception("canceled call reached server");})){
   LifecycleCanceled(()=>server.Core.EnsureRunning(null,()=>true),"core lifecycle cancels before startup without spawning");
   LifecycleCanceled(()=>server.Core.SubmitJob("123456",null,()=>true),"core lifecycle cancels before whole-book submit");
   LifecycleCanceled(()=>server.Core.SubmitJob("123456",null,1,2,()=>true),"core lifecycle cancels before preview");
   int checks=0;
   LifecycleCanceled(()=>server.Core.SubmitJob("123456",null,()=>++checks>=2),"core lifecycle rechecks immediately before POST");
   Check(server.Statuses+server.Previews+server.Submits==0,"core lifecycle canceled calls send no requests");
  }
  using(var canceled=new ManualResetEvent(false))
  using(var server=new LifecycleServer(r=>{canceled.Set();return "{\"chapter_count\":20}";})){
   LifecycleCanceled(()=>server.Core.SubmitJob("123456",null,1,2,()=>canceled.WaitOne(0)),"core lifecycle cancellation during preview prevents submit");
   Check(server.Previews==1&&server.Submits==0,"core lifecycle preview never followed by canceled POST");
  }
  using(var entered=new ManualResetEvent(false))using(var canceled=new ManualResetEvent(false)){
   LifecycleServer server=null;
   using(server=new LifecycleServer(r=>{entered.Set();server.StopSignal.WaitOne(12000);return "{}";})){
    var call=Task.Run(()=>{try{server.Core.EnsureRunning(null,()=>canceled.WaitOne(0));return false;}catch(OperationCanceledException){return true;}});
    try{
     Check(entered.WaitOne(3000),"core lifecycle startup status request reached loopback");
     var watch=Stopwatch.StartNew();canceled.Set();
     Check(call.Wait(2000)&&call.Result,"core lifecycle cancels blocked startup status request");
     Check(watch.ElapsedMilliseconds<1500,"core lifecycle startup checks cancellation at 100ms intervals");
    }finally{canceled.Set();server.StopSignal.Set();call.Wait(3000);}
   }
  }
  int cancelSeen=0,afterCancel=0;bool stop=false;var observed=new List<string>();
  using(var server=new LifecycleServer(r=>{
   if(r.Path.EndsWith("/cancel")){Interlocked.Exchange(ref cancelSeen,1);return "{}";}
   return LifecycleState(Interlocked.CompareExchange(ref cancelSeen,0,0)!=0&&Interlocked.Increment(ref afterCancel)>=3?"canceled":"running");
  })){
   var state=server.Core.WaitJob(7,s=>{observed.Add(s.State);if(s.State=="running")stop=true;},()=>stop);
   Check(state.State=="canceled"&&state.Exists&&server.Cancels==1&&afterCancel>=3,
    "core lifecycle waits through running until canceled after one cancel POST");
   Check(observed[0]=="running"&&observed[observed.Count-1]=="canceled","core lifecycle reports actual terminal state");
  }
  foreach(string terminal in new[]{"done","failed","canceled","absent"}){
   using(var server=new LifecycleServer(r=>r.Path.EndsWith("/cancel")?"{}":terminal=="absent"?"{\"items\":[]}":LifecycleState(terminal))){
    var state=server.Core.WaitJob(7,null,()=>true);
    Check(server.Cancels==1&&(terminal=="absent"?!state.Exists:state.Exists&&state.State==terminal),"core lifecycle confirms "+terminal);
   }
  }
  using(var server=new LifecycleServer(r=>r.Path.EndsWith("/cancel")?"{}":LifecycleState("canceled"))){
   var state=server.Core.WaitJob(7,null,()=>false,0);
   Check(state.State=="canceled"&&server.Cancels==1,"core lifecycle ordinary wait timeout also confirms cancellation");
  }
  using(var server=new LifecycleServer(r=>{if(r.Path.EndsWith("/cancel")){r.Status=503;return "{}";}return LifecycleState("done");})){
   Check(server.Core.WaitJob(7,null,()=>true).State=="done","core lifecycle cancel HTTP failure still requires terminal confirmation");
  }
  using(var server=new LifecycleServer(r=>r.Path.EndsWith("/cancel")?"{}":LifecycleState("running")))
   LifecycleUnconfirmed(server.Core,"core lifecycle perpetually running task");
  using(var server=new LifecycleServer(r=>"{}"))
   LifecycleUnconfirmed(server.Core,"core lifecycle malformed task list is not absence");
  LifecycleServer slow=null;
  using(slow=new LifecycleServer(r=>{slow.StopSignal.WaitOne(12000);return "{}";}))
   LifecycleUnconfirmed(slow.Core,"core lifecycle stalled cancel and status share deadline");
  using(var canceled=new ManualResetEvent(false))
  using(var server=new LifecycleServer(r=>{r.HoldBody=true;return LifecycleState("running");})){
   var call=Task.Run(()=>{
    try{server.Core.WaitJob(7,null,()=>canceled.WaitOne(0));return false;}
    catch(IOException ex){return ex.Message.Contains("尚未确认停止");}
   });
   try{
    Check(server.HeadersSent.WaitOne(3000),"core lifecycle normal polling reaches blocked response body");
    var watch=Stopwatch.StartNew();canceled.Set();
    Check(call.Wait(10000)&&call.Result,"core lifecycle cancellation interrupts polling body and requires confirmation");
    Check(watch.ElapsedMilliseconds>=7500&&watch.ElapsedMilliseconds<10000,"core lifecycle blocked polling does not add its fifteen-second timeout");
   }finally{canceled.Set();server.StopSignal.Set();call.Wait(3000);}
  }
 }
}
