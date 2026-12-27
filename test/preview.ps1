$ErrorActionPreference='Stop'
Add-Type -AssemblyName PresentationFramework,PresentationCore,WindowsBase,System.Xaml
$assembly=[Reflection.Assembly]::LoadFrom((Resolve-Path .\bin\J0Vpn.exe).Path)
$store=$assembly.GetType("J0Vpn.Store").GetField("Folder")
$store.SetValue($null,"$PWD\test\ui-data")
function Save-WindowPreview([string]$name,[bool]$en,[int]$policy){
    $p=[J0Vpn.Preferences]::new()
    $p.Advanced=$name -ne "simple"; $p.English=$en; $p.Policy=$policy
    if($policy -ne 0){
        $p.Links=@('vless://11111111-1111-4111-8111-111111111111@example.com:443?security=tls&type=ws#Test%20server')
        $p.Apps.Add('C:\Program Files\Example\Browser.exe')
    }
    if($name -eq "settings" -or $name -eq "manage" -or $name -eq "client" -or $name -eq "simple"){
        $p.Subscription="https://example.org/test"
        $p.Links=@("vless://11111111-1111-4111-8111-111111111111@example.com:443?security=tls&type=ws#Test%20server")
        if(!$en){$p.Links=@($p.Links[0].Replace("Test%20server","Тестовый%20сервер"))}
        $p.Apps.Clear();$p.Apps.Add("C:\Program Files\Example\Browser.exe")
    }
    if($name -eq "proxy"){$p.Mode=3}
    if($name -eq "servers"){
        $p.Links=@('trojan://synthetic@one.example.org:443?security=tls#Amsterdam','vless://11111111-1111-4111-8111-111111111111@two.example.org:443?security=tls&type=ws#Helsinki','hy2://synthetic@three.example.org:443#Frankfurt','trojan://synthetic@four.example.org:443?security=tls#London')
    }
    $ui=[J0Vpn.PanelUI]::new($p)
    $w=$ui.W;$w.Width=900;$w.Height=714
    if($name -eq "import"){
        $w.FindName("Import").RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
        $secret=$w.FindName("Secret")
        if($secret.Visibility -ne "Visible" -or $w.FindName("Input").Visibility -ne "Collapsed"){throw "Link was not masked"}
        $secret.Password="test.local.1" + [Environment]::NewLine + "test.local.2"
        $w.FindName("Reveal").RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
        if($w.FindName("Input").Text -notmatch "test.local.2"){throw "Multiline import failed"}
        $w.FindName("Reveal").RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
        if($w.FindName("Input").Text -ne "" -or $secret.Password -notmatch "test.local.1"){throw "Masking failed"}
    }
    if($name -eq "settings"){
        $w.FindName("Network").RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
        if($w.FindName("NetworkOverlay").Visibility -ne "Visible"){throw "Missing settings"}
    }
    if($name -eq "manage"){
        $w.FindName("Clear").RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
        if($w.FindName("ManageOverlay").Visibility -ne "Visible"){throw "Missing server manager"}
    }
    if($name -eq "servers"){
        $scores=$ui.GetType().GetField("latencies","Instance,NonPublic").GetValue($ui)
        $scores.Add(0,48);$scores.Add(1,28);$scores.Add(2,-1);$scores.Add(3,81)
        $w.FindName("Servers").RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
    }
    $grid=$w.Content
    $grid.Measure([Windows.Size]::new(884,675));$grid.Arrange([Windows.Rect]::new(0,0,884,675));$grid.UpdateLayout()
    $image=[Windows.Media.Imaging.RenderTargetBitmap]::new(884,675,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $image.Render($grid)
    $encoder=[Windows.Media.Imaging.PngBitmapEncoder]::new()
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($image))
    $stream=[IO.File]::Create("$PWD\test\$name.png");$encoder.Save($stream);$stream.Close()
    if($name -eq "import"){
        $w.FindName("Cancel").RaiseEvent([Windows.RoutedEventArgs]::new([Windows.Controls.Button]::ClickEvent))
        if($secret.Password.Length -ne 0 -or $w.FindName("Input").Text.Length -ne 0){throw "Clear on cancel failed"}
    }
    $w.Close()
}
Save-WindowPreview 'simple' $false 0
Save-WindowPreview 'ru' $false 0
Save-WindowPreview 'en' $true 1

Save-WindowPreview 'import' $false 0

Save-WindowPreview 'settings' $false 0
Save-WindowPreview 'manage' $true 1
Save-WindowPreview 'client' $false 1
Save-WindowPreview 'proxy' $false 1
Save-WindowPreview 'servers' $false 0

