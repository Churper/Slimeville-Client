#Requires -Version 7.2
# No network publishing or changes to the machine's trust stores.
[CmdletBinding(DefaultParameterSetName='Verify')]
param(
    [Parameter(Mandatory)][ValidateRange(1,2147483647)][int]$Build,
    [Parameter(Mandatory)][string]$OutDir,
    [string]$PackageCache=(Join-Path $env:LOCALAPPDATA 'SlimevilleBuild\packages'),
    [Parameter(Mandatory,ParameterSetName='Verify')][switch]$Verify,
    [Parameter(Mandatory,ParameterSetName='Exercise')][guid]$ExerciseId,
    [Parameter(Mandatory,ParameterSetName='Exercise')][string]$Fixture,
    [Parameter(Mandatory,ParameterSetName='Exercise')][ValidatePattern('^[0-9A-F]{64}$')][string]$Pin,
    [Parameter(Mandatory,ParameterSetName='Public')][switch]$Public,
    [Parameter(Mandatory,ParameterSetName='UnsignedWindows')][switch]$UnsignedWindows,
    [Parameter(ParameterSetName='Public')]
    [Parameter(ParameterSetName='UnsignedWindows')]
    [ValidatePattern('^https://github\.com/[A-Za-z0-9-]+/[A-Za-z0-9._-]+/tree/[0-9a-f]{40}$')]
    [string]$SourceUrl,
    [Parameter(Mandatory,ParameterSetName='Public')][string]$Organization,
    [Parameter(Mandatory,ParameterSetName='Public')][string]$Thumbprint,
    [Parameter(Mandatory,ParameterSetName='Public')][string]$TimestampUrl,
    [Parameter(Mandatory,ParameterSetName='UnsignedWindows')]
    [Parameter(Mandatory,ParameterSetName='Public')][ValidatePattern('^[0-9A-F]{64}$')][string]$TrustedKeyHash,
    [Parameter(Mandatory,ParameterSetName='UnsignedWindows')]
    [Parameter(Mandatory,ParameterSetName='Public')]
    [Parameter(Mandatory,ParameterSetName='Exercise')]
    [Parameter(Mandatory,ParameterSetName='Verify')][Security.Cryptography.RSA]$UpdateKey
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if(!$IsWindows -or ![Environment]::Is64BitProcess){throw 'Use x64 PowerShell on Windows.'}
if($UpdateKey.KeySize -lt 3072){throw 'Expected a 3072-bit or larger update signing key.'}
$exercise=$PSCmdlet.ParameterSetName -eq 'Exercise'
if(!($Public -or $UnsignedWindows -or $Verify -or $exercise)){throw 'Specify a build mode.'}
$here=$PSScriptRoot
. "$here/Installer.ps1"
. "$here/Signing.ps1"
$pub=$UpdateKey.ToXmlString($false)
$fingerprint=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($UpdateKey.ExportSubjectPublicKeyInfo()))
if($Public -or $UnsignedWindows){
    if($TrustedKeyHash -cne $fingerprint){throw 'Update key does not match the pinned public identity.'}
}
if($Public){
    Assert-SlimevilleTimestampUrl $TimestampUrl
    $signer=Get-SlimevilleSigner -Thumbprint $Thumbprint -Organization $Organization
}
$dir=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($OutDir)
$PackageCache=$ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($PackageCache)
if((Test-Path -LiteralPath $dir) -or $dir.Contains(',')){throw 'Use a new output directory without commas.'}
$ref=Join-Path $dir 'references'
$out=Join-Path $dir 'files'
$channel=Join-Path $dir 'channel'
$install=@{}
$folder='Programs\Slimeville'
$baseUrl='https://updates.slimeville.online/windows/x64/'
$policy="$here/host/HostedPolicy.cs"
if($exercise){
    if($ExerciseId -eq [guid]::Empty){throw 'Use a unique exercise ID.'}
    $install.ExerciseId=$ExerciseId.ToString('N')
    $folder='Slimeville-Exercise-'+$install.ExerciseId
    $Fixture=(Resolve-Path -LiteralPath $Fixture).Path
    $baseUrl='https://127.0.0.1:4212/updates/'
    $policy="$Fixture/HostedPolicy.cs"
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
$dotnet=Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
$csc=Join-Path $env:ProgramFiles 'dotnet\sdk\9.0.201\Roslyn\bincore\csc.dll'
if(!(Test-Path -LiteralPath $csc)){throw 'The reference build uses the x64 .NET SDK 9.0.201.'}
foreach($directory in @($PackageCache,$out,$ref)){[void][IO.Directory]::CreateDirectory($directory)}
Add-Type -AssemblyName System.IO.Compression.FileSystem
function Read-PinnedPackage($Id,$Version,$Digest,$Files){
    $file="$Id.$Version.nupkg"
    $local=Join-Path $PackageCache $file
    if(!(Test-Path -LiteralPath $local)){
        Invoke-WebRequest -UseBasicParsing -Uri "https://api.nuget.org/v3-flatcontainer/$Id/$Version/$file" -OutFile $local
    }
    if((Get-FileHash -Algorithm SHA256 -LiteralPath $local).Hash -ne $Digest){throw "Unexpected package bytes for $Id"}
    $zip=[IO.Compression.ZipFile]::OpenRead($local)
    try{
        foreach($item in $Files.GetEnumerator()){
            $e=$zip.GetEntry($item.Key)
            if(!$e){throw "Missing package member $($item.Key)"}
            [IO.Compression.ZipFileExtensions]::ExtractToFile($e,(Join-Path $item.Value $e.Name),$true)
        }
    }finally{$zip.Dispose()}
}
Read-PinnedPackage microsoft.web.webview2 1.0.4402.50 CE932A5FC2E49A050839434EEC3D31F8FF0B7CB8E2FFCC79CB541B256F4B1F2B @{
    'lib/net462/Microsoft.Web.WebView2.Core.dll'=$out
    'lib/net462/Microsoft.Web.WebView2.WinForms.dll'=$out
    'runtimes/win-x64/native/WebView2Loader.dll'=$out
    'LICENSE.txt'=$out
    'NOTICE.txt'=$out
}
$names=@('mscorlib','System','System.Core','System.Drawing','System.Windows.Forms','System.Web.Extensions','System.IO.Compression')
$files=@{}
foreach($name in $names){$files.Add("build/.NETFramework/v4.8/$name.dll",$ref)}
Read-PinnedPackage microsoft.netframework.referenceassemblies.net48 1.0.3 8A7E348538E7EB91351696911689F49E3D4F63F8BAB517432BBE159B8B1104A2 $files
$version='{0}.{1}.{2}.0' -f (1 + ($Build -shr 24)), (($Build -shr 16) -band 255), ($Build -band 65535)
$options=@('/noconfig','/nostdlib+','/nologo','/target:winexe','/deterministic+','/optimize+','/debug-','/platform:x64',
    '/utf8output','/codepage:65001',"/win32icon:$here/host/Slimeville.ico","/win32manifest:$here/host/app.manifest",
    "$here/update/Feed.cs","$dir/Channel.cs")
foreach($name in $names){$options+="/reference:$ref/$name.dll"}
$client=@("/reference:$out/Microsoft.Web.WebView2.Core.dll","/reference:$out/Microsoft.Web.WebView2.WinForms.dll",
    '/define:NATIVE_UPDATES',"$here/host/Slimeville.cs","$here/host/Photos.cs",$policy,
    "$here/update/NativeUpdate.cs","$here/update/Maintenance.cs")
$attributes='[assembly:System.Reflection.AssemblyFileVersion("'+$version+'")]'
if($exercise){
    $options+=@('/define:EXERCISE','/define:LOOPBACK_TLS',"$Fixture/TlsTest.cs")
    $client+="$Fixture/Exercise.cs"
    $attributes+='[assembly:System.Reflection.AssemblyVersion("'+$version+'")]'
}else{
    $attributes+='[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]'
}
function Write-ChannelSource([string]$PackageHash='', [string]$ReplacementHash=''){
    $content=@"
$attributes
namespace Slimeville.Update {
    internal static class Channel {
        internal const int Build=$Build;
        internal const string PortableFile="Slimeville-Portable.exe", PortableData="Slimeville Data";
        internal const string Base="$baseUrl", PublicKey="$pub", Folder=@"$folder";
        internal const string Pin="$Pin", Package="$PackageHash", Replacement="$ReplacementHash";
    }
}
"@
    [IO.File]::WriteAllText("$dir/Channel.cs",$content)
}
function Invoke-SlimevilleCompiler([string]$Path,[string[]]$Sources){
    & $dotnet $csc @options "/out:$Path" @Sources | Out-Host
    if($LASTEXITCODE){throw 'Native compilation failed.'}
    Assert-ClientPrivacy $Path
    $unsigned=(Get-FileHash -LiteralPath $Path).Hash
    if($Public){
        Protect-SlimevilleFile -Path $Path -Signer $signer -Organization $Organization -TimestampUrl $TimestampUrl
        Assert-ClientPrivacy $Path
    }
    return $unsigned
}
function Assert-ClientPrivacy([string]$Path){
    $bytes=[IO.File]::ReadAllBytes($Path)
    $patterns=@('[a-z](?::|%3a)(?:[/\\]+|%2f|%5c)users(?:[/\\]+|%2f|%5c)')
    $list=Join-Path $HOME '.config/slimeville/private-names.txt'
    if(Test-Path -LiteralPath $list){
        foreach($term in [IO.File]::ReadAllLines($list)){
            if($term.Trim()){$patterns+=[regex]::Escape($term.Trim())}
        }
    }
    if(($Public -or $UnsignedWindows) -and $patterns.Count -eq 1){throw 'Publisher private identity guard missing.'}
    $pattern=$patterns -join '|'
    if([Text.Encoding]::Latin1.GetString($bytes) -match $pattern -or
       [Text.Encoding]::Unicode.GetString($bytes) -match $pattern -or
       [Text.Encoding]::Unicode.GetString($bytes,1,$bytes.Length-1) -match $pattern){
        throw 'Private identity or user directory detected in client output.'
    }
}
function Write-ClientSource([string]$Destination){
    # Never recursively copy a working tree. The public source has everything
    # needed by -Verify, without operator tooling, keys, profiles or Git history.
    $files=@('README.md','LICENSE','Build.ps1','Verify-Download.ps1','Signing.ps1','Installer.ps1',
        'host/Slimeville.cs','host/Photos.cs','host/HostedPolicy.cs','host/Slimeville.ico','host/app.manifest',
        'update/Bootstrap.cs','update/Feed.cs','update/NativeUpdate.cs','update/Maintenance.cs')
    $zip=[IO.Compression.ZipFile]::Open($Destination,'Create')
    try {
        foreach($path in $files){
            $file=Get-Item -LiteralPath (Join-Path $here $path)
            if($file.LinkType -or $file.Directory.LinkTarget){throw 'Unexpected source link.'}
            Assert-ClientPrivacy $file.FullName
            $member=$zip.CreateEntry($path)
            $member.LastWriteTime=[DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
            $stream=$member.Open()
            try { $stream.Write([IO.File]::ReadAllBytes($file.FullName)) }
            finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }
}
$payload=@('LICENSE.txt','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll',
    'NOTICE.txt','Slimeville.exe','WebView2Loader.dll')
function Write-SignedArchive([string]$Destination){
    [void][IO.Directory]::CreateDirectory($Destination)
    $archive="$Destination/$Build.zip"
    $zip=[IO.Compression.ZipFile]::Open($archive,'Create')
    try {
        foreach($file in $payload){
            if((Get-Item -LiteralPath "$out/$file").Length -gt 4MB){throw 'Client exceeds the installed file size limit.'}
            $member=$zip.CreateEntry($file)
            $member.LastWriteTime=[DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
            $stream=$member.Open()
            try { $stream.Write([IO.File]::ReadAllBytes("$out/$file")) }
            finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }
    if((Get-Item -LiteralPath $archive).Length -gt 8MB){throw 'Archive exceeds the channel size limit.'}
    $lines=@('Slimeville-Windows-x64-v1',"$Build",(Get-FileHash -LiteralPath $archive).Hash)
    foreach($file in $payload){$lines+=(Get-FileHash -LiteralPath "$out/$file").Hash+'  '+$file}
    $bytes=[Text.Encoding]::ASCII.GetBytes(($lines -join [char]10)+[char]10)
    $signature=$UpdateKey.SignData($bytes,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    [IO.File]::WriteAllBytes("$Destination/latest.txt",$bytes)
    [IO.File]::WriteAllText("$Destination/latest.sig",[Convert]::ToBase64String($signature))
}
try {
    Write-ChannelSource
    $game="$out/Slimeville.exe"
    $unsignedSeed=Invoke-SlimevilleCompiler $game $client
    $launcher=@("$here/update/Bootstrap.cs")
    if(!$Verify){
        Write-SignedArchive "$dir/seed"
        foreach($file in $payload){$launcher+="/resource:$out/$file,seed.$file"}
        foreach($file in 'latest.txt','latest.sig'){$launcher+="/resource:$dir/seed/$file,seed.$file"}
    }
    $null=Invoke-SlimevilleCompiler "$dir/Start.exe" $launcher
    if($Verify){return}
    $msi=New-SlimevilleInstaller -Entry "$dir/Start.exe" -Build $Build -OutDir "$dir/installer" @install
    if($Public){Protect-SlimevilleFile -Path $msi.Path -Signer $signer -Organization $Organization -TimestampUrl $TimestampUrl}
    Assert-ClientPrivacy $msi.Path
    # Both downloads use the same launcher. Only the signed update carries
    # replacement files. Neither seed contains another launcher or installer.
    $portable="$dir/installer/Slimeville-Portable.exe"
    [IO.File]::Copy("$dir/Start.exe",$portable)
    Write-ChannelSource (Get-FileHash -LiteralPath $msi.Path).Hash (Get-FileHash -LiteralPath "$dir/Start.exe").Hash
    $null=Invoke-SlimevilleCompiler "$out/Slimeville.exe" ($client+("/resource:"+$msi.Path+",slimeville.msi")+
        "/resource:$portable,portable.exe")
    Write-SignedArchive $channel
    # Signed download receipt. Only public metadata is included. Never stage the
    # compiler work directory, reference assemblies or the nested seed archive.
    $receipt=[ordered]@{
        build=$Build
        windowsSignature=$(if($Public){'authenticode'}elseif($UnsignedWindows){'unsigned'}else{'exercise'})
        key=[Convert]::ToBase64String($UpdateKey.ExportSubjectPublicKeyInfo())
        unsignedSeed=$unsignedSeed
        installer=(Get-FileHash -LiteralPath $msi.Path).Hash
        launcher=(Get-FileHash -LiteralPath "$dir/Start.exe").Hash
        portableBytes=(Get-Item -LiteralPath $portable).Length
        client=(Get-FileHash -LiteralPath $game).Hash
        archive=(Get-FileHash -LiteralPath "$channel/$Build.zip").Hash
    }
    if(!$exercise){
        $sourcePath="$dir/installer/Slimeville-source.zip"
        Write-ClientSource $sourcePath
        $receipt.source=(Get-FileHash -LiteralPath $sourcePath).Hash
        $receipt.installerBytes=(Get-Item -LiteralPath $msi.Path).Length
        if($SourceUrl){$receipt.sourceUrl=$SourceUrl}
    }
    $bytes=[Text.Encoding]::UTF8.GetBytes(($receipt|ConvertTo-Json -Compress))
    $sig=$UpdateKey.SignData($bytes,[Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)
    [IO.File]::WriteAllBytes("$dir/installer/receipt.json",$bytes)
    Assert-ClientPrivacy "$dir/installer/receipt.json"
    [IO.File]::WriteAllText("$dir/installer/receipt.sig",[Convert]::ToBase64String($sig))
    $msi
} finally {
    if($Public){$signer.Dispose()}
}
