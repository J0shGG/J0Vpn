#requires -Version 5.1
<#
.SYNOPSIS
Проверяет SHA-256 файлов J0Vpn, перечисленных рядом в SHA256SUMS.txt.
.EXAMPLE
.\verify.ps1
.NOTES
Используйте доверенную копию скрипта и списка сумм. Проверка не запускает
приложение, не распаковывает архив и не проверяет файлы вне списка.
#>
[CmdletBinding()]
param()

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

function Assert-J0VpnPath {
    param([string]$Path, [string]$Label, [bool]$Directory)
    try {
        $attributes = [IO.File]::GetAttributes($Path)
    } catch {
        throw "Нет доступа или отсутствует файл либо папка «$Label»."
    }
    if ($attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw "Ссылки и точки повторной обработки запрещены. Проверьте «$Label»."
    }
    if ([bool]($attributes -band [IO.FileAttributes]::Directory) -ne $Directory) {
        throw "Неверный тип файла или папки «$Label»."
    }
    if (!$Directory) {
        $item = Microsoft.PowerShell.Management\Get-Item -LiteralPath $Path -Force
        if ($item.LinkType) { throw "Ссылки на файлы запрещены. Проверьте «$Label»." }
    }
}

function Open-J0VpnFile {
    param([string]$Root, [string]$Relative)
    $pieces = $Relative.Split('/')
    $folder = $Root
    if ($pieces.Length -eq 2) {
        $folder = [IO.Path]::Combine($Root, $pieces[0])
        Assert-J0VpnPath $folder $pieces[0] $true
    }
    $path = [IO.Path]::Combine($folder, $pieces[-1])
    Assert-J0VpnPath $path $Relative $false
    try {
        $stream = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    } catch {
        throw "Не удалось открыть «$Relative» для чтения. Закройте программы, изменяющие файл."
    }
    try {
        # Repeat checks while holding the read-only file handle.
        Assert-J0VpnPath $folder $folder $true
        Assert-J0VpnPath $path $Relative $false
        return $stream
    } catch {
        $stream.Dispose()
        throw
    }
}

# Release binaries are separate from archive paths. Never open arbitrary paths from the manifest.
function Get-J0VpnLayout {
    param([string]$Name)
    if ($Name -ieq 'verify.ps1') { return 'both' }
    if ($Name -ieq 'update.txt' -or $Name -ieq 'J0Vpn.exe' -or $Name -imatch '\AJ0Vpn-[0-9]+\.[0-9]+\.[0-9]+(?:\.zip|-arm64-v8a\.apk)\z') { return 'release' }
    if ($Name -iin @(
        'engines.ps1', 'GPL-3.0.txt', 'THIRD-PARTY.txt', '.gitignore', 'build.ps1', 'package.ps1', 'preview.png', 'servers.png', 'phone.png',
        'README.md', 'MOBILE.md', 'SECURITY.md', 'TESTING.md', 'publish.ps1', 'sign-update.ps1',
        'test/updatefeed.ps1', 'test/updateinstall.ps1', 'test/updatepanel.ps1', 'test/transfer.ps1',
        'src/app.ico', 'src/Main.xaml', 'src/J0Vpn.Profiles.csproj',
        'mobile/AndroidManifest.xml', 'mobile/ic_launcher.xml', 'mobile/ic_stat.xml', 'mobile/styles.xml',
        'mobile/libXray-LICENSE.txt', 'mobile/NOTICE.txt', 'mobile/Xray-core-LICENSE.txt',
        'mobile/build.ps1', 'mobile/prepare.mjs', 'mobile/tools.json',
        'mobile/ApkTool.java', 'mobile/BootReceiver.java', 'mobile/CoreEngine.java', 'mobile/MainActivity.java',
        'mobile/NetworkAccess.java', 'mobile/NotificationUi.java', 'mobile/PhoneUi.java', 'mobile/Profile.java',
        'mobile/ProfileVault.java', 'mobile/Settings.java', 'mobile/TransferStats.java', 'mobile/TunnelConfig.java', 'mobile/UpdateChecker.java', 'mobile/VpnController.java',
        'test/AndroidUpdateTest.java', 'test/MobileTest.java', 'test/NotificationTest.java', 'test/ProfileTest.java',
        'test/engines.ps1', 'test/standalone.ps1', 'test/portable.ps1', 'test/preview.ps1', 'test/run.ps1', 'test/safety.ps1', 'test/ui.ps1'
    )) { return 'project' }
    if ($Name -imatch '\A(src|test)/[a-z][a-z0-9_]*\.cs\z') { return 'project' }
    return 'unknown'
}

