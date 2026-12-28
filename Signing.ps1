# Dot-source with PowerShell 7.4+ on Windows. Get-SlimevilleSigner selects one
# approved organizational certificate. Protect-SlimevilleFile signs one staged
# EXE or MSI, then replaces it only after Authenticode and timestamp validation.
# Keep the key in its Windows provider. A hardware token may request a PIN.
# Only invoke during an authorized signing run with TSA and revocation access.

function Assert-SlimevillePublisherSubject {
    param(
        [Security.Cryptography.X509Certificates.X500DistinguishedName]$Subject,
        [string]$SimpleName,
        [string]$Organization
    )
    if ([string]::IsNullOrWhiteSpace($Organization) -or $Organization.Trim() -cne $Organization -or
        $Organization -match '[@\p{Cc}\p{Cf}\p{Zl}\p{Zp}]' -or
        ![string]::Equals($SimpleName, $Organization, [StringComparison]::Ordinal)) {
        throw 'Publisher display name must match the approved company.'
    }

    # Parse DER relative distinguished names. Commas, quoting, escapes and
    # repeated fields make string splitting or regex checks on Subject unsafe.
    $allowed = @(
        '2.5.4.3', '2.5.4.10',                              # common name, organization
        '2.5.4.6', '2.5.4.7', '2.5.4.8',                    # country, city, state
        '2.5.4.15', '2.5.4.5', '2.5.4.97',                  # company category and registration
        '1.3.6.1.4.1.311.60.2.1.1', '1.3.6.1.4.1.311.60.2.1.2', '1.3.6.1.4.1.311.60.2.1.3'
    )
    $fields = @{}
    foreach ($rdn in $Subject.EnumerateRelativeDistinguishedNames()) {
        if ($rdn.HasMultipleElements) { throw 'Ambiguous publisher identity.' }
        $oid = $rdn.GetSingleElementType().Value
        $value = $rdn.GetSingleElementValue()
        if ($oid -notin $allowed -or $fields.ContainsKey($oid) -or
            [string]::IsNullOrWhiteSpace($value) -or $value -match '[@\p{Cc}\p{Cf}\p{Zl}\p{Zp}]') {
            throw 'Unexpected, personal or repeated publisher identity field.'
        }
        $fields[$oid] = $value
    }
    foreach ($oid in '2.5.4.10', '2.5.4.3') {
        if (![string]::Equals($fields[$oid], $Organization, [StringComparison]::Ordinal)) {
            throw 'Both organization and common name must exactly match the approved company.'
        }
    }
    if ($fields.ContainsKey('2.5.4.15') -and $fields['2.5.4.15'] -notin
        'Private Organization','Government Entity','Business Entity','Non-Commercial Entity') {
        throw 'Unapproved publisher category.'
    }
}

