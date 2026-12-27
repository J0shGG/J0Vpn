#requires -Version 5.1
# Run from the trusted build directory. Use a fresh clone (no checkout required).
# A dry run writes only unreferenced objects to the clone, never its worktree or index.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ReleaseDir,
    [Parameter(Mandatory)][string]$RepositoryDir,
    [switch]$Push
)
Set-StrictMode -Version 2.0
$ErrorActionPreference='Stop'
$release=(Resolve-Path -LiteralPath $ReleaseDir).ProviderPath
$repo=(Resolve-Path -LiteralPath $RepositoryDir).ProviderPath
$project=Join-Path $release 'J0Vpn'
if(!(Test-Path -LiteralPath "$repo\.git" -PathType Container) -or $env:GIT_DIR -or $env:GIT_WORK_TREE -or $env:GIT_COMMON_DIR){
    throw 'Use an isolated Git clone without repository overrides.'
}
function Invoke-ReleaseGit {
    $result=& git -C $repo @args
    if($LASTEXITCODE){throw "Git operation failed: $($args[0])"}
    $result
}
function Get-ReleaseHash([string]$Path) {
    $file=Get-Item -LiteralPath $Path -Force
    if($file.PSIsContainer -or $file.LinkType -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)){
        throw 'A regular release file is required.'
    }
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
}
# Only run verifier copies identical to this checkout, then use their checked file lists.
$trusted=Get-ReleaseHash "$PSScriptRoot\verify.ps1"
foreach($dir in $release,$project){
    if((Get-ReleaseHash "$dir\verify.ps1") -ne $trusted){throw 'Verifier differs from the trusted source.'}
    & "$dir\verify.ps1" | Out-Null
}
$names=@(Get-Content -LiteralPath "$release\SHA256SUMS.txt" | ForEach-Object {$_.Substring(66)})
$zip=@($names | Where-Object {$_ -cmatch '^J0Vpn-[0-9]+\.[0-9]+\.[0-9]+\.zip$'})
$apk=@($names | Where-Object {$_ -cmatch '^J0Vpn-[0-9]+\.[0-9]+\.[0-9]+-arm64-v8a\.apk$'})
if($names.Count -ne 5 -or $zip.Count -ne 1 -or $apk.Count -ne 1 -or $names -cnotcontains 'J0Vpn.exe' -or
   $names -cnotcontains 'verify.ps1' -or $names -cnotcontains 'update.txt'){throw 'Incomplete release.'}
$version=(Get-Item -LiteralPath "$release\J0Vpn.exe").VersionInfo.FileVersion -replace '\.0$',''
if($zip[0] -cne "J0Vpn-$version.zip"){throw 'Source archive and EXE versions differ.'}
& "$PSScriptRoot\test\updatefeed.ps1" -Binary "$release\J0Vpn.exe" -Manifest "$release\update.txt"

