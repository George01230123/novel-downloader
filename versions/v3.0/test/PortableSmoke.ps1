param([Parameter(Mandatory=$true)][string]$PackageRoot)
$ErrorActionPreference='Stop'
$package=(Resolve-Path -LiteralPath $PackageRoot).Path
$exeSource=Join-Path $package '小说下载器.exe'
$coreSource=Join-Path $package 'fanqie-core'
if(-not (Test-Path -LiteralPath $exeSource -PathType Leaf)){throw "Missing app executable: $exeSource"}
if(-not (Test-Path -LiteralPath $coreSource -PathType Container)){throw "Missing bundled source core: $coreSource"}
$runs=Join-Path $PSScriptRoot 'runs\v3.0'
[void][IO.Directory]::CreateDirectory($runs)
$run=Join-Path $runs ('portable-smoke-'+[guid]::NewGuid().ToString('N')+' 中文路径')
New-Item -ItemType Directory -Path $run | Out-Null
Copy-Item -LiteralPath $exeSource -Destination (Join-Path $run '小说下载器.exe')
Copy-Item -LiteralPath $coreSource -Destination $run -Recurse
foreach($name in @('README.md','LICENSE','NOTICE.md')){ $source=Join-Path $package $name; if(Test-Path -LiteralPath $source -PathType Leaf){Copy-Item -LiteralPath $source -Destination $run} }
if(-not ('SmokeWindow' -as [type])){
Add-Type -TypeDefinition @"
using System;
using System.Text;
using System.Runtime.InteropServices;
public static class SmokeWindow {
 delegate bool Visitor(IntPtr h,IntPtr data);
 [DllImport("user32.dll")] static extern bool EnumWindows(Visitor visit,IntPtr data);
 [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetWindowText(IntPtr h,StringBuilder s,int n);
 [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h,uint id,IntPtr w,IntPtr l);
 public static string Title(uint pid,bool close){
  string title="";
  EnumWindows(delegate(IntPtr h,IntPtr data){uint owner;GetWindowThreadProcessId(h,out owner);if(owner!=pid)return true;
   var s=new StringBuilder(256);GetWindowText(h,s,256);if(!s.ToString().StartsWith("小说下载器   /"))return true;
   title=s.ToString();if(close)PostMessage(h,16,IntPtr.Zero,IntPtr.Zero);return false;
  },IntPtr.Zero);return title;
 }
}
"@
}

$watch=[Diagnostics.Stopwatch]::StartNew();$proc=Start-Process -FilePath (Join-Path $run '小说下载器.exe') -WorkingDirectory $run -WindowStyle Hidden -PassThru
$ready=$false
for($i=0;$i -lt 750;$i++){
 $proc.Refresh()
 if($proc.HasExited){throw "App exited during smoke test (code $($proc.ExitCode)); test folder: $run"}
 if([SmokeWindow]::Title($proc.Id,$false)){$ready=$true;break}
 Start-Sleep -Milliseconds 20
}
if(-not $ready){[void][SmokeWindow]::Title($proc.Id,$true);throw "Main window did not appear within 15 seconds; test folder: $run"}
if([SmokeWindow]::Title($proc.Id,$false) -notmatch '3\.0 稳定候选版'){[void][SmokeWindow]::Title($proc.Id,$true);throw "Unexpected app title: $([SmokeWindow]::Title($proc.Id,$false))"}
$title=[SmokeWindow]::Title($proc.Id,$false)
$startup=$watch.ElapsedMilliseconds
Start-Sleep -Milliseconds 750
$proc.Refresh()
Write-Output "window_ms=$startup working_set_MiB=$([Math]::Round($proc.WorkingSet64/1MB,1))"
$stateFile=Join-Path $run 'data\books.json'
[void][SmokeWindow]::Title($proc.Id,$true)
if(-not $proc.WaitForExit(8000)){throw "App did not close normally; test folder: $run"}
if(-not (Test-Path -LiteralPath $stateFile -PathType Leaf)){throw "App did not create portable state next to itself; test folder: $run"}
$state=(Get-Content -LiteralPath $stateFile -Raw).Trim()
if($state -ne '[]'){throw "Expected clean initial bookshelf, got: $state"}
Write-Output "PASS launch from Chinese/space path: $title"
Write-Output "PASS isolated writable data folder: $stateFile"
Write-Output "Kept smoke-test copy for inspection: $run"




