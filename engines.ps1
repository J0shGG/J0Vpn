param([string]$Cache=(Join-Path $env:LOCALAPPDATA 'J0VpnBuild\windows'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Directory]::CreateDirectory($Cache) | Out-Null
$Cache=(Resolve-Path -LiteralPath $Cache).Path
[Net.ServicePointManager]::SecurityProtocol=[Net.SecurityProtocolType]::Tls12

function Add-J0VpnEngine($Name,$Url,$Expected,$Prefix){
    $path=Join-Path $Cache "$Name.zip"
    if(!(Test-Path -LiteralPath $path)){
        Write-Output "Downloading $Name from $Url"
        $download="$path.$([Guid]::NewGuid().ToString('N')).tmp"
        $ProgressPreference='SilentlyContinue'
        Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $download
        if((Get-FileHash -LiteralPath $download).Hash -ne $Expected){throw "$Name download checksum mismatch"}
        [IO.File]::Move($download,$path)
    }
    $stream=[IO.File]::OpenRead($path)
    try{
        if((Get-FileHash -InputStream $stream).Hash -ne $Expected){throw "$Name archive checksum mismatch"}
        $stream.Position=0
        $source=[IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Read)
        try{
            foreach($file in "$Name.exe",'LICENSE'){
                $target=if($file -eq 'LICENSE'){"$Name-LICENSE.txt"}else{$file}
                $inputFile=$source.GetEntry($Prefix+$file).Open()
                try{
                    $outputFile=$bundle.CreateEntry($target).Open()
                    try{$inputFile.CopyTo($outputFile)}finally{$outputFile.Dispose()}
                }finally{$inputFile.Dispose()}
            }
        }finally{$source.Dispose()}
    }finally{$stream.Dispose()}
}
$dest=Join-Path $PSScriptRoot 'bin\engines.zip'
$bundle=[IO.Compression.ZipFile]::Open("$dest.$PID",[IO.Compression.ZipArchiveMode]::Create)
try{
    Add-J0VpnEngine 'xray' 'https://github.com/XTLS/Xray-core/releases/download/v26.12.22/Xray-windows-64.zip' '911102B2E68F91E38C44A54081657C25C586A1F4119A809B68E24C2E382A369D' ''
    Add-J0VpnEngine 'sing-box' 'https://github.com/SagerNet/sing-box/releases/download/v1.14.11/sing-box-1.14.11-windows-amd64.zip' '8CCCFC8E6C8F1FE5C52095F62140B86C0B507A94B94010DB4281B7DEC7C27405' 'sing-box-1.14.11-windows-amd64/'
    foreach($name in 'GPL-3.0.txt','THIRD-PARTY.txt'){
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($bundle,"$PSScriptRoot\$name",$name) | Out-Null
    }
}finally{$bundle.Dispose()}
Move-Item -LiteralPath "$dest.$PID" -Destination $dest -Force
