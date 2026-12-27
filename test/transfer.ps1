$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    $tools=Join-Path $PSScriptRoot '.transfer-tools'
    New-Item -ItemType Directory -Force -Path $tools | Out-Null
    Expand-Archive -LiteralPath "$PSScriptRoot\..\bin\engines.zip" -DestinationPath $tools -Force
    $compiler="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    & $compiler /nologo /target:exe /platform:x64 /out:"$tools\TransferTests.exe" /r:System.Web.Extensions.dll /r:System.Security.dll ..\src\Shared.cs ..\src\Plans.cs ..\src\Catalog.cs ..\src\EncryptedLookup.cs ..\src\Windows.cs ..\src\ConnectionProbe.cs ..\src\Transfer.cs TransferTests.cs
    if($LASTEXITCODE -ne 0){throw 'Transfer test compilation failed'}
    & "$tools\TransferTests.exe" "$tools\xray.exe"
    if($LASTEXITCODE -ne 0){throw 'Transfer tests failed'}
} finally {Pop-Location}
