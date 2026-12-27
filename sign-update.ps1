# Windows PowerShell 5.1. The signing key never leaves the current user's CSP.
[CmdletBinding(DefaultParameterSetName='Sign')]
param(
    [Parameter(Mandatory,ParameterSetName='Initialize')][switch]$Initialize,
    [Parameter(Mandatory,ParameterSetName='Sign')][string]$ReleaseDir
)
$ErrorActionPreference='Stop'
$parameters=New-Object System.Security.Cryptography.CspParameters(24)
$parameters.KeyContainerName='J0Vpn.Windows.Update.v1'
# UseExistingKey and UseNonExportableKey are mutually exclusive CspProviderFlags.
$parameters.Flags=if($Initialize){[Security.Cryptography.CspProviderFlags]::UseNonExportableKey}else{[Security.Cryptography.CspProviderFlags]::UseExistingKey}
$key=[Security.Cryptography.RSACryptoServiceProvider]::new(3072,$parameters)
try {
    if($key.KeySize -ne 3072){throw 'Wrong signing key size'}
    $public=$key.ToXmlString($false)
    if($Initialize){return $public}
    if(![IO.File]::ReadAllText("$PSScriptRoot\src\UpdateFeed.cs").Contains('"'+$public+'"')){throw 'Wrong Windows signing account or key'}
    $app=Get-Item -LiteralPath (Join-Path $ReleaseDir 'J0Vpn.exe')
    $version=$app.VersionInfo.FileVersion -replace '\.0$',''
    if($app.VersionInfo.ProductName -ne 'J0Vpn' -or $version -notmatch '^\d+\.\d+\.\d+$' -or $app.Length -gt 100MB){throw 'Not a valid J0Vpn Windows release'}
    $hash=(Get-FileHash -LiteralPath $app.FullName -Algorithm SHA256).Hash
    $line="J0Vpn-Windows-x64 $version $($app.Length) $hash"
    $bytes=[Text.Encoding]::ASCII.GetBytes($line)
    $signature=$key.SignData($bytes,'SHA256')
    if(!$key.VerifyData($bytes,'SHA256',$signature)){throw 'Invalid update signature'}
    $text=$line+[Environment]::NewLine+[Convert]::ToBase64String($signature)
    $file=[IO.File]::Open((Join-Path $app.DirectoryName 'update.txt'),'CreateNew','Write','None')
    try{$data=[Text.Encoding]::ASCII.GetBytes($text);$file.Write($data,0,$data.Length)}finally{$file.Dispose()}
}finally{$key.Dispose()}
