$ErrorActionPreference='Stop'
$exe=(Resolve-Path -LiteralPath "$PSScriptRoot\..\bin\J0Vpn.exe").Path
$asm=[Reflection.Assembly]::LoadFrom($exe)
$core=$asm.GetType('J0Vpn.Core',$true)
$prepare=$asm.GetType('J0Vpn.EngineBundle',$true).GetMethod('Prepare')
$folder=$core.GetField('Folder').GetValue($null)
$expected=Join-Path $env:LOCALAPPDATA 'J0Vpn\engines\0.3.1'
if($folder -ne $expected){throw 'Unexpected engine folder'}
$prepare.Invoke($null,@())
foreach($key in 'Box','Xray'){
    $path=$core.GetField($key).GetValue($null)
    if([IO.Path]::GetDirectoryName($path) -ne $folder){throw 'External engine path'}
    $core.GetMethod('Verify').Invoke($null,@($path))
}
Write-Output 'OK - embedded Windows engines verified'
