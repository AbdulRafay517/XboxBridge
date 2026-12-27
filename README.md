# XboxBridge

XboxBridge puts your own PC games into the Xbox app on Windows, with proper names and covers. It is for games that no launcher knows about: standalone installs and old games. Games you add also show in Xbox mode.

![The Add games page, listing the games found in a folder](docs/images/add-games.png)

## What you need

- Windows 11, on a 64-bit Intel or AMD PC (x64).
- The Xbox app, opened at least once.
- Nothing else. XboxBridge does not need administrator rights.

## Install

1. Open the [Releases page](https://github.com/AbdulRafay517/XboxBridge/releases) and download `XboxBridge-Setup-<version>.exe`.
2. Run it.
3. Windows will probably show **Windows protected your PC**. Click **More info**, then **Run anyway**.

Windows shows that warning because the installer is not signed. Signing costs money, and this is a free project. Only run a copy you downloaded from the Releases page.

### Check your download (optional)

Each release has a `.sha256` file next to the installer. Open PowerShell in your download folder and run:

```powershell
Get-FileHash .\XboxBridge-Setup-<version>.exe
```

The hash it prints must match the one in the `.sha256` file. Capital letters do not matter.

## Get a SteamGridDB key (recommended)

[SteamGridDB](https://www.steamgriddb.com) is a free site with game covers. A key gives you better covers and better matches. Without one, covers come from Steam.

1. Open your [SteamGridDB preferences](https://www.steamgriddb.com/profile/preferences) and sign in.
2. Copy your API key.
3. Paste it into XboxBridge, when it first starts or later in **Settings**.

## Add your games

1. Put your games in one folder, with one folder for each game inside it.
2. In XboxBridge, open **Add games**, choose **Add folder**, then **Scan**.
3. Look at each row. **Ready** games are already ticked. For **Check the match**, make sure the name and cover are right. Choose **Edit** to change the name, cover, program or launch arguments.
4. Tick the games you want and choose **Add to Xbox app**.

The Xbox app closes and reopens. Finish any game you are playing first.

### Add one game by hand

Choose **Add a game**. Pick the game's program (`.exe`) and give it a title. You can search SteamGridDB to link it to the right game, or use your own image. Linking needs the free key. Without it, you still get Steam results and can use your own images.

![The game form, with the program, title, Library cover, Home picture and previews](docs/images/form.png)

### Pictures for the Library and Home

The Xbox app keeps one picture for each added game. XboxBridge puts two in that one file: the cover for the Library, and wide art for the large panel on Home. Choose each in the form, and check the previews, because a logo can be hard to read. Without wide art, Home shows the cover on a blurred background. For games you added with an older version, choose **Update pictures** in **My games**.

### Change or remove a game

Open **My games**. **Remove** takes the game out of the Xbox app. It never deletes the game's files. Games you added in the Xbox app itself are shown, but XboxBridge does not change them.

## Restore a backup

XboxBridge saves a copy of your Xbox app library before every change, and keeps the last 10.

1. Open **Settings** and find **Backups**.
2. Choose **Restore** next to the copy you want.
3. XboxBridge lists the games that will come back and the games that will disappear. Confirm if that is what you want.

## If your Library looks empty

Restart the Xbox app. Your games are safe. Use **Restart** in XboxBridge's **Settings**, or close and open the Xbox app yourself. This has happened once in testing, and a restart fixed it.

## Limits

- The Xbox app labels added games **From device**. No tool can change that.
- No achievements, cloud saves or Store ownership.
- Clicking an added game starts it at once. It has no page with a description.
- No Steam, Epic, GOG or other launchers yet, and no emulator ROMs yet.
- Showing two pictures relies on a kind of image file (SVG) that the Xbox app accepts but Microsoft does not document. If pictures stop showing after an Xbox app update, turn off **Different pictures in the Library and on Home** in **Settings**, then choose **Update pictures**.
- XboxBridge edits a file that Microsoft does not document. If an Xbox app update changes its format, XboxBridge stops and changes nothing. Look for a newer version.

## Privacy

- To find covers, XboxBridge sends game names to SteamGridDB and Steam, and downloads the pictures.
- XboxBridge has no account and no tracking of its own. Windows components it uses follow your Windows privacy settings.
- Your API key is stored on your PC, encrypted for your Windows user. It is sent only to SteamGridDB.
- Settings, backups and logs are in `%LOCALAPPDATA%\XboxBridge`. Logs can contain folder and game names, so check them before you share them.

## Uninstall

Uninstall XboxBridge from **Settings > Apps > Installed apps**. The games you added stay in the Xbox app. If you want them gone, remove them in **My games** first.

Your settings and backups stay in `%LOCALAPPDATA%\XboxBridge`. Delete that folder if you don't need them.

## Build from source

You need Windows 11 and the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
dotnet test tests/XboxBridge.Tests/XboxBridge.Tests.csproj -p:Platform=x64
dotnet run --project src/XboxBridge.App/XboxBridge.App.csproj -p:Platform=x64
```

From WSL, `scripts/dev.sh` does the same with the Windows SDK: `test`, `build`, `check`, `run` and `publish`.

A Debug build uses a test folder instead of your real library if you set `XBOXBRIDGE_TEST_ROOT` to a folder. Set it while you work on the code.

To build the installer, publish first, then compile `installer/XboxBridge.iss` with [Inno Setup 6](https://jrsoftware.org/isinfo.php). The top of that file shows the command.

## How the code is organised

- `src/XboxBridge.Core`: all the logic, with no UI. `Sources` finds games, `Matching` cleans and compares titles, `Artwork` fetches and draws covers, `XboxLibrary` reads and writes the library, `Storage` saves our own data. These do not use each other. `Games` combines them.
- `src/XboxBridge.App`: the WinUI 3 app, with one folder for each feature.
- `tests/XboxBridge.Tests`: mirrors Core, and fails if a module breaks these rules.

Where to plug in something new:

| To add | Create | Then |
|---|---|---|
| A place to find games | `Core/Sources/<Name>/`, implementing `IGameSource` | Register it in `CoreServices.cs` |
| An artwork site | `Core/Artwork/<Name>/`, implementing `IArtProvider`, plus an `ArtSource` value | Register it in `CoreServices.cs`. Order sets priority |
| A page | `App/Features/<Name>/` | Add one line to `NavigationPages.cs` |
| Saved data | A field on `AppState` | Raise its `Version` if old files need converting |

## Contributing and releases

Send changes as a pull request. `main` is protected: the tests and the app build must pass, and the maintainer must approve.

Versions follow [Semantic Versioning](https://semver.org): fixes raise the last number, new features the middle one, and changes that break something you rely on the first. Pushing a tag such as `v1.2.3` builds the installer and makes a draft release.

## Credits

Two MIT-licensed projects showed how the Xbox app's library works:

- [xbox-rom-manager](https://github.com/izzyjade06/xbox-rom-manager) by izzyjade06
- [XboxGridSync](https://github.com/kllakm/XboxGridSync) by kllakm

Covers come from [SteamGridDB](https://www.steamgriddb.com) and Steam. Game names and pictures belong to their owners.

XboxBridge is not made, endorsed or supported by Microsoft, Valve or SteamGridDB. Xbox and Windows are trademarks of Microsoft.

## Licence

[MIT](LICENSE). See [third-party notices](THIRD-PARTY-NOTICES.md) for what XboxBridge ships with.
