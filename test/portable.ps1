$ErrorActionPreference='Stop'
Push-Location $PSScriptRoot
try {
    $compiler="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
    & $compiler /nologo /target:library /out:J0Vpn.Profiles.dll ..\src\Shared.cs ..\src\Catalog.cs
    if($LASTEXITCODE -ne 0){throw 'Profile library build failed'}
    & $compiler /nologo /out:Portable.exe /r:J0Vpn.Profiles.dll Portable.cs
    if($LASTEXITCODE -ne 0){throw 'Portable test build failed'}
    & $compiler /nologo /out:ImportSafetyTests.exe /r:J0Vpn.Profiles.dll ImportSafetyTests.cs
    if($LASTEXITCODE -ne 0){throw 'Import validation test build failed'}
    & .\ImportSafetyTests.exe
    if($LASTEXITCODE -ne 0){throw 'Import validation failed'}
    & .\Portable.exe
    if($LASTEXITCODE -ne 0){throw 'Framework test failed'}
    if(Get-Command dotnet -ErrorAction SilentlyContinue){
        $runtime=dotnet --list-runtimes | Where-Object {$_ -match '^Microsoft\.NETCore\.App (8|9|10)\.'} | Select-Object -Last 1
        if($runtime){
            $version=($runtime -split ' ')[1]
            $tfm='net'+($version -split '\.')[0]+'.0'
            @{runtimeOptions=@{tfm=$tfm;framework=@{name='Microsoft.NETCore.App';version=$version}}} | ConvertTo-Json -Depth 4 | Set-Content -Encoding ASCII Portable.runtimeconfig.json
            Copy-Item -LiteralPath 'Portable.runtimeconfig.json' -Destination 'ImportSafetyTests.runtimeconfig.json' -Force
            & dotnet .\ImportSafetyTests.exe
            if($LASTEXITCODE -ne 0){throw 'Modern .NET import validation failed'}
            & dotnet .\Portable.exe
            if($LASTEXITCODE -ne 0){throw 'Modern .NET test failed'}
        }
    }
} finally {Pop-Location}
