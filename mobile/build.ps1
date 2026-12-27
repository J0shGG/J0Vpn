[CmdletBinding()]
param(
    [string]$ToolDir=(Join-Path $env:LOCALAPPDATA 'J0VpnBuild\tools'),
    [string]$SigningDir=(Join-Path $env:LOCALAPPDATA 'J0VpnBuild\signing'),
    [ValidateSet('arm64-v8a','armeabi-v7a','x86_64','x86','universal')][string]$Abi='arm64-v8a',
    [string]$Destination,
    [switch]$NewSigningKey
)
Set-StrictMode -Version 2
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Security
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root=Split-Path -Path $PSScriptRoot -Parent
$tools=(Resolve-Path -LiteralPath $ToolDir).Path
$identity=[IO.Path]::GetFullPath($SigningDir)
if($identity.StartsWith($root+'\',[StringComparison]::OrdinalIgnoreCase) -or $identity -eq $root -or $identity.StartsWith('\\')){
    throw 'Keep the private signing key in a separate local folder outside the project.'
}
if(!$Destination){$Destination=Join-Path $root "bin\J0Vpn-0.3.8-$Abi.apk"}
$apk=[IO.Path]::GetFullPath($Destination)
if(!($apk.EndsWith('.apk',[StringComparison]::OrdinalIgnoreCase))){throw 'Use an .apk filename'}
$work=Join-Path $env:TEMP ('J0Vpn-android-'+[guid]::NewGuid().ToString('N'))
function Test-J0VpnBuildExit([string]$Operation){
    if($LASTEXITCODE -ne 0){throw "$Operation failed with exit code $LASTEXITCODE"}
}
function New-J0VpnFolder([string]$Path) {
    [IO.Directory]::CreateDirectory($Path) | Out-Null
}
function Expand-J0VpnArchive([string]$InputFile,[string]$OutputFolder){
    [IO.Compression.ZipFile]::ExtractToDirectory($InputFile,$OutputFolder)
}
$deps=Get-Content -LiteralPath "$PSScriptRoot\tools.json" -Encoding UTF8 -Raw | ConvertFrom-Json
foreach($item in $deps){
    if($item.name -cnotmatch '^[a-z0-9.-]+$'){throw 'Invalid tool filename'}
    $path=Join-Path $tools $item.name
    if(!(Test-Path -LiteralPath $path -PathType Leaf)){throw 'Missing build tools. Run node .\mobile\prepare.mjs first.'}
    if((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $item.sha256){throw "Build tool checksum mismatch: $($item.name)"}
}
$certFile=Join-Path $identity 'J0Vpn.p12'
$secretFile=Join-Path $identity 'J0Vpn.dpapi'
$hasKey=Test-Path -LiteralPath $certFile
$hasSecret=Test-Path -LiteralPath $secretFile
if($hasKey -ne $hasSecret){throw 'Incomplete signing identity. Restore both files before building.'}
if($NewSigningKey -and $hasKey){throw 'This identity already exists. Omit -NewSigningKey.'}
if(!$hasKey -and !$NewSigningKey){throw 'No signing key found. Use -NewSigningKey only for your first build.'}
New-J0VpnFolder $work
New-J0VpnFolder ([IO.Path]::GetDirectoryName($apk))
foreach($name in 'res\drawable','res\values','assets','generated','classes','host','dex','tests'){
    New-J0VpnFolder (Join-Path $work $name)
}
try{
    # Use freshly extracted, pinned tools. Nothing is installed on the system.
    Expand-J0VpnArchive "$tools\jdk.zip" "$work\java"
    Expand-J0VpnArchive "$tools\libxray.zip" "$work\libxray"
    Expand-J0VpnArchive "$work\libxray\libxray-android\libXray.aar" "$work\aar"
    Expand-J0VpnArchive "$tools\aapt2.jar" "$work\aapt"
    $jdk="$work\java\jdk-21.0.13.1+2\bin"
    $aapt="$work\aapt\aapt2.exe"
    $android="$tools\public-android.jar"
    foreach($name in 'ic_stat.xml','ic_launcher.xml'){
        Copy-Item -LiteralPath "$PSScriptRoot\$name" "$work\res\drawable"
    }
    foreach($name in 'NOTICE.txt','Xray-core-LICENSE.txt','libXray-LICENSE.txt'){
        Copy-Item -LiteralPath "$PSScriptRoot\$name" "$work\assets"
    }
    Copy-Item -LiteralPath "$PSScriptRoot\styles.xml" "$work\res\values"
    & $aapt compile --dir "$work\res" -o "$work\resources.zip"
    Test-J0VpnBuildExit 'Compiling Android resources'
    & $aapt link -o "$work\base.apk" -I $android -A "$work\assets" --manifest "$PSScriptRoot\AndroidManifest.xml" --java "$work\generated" --min-sdk-version 28 --target-sdk-version 35 "$work\resources.zip"
    Test-J0VpnBuildExit 'Linking Android resources'
    $source=@('BootReceiver','CoreEngine','MainActivity','NetworkAccess','NotificationUi','PhoneUi','PingNotice','Profile','ProfileVault','QuickConnect','QuickTileService','Settings','TransferStats','TunnelConfig','UpdateChecker','VpnController') | ForEach-Object {"$PSScriptRoot\$_.java"}
    & "$jdk\javac.exe" -Xlint:-options --release 8 -encoding UTF-8 -cp "$android;$work\aar\classes.jar" -d "$work\classes" "$work\generated\app\j0vpn\R.java" $source
    Test-J0VpnBuildExit 'Compiling Android app'
    $testFiles=@("$root\test\ProfileTest.java","$root\test\MobileTest.java","$root\test\AndroidUpdateTest.java")
    & "$jdk\javac.exe" -Xlint:-options --release 8 -encoding UTF-8 -cp "$tools\json.jar;$work\classes;$android" -d "$work\tests" $testFiles
    Test-J0VpnBuildExit 'Compiling offline Android tests'
    foreach($test in 'ProfileTest','MobileTest','AndroidUpdateTest'){
        & "$jdk\java.exe" "-Dfile.encoding=UTF-8" -cp "$tools\json.jar;$work\classes;$work\tests;$android" "app.j0vpn.$test"
        Test-J0VpnBuildExit $test
    }
    & "$jdk\jar.exe" cf "$work\app.jar" -C "$work\classes" .
    Test-J0VpnBuildExit 'Packaging Java classes'
    & "$jdk\java.exe" -cp "$tools\r8.jar" com.android.tools.r8.D8 --release --min-api 28 --lib $android --output "$work\dex" "$work\app.jar" "$work\aar\classes.jar"
    Test-J0VpnBuildExit 'DEX conversion'
    if(@(Get-ChildItem -LiteralPath "$work\dex" -Filter '*.dex').Count -ne 1){throw 'Unexpected DEX layout'}
    & "$jdk\javac.exe" -encoding UTF-8 -cp "$tools\apksig.jar" -d "$work\host" "$PSScriptRoot\ApkTool.java"
    Test-J0VpnBuildExit 'Compiling the local APK signer'

    if($NewSigningKey){
        New-J0VpnFolder $identity
        if((Get-Item -LiteralPath $identity -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Unsafe signing folder'}
        $bytes=New-Object byte[] 32
        $rng=[Security.Cryptography.RandomNumberGenerator]::Create()
        try{$rng.GetBytes($bytes)}finally{$rng.Dispose()}
        $protected=[Security.Cryptography.ProtectedData]::Protect($bytes,$null,[Security.Cryptography.DataProtectionScope]::CurrentUser)
        $stream=[IO.File]::Open($secretFile,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
        try{$stream.Write($protected,0,$protected.Length);$stream.Flush($true)} finally {$stream.Dispose()}
        $pass=[Convert]::ToBase64String($bytes)
        $info=New-Object Diagnostics.ProcessStartInfo
        $info.FileName="$jdk\keytool.exe"
        $info.UseShellExecute=$false
        $info.CreateNoWindow=$true
        $info.WorkingDirectory=$identity
        $info.EnvironmentVariables['J0VPN_KEY_PASS']=$pass
        $info.Arguments='-genkeypair -keystore J0Vpn.p12 -alias j0vpn -storetype PKCS12 -storepass:env J0VPN_KEY_PASS -keypass:env J0VPN_KEY_PASS -keyalg RSA -keysize 3072 -validity 12000 -dname "CN=J0Vpn Android" -noprompt'
        $process=[Diagnostics.Process]::Start($info)
        try{$process.WaitForExit();if($process.ExitCode -ne 0){throw 'Signing key creation failed'}}finally{$process.Dispose();$info.EnvironmentVariables.Remove('J0VPN_KEY_PASS')}
    }else{
        $bytes=[Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($secretFile),$null,[Security.Cryptography.DataProtectionScope]::CurrentUser)
        $pass=[Convert]::ToBase64String($bytes)
    }
    $pass | & "$jdk\java.exe" -cp "$work\host;$tools\apksig.jar" ApkTool $work "$work\aar\jni" $Abi $certFile "$work\ready.apk"
    Test-J0VpnBuildExit 'Signing and verifying APK'
    Copy-Item -LiteralPath "$work\ready.apk" -Destination $apk -Force
    & "$jdk\java.exe" -cp "$work\host;$tools\apksig.jar" ApkTool verify $apk
    Test-J0VpnBuildExit 'Release APK verification'
    Get-FileHash -LiteralPath $apk
}finally{
    if(Get-Variable -Name bytes -Scope Local -ErrorAction SilentlyContinue){[Array]::Clear($bytes,0,$bytes.Length)}
    $pass=$null
    # Clean only our unique disposable build tree, after verifying the exact parent and leaf.
    $actual=(Resolve-Path -LiteralPath $work).Path
    if([IO.Path]::GetDirectoryName($actual) -eq [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') -and
       [IO.Path]::GetFileName($actual) -cmatch '^J0Vpn-android-[0-9a-f]{32}$' -and
       !((Get-Item -LiteralPath $actual).Attributes -band [IO.FileAttributes]::ReparsePoint)){
        Remove-Item -LiteralPath $actual -Recurse -Force
    }
}
