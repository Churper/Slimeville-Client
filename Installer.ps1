# Dot-source in PowerShell 7. Build only. No MSI installation or elevation.
# Each release needs a higher Build and higher Windows file version on Start.exe.
function New-SlimevilleInstaller {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$Entry,
        [Parameter(Mandatory)][ValidateRange(1,2147483647)][int]$Build,
        [Parameter(Mandatory)][string]$OutDir,
        [ValidateNotNullOrEmpty()][string]$ExerciseId
    )
    $ErrorActionPreference = 'Stop'
    if (!$IsWindows -or ![Environment]::Is64BitProcess) { throw 'Use x64 PowerShell 7 on Windows.' }

    # Keep these inputs stable across upgrades. UUIDv8 uses a project namespace,
    # platform, channel and role. The product's last eight hex digits encode Build.
    $exercise = $PSBoundParameters.ContainsKey('ExerciseId')
    $channel = 'public'
    if ($exercise) {
        $id = [guid]::Parse($ExerciseId)
        if ($id -eq [guid]::Empty) { throw 'Provide a unique nonempty GUID for a private exercise.' }
        $channel = $id.ToString('N')
    }
    function Get-InstallerId([string]$Role) {
        $seed = "53D36F1B-8270-46BD-9D38-16B2BFA8AD9E/windows-x64/$channel/$Role"
        $bytes = [Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($seed))
        $bytes[6] = ($bytes[6] -band 15) -bor 128
        $bytes[8] = ($bytes[8] -band 63) -bor 128
        # Separate the private and public identifier ranges as well as their namespaces.
        $bytes[9] = ($bytes[9] -band 127) -bor (128 * [int]$exercise)
        $hex = [Convert]::ToHexString($bytes,0,16)
        if ($Role -eq 'product') { $hex = $hex.Substring(0,24) + $Build.ToString('X8') }
        [guid]::ParseExact($hex,'N').ToString('B').ToUpperInvariant()
    }
    $product = Get-InstallerId product
    $upgrade = Get-InstallerId upgrade
    $component = Get-InstallerId component
    $menuComponent = Get-InstallerId startmenu
    $desktopComponent = Get-InstallerId desktop
    # MSI compares only the first 8, 8 and 16 bits of a three-field product version.
    $version = '{0}.{1}.{2}' -f (1 + ($Build -shr 24)), (($Build -shr 16) -band 255), ($Build -band 65535)
    $local = [Environment]::GetFolderPath('LocalApplicationData')
    $directories = @('TARGETDIR;;SourceDir','LocalAppDataFolder;TARGETDIR;.')
    if ($exercise) {
        $name = "Slimeville exercise $channel"
        $folder = "Slimeville-Exercise-$channel"
        $target = Join-Path $local $folder
        $directories += "AppDir;LocalAppDataFolder;SLTEST|$folder"
        $shortcutDir = 'AppDir'
        $desktopDir = 'TestDesktop'
        $directories += 'TestDesktop;AppDir;TESTDESK|TestDesktop'
        $link = Join-Path $target 'Slimeville.lnk'
    } else {
        $name = 'Slimeville'
        $target = Join-Path $local 'Programs\Slimeville'
        $directories += @('UserPrograms;LocalAppDataFolder;Programs','AppDir;UserPrograms;SLIME|Slimeville',
            'ProgramMenuFolder;TARGETDIR;.','DesktopFolder;TARGETDIR;.')
        $desktopDir = 'DesktopFolder'
        $shortcutDir = 'ProgramMenuFolder'
        $link = Join-Path ([Environment]::GetFolderPath('Programs')) 'Slimeville.lnk'
    }

    $source = Get-Item -LiteralPath $Entry -Force
    if ($source.PSIsContainer -or $source.LinkType -or $source.Extension -ne '.exe') {
        throw 'Expected a regular compiled Start.exe.'
    }
    $icon = Join-Path $PSScriptRoot 'host\Slimeville.ico'
    $out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
    $destination = [IO.Directory]::CreateDirectory($out)
    if ($destination.LinkTarget -or @(Get-ChildItem -LiteralPath $out -Force).Count) {
        throw 'The output directory must be new or empty and cannot be a link.'
    }
    $out = $destination.FullName
    $filename = if ($exercise) { 'Slimeville-Exercise.msi' } else { 'Slimeville.msi' }
    $result = Join-Path $out $filename

    function Assert-InstallerPrivacy([string]$File) {
        # Scan before compression too. Byte-preserving strings find UTF-16 at odd offsets.
        $data = [Text.Encoding]::Latin1.GetString([IO.File]::ReadAllBytes($File))
        foreach ($marker in '\Users\', [Environment]::GetFolderPath('UserProfile'), $local,
                 $PSScriptRoot, $source.DirectoryName, $out) {
            if (!$marker) { continue }
            foreach ($needle in $marker, $marker.Replace('\','/')) {
                foreach ($encoding in [Text.Encoding]::UTF8, [Text.Encoding]::Unicode) {
                    $pattern = [Text.Encoding]::Latin1.GetString($encoding.GetBytes($needle))
                    if ($data.IndexOf($pattern,[StringComparison]::OrdinalIgnoreCase) -ge 0) {
                        throw 'A private absolute path was detected in an installer input or package.'
                    }
                }
            }
        }
    }

    function Invoke-MsiMember($Object,$Member,$Values=@(),$Binding='InvokeMethod') {
        for ($i=0; $i -lt $Values.Length; $i++) {
            if ($Values[$i] -is [string]) { $Values[$i] = $Values[$i].PSObject.BaseObject }
        }
        $Object.GetType().InvokeMember($Member,$Binding,$null,$Object,$Values)
    }
    function Add-MsiTable($Table,$Columns,$Types,$Keys,$Rows) {
        $lines = @($Columns,$Types,"$Table;$Keys") + $Rows
        $text = [string]::Join([Environment]::NewLine,$lines).Replace(';',[char]9) + [Environment]::NewLine
        [IO.File]::WriteAllText((Join-Path $work "$Table.idt"),$text,[Text.Encoding]::ASCII)
        [void](Invoke-MsiMember $db Import @($work,"$Table.idt"))
    }
    function Add-MsiStream($Table,$StreamName,$File) {
        $record = Invoke-MsiMember $engine CreateRecord @(2)
        $view = $null
        try {
            [void](Invoke-MsiMember $record StringData @(1,$StreamName) SetProperty)
            [void](Invoke-MsiMember $record SetStream @(2,$File))
            $quote = [char]96
            $sql = 'INSERT INTO {0}{1}{0} ({0}Name{0},{0}Data{0}) VALUES (?, ?)' -f $quote,$Table
            $view = Invoke-MsiMember $db OpenView @($sql)
            [void](Invoke-MsiMember $view Execute @($record))
            [void](Invoke-MsiMember $view Close)
        } finally {
            foreach ($item in $view,$record) {
                if ($null -ne $item) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($item) }
            }
        }
    }

    $leaf = '.msi-' + [guid]::NewGuid().ToString('N')
    $work = (New-Item -ItemType Directory -Path (Join-Path $out $leaf)).FullName
    try {
        $payload = Join-Path $work 'Start.exe'
        [IO.File]::Copy($source.FullName,$payload)
        Assert-InstallerPrivacy $payload
        Assert-InstallerPrivacy $icon
        $ddf = @('.OPTION EXPLICIT','.Set CabinetNameTemplate=app.cab','.Set DiskDirectoryTemplate=.',
            '.Set RptFileName=app.rpt','.Set InfFileName=app.inf','.Set Cabinet=on',
            '.Set Compress=on','.Set CompressionType=MSZIP','"Start.exe" BootstrapFile')
        [IO.File]::WriteAllLines((Join-Path $work 'app.ddf'), [string[]]$ddf, [Text.Encoding]::ASCII)
        Push-Location -LiteralPath $work
        try {
            & "$env:WINDIR\System32\makecab.exe" /F app.ddf *> cabinet.log
            if ($LASTEXITCODE) { throw 'Creating the Windows Installer cabinet failed.' }
        } finally { Pop-Location }

        $msi = Join-Path $work 'app.msi'
        $engine = New-Object -ComObject WindowsInstaller.Installer
        $db = $summary = $null
        try {
            $fileVersion = Invoke-MsiMember $engine FileVersion @($payload,$false)
            if (!$fileVersion -or [version]$fileVersion -le [version]'0.0.0.0') {
                throw 'Start.exe must have a Windows file version for upgrades.'
            }
            $db = Invoke-MsiMember $engine OpenDatabase @($msi,3)
            $summary = Invoke-MsiMember $db SummaryInformation @(12) GetProperty
            # Each package gets a fresh PackageCode. Word count 10 = cabinet + no elevation.
            $metadata = @{1=1252;2='Installation Database';3=$name;4='Slimeville';7='x64;1033';
                9=[guid]::NewGuid().ToString('B').ToUpperInvariant();14=500;15=10;18='Windows Installer';19=2}
            foreach ($key in $metadata.Keys) {
                [void](Invoke-MsiMember $summary Property @([int]$key,$metadata[$key]) SetProperty)
            }
            [void](Invoke-MsiMember $summary Persist)
            Add-MsiTable Property 'Property;Value' 's72;l0' 'Property' @(
                "ProductCode;$product","UpgradeCode;$upgrade","ProductVersion;$version","ProductName;$name",
                'ProductLanguage;1033','Manufacturer;Slimeville','ARPNOMODIFY;1',
                'ARPPRODUCTICON;Slimeville.ico','SecureCustomProperties;OLDER',
                'INSTALLLEVEL;1','DefaultUIFont;Normal','MenuChoice;1','LaunchChoice;1')
            Add-MsiTable Directory 'Directory;Directory_Parent;DefaultDir' 's72;S72;l255' 'Directory' $directories
            Add-MsiTable Feature 'Feature;Feature_Parent;Title;Description;Display;Level;Directory_;Attributes' 's38;S38;L64;L255;I2;i2;S72;i2' 'Feature' @(
                'Client;;Slimeville;;1;1;AppDir;0','MenuShortcut;;Start menu;;2;1;;8','DesktopShortcut;;Desktop;;3;2;;8')
            Add-MsiTable Component 'Component;ComponentId;Directory_;Attributes;Condition;KeyPath' 's72;S38;s72;i2;S255;S72' 'Component' @(
                "Bootstrap;$component;AppDir;256;;BootstrapFile","MenuLink;$menuComponent;$shortcutDir;260;;MenuKey",
                "DesktopLink;$desktopComponent;$desktopDir;260;;DesktopKey")
            Add-MsiTable FeatureComponents 'Feature_;Component_' 's38;s72' 'Feature_;Component_' @(
                'Client;Bootstrap','MenuShortcut;MenuLink','DesktopShortcut;DesktopLink')
            # Separate HKCU key paths allow Windows Installer to track each optional shortcut.
            $settings = "Software\Slimeville\Installer\$channel"
            Add-MsiTable Registry 'Registry;Root;Key;Name;Value;Component_' 's72;i2;l255;L255;L0;s72' 'Registry' @(
                "MenuKey;1;$settings;StartMenu;#1;MenuLink","DesktopKey;1;$settings;Desktop;#1;DesktopLink")
            Add-MsiTable File 'File;Component_;FileName;FileSize;Version;Language;Attributes;Sequence' 's72;s72;l255;i4;S72;S20;I2;i4' 'File' @("BootstrapFile;Bootstrap;Start.exe;$($source.Length);$fileVersion;;16384;1")
            Add-MsiTable Media 'DiskId;LastSequence;DiskPrompt;Cabinet;VolumeLabel;Source' 'i2;i4;L64;S255;S32;S72' 'DiskId' @('1;1;;#app.cab;;')
            # The non-advertised shortcut inherits the target executable's game icon.
            # Apps & Features gets a separate icon so the MSI retains no build paths.
            Add-MsiTable Icon 'Name;Data' 's72;v0' 'Name' @()
            Add-MsiStream Icon 'Slimeville.ico' $icon
            Add-MsiTable Shortcut 'Shortcut;Directory_;Name;Component_;Target;Arguments;Description;Hotkey;Icon_;IconIndex;ShowCmd;WkDir;DisplayResourceDLL;DisplayResourceId;DescriptionResourceDLL;DescriptionResourceId' 's72;s72;l128;s72;s72;S255;L255;I2;S72;I2;I2;S72;L255;I4;L255;I4' 'Shortcut' @(
                "ClientLink;$shortcutDir;SLIME|Slimeville;MenuLink;[#BootstrapFile];;Slimeville;;;;1;AppDir;;;;",
                "DesktopShortcut;$desktopDir;SLIME|Slimeville;DesktopLink;[#BootstrapFile];;Slimeville;;;;1;AppDir;;;;")
            Add-MsiTable Upgrade 'UpgradeCode;VersionMin;VersionMax;Language;Attributes;Remove;ActionProperty' 's38;S20;S20;S255;i4;S255;s72' 'UpgradeCode;VersionMin;VersionMax;Language;Attributes' @(
                "$upgrade;0.0.0;$version;;257;;OLDER","$upgrade;$version;;;258;;NEWER")
            Add-MsiTable LaunchCondition 'Condition;Description' 's255;l255' 'Condition' @(
                'NOT ALLUSERS;Slimeville installs for the current user only.',
                'NOT NEWER OR Installed;This or a newer version of Slimeville is already installed.')
            # First interactive install only. The installer migrates both shortcut features
            # on upgrades. Build 1 defaults match the initial Start menu link.
            Add-MsiTable TextStyle 'TextStyle;FaceName;Size;Color;StyleBits' 's72;l32;i2;I4;I2' 'TextStyle' @(
                'Normal;Segoe UI;9;;','Heading;Segoe UI;13;;1')
            Add-MsiTable Binary 'Name;Data' 's72;v0' 'Name' @()
            Add-MsiStream Binary 'Slime' $icon
            Add-MsiTable Dialog 'Dialog;HCentering;VCentering;Width;Height;Attributes;Title;Control_First;Control_Default;Control_Cancel' 's72;i2;i2;i2;i2;I4;L128;s50;S50;S50' 'Dialog' @(
                'Setup;50;50;300;176;3;Slimeville Setup;Menu;Install;Cancel')
            Add-MsiTable Control 'Dialog_;Control;Type;X;Y;Width;Height;Attributes;Property;Text;Control_Next;Help' 's72;s50;s20;i2;i2;i2;i2;I4;S72;L0;S50;L50' 'Dialog_;Control' @(
                'Setup;Logo;Icon;16;11;26;26;3;;Slime;;',
                'Setup;Title;Text;49;14;231;21;3;;{\Heading}Install Slimeville;;',
                'Setup;Menu;CheckBox;20;49;259;16;3;MenuChoice;Create a &Start menu shortcut;Desktop;',
                'Setup;Desktop;CheckBox;20;72;259;16;3;DesktopChoice;Create a &desktop shortcut;Launch;',
                'Setup;Launch;CheckBox;20;95;259;16;3;LaunchChoice;&Launch Slimeville after installation;Install;',
                'Setup;Divider;Line;0;127;300;1;1;;;;',
                'Setup;Install;PushButton;144;140;66;22;3;;&Install;Cancel;',
                'Setup;Cancel;PushButton;218;140;66;22;3;;Cancel;Menu;')
            Add-MsiTable CheckBox 'Property;Value' 's72;L64' 'Property' @('MenuChoice;1','DesktopChoice;1','LaunchChoice;1')
            Add-MsiTable ControlEvent 'Dialog_;Control_;Event;Argument;Condition;Ordering' 's72;s50;s50;L255;S255;I2' 'Dialog_;Control_;Event;Argument;Condition' @(
                'Setup;Install;AddLocal;MenuShortcut;MenuChoice;1','Setup;Install;Remove;MenuShortcut;NOT MenuChoice;2',
                'Setup;Install;AddLocal;DesktopShortcut;DesktopChoice;3','Setup;Install;Remove;DesktopShortcut;NOT DesktopChoice;4',
                'Setup;Install;[LaunchRequested];1;LaunchChoice;5','Setup;Install;EndDialog;Return;1;6',
                'Setup;Cancel;EndDialog;Exit;1;1')
            # Type 18 launches the installed executable asynchronously in the user's UI.
            Add-MsiTable CustomAction 'Action;Type;Source;Target' 's72;i2;S72;S255' 'Action' @('LaunchClient;210;BootstrapFile;')
            $costing = @('FindRelatedProducts;NOT Installed;25','LaunchConditions;;100','CostInitialize;;800',
                'FileCost;;900','CostFinalize;;1000','MigrateFeatureStates;NOT Installed;1200')
            Add-MsiTable InstallUISequence 'Action;Condition;Sequence' 's72;S255;I2' 'Action' ($costing + @(
                'Setup;UILevel = 5 AND NOT Installed AND NOT OLDER AND NOT REMOVE;1250','ExecuteAction;;1300',
                'LaunchClient;LaunchRequested AND UILevel = 5;1350'))
            # Register the new reference to the shared component before retiring the old product.
            Add-MsiTable InstallExecuteSequence 'Action;Condition;Sequence' 's72;S255;I2' 'Action' ($costing + @(
                'InstallValidate;;1400','InstallInitialize;;1500',
                'ProcessComponents;;1600','UnpublishFeatures;;1800','RemoveRegistryValues;;2600','RemoveShortcuts;;3200','RemoveFiles;;3500',
                'InstallFiles;;4000','CreateShortcuts;;4500','WriteRegistryValues;;5000','InstallExecute;;5500','RegisterUser;;6000',
                'RegisterProduct;;6100','PublishFeatures;;6300','PublishProduct;;6400','InstallExecuteAgain;;6500',
                'RemoveExistingProducts;OLDER;6550','InstallFinalize;;6600'))
            Add-MsiStream _Streams 'app.cab' (Join-Path $work 'app.cab')
            [void](Invoke-MsiMember $db Commit)
        } finally {
            foreach ($item in $summary,$db,$engine) {
                if ($null -ne $item) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($item) }
            }
        }
        Assert-InstallerPrivacy $msi
        [IO.File]::Move($msi,$result)
        [pscustomobject]@{Path=$result;Product=$product;Target=$target;Link=$link;Upgrade=$upgrade;Component=$component}
    } finally {
        $scratch = Get-Item -LiteralPath $work -Force
        if ($scratch.LinkType -or $scratch.FullName -ne (Join-Path $out $leaf)) {
            throw 'Unexpected temporary installer directory.'
        }
        Remove-Item -LiteralPath $scratch.FullName -Recurse -Force
    }
}
