$ErrorActionPreference='Stop'
$compiler="$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
# Isolated test copies and a disposable signing key. No use of the project's signing key.
$root=Join-Path ([IO.Path]::GetTempPath()) ('J0Vpn test '+[char]0x416+' '+[Guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $root
$parameters=New-Object System.Security.Cryptography.CspParameters(24)
$parameters.Flags=[Security.Cryptography.CspProviderFlags]::CreateEphemeralKey
$rsa=New-Object Security.Cryptography.RSACryptoServiceProvider(2048,$parameters)
function Compile-Client([string]$variant){
    $folder=Join-Path $root $variant
    $null=New-Item -ItemType Directory -Path $folder
    & $compiler /nologo /target:exe /platform:x64 "/out:$folder\J0Vpn.exe" "/define:$variant" "$root\UpdateFeed.cs" "$PSScriptRoot\..\src\UpdateInstall.cs" "$PSScriptRoot\UpdateInstallTests.cs"
    if($LASTEXITCODE){throw 'Compilation failed'}
}
try {
    $source=[IO.File]::ReadAllText("$PSScriptRoot\..\src\UpdateFeed.cs")
    $source=$source -replace 'const string PublicKey="[^"]+";',('const string PublicKey="'+$rsa.ToXmlString($false)+'";')
    [IO.File]::WriteAllText("$root\UpdateFeed.cs",$source)
    Compile-Client OLD
    Compile-Client NEW
    $old=(Get-FileHash -LiteralPath "$root\OLD\J0Vpn.exe").Hash
    $new=(Get-FileHash -LiteralPath "$root\NEW\J0Vpn.exe").Hash
    $size=(Get-Item -LiteralPath "$root\NEW\J0Vpn.exe").Length
    foreach($mode in 'signature','damaged','wrongname','mismatch','success','startup','rollback','tamper'){
        $dir=Join-Path $root $mode
        $null=New-Item -ItemType Directory -Path $dir
        $path=if($mode -eq 'wrongname'){"$dir\Other.exe"}else{"$dir\J0Vpn.exe"}
        Copy-Item -LiteralPath "$root\OLD\J0Vpn.exe" -Destination $path
        Copy-Item -LiteralPath "$root\NEW\J0Vpn.exe" -Destination "$dir\next.bin"
        $version=if($mode -eq 'mismatch'){'1.2.5'}else{'1.2.4'}
        $line="J0Vpn-Windows-x64 $version $size $new"
        $signature=$rsa.SignData([Text.Encoding]::ASCII.GetBytes($line),'SHA256')
        [IO.File]::WriteAllText("$dir\update.txt",$line+[char]10+[Convert]::ToBase64String($signature))
        if($mode -eq 'rollback'){[IO.File]::WriteAllText("$dir\fail-new","1")}
        & $path $mode
        if($LASTEXITCODE){throw "$mode test failed with status $LASTEXITCODE"}
        $expectedHash=$old
        if($mode -in 'success','startup','rollback','tamper'){
            $expected='1.2.3.0 '
            if($mode -in 'success','startup'){$expected='1.2.4.0 ';$expectedHash=$new}
            if($mode -eq 'startup'){$expected+='--startup'}
            for($i=0;$i -lt 100 -and !(Test-Path -LiteralPath "$dir\result");$i++){Start-Sleep -Milliseconds 100}
            if([IO.File]::ReadAllText("$dir\result") -ne $expected){throw "Unexpected relaunch for $mode"}
        }
        if((Get-FileHash -LiteralPath $path).Hash -ne $expectedHash){throw "Wrong binary for $mode"}
        if(Get-ChildItem -LiteralPath $dir -Filter 'J0Vpn-update-*'){throw "Staging file left over for $mode"}
        Write-Output "PASS  Update $mode"
    }
} finally {
    $rsa.Dispose()
    # Remove only this test's known, generated files.
    foreach($folder in 'OLD','NEW','signature','damaged','wrongname','mismatch','success','startup','rollback','tamper'){
        $sub=Join-Path $root $folder
        if(!(Test-Path -LiteralPath $sub)){continue}
        foreach($file in 'J0Vpn.exe','Other.exe','next.bin','update.txt','result','fail-new'){
            $target=Join-Path $sub $file
            if(Test-Path -LiteralPath $target){Remove-Item -LiteralPath $target -ErrorAction SilentlyContinue}
        }
        if(!(Get-ChildItem -LiteralPath $sub -Force)){Remove-Item -LiteralPath $sub}
    }
    Remove-Item -LiteralPath "$root\UpdateFeed.cs" -ErrorAction SilentlyContinue
    if(!(Get-ChildItem -LiteralPath $root -Force)){Remove-Item -LiteralPath $root}
}
