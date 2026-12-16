param([string]$Output='dist',[switch]$LiteOnly,[switch]$Smoke)
$ErrorActionPreference='Stop'
Set-Location (Split-Path $PSScriptRoot)
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach($target in 'app','test'){
    & .\build.cmd $target
    if($LASTEXITCODE){throw "Build failed $target"}
}
& .\test\Tests.exe
if($LASTEXITCODE){throw 'Regression failed'}
& .\test\Tests.exe invalid-shelf
if($LASTEXITCODE){throw 'Recovery failed'}
$version=[Reflection.AssemblyName]::GetAssemblyName((Resolve-Path app/NovelLite.exe).Path).Version.ToString(3)
$targetDir=(New-Item -Force -Type Directory $Output).FullName
$packs=@('Lite')
if(!$LiteOnly){
    if((Get-FileHash fanqie-core/TomatoNovelDownloader.exe).Hash -ne '4E3CDF7890005A9D26615CCFBB7C5DACA30A16850FCB6AC48CA1AB209A4EB893'){throw 'Unexpected core version'}
    if((Get-FileHash fanqie-core/LICENSE-upstream.txt).Hash -ne '7306578E1FDFA3FFC5DBDD6447C5AE040F843B88C4F116FB3B77CC783B6C8A13'){throw 'Unexpected license'}
    $packs+='Portable'
}
$sum=@()
foreach($pack in $packs){
    $stage=(New-Item -Type Directory ("test/runs/"+[guid]::NewGuid().ToString('N'))).FullName
    $names=@('小说下载器.exe','README.md','NOTICE.md','LICENSE')
    Copy-Item app/NovelLite.exe "$stage/小说下载器.exe"
    Copy-Item README.md,NOTICE.md,LICENSE $stage
    if($pack -eq 'Portable'){
        New-Item -Type Directory "$stage/fanqie-core" | Out-Null
        foreach($item in 'TomatoNovelDownloader.exe','LICENSE-upstream.txt'){
            $names+="fanqie-core/$item"
            Copy-Item "fanqie-core/$item" "$stage/fanqie-core/"
        }
    }
    $name="NovelDownloader-v$version-Windows-x64-$pack.zip"
    $zip=Join-Path $targetDir $name
    [IO.Compression.ZipFile]::CreateFromDirectory($stage,$zip,[IO.Compression.CompressionLevel]::Optimal,$false,[Text.Encoding]::UTF8)
    $reader=[IO.Compression.ZipFile]::OpenRead($zip)
    try{if(Compare-Object $names @($reader.Entries | ForEach-Object {$_.FullName.Replace('\','/')})){throw 'Unexpected archive contents'}}finally{$reader.Dispose()}
    if($Smoke){& .\test\PortableSmoke.ps1 -PackageRoot $stage}
    $sum+=((Get-FileHash $zip).Hash.ToLower()+"  "+$name)
}
$sum | Set-Content "$targetDir/SHA256SUMS.txt" -Encoding ascii
$sum
