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

## Read the code

Browse the [Windows client](https://github.com/Churper/Slimeville-Client#read-the-code)
on GitHub. You can inspect the game window, screenshot handling, launcher and
updater without installing or running anything.

## Check a download (optional)

The [download page](https://slimeville.online/download/) checks Slimeville's
signed release details and the selected file before saving it. Windows checks
the publisher separately.

To check a saved MSI or portable EXE, use the
[PowerShell instructions](https://github.com/Churper/Slimeville-Client#check-your-download-optional)
for your build. The guide also covers checking the signed receipt and source
archive. Keep the original ZIP for that check. GitHub packages its ZIP differently.

## Build from source

Follow the [build guide](https://github.com/Churper/Slimeville-Client#build-from-source)
to compile a local copy or compare the rebuilt app with the signed receipt.
Use x64 Windows, PowerShell 7.4 or newer and the x64 .NET SDK 9.0.201.
The comparison covers the initial Slimeville.exe. The installer, launcher
and hosted game are separate.

## How it works

- `host/` contains the game window, permitted network destinations and screenshot handling.
- `update/` contains the launcher, update checks, startup recovery and launcher maintenance.
- The app checks for updates on startup and every two hours. When an update is downloaded and verified, the arrow beside the camera lets you restart now or wait until the next launch. Restarting closes both tabs and reopens Main. If startup fails, the launcher can restore the prior client.
- The camera and automatic death and collection screenshots save the active game window, including visible chat, tabs and sidebar content. Check for private information before sharing. Shift-click opens Photo Mode for a clean scene.
- Screenshots go to **Pictures → Slimeville** by default. Right-click the camera and choose **Open screenshots folder** to find them. In **Screenshot settings**, Main and Alt each remember the folder and both automatic capture switches across restarts. If you move or replace a custom folder, select it again to resume saving.
- Both versions keep the two account profiles separate. The installed version uses your Windows account's local app data folder. Uninstalling can leave local profiles and cached files behind.
- After a successful session closes, the installer can update the registered launcher. The portable version replaces its own EXE and keeps the previous copy in `Slimeville Data/previous-launcher.bak`.

## License

The [MIT license](LICENSE) covers the Windows client code. The Slimeville
name, icon, logos, artwork and game remain reserved. Replace the branding
before redistributing a fork. Third-party licenses continue to apply.