$root = [IO.Path]::GetFullPath($PSScriptRoot)
if ($root -cnotmatch '\A[A-Za-z]:\\' -or [IO.DriveInfo]::new($root).DriveType -eq [IO.DriveType]::Network) {
    throw 'Распакуйте J0Vpn в локальную папку и повторите проверку.'
}
# Inspect ancestors from the drive down, before opening the manifest.
$prefix = [IO.Path]::GetPathRoot($root)
foreach ($part in $root.Substring($prefix.Length).Split('\')) {
    if (!$part) { continue }
    $prefix = [IO.Path]::Combine($prefix, $part)
    Assert-J0VpnPath $prefix $prefix $true
}

$manifest = Open-J0VpnFile $root 'SHA256SUMS.txt'
try {
    if ($manifest.Length -lt 1 -or $manifest.Length -gt 262144) {
        throw 'Список SHA256SUMS.txt пуст или превышает 256 КиБ.'
    }
    $reader = [IO.StreamReader]::new($manifest, [Text.UTF8Encoding]::new($false, $true), $false)
    try {
        $text = $reader.ReadToEnd()
    } catch {
        throw 'Не удалось прочитать SHA256SUMS.txt. Нужен текст в UTF-8 или ASCII.'
    } finally {
        $reader.Dispose()
    }
} finally {
    $manifest.Dispose()
}

if ($text.StartsWith([string][char]0xfeff, [StringComparison]::Ordinal)) { $text = $text.Substring(1) }
# Allow LF or CRLF and a single optional final line ending. Do not trim paths.
$text = $text.Replace("`r`n", "`n")
if ($text.EndsWith("`n", [StringComparison]::Ordinal)) { $text = $text.Substring(0, $text.Length - 1) }
if (!$text) { throw 'В SHA256SUMS.txt нет файлов для проверки.' }

$seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
$layout = 'both'
$releaseVersions = @{}
$number = 0
$entries = foreach ($line in $text.Split([char]10)) {
    $number++
    if ($line -cnotmatch '\A([0-9a-fA-F]{64})  ([a-zA-Z0-9._/-]{1,160})\z') {
        throw "SHA256SUMS.txt, строка $number. Нужны 64 знака SHA-256, два пробела и относительный путь с /."
    }
    $hash = $Matches[1]
    $name = $Matches[2]
    if ($name.Contains('..') -or $name -imatch '(?:\A|/)(?:con|nul|aux|prn|com[0-9]|lpt[0-9])(?:\.|/|\z)') {
        throw "SHA256SUMS.txt, строка $number. Недопустимый путь."
    }
    $kind = Get-J0VpnLayout $name
    if ($kind -eq 'unknown') { throw "SHA256SUMS.txt, строка $number. Путь «$name» не входит в поставку J0Vpn." }
    if (!$seen.Add($name)) { throw "SHA256SUMS.txt, строка $number. Файл «$name» указан дважды." }
    if ($kind -ne 'both') {
        if ($layout -ne 'both' -and $layout -ne $kind) {
            throw "SHA256SUMS.txt, строка $number. Смешаны пути из архива и папки выпуска."
        }
        $layout = $kind
    }
    if ($kind -eq 'release' -and $name -imatch '\AJ0Vpn-([0-9]+\.[0-9]+\.[0-9]+)') {
        # Windows and Android can ship independently. Reject mixed versions within each platform.
        $extension = [IO.Path]::GetExtension($name)
        if ($releaseVersions[$extension] -and $releaseVersions[$extension] -ne $Matches[1]) {
            throw "SHA256SUMS.txt, строка $number. Указаны файлы разных версий одной платформы J0Vpn."
        }
        $releaseVersions[$extension] = $Matches[1]
    }
    [pscustomobject]@{ Name = $name; Expected = $hash; Line = $number }
}

$sha = [Security.Cryptography.SHA256]::Create()
try {
    foreach ($entry in $entries) {
        $file = Open-J0VpnFile $root $entry.Name
        try {
            $actual = [BitConverter]::ToString($sha.ComputeHash($file)).Replace('-', '')
        } catch {
            throw "Ошибка чтения «$($entry.Name)». Проверка прервана."
        } finally {
            $file.Dispose()
        }
        if ($actual -ine $entry.Expected) {
            throw "SHA-256 не совпадает для «$($entry.Name)» (строка $($entry.Line)). Не запускайте приложение. Получите файлы из доверенного источника."
        }
        Write-Output "[OK] $($entry.Name)"
    }
} finally {
    $sha.Dispose()
}
Write-Output "J0Vpn. Проверено файлов — $($seen.Count). Все перечисленные SHA-256 совпали."
Write-Output 'Файлы вне списка не проверялись. Совпадение сумм не подтверждает происхождение самого списка.'
