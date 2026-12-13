# Releasing

PenShelf is released for Windows x64 through [GitHub Releases](https://github.com/TomOndrej/PenShelf/releases), packaged with [Velopack](https://docs.velopack.io/).

## Steps

1. Check that `main` is green, and go through the manual release check in [accessibility.md](accessibility.md).
2. Tag the commit and push the tag. The tag is the only source of the version:
   ```
   git tag v1.2.0 origin/main
   git push origin v1.2.0
   ```
   Versions follow [SemVer](https://semver.org/). A suffix (`v1.2.0-rc.1`) makes a pre-release.
3. The [Release workflow](../.github/workflows/release.yml) runs the tests, packages the app, installs and uninstalls it on a clean machine, and creates a **draft** release. Nobody but the maintainers sees it yet.
4. Download the installer from the draft and try it. Write the release notes.
5. Publish the release. From now on the installed apps offer it to their users. Do not replace its files afterwards; release a new version instead.

A wrong draft can be deleted, the tag moved and pushed again. Once a release is published, its version is final.

To try the packaging without a release, run the workflow by hand (Actions > Release > Run workflow) and download the `releases` artifact.

To try an update before publishing it, put the packages of the new version into a folder and start an older installed version with `PENSHELF_UPDATE_URL` set to that folder.

## Rules

- **The package id is `TomOndrej.PenShelf`, for good.** It identifies the installed app for updates. It must not be `PenShelf`: the installer replaces and removes the whole `%LOCALAPPDATA%\<id>` folder, and `%LOCALAPPDATA%\PenShelf` holds the user's settings and backups. `tools/test-installer.ps1` guards this.
- `VelopackApp.Build().Run()` stays the first line of `Main`.
- The `Velopack` package (`Directory.Packages.props`) and the `vpk` tool (`dotnet-tools.json`) have the same version.
- When adding a package, add it to `THIRD-PARTY-NOTICES.txt`. License files shipped inside packages are copied to `licenses` automatically.

## Packaging locally

```
dotnet tool restore
dotnet publish src/PenShelf.App -c Release -r win-x64 --self-contained -p:Version=0.0.1 -o artifacts/publish
dotnet vpk pack --packId TomOndrej.PenShelf --packVersion 0.0.1 --packDir artifacts/publish --mainExe PenShelf.exe --packTitle PenShelf --icon src/PenShelf.App/Assets/penshelf.ico --runtime win-x64 --outputDir artifacts/releases
```
