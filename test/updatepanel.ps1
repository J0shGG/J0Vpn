$ErrorActionPreference='Stop'
$compiler="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$wpf=Join-Path "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319" 'WPF'
$exe=Join-Path $PSScriptRoot 'UpdatePanelTests.exe'
& $compiler /nologo /target:exe /platform:x64 /main:J0Vpn.UpdatePanelTests "/out:$exe" /r:System.Xaml.dll "/r:$wpf\WindowsBase.dll" "/r:$wpf\PresentationCore.dll" "/r:$wpf\PresentationFramework.dll" "$PSScriptRoot\..\src\UpdatePanel.cs" "$PSScriptRoot\UpdatePanelTests.cs"
if($LASTEXITCODE){throw 'UpdatePanel test compilation failed'}
& $exe
if($LASTEXITCODE){throw 'UpdatePanel tests failed'}
