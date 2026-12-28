#Requires -Version 7.2
# Read only. Use a separately obtained build, key fingerprint and publisher.
[CmdletBinding(DefaultParameterSetName='Publisher')]
param(
    [Parameter(Mandatory)][Alias('Download')][string]$Installer,
    [Parameter(Mandatory)][ValidateRange(1,2147483647)][int]$Build,
    [Parameter(Mandatory)][ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$TrustedKeyHash,
    [Parameter(Mandatory,ParameterSetName='Publisher')][string]$Organization,
    [Parameter(Mandatory,ParameterSetName='UnsignedWindows')][switch]$UnsignedWindows,
    [string]$RebuiltSeed,
    [string]$SourceArchive
)
$ErrorActionPreference='Stop'
Set-StrictMode -Version Latest
. "$PSScriptRoot/Signing.ps1"
$file=Get-Item -LiteralPath $Installer
$portable=$file.Extension -eq '.exe'
if((!$portable -and $file.Extension -ne '.msi') -or $file.LinkType){throw 'Expected a regular MSI or portable EXE.'}
$data=[IO.File]::ReadAllBytes((Join-Path $file.DirectoryName 'receipt.json'))
$sig=[Convert]::FromBase64String([IO.File]::ReadAllText((Join-Path $file.DirectoryName 'receipt.sig')))
$receipt=[Text.Encoding]::UTF8.GetString($data) | ConvertFrom-Json
$key=[Convert]::FromBase64String($receipt.key)
if([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($key)) -ne $TrustedKeyHash){
    throw 'Unexpected public key.'
}
$rsa=[Security.Cryptography.RSA]::Create()
try {
    $read=0
    $rsa.ImportSubjectPublicKeyInfo($key,[ref]$read)
    if($read -ne $key.Length -or $rsa.KeySize -lt 3072 -or !$rsa.VerifyData($data,$sig,
        [Security.Cryptography.HashAlgorithmName]::SHA256,[Security.Cryptography.RSASignaturePadding]::Pkcs1)){
        throw 'Invalid receipt signature.'
    }
} finally {$rsa.Dispose()}
$expected=$receipt.installer
if($portable){
    if(!$receipt.PSObject.Properties['portableBytes'] -or $receipt.portableBytes -ne $file.Length){
        throw 'Unexpected portable download.'
    }
    $expected=$receipt.launcher
}
if($receipt.build -ne $Build -or (Get-FileHash -LiteralPath $file.FullName).Hash -cne $expected){
    if($portable){throw 'Wrong build or portable launcher bytes.'}
    throw 'Wrong build or installer bytes.'
}
if($SourceArchive -and (Get-FileHash -LiteralPath $SourceArchive).Hash -cne $receipt.source){
    throw 'Source archive differs from the signed receipt.'
}
if($RebuiltSeed -and (Get-FileHash -LiteralPath $RebuiltSeed).Hash -cne $receipt.unsignedSeed){
    throw 'Rebuilt game host differs from the unsigned seed in the receipt.'
}
$check=Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $file.FullName
if($UnsignedWindows){
    if($receipt.windowsSignature -cne 'unsigned' -or $check.Status -ne 'NotSigned' -or $check.SignerCertificate){
        throw 'Expected an explicitly unsigned Windows release with a signed download receipt.'
    }
    [pscustomobject]@{ Build=$Build; Publisher='Unverified (no Windows signature)'; SHA256=$expected; RebuiltSeedCompared=[bool]$RebuiltSeed }
    return
}
if($check.Status -ne 'Valid' -or $check.SignatureType -ne 'Authenticode' -or !$check.TimeStamperCertificate){
    throw 'Windows did not verify the signed, timestamped installer.'
}
Assert-SlimevilleTrustedCertificate -Certificate $check.SignerCertificate -Organization $Organization
[pscustomobject]@{ Build=$Build; Publisher=$Organization; SHA256=$expected; RebuiltSeedCompared=[bool]$RebuiltSeed }
