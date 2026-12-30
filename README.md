# Slimeville for Windows

[Download for Windows](https://slimeville.online/download/) · [Play in your browser](https://slimeville.online/)

The Windows app adds screenshots, a second account tab and automatic updates.
It opens the live game and sidebar in Microsoft Edge WebView2. You need
64-bit Windows and an internet connection.

## Play

- **Installer** is the easiest way to play. Pick your shortcuts during setup.
  To launch without a shortcut, press Windows+R and enter
  `%LOCALAPPDATA%\Programs\Slimeville\Start.exe`.
- **Portable** runs from a writable folder. Keep the name `Slimeville-Portable.exe`.
  To move it, close the app and move both the EXE and the private
  `Slimeville Data` folder together. You may need to sign in again on a new PC.

The download page checks each file before saving it. Windows may show
**Unknown publisher** for build 8. Slimeville signs its update files and
download receipts separately. You can also play in your browser.

## Read the code

You can read the source here without downloading or running anything.

| If you want to see how the app works | Start here |
| --- | --- |
| Game window and account tabs | [Slimeville.cs](host/Slimeville.cs) |
| Which websites the app can open | [HostedPolicy.cs](host/HostedPolicy.cs) |
| Where screenshots go | [Photos.cs](host/Photos.cs) |
| Update signatures and startup recovery | [Feed.cs](update/Feed.cs) and [Bootstrap.cs](update/Bootstrap.cs) |

The [build 8 snapshot](https://github.com/Churper/Slimeville-Client/tree/windows-v8)
contains the original release files. This guide supersedes the instructions
in that snapshot. The game, artwork and server code are separate.

## Check your download (optional)

<details>
<summary>Check the installer or portable EXE with Windows PowerShell</summary>

1. Open the folder where you saved the file. Click the address bar, type
   `powershell` and press Enter.
2. Copy the command for your file into that window and press Enter.
3. Look for `Matches Slimeville build 8`. This means your file matches the
   published hash. If you see a mismatch or an error, leave the file closed
   and check the filename and build number.

**Installer**

```powershell
$expected = '2CC9134F8277BFAF9A8D8B766F3D2A46A90D8B1A851FD1403A78902D1A34D6A0'
if ((Get-FileHash -Algorithm SHA256 -LiteralPath .\Slimeville.msi -ErrorAction Stop).Hash -eq $expected) {
    'Matches Slimeville build 8'
} else { 'File mismatch' }
```

**Portable**

```powershell
$expected = '2767B9EC0620D8EA7BAB848A89453E943BF5FB8B672AFF6CA2E4D41F9996F877'
if ((Get-FileHash -Algorithm SHA256 -LiteralPath .\Slimeville-Portable.exe -ErrorAction Stop).Hash -eq $expected) {
    'Matches Slimeville build 8'
} else { 'File mismatch' }
```

</details>

<details>
<summary>Verify the signed receipt and source archive</summary>

1. Save [receipt.json](https://updates.slimeville.online/windows/x64/8/receipt.json),
   [receipt.sig](https://updates.slimeville.online/windows/x64/8/receipt.sig)
   and [Slimeville-source.zip](https://updates.slimeville.online/windows/x64/8/Slimeville-source.zip)
   beside the MSI or EXE. Use **Save link as** if the browser displays a file.
   Keep the original filenames. GitHub packages the same source files differently.
2. Get the [build 8 code from GitHub](https://github.com/Churper/Slimeville-Client/archive/refs/tags/windows-v8.zip).
   Extract it separately. Open 64-bit PowerShell 7.4 or newer in the folder
   containing `Verify-Download.ps1`. You can [read the script](Verify-Download.ps1) first.
3. Paste this block. When prompted, paste the full path of the MSI or EXE.
   You can right-click the file in Explorer and choose **Copy as path**.

```powershell
$file = (Read-Host 'Path to the MSI or EXE').Trim().Trim('"')
$folder = Split-Path -LiteralPath $file
$check = @{
    Installer = $file
    SourceArchive = Join-Path $folder 'Slimeville-source.zip'
    Build = 8
    TrustedKeyHash = 'F77E2E41ABB7E45EA8DABD844AE3FD442F97137FCA85C4581D4A5A854A9EB8FD'
    UnsignedWindows = $true
}
& .\Verify-Download.ps1 @check
```

The script checks the signing key, receipt signature, build number, file
hashes and Windows signing status without launching the download. Expect
build `8` and `Unverified (no Windows signature)`. An error means verification
failed. The public key fingerprint is already in the command.

</details>

## Build from source

<details>
<summary>Compile a local copy from GitHub</summary>

Use 64-bit Windows, PowerShell 7.4 or newer and the x64 .NET SDK 9.0.201.
Extract the [build 8 source](https://github.com/Churper/Slimeville-Client/archive/refs/tags/windows-v8.zip).
Open PowerShell in the folder containing `Build.ps1` and run this block.
The script fetches two NuGet packages if needed and checks their hashes.

```powershell
$key = [Security.Cryptography.RSA]::Create(3072)
$out = Join-Path $env:TEMP ([guid]::NewGuid().ToString('N'))
try {
    & .\Build.ps1 -Verify -Build 8 -UpdateKey $key -OutDir $out
    Get-Item -LiteralPath (Join-Path $out 'files/Slimeville.exe')
} finally { $key.Dispose() }
```

This compiles the app with a temporary key. The output is for local
inspection. For a byte comparison with the official app, use the steps below.

</details>

<details>
<summary>Compare a rebuild with the signed release</summary>

First verify the signed receipt above. In the same PowerShell session
and source folder, with the x64 .NET SDK 9.0.201 installed, run this block.
It uses the verified release's public key.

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

`RebuiltSeedCompared` should be `True`. This compares the compiled
`Slimeville.exe` with the app hash recorded in the signed receipt.
It doesn't reproduce the whole installer, launcher or hosted game.

</details>

## Updates and privacy

The app checks for updates at startup and every two hours. When the refresh
icon appears beside the camera, the update is downloaded and verified.
Choose **Restart now** or wait until the next launch. Restarting closes
both tabs and reopens Main. If startup fails, the launcher can restore
the previous version.

The camera and automatic death and collection screenshots capture the
whole game window, including visible chat, tabs and sidebar notes. Check
the image before sharing. Shift-click the camera for Photo Mode to capture
the scene alone. Screenshots go to **Pictures → Slimeville**
by default. Right-click the camera and choose **Open screenshots folder**
to find them. In **Screenshot settings**, Main and Alt each remember the folder
and both automatic capture switches across restarts. If you move or replace
a custom folder, select it again to resume saving.

Each account tab has a separate profile. Uninstalling can leave local
profiles and cached files behind.

## License

The [MIT license](LICENSE) covers the original Windows code, build scripts
and documentation. The Slimeville name, logos, icon, artwork and game remain
reserved. Replace the branding before redistributing a fork. Third-party
licenses continue to apply.