# Bind the extracted source manifest to the verified ZIP. No filesystem discovery or git add.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$archive=[IO.Compression.ZipFile]::OpenRead("$release\$($zip[0])")
try{
    $entry=$archive.GetEntry('J0Vpn/SHA256SUMS.txt')
    if(!$entry -or $entry.Length -gt 262144){throw 'Missing source manifest.'}
    $inputStream=$entry.Open()
    $sha=[Security.Cryptography.SHA256]::Create()
    try{$digest=[BitConverter]::ToString($sha.ComputeHash($inputStream)).Replace('-','')}
    finally{$inputStream.Dispose();$sha.Dispose()}
    if($digest -ne (Get-ReleaseHash "$project\SHA256SUMS.txt")){throw 'Wrong source manifest.'}
}finally{$archive.Dispose()}
$files=[ordered]@{}
foreach($name in ($names+'SHA256SUMS.txt')){$files[$name]="$release\$name"}
foreach($line in Get-Content -LiteralPath "$project\SHA256SUMS.txt"){
    $name=$line.Substring(66)
    if($name -cmatch '^(src|mobile|test)/'){
        $files[$name]="$project\$name"
        continue
    }
    if($name.Contains('/') -or ($files.Contains($name) -and $name -cne 'verify.ps1')){throw 'Unexpected project file.'}
    $file="$release\$name"
    $hash=Get-ReleaseHash $file
    if($name -ceq 'README.md'){
        # The ZIP's README links to GitHub. The repository README uses relative links.
        $text=[IO.File]::ReadAllText($file)
        foreach($asset in $zip[0],$apk[0],'J0Vpn.exe'){
            $text=$text.Replace("($asset)","(https://github.com/J0shGG/J0Vpn/blob/main/$asset)")
        }
        if($text.TrimEnd() -cne [IO.File]::ReadAllText("$project\README.md").TrimEnd()){throw 'README mismatch.'}
    }elseif($hash -ne $line.Substring(0,64)){throw "Root copy differs: $name"}
    $files[$name]=$file
}
foreach($required in 'README.md','src/UpdateFeed.cs','mobile/AndroidManifest.xml','test/UpdateFeedTests.cs'){
    if(!$files.Contains($required)){throw "Missing source: $required"}
}
$parent=Invoke-ReleaseGit rev-parse --verify 'refs/remotes/origin/main^{commit}'
$keep=$zip[0]
$old=@(Invoke-ReleaseGit ls-tree --name-only $parent | Where-Object {$_ -cmatch '^J0Vpn-\d+\.\d+\.\d+\.zip$' -and $_ -cne $keep})
foreach($name in ($old+@(Invoke-ReleaseGit ls-tree --name-only HEAD))){
    if($name -cmatch '^J0Vpn-(\d+\.\d+\.\d+)\.zip$' -and [version]$Matches[1] -gt [version]$version){
        throw "Refusing to replace newer version $name."
    }
}
$previousIndex=$env:GIT_INDEX_FILE
$index=Join-Path $repo ('.git\publish-'+[Guid]::NewGuid().ToString('N')+'.index')
try{
    $env:GIT_INDEX_FILE=$index
    Invoke-ReleaseGit read-tree $parent
    foreach($name in $old){Invoke-ReleaseGit update-index --force-remove -- $name}
    $paths=[string[]]$files.Values
    $objects=@(Invoke-ReleaseGit hash-object -w --no-filters -- @paths)
    if($objects.Count -ne $paths.Count){throw 'Missing Git objects.'}
    $i=0
    foreach($name in $files.Keys){
        Invoke-ReleaseGit update-index --add --cacheinfo "100644,$($objects[$i]),$name"
        $i++
    }
    $tree=Invoke-ReleaseGit write-tree
    Write-Output "Parent $parent, tree $tree"
    $changes=@(Invoke-ReleaseGit diff-tree --name-status -r --no-renames $parent $tree)
    if(!$changes.Count){Write-Output 'Already published.';return}
    $changes
}finally{
    $env:GIT_INDEX_FILE=$previousIndex
    if(Test-Path -LiteralPath $index){Remove-Item -LiteralPath $index -Force}
}
if(!$Push){Write-Output 'Dry run. No commit created or pushed.';return}
$urls=@(Invoke-ReleaseGit remote get-url --push --all origin)
if($urls.Count -ne 1 -or $urls[0] -notmatch '\A(?:https://github\.com/|git@github\.com:)J0shGG/J0Vpn(?:\.git)?\z'){
    throw 'Expected the J0shGG/J0Vpn origin only.'
}
$identity=@()
if(!(& git -C $repo config --get user.name)){$identity+='-c','user.name=J0shGG'}
if(!(& git -C $repo config --get user.email)){$identity+='-c','user.email=152741841+J0shGG@users.noreply.github.com'}
$commit=Invoke-ReleaseGit @identity commit-tree $tree -p $parent -m "J0Vpn $version"
Invoke-ReleaseGit -c push.followTags=false push origin ($commit+':refs/heads/main')
Write-Output "Published $commit"
