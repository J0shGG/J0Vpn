param([string]$EngineCache=(Join-Path $env:LOCALAPPDATA 'J0VpnBuild\windows'))
$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    $framework="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
    $wpf=Join-Path $framework 'WPF'
    if (!(Test-Path bin)) {New-Item -ItemType Directory -Path bin | Out-Null}
    & "$PSScriptRoot\engines.ps1" -Cache $EngineCache
    & "$framework\csc.exe" /r:System.IO.Compression.dll /resource:bin\engines.zip,engines.zip /nologo /target:winexe /platform:x64 /optimize+ /out:bin\J0Vpn.exe /win32icon:src\app.ico /resource:src\Main.xaml,Main.xaml /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Security.dll /r:System.Web.Extensions.dll "/r:$wpf\WindowsBase.dll" "/r:$wpf\PresentationCore.dll" "/r:$wpf\PresentationFramework.dll" src\*.cs
    if($LASTEXITCODE -ne 0){throw 'Build failed'}
    Get-FileHash bin\J0Vpn.exe
} finally {Pop-Location}
