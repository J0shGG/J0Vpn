param([string]$Destination,[switch]$SignUpdate)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
Push-Location $PSScriptRoot
try {
    foreach($dir in 'bin','src','test','mobile'){
        $folder=Get-Item -LiteralPath $dir -Force
        if(!$folder.PSIsContainer -or ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint)){
            throw "Unexpected source folder: $dir"
        }
    }
    $app=Get-Item -LiteralPath 'bin\J0Vpn.exe'
    $version=$app.VersionInfo.FileVersion -replace '\.0$',''
    if($app.LinkType -or ($app.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Invalid Windows executable'}
    if($version -notmatch '^\d+\.\d+\.\d+$' -or $app.VersionInfo.ProductName -ne 'J0Vpn'){throw 'Build J0Vpn first'}
    $manifest=[xml](Get-Content -LiteralPath 'mobile\AndroidManifest.xml' -Raw -Encoding UTF8)
    $android=$manifest.manifest.versionName
    if($android -notmatch '^\d+\.\d+\.\d+$'){throw 'Invalid Android version'}
    $apkName="J0Vpn-$android-arm64-v8a.apk"
    $apk=Get-Item -LiteralPath "bin\$apkName"
    if($apk.PSIsContainer -or $apk.LinkType -or ($apk.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "Unexpected Android package: $apkName"}
    if([string]::IsNullOrWhiteSpace($Destination)){
        $Destination=Join-Path $PSScriptRoot ('dist\'+$version+'-'+(Get-Date -Format 'yyyyMMdd-HHmmss'))
    }
    if(Test-Path -LiteralPath $Destination){throw 'Use a new empty destination path.'}
    $dest=(New-Item -ItemType Directory -Path $Destination).FullName
    $project=Join-Path $dest 'J0Vpn'
    New-Item -ItemType Directory -Path $project,"$project\bin","$project\src","$project\test","$project\mobile" | Out-Null
    # No directory scans. Keep signing keys, profiles, test outputs and the separately published APK out of the ZIP.
    $rootFiles=@('build.ps1','engines.ps1','THIRD-PARTY.txt','GPL-3.0.txt','package.ps1','verify.ps1','publish.ps1','sign-update.ps1','.gitignore','README.md','SECURITY.md','MOBILE.md','TESTING.md','preview.png','servers.png','phone.png')
    $files=$rootFiles+@(
        'src\App.cs','src\app.ico','src\ApplicationPicker.cs','src\Catalog.cs','src\ConnectionProbe.cs','src\EngineBundle.cs','src\EncryptedLookup.cs',
        'src\J0Vpn.Profiles.csproj','src\Launch.cs','src\Main.xaml','src\Messages.cs','src\PanelOptions.cs','src\Plans.cs',
        'src\ProfilePanel.cs','src\ServerPicker.cs','src\Shared.cs','src\Startup.cs','src\Windows.cs','src\Transfer.cs',
        'src\UpdateFeed.cs','src\UpdateInstall.cs','src\UpdatePanel.cs',
        'test\updatefeed.ps1','test\updateinstall.ps1','test\updatepanel.ps1','test\transfer.ps1',
        'test\UpdateFeedTests.cs','test\UpdateInstallTests.cs','test\UpdatePanelTests.cs','test\TransferTests.cs',
        'test\CatalogTests.cs','test\FragmentTests.cs','test\ImportSafetyTests.cs','test\OptionsTests.cs','test\Portable.cs',
        'test\ProbeSafetyTests.cs','test\Protocols.cs','test\RealityLoopback.cs','test\RouteFailureTests.cs','test\SessionSafetyTests.cs',
        'test\StartupTests.cs','test\Tests.cs','test\UiTests.cs','test\VlessLoopback.cs',
        'test\MobileTest.java','test\NotificationTest.java','test\ProfileTest.java','test\AndroidUpdateTest.java',
        'test\engines.ps1','test\standalone.ps1','test\portable.ps1','test\preview.ps1','test\run.ps1','test\safety.ps1','test\ui.ps1',
        'mobile\AndroidManifest.xml','mobile\ApkTool.java','mobile\BootReceiver.java','mobile\build.ps1','mobile\CoreEngine.java',
        'mobile\ic_launcher.xml','mobile\ic_stat.xml','mobile\libXray-LICENSE.txt','mobile\MainActivity.java','mobile\NetworkAccess.java',
        'mobile\NOTICE.txt','mobile\NotificationUi.java','mobile\PhoneUi.java','mobile\PingNotice.java','mobile\prepare.mjs','mobile\Profile.java',
        'mobile\ProfileVault.java','mobile\QuickConnect.java','mobile\QuickTileService.java','mobile\Settings.java','mobile\styles.xml','mobile\tools.json','mobile\TunnelConfig.java',
        'mobile\TransferStats.java','mobile\UpdateChecker.java','mobile\VpnController.java','mobile\Xray-core-LICENSE.txt'
    )
    foreach($name in $files){
        $item=Get-Item -LiteralPath $name -Force
        if($item.PSIsContainer -or $item.LinkType -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw "Unexpected source file at $name"}
        Copy-Item -LiteralPath $name -Destination (Join-Path $project $name) -Force
    }
    $zipName="J0Vpn-$version.zip"
    $zipPath=Join-Path $dest $zipName
    $base='https://github.com/J0shGG/J0Vpn/blob/main'
    $readme=Get-Content -LiteralPath "$project\README.md" -Raw -Encoding UTF8
    $readme=$readme.Replace("($zipName)","($base/$zipName)").Replace("($apkName)","($base/$apkName)").Replace('(J0Vpn.exe)',"($base/J0Vpn.exe)")
    Set-Content -LiteralPath "$project\README.md" -Value $readme.TrimEnd() -Encoding UTF8
    $checks=foreach($name in $files){
        $actual=(Get-FileHash -LiteralPath "$project\$name").Hash
        $actual+'  '+$name.Replace('\','/')
    }
    $checks | Set-Content -LiteralPath "$project\SHA256SUMS.txt" -Encoding ASCII
    $archive=[IO.Compression.ZipFile]::Open($zipPath,[IO.Compression.ZipArchiveMode]::Create)
    try{
        foreach($name in ($files+@('SHA256SUMS.txt'))){
            $entry='J0Vpn/'+$name.Replace('\','/')
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,"$project\$name",$entry,[IO.Compression.CompressionLevel]::Optimal) | Out-Null
        }
    }finally{$archive.Dispose()}
    foreach($name in $rootFiles){
        Copy-Item -LiteralPath $name -Destination $dest -Force
    }
    Copy-Item -LiteralPath $app.FullName -Destination "$dest\J0Vpn.exe"
    Copy-Item -LiteralPath $apk.FullName -Destination "$dest\$apkName"
    $releaseFiles=@('J0Vpn.exe',$apkName,$zipName,'verify.ps1')
    if($SignUpdate){
        & "$PSScriptRoot\sign-update.ps1" -ReleaseDir $dest
        $releaseFiles+='update.txt'
    }
    $releaseChecks=foreach($name in $releaseFiles){
        (Get-FileHash -LiteralPath "$dest\$name" -Algorithm SHA256).Hash+'  '+$name
    }
    $releaseChecks | Set-Content -LiteralPath "$dest\SHA256SUMS.txt" -Encoding ASCII
    Write-Output $dest
    Get-Content -LiteralPath "$dest\SHA256SUMS.txt"
} finally {Pop-Location}
