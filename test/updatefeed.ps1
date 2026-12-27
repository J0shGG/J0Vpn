param([string]$Binary,[string]$Manifest)
$ErrorActionPreference='Stop'
if([bool]$Binary -ne [bool]$Manifest){throw 'Provide both -Binary and -Manifest'}
$compiler="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
$exe=Join-Path $PSScriptRoot 'UpdateFeedTests.exe'
& $compiler /nologo /target:exe /platform:x64 "/out:$exe" "$PSScriptRoot\..\src\UpdateFeed.cs" "$PSScriptRoot\UpdateFeedTests.cs"
if($LASTEXITCODE){throw 'Update test compilation failed'}
if($Binary){& $exe $Binary $Manifest}else{& $exe}
if($LASTEXITCODE){throw 'Update tests failed'}
