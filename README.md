# FuryPlusPlus

FuryPlusPlus (Fury++) makes VRCFury bakes faster and their output leaner. It is an
Editor-only add-on for an existing VRCFury install: it patches VRCFury in memory, replacing
slow parts of the bake with indexed versions, and adds optional passes that remove animator
layers, duplicate clips and synced parameter bits. It never ships or edits VRCFury's files.

On a large test avatar with VRCFury 1.1504.0, preprocessing took 58.6 s with stock VRCFury
and 38.8 s with Fury++'s speed modules, with identical output. The quality passes cut the
same avatar from 1,176 to 956 animation clips and from 237 to 234 synced bits. Results
depend on the avatar.

## Requirements

- Unity 2022.3
- VRChat Avatars SDK 3.10.3 or newer
- VRCFury 1.1427.0 or newer (1.x), installed separately

## Install

Add the listing to the VRChat Creator Companion, either with **Add to VCC** on the
[listing page](https://vividnightmareunleashed.github.io/furyplusplus/) or under
**Settings > Packages > Add Repository**:

```text
https://vividnightmareunleashed.github.io/furyplusplus/index.json
```

Then add **FuryPlusPlus** to your project. The Creator Companion also handles updates.

Without the Creator Companion, use **Window > Package Manager > + > Add package from disk**
and pick `com.furyplusplus.addon/package.json` from a release zip or clone.

If QuickFury is installed, remove it. Fury++ replaces it and switches QuickFury's patches
off while both are present.

## Use

Open **Tools > FuryPlusPlus > Settings**. The defaults are the recommended setup. The window
shows the last bake time, a one-click **Benchmark** against stock VRCFury, and every module
grouped under **Advanced** with its own switch. **Disable all optimizations** turns every
module off for a stock comparison. Settings live in EditorPrefs, so they belong to your
Editor, not the avatar.

### What the modules do

**Build speed** (identical output)

- Indexes for Armature Link's constraint, PhysBone, skin and destroy lookups, which
  otherwise scan the whole avatar thousands of times.
- Skips Armature Link debug components in play-mode test builds.
- Caches which materials are DPS or TPS materials between bakes.
- Memoizes repeated parameter and menu queries in the parameter compressor.
- A one-pass Blendshape Optimizer bake. It also fixes VRCFury's frame selection for
  multi-frame blendshapes; the stock behavior is one checkbox away.
- Skips upload-only passes (mip streaming fix, menu icons, final validation) in play mode.

**Quality** (changes the output on purpose)

- Un-syncs synced parameters no controller reads (never deletes them), with a keep list.
- Turns synced Ints that only ever hold 0 or 1 into Bools.
- Parameter compressor improvements: bool lane packing, an exhaustive batch solver, extra
  eligible parameters, and optional 4-bit float pairs. Mobile builds are checked against
  the desktop upload so both stay in sync.
- Fewer FX layers and smaller controllers: full-scope DBT, no-op curve stripping, clip
  deduplication, off-side elimination and DBT layer consolidation.
- Optional toggle conversions (off by default): "Separate Local State" and crossfade
  toggles become blendtree branches. The module descriptions explain the feel differences.

**Play-mode iteration** (experimental, off by default)

- A bake cache that restores the avatar from a snapshot when nothing changed, skipping the
  whole NDMF and VRCFury chain. Uploads are never cached.
- Skips VRCFury's final save to disk in play-mode test builds.
- A dry-run mode that only logs what the cache would have done.

### Profiling

Fury++ times every bake and every VRCFury action. **Detailed profiling** (Extras tab) adds
method-level timings. **Tools > FuryPlusPlus > Log last profile report** prints the latest
report; scripts can read it from `FuryPlusPlus.FuryPlusPlusProfilerApi.LastReport`.

## Compatibility

Fury++ runs with any VRCFury 1.x release from 1.1427.0. Every time Unity loads scripts, each
module checks the VRCFury code it patches. If that code changed, the module turns itself off
and that part of the bake runs as stock VRCFury. Each Fury++ release is tested with the
newest VRCFury of its day; Settings tells you when your VRCFury is newer than that.

Some breakage can't be detected that way. Those VRCFury versions go on a
[blocklist](blocklist.json), and Fury++ turns its optimizations off for them. With online
checks allowed, Fury++ reads the list from GitHub once per Unity session; a change applies
at the next script reload. The same check tells you when a new Fury++ release is out.
Fury++ asks before the first check. GitHub sees an ordinary web request; no avatar data
or version information is sent.

## Problems and removal

Fury++ is unofficial and not supported by VRCFury. If a bake breaks, remove Fury++, let
Unity recompile, and try again with stock VRCFury before reporting anything to VRCFury.
Problems that only happen with Fury++ belong in this repository's issue tracker.

Removing the package removes every patch; Fury++ never changes VRCFury's files.

Since VRCFury 1.1351.0, VRCFury's commercial license forbids patching tools like this one.
See [NOTICE.md](NOTICE.md) before using Fury++ for commercial work.
