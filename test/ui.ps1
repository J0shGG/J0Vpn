$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    $framework="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
    $wpf=Join-Path $framework 'WPF'
    & "$framework\csc.exe" /nologo /r:System.IO.Compression.dll /target:exe /platform:x64 /main:J0Vpn.UiTests /out:UiTests.exe /resource:..\src\Main.xaml,Main.xaml /r:System.Xaml.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Security.dll /r:System.Web.Extensions.dll "/r:$wpf\WindowsBase.dll" "/r:$wpf\PresentationCore.dll" "/r:$wpf\PresentationFramework.dll" ..\src\*.cs UiTests.cs
    if($LASTEXITCODE -ne 0){throw 'UI test build failed'}
    & .\UiTests.exe
    if($LASTEXITCODE -ne 0){throw 'UI test failed'}
} finally {Pop-Location}
