$ErrorActionPreference='Stop'
& "$PSScriptRoot\engines.ps1"
Push-Location $PSScriptRoot
try {
    $compiler="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    & $compiler /nologo /target:exe /platform:x64 /out:SessionSafetyTests.exe /r:System.Web.Extensions.dll /r:System.Security.dll ..\src\Shared.cs ..\src\Plans.cs ..\src\Catalog.cs ..\src\EncryptedLookup.cs ..\src\Windows.cs ..\src\ConnectionProbe.cs SessionSafetyTests.cs
    if($LASTEXITCODE -ne 0){throw 'Safety test compilation failed'}
    & .\SessionSafetyTests.exe
    if($LASTEXITCODE -ne 0){throw 'Session safety tests failed'}
    & $compiler /nologo /target:exe /platform:x64 /out:StartupTests.exe ..\src\Shared.cs ..\src\Startup.cs StartupTests.cs
    if($LASTEXITCODE -ne 0){throw 'Startup test compilation failed'}
    & .\StartupTests.exe
    if($LASTEXITCODE -ne 0){throw 'Startup tests failed'}
    & $compiler /nologo /target:exe /platform:x64 /out:ProbeSafetyTests.exe /r:System.Web.Extensions.dll /r:System.Security.dll ..\src\Shared.cs ..\src\Plans.cs ..\src\Catalog.cs ..\src\EncryptedLookup.cs ..\src\Windows.cs ..\src\ConnectionProbe.cs ProbeSafetyTests.cs
    if($LASTEXITCODE -ne 0){throw 'Probe test compilation failed'}
    & .\ProbeSafetyTests.exe
    if($LASTEXITCODE -eq 2){Write-Warning 'The OS could not complete the local TLS probe.'}
    elseif($LASTEXITCODE -ne 0){throw 'Proxy probe tests failed'}
} finally {Pop-Location}
