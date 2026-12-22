param([Parameter(Mandatory=$true)][string]$PackageRoot,[string]$ExpectedVersion='3.0.0.0')
$ErrorActionPreference='Stop'
$root=(Resolve-Path -LiteralPath $PackageRoot).Path
$expected=@('fanqie-core\LICENSE-upstream.txt','fanqie-core\TomatoNovelDownloader.exe','LICENSE','NOTICE.md','README.md','SHA256SUMS.txt','小说下载器.exe','验证记录.md')|Sort-Object
$actual=@(Get-ChildItem -LiteralPath $root -Recurse -File -Force |ForEach-Object {$_.FullName.Substring($root.Length+1)})|Sort-Object
if(Compare-Object $expected $actual){throw '发布包文件与白名单不符（可能混入用户数据）'}
foreach($d in Get-ChildItem -LiteralPath $root -Recurse -Directory -Force){if(($d.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0){throw '禁止重解析目录'}}
$version=[Reflection.AssemblyName]::GetAssemblyName((Join-Path $root '小说下载器.exe')).Version.ToString()
if($version -ne $ExpectedVersion){throw "程序版本不一致 $version"}
$seen=@{}
foreach($line in Get-Content -LiteralPath (Join-Path $root 'SHA256SUMS.txt')){
 if($line -notmatch '^([A-F0-9]{64})  (.+)$'){throw '校验行格式异常'}
 $digest=$Matches[1];$relative=$Matches[2]
 if($relative -notin $expected -or $relative -eq 'SHA256SUMS.txt' -or $seen.ContainsKey($relative)){throw '清单路径重复或非法'}
 $seen[$relative]=$true
 if((Get-FileHash -LiteralPath (Join-Path $root $relative)).Hash -ne $digest){throw "哈希不一致 $relative"}
}
if($seen.Count -ne 7){throw '校验清单未覆盖7个发布文件'}
Write-Output "PASS package whitelist, version $version and seven checksums"
