# Windows PowerShell 5.1. Load only the EXE, redirect its cache to a fresh test directory.
$ErrorActionPreference='Stop'
$root=Join-Path $env:TEMP ('J0Vpn-check-'+[Guid]::NewGuid().ToString('N'))
$folder=Join-Path $root 'engines\0.3.1'
$exe=(Resolve-Path "$PSScriptRoot\..\bin\J0Vpn.exe").Path
$asm=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))
$core=$asm.GetType('J0Vpn.Core',$true)
$prepare=$asm.GetType('J0Vpn.EngineBundle',$true).GetMethod('Prepare')
$core.GetField('Folder').SetValue($null,$folder)
$paths=@{Box="$folder\sing-box.exe"; Xray="$folder\xray.exe"}
foreach($key in $paths.Keys){$core.GetField($key).SetValue($null,$paths[$key])}
try{
    if(Test-Path -LiteralPath $root){throw 'Expected empty test path'}
    $prepare.Invoke($null,@())
    foreach($path in $paths.Values){
        if(!(Test-Path -LiteralPath $path -PathType Leaf)){throw 'Missing bundled engine'}
    }
    $prepare.Invoke($null,@())
    Write-Output 'PASS  EXE-only extraction, checksums and second launch'
    [IO.File]::WriteAllText($paths.Box,'invalid test file')
    $rejected=$false
    try{$prepare.Invoke($null,@())}catch{
        $rejected=($_.Exception.GetBaseException().GetType().FullName -eq 'J0Vpn.Notice')
    }
    if(!$rejected){throw 'Corrupted engine accepted'}
    Write-Output 'PASS  Modified engine rejected without fallback'
    Remove-Item -LiteralPath $paths.Box
    $prepare.Invoke($null,@())
    Write-Output 'PASS  Missing engine restored from the executable'
}finally{
    if(Test-Path -LiteralPath $root){
        $dir=Get-Item -LiteralPath $root -Force
        if($dir.Parent.FullName -eq [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') -and
            $dir.Name -cmatch '^J0Vpn-check-[0-9a-f]{32}$' -and !$dir.LinkType){
            Remove-Item -LiteralPath $dir.FullName -Recurse -Force
        }
    }
}