function Assert-SlimevilleCertificateUsage {
    param(
        [Security.Cryptography.X509Certificates.X509ExtensionCollection]$Extensions,
        [switch]$Timestamp
    )
    $purpose = if ($Timestamp) { '1.3.6.1.5.5.7.3.8' } else { '1.3.6.1.5.5.7.3.3' }
    $found = $false
    foreach ($ext in $Extensions) {
        switch ($ext.Oid.Value) {
            '2.5.29.37' {
                $eku = [Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($ext, $ext.Critical)
                if ($found -or $purpose -notin $eku.EnhancedKeyUsages.Value) { throw 'Wrong certificate purpose.' }
                $found = $true
            }
            '2.5.29.15' {
                $use = [Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new($ext, $ext.Critical)
                if (!$Timestamp -and !($use.KeyUsages -band [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature)) {
                    throw 'Publisher key cannot sign files.'
                }
            }
            '2.5.29.19' {
                $ca = [Security.Cryptography.X509Certificates.X509BasicConstraintsExtension]::new($ext, $ext.Critical)
                if ($ca.CertificateAuthority) { throw 'A CA certificate cannot be used as the signing leaf.' }
            }
        }
        if (!$Timestamp -and $ext.Oid.Value -in '2.5.29.17','2.5.29.7') {
            throw 'Publisher alternate identities are not permitted.'
        }
    }
    if (!$found) { throw 'Explicit signing purpose is required.' }
    return $purpose
}

function Assert-SlimevilleTrustedCertificate {
    param(
        [Security.Cryptography.X509Certificates.X509Certificate2]$Certificate,
        [string]$Organization,
        [switch]$Timestamp
    )
    $now = [DateTime]::UtcNow
    if (!$Certificate -or $now -lt $Certificate.NotBefore.ToUniversalTime() -or $now -gt $Certificate.NotAfter.ToUniversalTime()) {
        throw 'Missing or out-of-date certificate.'
    }
    if (!$Timestamp) {
        Assert-SlimevillePublisherSubject -Subject $Certificate.SubjectName -SimpleName $Certificate.GetNameInfo('SimpleName',$false) -Organization $Organization
    }
    $purpose = Assert-SlimevilleCertificateUsage -Extensions $Certificate.Extensions -Timestamp:$Timestamp

    $chain = [Security.Cryptography.X509Certificates.X509Chain]::new()
    try {
        $null = $chain.ChainPolicy.ApplicationPolicy.Add([Security.Cryptography.Oid]::new($purpose))
        $chain.ChainPolicy.RevocationMode = 'Online'
        $chain.ChainPolicy.RevocationFlag = 'ExcludeRoot'
        $chain.ChainPolicy.VerificationFlags = 'NoFlag'
        $chain.ChainPolicy.UrlRetrievalTimeout = [TimeSpan]::FromSeconds(15)
        if (!$chain.Build($Certificate) -or $chain.ChainElements.Count -lt 2 -or $chain.ChainStatus.Count) {
            throw 'Certificate trust or revocation verification failed.'
        }
    } finally {
        $chain.Dispose()
    }
}

function Get-SlimevilleSigner {
    [CmdletBinding()]
    [OutputType([Security.Cryptography.X509Certificates.X509Certificate2])]
    param(
        [Parameter(Mandatory)][string]$Thumbprint,
        [Parameter(Mandatory)][string]$Organization
    )
    $ErrorActionPreference = 'Stop'
    $id = $Thumbprint.Replace(' ','').ToUpperInvariant()
    if ($id -cnotmatch '\A[0-9A-F]{40}\z') { throw 'Expected one exact Windows certificate thumbprint.' }
    $store = [Security.Cryptography.X509Certificates.X509Store]::new('My','CurrentUser')
    try {
        $store.Open([Security.Cryptography.X509Certificates.OpenFlags]::OpenExistingOnly)
        $matchesInStore = $store.Certificates.Find('FindByThumbprint', $id, $false)
        if ($matchesInStore.Count -ne 1 -or $matchesInStore[0].Thumbprint -cne $id -or !$matchesInStore[0].HasPrivateKey) {
            throw 'A unique signing certificate with a private key is required in CurrentUser\My.'
        }
        $cert = $matchesInStore[0]
        Assert-SlimevilleTrustedCertificate -Certificate $cert -Organization $Organization
        return $cert
    } finally {
        $store.Dispose()
    }
}

function Assert-SlimevilleTimestampUrl {
    param([string]$TimestampUrl)
    $uri = $null
    if (![Uri]::TryCreate($TimestampUrl, [UriKind]::Absolute, [ref]$uri) -or
        $uri.Scheme -cne 'https' -or !$uri.IsWellFormedOriginalString() -or !$uri.Host -or
        $uri.UserInfo -or $uri.Fragment -or $TimestampUrl -match '[\\\s@#]') {
        throw 'A valid HTTPS timestamp server URL without credentials or a fragment is required.'
    }
}

function Protect-SlimevilleFile {
    [CmdletBinding(SupportsShouldProcess)]
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][Security.Cryptography.X509Certificates.X509Certificate2]$Signer,
        [Parameter(Mandatory)][string]$Organization,
        [Parameter(Mandatory)][string]$TimestampUrl
    )
    $ErrorActionPreference = 'Stop'
    Assert-SlimevilleTimestampUrl -TimestampUrl $TimestampUrl
    $file = Get-Item -LiteralPath $Path -Force -ErrorAction Stop
    if ($file -isnot [IO.FileInfo] -or $file.Extension -notin '.exe','.msi' -or
        ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $file.FullName -notmatch '\A[A-Za-z]:\\[^:]+\z') {
        throw 'Select one regular local EXE or MSI.'
    }
    if (!$PSCmdlet.ShouldProcess($file.Name,'Apply and verify an organizational Authenticode signature')) {
        throw 'Signing was skipped. The build is incomplete.'
    }

    # Re-select through the store trust gate. Never sign using an injected key.
    $cert = Get-SlimevilleSigner -Thumbprint $Signer.Thumbprint -Organization $Organization
    $staged = [IO.Path]::Combine($file.DirectoryName, [guid]::NewGuid().ToString('N') + $file.Extension)
    $created = $false
    try {
        $expected = [Convert]::ToBase64String($cert.RawData)
        if ([Convert]::ToBase64String($Signer.RawData) -cne $expected) { throw 'Unexpected signing identity.' }
        $before = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256 -ErrorAction Stop).Hash
        [IO.File]::Copy($file.FullName, $staged, $false)
        $created = $true
        if ((Get-FileHash -LiteralPath $staged -Algorithm SHA256 -ErrorAction Stop).Hash -cne $before) {
            throw 'Input changed while staging.'
        }
        try {
            $null = Microsoft.PowerShell.Security\Set-AuthenticodeSignature -LiteralPath $staged -Certificate $cert -HashAlgorithm SHA256 -IncludeChain NotRoot -TimestampServer $TimestampUrl -ErrorAction Stop -WarningAction Stop
            $receipt = Microsoft.PowerShell.Security\Get-AuthenticodeSignature -LiteralPath $staged -ErrorAction Stop
        } catch {
            throw 'Windows could not sign or timestamp the staged file.'
        }
        if ($receipt.Status -ne 'Valid' -or $receipt.SignatureType -ne 'Authenticode' -or
            !$receipt.SignerCertificate -or [Convert]::ToBase64String($receipt.SignerCertificate.RawData) -cne $expected -or
            !$receipt.TimeStamperCertificate) {
            throw 'Windows did not verify an embedded signature and timestamp for this publisher.'
        }
        Assert-SlimevilleTrustedCertificate -Certificate $receipt.SignerCertificate -Organization $Organization
        Assert-SlimevilleTrustedCertificate -Certificate $receipt.TimeStamperCertificate -Timestamp
        if ((Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256 -ErrorAction Stop).Hash -cne $before) {
            throw 'Input changed during signing.'
        }
        [IO.File]::Replace($staged, $file.FullName, [NullString]::Value)
        $created = $false
    } finally {
        if ($created) { [IO.File]::Delete($staged) }
        $cert.Dispose()
    }
}
