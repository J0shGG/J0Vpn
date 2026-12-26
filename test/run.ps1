$ErrorActionPreference = 'Stop'
& "$PSScriptRoot\engines.ps1"
Push-Location $PSScriptRoot
try {
    $compiler = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    & $compiler /nologo /target:exe /platform:x64 /out:Tests.exe /r:System.Web.Extensions.dll /r:System.Security.dll ..\src\Shared.cs ..\src\Plans.cs ..\src\Catalog.cs ..\src\EncryptedLookup.cs ..\src\Windows.cs ..\src\ConnectionProbe.cs Tests.cs VlessLoopback.cs RealityLoopback.cs OptionsTests.cs Protocols.cs CatalogTests.cs RouteFailureTests.cs FragmentTests.cs
    if ($LASTEXITCODE -ne 0) { throw 'Test compilation failed' }
    & .\Tests.exe
    if ($LASTEXITCODE -ne 0) { throw 'Test suite failed' }
} finally {
    Pop-Location
}
