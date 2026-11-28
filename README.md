# <img src="docs/images/furyplusplus-icon.svg" alt="" width="40" align="top"> FuryPlusPlus

[![Latest release](https://img.shields.io/github/v/release/VividNightmareUnleashed/furyplusplus?label=stable&sort=semver&display_name=tag&color=brightgreen)](https://github.com/VividNightmareUnleashed/furyplusplus/releases/latest)
[![Unity](https://img.shields.io/badge/Unity-2022.3-000000?logo=unity&logoColor=white)](https://unity.com/releases/editor/archive)
[![VRChat Avatars SDK](https://img.shields.io/badge/VRChat%20Avatars%20SDK-3.10.3%2B-1A1A1A?logo=vrchat&logoColor=white)](https://creators.vrchat.com/sdk/)
[![VRCFury](https://img.shields.io/badge/VRCFury-1.1427.0%2B-FF8000)](https://vrcfury.com)

FuryPlusPlus (Fury++) makes VRCFury's avatar builds faster, in play mode and on upload, and
can make the built avatar smaller: fewer animator layers, fewer duplicate clips and fewer
synced parameter bits. It's an Editor-only add-on for the VRCFury you already have. It
patches VRCFury in memory while Unity runs and never changes VRCFury's files.

On a large test avatar with VRCFury 1.1504.0, the build took 58.6 seconds with stock
VRCFury and 38.8 seconds with Fury++'s speed modules, with identical output. The quality
options cut the same avatar from 1,176 to 956 animation clips and from 237 to 234 synced
bits. How much you gain depends on your avatar; avatars with many Armature Links gain the
most.

![The Fury++ settings window](docs/images/furyplusplus-settings.png)

> **Before you install:** remove QuickFury if you have it. Fury++ replaces it, and while
> both are installed Fury++ switches QuickFury's patches off.

## Install

You need Unity 2022.3, the VRChat Avatars SDK 3.10.3 or newer, and VRCFury 1.1427.0 or
newer (1.x), installed separately.

With the VRChat Creator Companion:

1. Choose **Add to VCC** on the [listing page](https://vividnightmareunleashed.github.io/furyplusplus/),
   or add this URL under **Settings > Packages > Add Repository**:

   ```text
   https://vividnightmareunleashed.github.io/furyplusplus/index.json
   ```

2. Open your project in the Creator Companion and add **FuryPlusPlus**. Updates show up
   there too.

Without the Creator Companion:

1. Download `com.furyplusplus.addon-<version>.zip` from the
   [latest release](https://github.com/VividNightmareUnleashed/furyplusplus/releases/latest).
   GitHub's **Source code** archives hold the whole repository; use the release files.
2. Extract it. In Unity, open **Window > Package Manager**, choose **+ > Add package from
   disk** and pick the `package.json` in the extracted folder.

   You can import `FuryPlusPlus-<version>.unitypackage` with **Assets > Import Package >
   Custom Package** instead.

A manual install doesn't update itself. With online checks allowed, Fury++ tells you when
a new release is out. To update, remove the old version first (delete the
`Packages/com.furyplusplus.addon` folder, or remove the package in the Package Manager),
then add the new one.

## Using it

Open **Tools > FuryPlusPlus > Settings…**. The defaults are the recommended setup, so you
mostly need this window to see what Fury++ did:

- The top of the window shows your Fury++ and VRCFury versions and your last bake time.
  **Benchmark** makes your next bake run with every module off and records it, so you can
  compare against stock VRCFury.
- The **Speed**, **Quality**, **Parameters** and **Extras** tabs list every module with its
  own switch. Hover one for the details.
- The switch at the top turns Fury++ off completely, for a bake with stock VRCFury.

Settings are stored per Editor user, so they apply to every project and never travel with
the avatar.

During a bake, Fury++ replaces VRCFury's progress window with one that lists the bake's
phases as they run, with the time each step took:

![The Fury++ progress window during a play-mode bake](docs/images/furyplusplus-progress.png)

### What the modules do

**Speed**:

- Index Armature Link's constraint, PhysBone, skin and cleanup lookups, which otherwise
  scan the whole avatar thousands of times.
- Remember which materials are DPS or TPS materials between bakes, and cache the parameter
  compressor's repeated menu walks.
- Rebuild the Blendshape Optimizer's bake so dense meshes don't copy huge arrays. It also
  fixes VRCFury's frame selection for multi-frame blendshapes; turn **Fix multi-frame
  blendshape interpolation** off for VRCFury's exact behavior.
- In play mode only, skip the debug components Armature Link adds to merged bones and the
  passes that only matter for uploads (the mipmap-streaming fix, menu icon resizing and
  final validation warnings). Uploads are unchanged.

**Quality**:

- Un-sync parameters that no controller reads. They stay in your menu and keep working
  locally. A keep-list protects any you need synced, for an OSC app for example.
- Turn synced Ints that only ever hold 0 or 1 into Bools, saving 7 bits each.
- Shrink the FX controller: convert your own FX layers to blendtrees, strip curves that
  only write a property's resting value, share identical clips, make blendtree toggles
  one-sided and merge blendtree layers.
- When VRCFury's parameter compressor kicks in (over 256 bits): pack bools into spare
  number slots and search every layout for the fewest sync batches. For parameters you
  list, Fury++ can also compress more of them or pack pairs of floats at 4-bit precision.
  Android and Quest uploads of the same avatar need Fury++ with the same settings; the
  build stops with an explanation if they differ.
- Off by default: convert "Separate Local State" toggles and simple fade toggles to
  blendtrees. A converted fade eases out instead of moving linearly, so try it on your
  avatar before leaving it on.

**Play-mode iteration** (experimental, off by default):

- Keep play-mode bakes in memory instead of writing their assets to disk.
- A bake cache that restores the built avatar from a snapshot when nothing changed since
  the last play-mode bake, and a dry run that only logs what it would have skipped.
  Uploads are never cached.

These are new, so if you try them, please
[open an issue](https://github.com/VividNightmareUnleashed/furyplusplus/issues) to say how
it went.

### The bake report

Every bake logs a report to the Console: how long each VRCFury step took and what each
module did. **Tools > FuryPlusPlus > Print last bake report** prints it again.
**Detailed profiling**, in the Extras tab, adds timings for VRCFury's busiest methods.
Scripts can read the report from `FuryPlusPlus.FuryPlusPlusProfilerApi.LastReport`.

## What it doesn't do

- It doesn't speed up other build tools. Modular Avatar, NDMF plugins and other
  preprocessors take as long as before, and on some avatars they take longer than VRCFury
  itself.
- It isn't part of VRCFury, and VRCFury doesn't support it. See
  [Something wrong?](#something-wrong) before reporting a problem anywhere.

## Compatibility

Fury++ works with VRCFury 1.x from 1.1427.0. Each Fury++ release is tested with the newest
VRCFury of its day, and Settings tells you when yours is newer than that.

Every time Unity loads scripts, each module checks the VRCFury code it patches. If that
code is different, the module switches itself off, Settings says which ones and why, and
that part of the bake runs as stock VRCFury. On older VRCFury releases a few modules can
switch off this way; updating VRCFury brings them back.

Some breakage can't be detected like that. Those VRCFury versions go on a
[blocklist](blocklist.json), and Fury++ turns its optimizations off for them. With online
checks allowed, Fury++ reads the list from GitHub once per Unity session, and a change
applies at the next script reload. The same check tells you when a new Fury++ release is
out. Fury++ asks before the first check. GitHub sees an ordinary web request; no avatar
data or version information is sent.

## Verify your download

The Creator Companion checks each package against the SHA-256 in the listing for you.
For a manual download, every release lists the SHA-256 of
`com.furyplusplus.addon-<version>.zip` and `FuryPlusPlus-<version>.unitypackage`. To check
a file in PowerShell:

```powershell
Get-FileHash .\FuryPlusPlus-1.4.0.unitypackage -Algorithm SHA256
```

Compare the result with the release notes. Only download Fury++ from this repository's
releases or its Creator Companion listing.

## Something wrong?

First take Fury++ out of the picture: switch it off at the top of Settings, or remove the
package and let Unity recompile, then bake again. If the problem stays, it comes from
VRCFury or another tool. Please don't report a problem to VRCFury before checking that it
also happens without Fury++.

If it only happens with Fury++,
[open an issue](https://github.com/VividNightmareUnleashed/furyplusplus/issues/new) with:

- your Fury++ and VRCFury versions, shown at the top of Settings;
- the bake report: run **Tools > FuryPlusPlus > Print last bake report** and copy it from
  the Console;
- any errors from the Console, or Unity's `Editor.log`
  (`%LOCALAPPDATA%\Unity\Editor\Editor.log`).

## Documentation

- [CHANGELOG.md](CHANGELOG.md): what changed in each release.
- [NOTICE.md](NOTICE.md): how Fury++ relates to VRCFury and its licenses, and to QuickFury.
- [RELEASING.md](RELEASING.md): how releases are made, and the blocklist format.

## Building from source

The package doesn't compile on its own: Harmony comes from the VRChat SDK, and the code it
patches from VRCFury. Work on it inside a Unity 2022.3 project that has both, with the
package linked into the project's `Packages` folder:

```powershell
New-Item -ItemType Junction -Path "<project>\Packages\com.furyplusplus.addon" -Target "<repo>\com.furyplusplus.addon"
```

To build the `.unitypackage`, run this from the repository root:

```powershell
powershell -File build-unitypackage.ps1
```

It writes `dist/FuryPlusPlus-<version>.unitypackage`, with the version from
`com.furyplusplus.addon/package.json`. It also regenerates the `.meta` files; their GUIDs
come from each file's path, so commit them with new files.

The EditMode tests (`FuryPlusPlus.Editor.Tests`) run in Unity's Test Runner once the
project lists `com.furyplusplus.addon` under `testables` in `Packages/manifest.json`.

## License

You can use, change, fork and redistribute Fury++, as long as you keep the license and
credit Fury++ with a link to this repository, say so when a copy is modified, and don't
sell it, put it behind a paywall or charge for access. The license covers Fury++ itself,
not the avatars you build with it. See [LICENSE.md](LICENSE.md) for the exact terms.

Fury++ contains no VRCFury code and doesn't redistribute VRCFury, which is © Senky and
under [its own license](https://github.com/VRCFury/VRCFury/blob/main/LICENSE.md).

Since VRCFury 1.1351.0, VRCFury's commercial license forbids patching tools like this one.
See [NOTICE.md](NOTICE.md) before using Fury++ for commercial work.

Fury++ is not affiliated with VRCFury or VRChat.
