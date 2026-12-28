# Slimeville for Windows

[Download for Windows](https://slimeville.online/download/) · [Play in your browser](https://slimeville.online/)

This is the Windows app that opens Slimeville in Microsoft Edge WebView2.
It provides the title bar, screenshots, optional second account tab,
launcher and automatic updates. The game and sidebar load from the Slimeville
website. You need an internet connection to play.

During setup you can choose Start menu and desktop shortcuts and whether to open
Slimeville when installation finishes. If you skip both shortcuts, press Windows+R
and enter `%LOCALAPPDATA%\Programs\Slimeville\Start.exe` to play. Automatic updates
keep your shortcut choices.

For the portable version, save `Slimeville-Portable.exe` in a writable folder
you control. Keep that filename. The app creates `Slimeville Data` beside it
for local profiles, cached versions and a launcher backup. Move both together
after closing Slimeville. Keep this folder private. You may need to sign in
again on another computer. Screenshots stay wherever you chose to save them.

## Check a download

Before installing, get the expected build number, signing status and SHA-256
fingerprint of the update public key from a trusted Slimeville announcement
independent of the download. If you cannot confirm those values, stop here.

Save your MSI or portable EXE with `Slimeville-source.zip`, `receipt.json`
and `receipt.sig`. For a portable download, substitute `Slimeville-Portable.exe`
for `Slimeville.msi` below. Use a trusted copy of the verifier, including `Signing.ps1`. Open
64-bit PowerShell 7.4 or newer in that source directory. For a release
announced as unsigned on Windows, run the following commands.

```powershell
$folder = Read-Host 'Folder with the four downloaded files'
$check = @{
    Installer = Join-Path $folder 'Slimeville.msi'
    SourceArchive = Join-Path $folder 'Slimeville-source.zip'
    Build = [int](Read-Host 'Announced build number')
    TrustedKeyHash = (Read-Host 'Announced public key fingerprint').Trim().ToUpperInvariant()
    UnsignedWindows = $true
}
& .\Verify-Download.ps1 @check
```

If the announcement specifies a Windows publisher, replace `UnsignedWindows = $true`
with `Organization = Read-Host 'Announced publisher'` in the command above.

The verifier checks the receipt signature, build number, Windows signature
status and the exact download and source archive hashes. It never launches
the app or installer. Stop if any check fails. An unsigned download can trigger
an unknown publisher warning in Windows.

## Build and compare the app

Use x64 Windows with PowerShell 7.4 or newer and the x64 .NET SDK 9.0.201.
The build checks the SHA-256 hashes of its two NuGet packages. After verifying
the files, extract the source ZIP into a fresh directory. Change to that
directory in the same PowerShell session and run the following commands.

```powershell
$data = Get-Content -LiteralPath (Join-Path $folder 'receipt.json') -Raw | ConvertFrom-Json
$key = [Security.Cryptography.RSA]::Create()
$out = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
try {
    $count = 0
    $key.ImportSubjectPublicKeyInfo([Convert]::FromBase64String($data.key), [ref]$count)
    & .\Build.ps1 -Verify -Build $check.Build -UpdateKey $key -OutDir $out
    & .\Verify-Download.ps1 @check -RebuiltSeed (Join-Path $out 'files/Slimeville.exe')
} finally { $key.Dispose() }
```

A successful comparison means your compiled Windows app matches the initial
unsigned executable recorded in the signed receipt. This does not reproduce the
entire MSI, launcher or hosted game. To compile the sources alone without
a release, run this independent build with a temporary key.

```powershell
$key = [Security.Cryptography.RSA]::Create(3072)
try {
    & .\Build.ps1 -Verify -Build 1 -UpdateKey $key -OutDir (Join-Path $env:TEMP ([guid]::NewGuid().ToString('N')))
} finally { $key.Dispose() }
```

## How it works

- `host/` contains the game window, permitted network destinations and screenshot handling.
- `update/` contains the launcher, update checks, startup recovery and launcher maintenance.
- The app checks for updates on startup and every two hours. A verified update takes effect on the next launch. If startup fails, the launcher can restore the prior client.
- Both versions keep the two account profiles separate. The installed version uses your Windows account's local app data folder. Uninstalling can leave local profiles and cached files behind.
- After a successful session closes, the installer can update the registered launcher. The portable version replaces its own EXE and keeps the previous copy in `Slimeville Data/previous-launcher.bak`.

## License

The [MIT license](LICENSE) covers the Windows client code. The Slimeville
name, icon, logos, artwork and game remain reserved. Replace the branding
before redistributing a fork. Third-party licenses continue to apply.
