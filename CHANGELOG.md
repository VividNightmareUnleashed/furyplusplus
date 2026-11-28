# Changelog

## 1.4.0 (2026-11-28)

New VRCFury releases no longer need an approval before Fury++ optimizes with them, and the
code base is much smaller. Bake output is unchanged apart from the fixes listed below.

- **Compatibility:** Fury++ runs with VRCFury 1.x from 1.1427.0. Each module still checks
  the VRCFury code it patches and turns itself off if that code changed, so on older VRCFury
  releases some modules can be off; Settings says which. Settings notes when VRCFury is
  newer than the last tested release. The per-release approval list, its 30-day cache and
  its reload prompts are gone.
- **Blocklist:** VRCFury releases that break Fury++ without changing the patched code can
  be listed in `blocklist.json`. Fury++ turns its optimizations off for them after the next
  script reload. Editor visuals and profiling keep working.
- **Settings window:** rebuilt in UI Toolkit with a new look: VRCFury's slanted black tags and
  orange, Fury++ purple for measured results, and whole-row toggles with each module's
  description. Experimental modules carry a badge instead of a marker in their name.
- **Module names and text:** modules are named for what they do ("Merge blendtree layers",
  "Skip upload-only passes in play mode") and their descriptions are shorter, with the
  longer detail in the tooltip. Your settings carry over. The Passes tab is now Parameters,
  and "Log last profile report" is now "Print last bake report".
- **Progress window:** Fury++ now replaces the content of VRCFury's build progress window
  instead of restyling it: a progress bar, then the bake's phases (Prepare, Build, Optimize &
  fix, Menus, Save assets). The running phase expands into its steps, with a spinner and live
  time on the running step and a check and final time on finished ones. The "Show live phase
  timings" option is gone, since the window always shows them.
- **Status line:** VRCFury versions older than the tested release no longer claim to be the
  tested version. Modules turned off by a VRCFury change say so, and say what changed.
- **Online checks:** one consent now covers the blocklist and the update check, at most
  once per Unity session.
- **Updates:** the in-Editor installer is gone. Fury++ tells you when a new release is out
  and links its release notes; update through the Creator Companion.
- **Fixes:**
  - Batch skin rewrites: a failure while committing bone rewrites no longer breaks
    the build or leaves bones unrewritten. The remaining rewrites go back to VRCFury.
  - Speed up Blendshape Optimizer: a failure partway through can no longer leave a mesh half
    rewritten before VRCFury takes over.
  - Mobile builds now stop with an explanation when the desktop version was uploaded
    without Fury++ and this build would change the sync layout. Desktop uploads also record
    the compressor settings when the parameter passes are skipped.
  - Settings chips and the profiler report no longer show numbers from an earlier bake.
  - Choosing "Fail the Build" in the out-of-parameter-space dialog no longer asks a second
    time.
  - The toggle-conversion modules check the VRCFury members they use when they install,
    and 4-bit float pairs no longer require a VRCFury method it never calls.
  - The bake cache dry run no longer records telemetry when it failed to install.
  - Convert fade toggles to blendtrees: toggles with VRCFury's default "Transition Out is
    reverse of Transition In" now convert. Their empty out state plays in reverse, which
    the conversion rejected although it changes nothing.
  - Strip no-op animation curves: a layer the strip leaves with nothing to animate is now
    removed in play-mode and test builds too. VRCFury already removed it on upload, but kept
    it in test builds under a "(NO VALID ANIMATIONS)" warning.
  - Bake cache: the fingerprint taken at VRCFury's main build no longer changes on every
    bake. VRCFury's components on the build clone serialized with new internal reference
    ids each time, so that check could never match. Existing cache records miss once.
  - Benchmark: the parameter passes and compressor options after VRCFury's main build now
    stay off for the stock bake too. The recorded time was unaffected; the stock bake's
    parameters were not.
  - The bake report is logged once the whole preprocess chain has finished, so it includes
    the parameter passes and compressor, and it lists stats only for modules that ran in
    that bake. The progress bar, in-memory bake and dry run counts reset with every bake.
- **Retired modules:** the 16 speed modules that VRCFury made unnecessary no longer appear
  in Settings: ordered path rewrite, fast Armature Link moves, blendshape binding cache and
  layer-to-tree binding index (VRCFury 1.1372.0); controller layer-list cache and
  layer-to-tree layer index (1.1364.0); SaveAssets discovery, consolidated asset container,
  fast controller asset graph, controller parameter index, tracking behaviour index,
  behaviour container filter, Full Controller merge path cache and motion graph traversal
  cache (1.1382.0); SaveAssets batching (1.1394.0); covered SPS mesh probe skip (1.1443.0).

## 1.3.6 (2026-11-23)

Restores full optimization coverage on VRCFury 1.1504.0. VRCFury rewrote its parameter
compressor after 1.1470.0: it removed the legacy compression layer, sends each value
through a new encoding that keeps custom bit widths and signedness, and changed the
desktop sync file that mobile builds read. Validated with VRCFury 1.1504.0.

- **Compressor modules:** lane packing, the exhaustive solver, extra eligible parameters
  and 4-bit float pairs turned themselves off on VRCFury 1.1504.0, because a setting they
  read was removed with the legacy layer. They install again, and still read it on
  earlier releases.
- **4-bit float pairs:** VRCFury now writes one to three driver steps per compressed
  value, depending on its encoding. The module finds the steps it replaces by parameter
  name instead of by position. It pairs only floats with the standard 8-bit signed
  encoding; floats with a custom bit width or an unsigned range, which VRCFury now also
  compresses, keep VRCFury's own encoding.
- **Desktop and mobile check:** mobile builds compare FuryPlusPlus settings with the
  desktop upload. The check now reads VRCFury's new desktop sync file. The old reader
  rejected that file as invalid, which would have stopped mobile builds.
- **One-sided blendtree toggles:** the reported count includes only layers that VRCFury
  converts. VRCFury 1.1504.0 builds both sides of a layer before it checks the
  transitions, so layers it then skipped were counted too. Build output is unchanged.
- **Parameter names:** VRCFury 1.1504.0 names its generated parameters
  `VF_<hash>_<name>` instead of `VF<number>_<name>`. Wildcard patterns such as `VF*_Name`
  in the precision, eligibility and keep lists still match. Patterns that spell out an
  old number, such as `VF12_Name`, no longer do.

## 1.3.5 (2026-11-16)

Makes in-editor updates more reliable on Windows. Validated with VRCFury 1.1470.0.

- **Update installer:** antivirus scanners and search indexers briefly open newly written
  files, and Windows refuses to move a folder or replace a file while another program has
  one open. A scan at the wrong moment made an update fail with "access denied", and the
  same failure while undoing a failed update could leave the project without the package.
  The installer now retries these folder moves and the Creator Companion manifest update
  for up to about 1.6 seconds, and still stops at once on any other error.

## 1.3.4 (2026-11-14)

Restores full optimization coverage on VRCFury 1.1443.0 and later. VRCFury 1.1443.0
reworked SPS plug upgrading and rewrote how it converts two-state layers into blend trees,
and VRCFury 1.1459.0 changed how clip curves are read. Both changed or removed methods
that FuryPlusPlus modules depended on.

- **One-sided blendtree toggles:** VRCFury 1.1443.0 removed the conversion step this
  module hooked, so it no longer installed. It now drops a side where VRCFury reads each
  state's motion for the conversion, which works with both the old and the new
  conversion. Because the new conversion has no fixed on and off side, the module drops
  whichever side only writes resting values, at most one per layer. It also applies to
  the layers with combined conditions that VRCFury can now convert. A side is kept when
  another state in the layer has no motion, so the layer stays convertible.
- **Fade toggles and separate local toggles:** since VRCFury 1.1443.0 the clip list these
  modules read is inherited from a shared base class instead of declared on its own
  class, so both modules turned themselves off. They find it there now and install
  again.
- **Clip curve reading:** VRCFury 1.1459.0 gave its clip curve list an optional filter.
  One-sided toggles, clip deduplication, DBT consolidation and the no-op curve strip
  turned themselves off on that release. They now read every curve through the new
  form, and still use the old form on earlier releases.
- **SPS material probe cache:** VRCFury 1.1443.0 moved the DPS/TPS material probe from
  `TpsConfigurer` to `TpsUtils` with the same test. The cache now finds it there, and
  still finds it in `TpsConfigurer` on earlier releases.
- **Covered SPS mesh probe skip:** superseded. VRCFury 1.1443.0 now skips renderers that
  a plug already covers before it bakes their mesh to measure them, which is what this
  module did. The toggle stays in settings, struck through.
- **Profiler:** the detailed profile also times VRCFury's new SPS plug discovery and the
  moved material probe.
- **Dynamics parameters fix:** the synced-parameter passes now know every parameter that
  contact receivers and VRC Raycasts write. Before, they only knew a receiver's main
  parameter, so they missed the advanced contact parameters of VRChat SDK 3.10.6 (such as
  `_SenderType` and `_CollisionTag_<tag>`, which VRCFury now uses for SPS) and the
  raycast `_Hit`, `_Ratio` and `_Distance` outputs. Int narrowing could turn a synced
  `_SenderType` Int into a Bool when a menu also wrote 0 or 1 to it, and the "keep
  dynamics" option of the unused-parameter strip did not keep these outputs synced.
  This affected every earlier release on SDK 3.10.6.

## 1.3.3 (2026-11-09)

Restores full optimization coverage on VRCFury 1.1437.0 and later. VRCFury 1.1437.0 moved
animator and expression parameters into its own model, which removed several methods that
FuryPlusPlus modules depended on.

- **Toggle conversions:** separate local/remote toggles and fade toggles install again.
  They read parameter types and defaults through VRCFury's new parameter model, and the
  fade matcher recognizes VRCFury's new always-true condition (`One > 0`).
- **Compressor solver:** reads the expression parameters through VRCFury's new
  expression parameter service, with the same inputs as the stock solver.
- **Compressor eligibility:** works with the parameter list that the stock solver now
  passes. On VRCFury 1.1437.0 it fell back to stock VRCFury on every bake.
- **Compressor 4-bit float pairs:** creates its parameters through VRCFury's new
  controller API and uses `One > 0` for its decode transition, because VRCFury no longer
  creates the always-true bool parameter.
- **Compressor 4-bit float pairs fix:** the encode and decode blend trees read the packed
  float parameters and the sync slot, but these were not declared in the controller that
  holds the trees, so Unity reported them as missing and the packed pair carried no
  values. They are now declared there as float parameters. This affected every earlier
  release that had the module, for avatars that listed parameters for it.
- **Compressor memoization:** keeps the menu walk cache. The parameter name cache is
  removed, because VRCFury no longer has the lookup it sped up.

## 1.3.2 (2026-10-31)

Restores full optimization coverage on VRCFury 1.1435.0 and later, and handles the face
tracking and parameter encoding features of VRChat SDK 3.10.6.

- **VRCFury 1.1435.0 compatibility:** VRCFury added an optional parameter to its mesh and
  asset clone helpers. Armature skin indexing, the blendshape optimizer rewrite and the
  compressor solver now accept both forms and pass VRCFury's default, so they install
  again instead of falling back to stock VRCFury.
- **Face tracking blendshapes:** with SDK 3.10.6 face tracking, the blendshape optimizer
  rewrite keeps the blendshapes that the avatar descriptor's face tracking drives on its
  face tracking meshes, matching VRCFury 1.1435.0. On earlier VRCFury releases it keeps
  stock behavior, so the speed module stays output-identical.
- **Compressor eligibility:** parameters added by eligibility globs must have a network
  encoding the compressor can keep. VRCFury 1.1435.0 fails the build when asked to
  compress a parameter with a custom bit width or signedness.
- **Unused parameter stripping:** a face tracking blend set driven by a parameter now
  counts as a read of that parameter, so the parameter stays synced.
- **Custom parameter encodings:** with SDK 3.10.6, sync bit counts use each parameter's
  own bit width, and Int narrowing leaves parameters with a custom bit width or
  signedness unchanged. FuryPlusPlus no longer calls the SDK method that 3.10.6 marks
  obsolete.
## 1.3.1 (2026-10-16)

Fixes misleading compatibility and play-mode warnings. Bake output is unchanged.

- **Approval warning timing:** a project without cached approvals no longer reports
  "optimizations disabled" while the automatic check is still downloading an approval.
  The warning waits for the check. When the downloaded list approves the installed pair,
  FuryPlusPlus offers to reload scripts, and settings show the pending approval with a
  reload button. Approvals still apply only after a script reload.
- **Avatars without VRCFury components:** end-of-build passes no longer run when VRCFury
  skips an avatar. In play mode, such avatars previously logged a warning for each
  toggle conversion and blendtree consolidation pass.

## 1.3.0 — 2026-09-05

Adds compatibility approvals for exact FuryPlusPlus/VRCFury release pairs. New VRCFury
releases can be approved after testing without rebuilding FuryPlusPlus solely to change a pin.

- **GitHub approval list:** unknown combinations keep optimizations disabled. Each approved
  module still checks its required methods and fields when it installs.
- **Optional automatic checks:** a one-time prompt asks permission and explains what is
  sent to GitHub. Settings remember the choice and offer a separate one-time check.
- **Fury++ updater:** separate consent enables release checks at Editor startup and daily.
  Each installation asks for confirmation, verifies the release checksum and VRCFury
  approval, and keeps a backup. Updates with changed requirements use Creator Companion.
- **Armature pruning:** commits batched skin updates before VRCFury scans bone usage,
  so obsolete outfit bones are removed as they are in stock VRCFury.
- **Optimization guards:** build-phase callbacks honor both switches. Blendtree merging
  preserves intervening layer priority; toggle conversions retain masks and altered
  playback by leaving those layers alone. No-op stripping preserves additive writers.
- **Older edge cases:** dynamics outputs cannot be narrowed to booleans. Clip keys
  distinguish escaped strings and additive poses; SPS caches include the VRCFury
  implementation. The blendshape fix corrects below-first-frame scaling as well.
- **Saved compression data:** rejects missing parameter lists, non-boolean compression
  flags and duplicate fields instead of accepting uncertain desktop/mobile layouts.
- **Cached decisions:** background checks update a project-local cache, valid for 30 days.
  Downloaded changes apply after a script reload, never during a bake. Settings show the
  current decision and offer a manual approval check.
- **VRCFury dependency range:** permits 1.1427.0 through later 1.x releases to be installed;
  installation alone does not approve a combination. Each new FuryPlusPlus release
  needs approval for the exact installed VRCFury version.
- **Current feature documentation:** both READMEs now distinguish active optimizations from
  retired modules and label older performance measurements with their tested version.

## 1.2.4 — 2026-08-24

Tracks VRCFury 1.1426 and tightens FuryPlusPlus's compatibility boundaries. VRCFury 1.1417-1.1426
reworked its SPS shader patcher, moved the write-defaults decision into its own build phase, and
switched many error messages to `GetDebugPath`; the pinned members FuryPlusPlus consumes remain
compatible. Bake output is unchanged.

- **VRCFury pin → 1.1426.0:** the exact package and runtime compatibility pins move from
  1.1416.0 to 1.1426.0.
- **Centralized compatibility surface:** reflection and dynamic construction now live behind
  subsystem-specific accessors in `Editor/Compat/`, with missing members failing closed.
- **Safer cross-platform verification:** sidecars use structured JSON, reject invalid blueprint
  IDs, and hard-fail unreadable or uncertain desktop/mobile layout data.
- **Lower hot-path overhead:** clip deduplication and SPS probing latch settings at phase
  boundaries; package identity and large bake orchestration flows have single owners.

## 1.2.3 — 2026-08-10

Tracks VRCFury 1.1416. VRCFury added an optional debug-path flag to
`VFGameObject.GetPath`.

- **VRCFury pin → 1.1416.0:** the exact package and runtime compatibility pins move from
  1.1408.0 to 1.1416.0.
- **Kept the fast blendshape optimizer active:** its reflected path lookup now binds the
  three-argument `GetPath(root, prettyRoot, removeCloneFromRoot)` signature and passes
  `false` for the new flag, preserving the previous bake-log path behavior.

## 1.2.2 — 2026-08-03

Tracks VRCFury 1.1408. VRCFury now builds the parameter compressor in the Action controller
and passes that controller directly to `ParameterCompressorLayerService.BuildLayer`.

- **VRCFury pin → 1.1408.0:** the exact package and runtime compatibility pins move from
  1.1394.0 to 1.1408.0.
- **Ported opt-in 4-bit float pairs to the Action compressor:** sub-8 layer surgery now uses
  the controller passed to `BuildLayer(decision, controller)`, keeping its encode, decode and
  compressor layers together without depending on the removed controller-service field or an
  FX lookup.

## 1.2.1 — 2026-07-27

Tracks VRCFury 1.1394. VRCFury now keeps SaveAssets inside its build-wide asset-editing
scope, requires an explicit avatar root when validating animation bindings, and commits a
save session through `SaveAssetsSession.Finish()`.

- **VRCFury pin → 1.1394.0:** the exact package and runtime compatibility pins move from
  1.1382.0 to 1.1394.0.
- **SaveAssets batching retired as native:** VRCFury's save rewrite no longer exits and
  re-enters asset editing during SaveAssets. The old Unity 2022 patch has been removed and
  its toggle remains struck through with the upstream replacement linked.
- **Fixed the separate-local and fade toggle converters on 1.1394:** both validators now
  pass the same avatar binding root as VRCFury's own layer-to-tree optimizer.
- **Updated experimental play-mode no-disk saving:** the patch now suppresses the
  `SaveAssetsSession.Finish()` commit and scopes the controller-list save overload, covering
  both the main save and the parameter compressor's late FX-only re-save.

## 1.2.0 — 2026-07-24

Tracks VRCFury 1.1382. VRCFury 1.1370–1.1382 replaced its animation model wholesale: clips,
bindings, motions, layers and state machines are now detached in-memory objects, loaded once,
edited, and written back at the end, and several of the extension classes FuryPlusPlus patched
were deleted along the way. Every module was revalidated against the new model — most were
rewritten onto it, and twelve are retired because VRCFury now does the same work natively.
Nothing is left disabled. Where a module claims output-identical behavior, that still holds:
skin bone arrays and full blendshape and mesh state hash identically with the speed modules on
and off.

Worth setting expectations: VRCFury's own rewrite made stock bakes roughly 2.4× faster on the
test avatar. FuryPlusPlus still takes a ~33s bake down to ~3.7s there, but the gap is narrower
than it was, and most of what remains comes from Armature Link — avatars that don't lean on it
will see less.

- **VRCFury pin → 1.1382.0:** the exact `com.vrcfury.vrcfury` pin moves from 1.1367.0 to
  1.1382.0, so the Creator Companion installs and keeps this version. From-disk installs still
  load any version and fail closed as before.
- **Twelve more modules retired as native:** "Ordered path rewrite", "Fast Armature Link
  moves", "Blendshape binding cache", "Layer-to-tree binding index", "Controller parameter
  index", "Behaviour container filter", "Tracking behaviour index", "Full Controller merge path
  cache", "Motion graph traversal cache", "Fast SaveAssets discovery", "Consolidated asset
  container" and "Fast controller asset graph". VRCFury now caches or restructures the same
  work itself, so keeping ours would only stack a second mechanism with a different
  invalidation point. Their toggles stay in the settings window, struck through and linking the
  VRCFury commit that absorbed them.
- **The whole asset-saving group is now native.** VRCFury narrowed its end-of-build asset scan
  from every component on the avatar down to the avatar, Renderers, MeshFilters and
  AudioSources, stopped scanning the same component twice, added a single shared "VRCFury
  Other" container for generated assets instead of a file each, and stopped re-walking
  controllers to rediscover assets it had already collected. That is the entire premise of
  those three modules. "Fast SaveAssets discovery" also loses its "overrides VRCFury" note —
  the pass it used to override has itself been replaced.
- **Two retirements were decided by measurement, not by a changed signature:** the motion-graph
  walks "Motion graph traversal cache" existed to cache now measure 79ms of a 3.7s bake, and
  binding validation no longer searches the hierarchy at all, so "Full Controller merge path
  cache" has nothing left to cache.
- **Fixed: SPS material probe cache cost ~3s on an unrelated phase.** VRCFury now holds one
  asset-editing batch open for the whole build, and hashing asset dependencies inside it
  deferred import work onto the next material write. The cache now prefills from the avatar
  before the batch opens and treats a miss as "don't cache".
- **Fixed: one-sided blendtree conversion could empty the wrong side.** The conversion assumed
  the off side is always the second motion, but VRCFury swaps the two for `IfNot`, `Less` and
  `NotEqual` conditions — on those, the toggle's content could have been emptied instead of its
  off state. It now picks the side that survives that normalization.
- **Faster Blendshape Optimizer bake:** the rewritten bake avoids re-reading and rewriting whole
  mesh vertex arrays per shape, taking that phase from ~463ms to ~70ms on the test avatar with
  bit-identical output.
- **Clip deduplication moved to save time:** identical generated clips now hand back the first
  one's asset as it is written, instead of being created and then repointed. This also absorbs
  the deduplication half of the retired "Fast controller asset graph". 325 duplicates collapsed
  on the test avatar.

## 1.1.2 — 2026-07-15

Tracks VRCFury 1.1367. VRCFury 1.1366 and 1.1367 were haptics and in-editor rendering fixes — an
OGB fix for avatars with unusual root scales, and a reworked scene-view SPS greenscreen fix — none
of which touch the build-speed or bake-output paths FuryPlusPlus optimizes. This is a pin bump
only: no module changes, and baked output is unchanged.

- **VRCFury pin → 1.1367.0:** the exact `com.vrcfury.vrcfury` pin moves from 1.1365.0 to 1.1367.0,
  so the Creator Companion installs and keeps this version. From-disk installs still load any
  version and fail closed as before.

## 1.1.1 — 2026-07-15

Log-cosmetic fix, no behavior or bake-output change from 1.1.0. The bootstrap console line
counted the two modules superseded by VRCFury 1.1365 in its "modules installed" total, so a
clean install read `Ready: 42/44` — as if two modules had failed. Superseded modules now leave
that ratio (it reads `42/42`) and are noted separately.

## 1.1.0 — 2026-07-15

Tracks VRCFury 1.1365. VRCFury 1.1364 added its own build-speed caching that overlaps a
couple of FuryPlusPlus modules, so this release re-pins to the new validated version and
reconciles the overlap: where VRCFury now matches us we step aside, and where we still win we
stay and say so. Baked output is unchanged — byte-identical to stock VRCFury — and the ~7–10×
speedup on a heavy avatar holds.

- **VRCFury pin → 1.1365.0:** the exact `com.vrcfury.vrcfury` pin moves from 1.1363.0 to
  1.1365.0, so the Creator Companion installs and keeps this version. From-disk installs still
  load any version and fail closed as before.
- **Dropped two now-native modules:** VRCFury 1.1364 gave VFController a native cache — the
  layer list plus a state-machine-to-layer-id lookup — that does the same work as the
  "Controller layer-list cache" and "Layer-to-tree layer index" modules. Benchmarked, VRCFury's
  version keeps pace, so keeping ours would only stack a second cache with a different
  invalidation point. Both are removed; their toggles stay in the settings window, struck
  through and linking the VRCFury commit that absorbed them.
- **"Fast SaveAssets discovery" now marked as overriding VRCFury:** VRCFury 1.1364 also added
  its own SaveAssets de-duplication, but the discovery pass here still benchmarks faster and
  bypasses it, so the module stays on and its row shows an "overrides VRCFury" note linking the
  upstream commit.

## 1.0.1 — 2026-07-14

Distribution and metadata release; bake behavior is unchanged from 1.0.0. FuryPlusPlus is now
installable through the VRChat Creator Companion, and the manifest pins VRCFury to the exact
validated version so the Companion only installs and keeps combinations that actually work.

- **Creator Companion support:** a hosted VPM listing at
  https://vividnightmareunleashed.github.io/furyplusplus/ with an Add to VCC button; releases
  now ship a VPM zip alongside the unitypackage, and the listing rebuilds automatically on every
  release.
- **Exact VRCFury pin:** the VPM dependency on `com.vrcfury.vrcfury` is now exactly `1.1363.0`
  (was `>=`), so the Companion refuses to update VRCFury past the validated version while
  FuryPlusPlus is installed. From-disk installs still load any version and fail closed as
  before.
- **Settings-window footer:** the window now shows the addon version and author credit, linking
  to the GitHub page.
- **License metadata:** the license is declared in the package manifest, and LICENSE.md,
  NOTICE.md, and the README are mirrored at the repository root.

## 1.0.0 — 2026-07-14

First full release: the output-quality passes join the ported speed patches, so FuryPlusPlus now
covers both halves of its charter — faster bakes and leaner bake output. On the reference avatar
the quality passes cut synced parameter data from 444 to 177 bits, and the new speed modules bring
the warm bake from 12.6 s at 0.1.0 down to roughly 11–12 s (93.8 s stock). 44 modules total.

### Output quality (change bake output)

- **Unused synced-parameter stripper:** post-build pass that un-syncs (never deletes) synced
  expression parameters no controller reads. Keep-list globs and a keep-dynamics option; refuses
  to touch parameter assets VRCFury did not generate.
- **Int-to-Bool narrowing:** synced Ints whose entire observable usage is 0/1 become Bools
  (7 bits each). Closed-world eligibility; OSC-suspect parameters are skipped and reported.
- **Parameter compressor family:** trailing-bool lane packing, an exhaustive batch solver that
  replaces the greedy one (444 → 177 bits at 3 batches per sync on the reference avatar),
  user-listed eligibility additions, and optional sub-8-bit packing of paired floats. Desktop
  decisions replay onto mobile through VRCFury's own alignment file, and a build sidecar
  hard-fails mobile builds whose inputs diverge from the desktop upload.
- **Full-scope DBT:** injects DirectTreeOptimizer on the build clone so hand-authored FX layers
  are eligible for VRCFury's own layer-to-tree conversion, with its per-layer guards intact.
- **No-op curve stripping, controller-wide clip dedup, off-side elimination, DBT layer
  consolidation:** fewer FX layers and smaller controllers via conservative passes that only act
  when every writer/binding check proves the change unobservable.
- **Toggle conversions (default off):** "Separate Local State" 3-state toggle layers become an
  IsLocal-selected blendtree branch, and pure-crossfade toggles become a smoothed-parameter fade
  tree (documented feel deltas; off until judged in-game).

### Build speed

- New memo/index modules beyond the QuickFury ports: layer-to-tree binding index, compressor
  menu-walk memoization, `VFController.GetLayers` cache, Full Controller merge path-validation
  memo, and a motion-graph traversal cache with shadow validation.
- **Fast blendshape optimizer bake:** one-pass rewrite of the Blendshape Optimizer bake (4.3×
  on that phase) with a default-on fix for VRCFury's multi-frame interpolation frame selection
  (stock-identical behavior selectable per sub-toggle).
- **Play-mode pass skipping:** upload-only passes (mipmap streaming fix, menu icon textures,
  final validation) are skipped during play-mode test builds only.

### Play-mode iteration (experimental, default off)

- **Bake cache replay:** on a whole-chain fingerprint HIT the entire NDMF+VRCFury preprocessor
  chain is skipped and the avatar is restored in place from a cached snapshot of the previous
  processed result. The restore takes well under a second; total play entry is meaningfully
  faster but still dominated by Unity's normal scene/avatar startup. The bigger win is resource
  load: the CPU-heavy bake never runs, so entering play mode is far lighter on CPU/memory/disk —
  most noticeable on weaker PCs or while working in VR. Snapshots live in
  `Packages/com.furyplusplus.bakecache`, are replaced atomically after each successful bake, and
  are validated against the sidecar's fingerprint hashes before every replay. Play-mode only;
  uploads are never cached. Ships with a "capture snapshots but never replay" validation option
  and a Clear-bake-cache button. Known limits: avatars referencing scene objects outside their
  own hierarchy are not cached; AudioLink's play-mode refresh is skipped on replayed bakes. The
  cache key covers output-relevant modules and options only, so cosmetic or pure-speed toggles
  do not invalidate snapshots.
- **No-disk-save:** skips VRCFury's end-of-bake disk serialization during play-mode test builds
  (~3,300 disk writes and 1.5–3 s per play entry on the reference avatar). Never active for
  uploads; a domain reload while playing loses the in-memory bake.
- **Bake-cache dry-run telemetry:** fingerprints each play-mode bake and logs whether a cache
  would have hit — and how much time it would have saved — without replaying anything.

### UI and core

- Settings window redesign: stat-card header (sync-bit gauge, FX layer count, last bake time),
  category tabs, per-module chips that only ever show measured or projected numbers, and a
  one-shot Benchmark that records a stock-VRCFury baseline and overlays a per-phase comparison
  breakdown. Baseline persists per project in `UserSettings/`.
- Liquid progress bar with a repaint pump so long phases keep animating; accent theme, status
  badge, and degraded-mode warning banner on VRCFury's progress window; native progress bars
  during bake-cache capture and replay.
- Welcome window with read-only per-avatar projections (synced bits vs cap, strippable
  parameters, narrowable Ints, FX layer count, non-animated blendshapes); opens once per project
  and shares the estimators' logic with the real passes so numbers cannot drift.
- QuickFury coexistence: instead of refusing to initialize, FuryPlusPlus now suppresses
  QuickFury's patches (console warning each reload, dialog once per session) and runs normally.
- An untested VRCFury version now raises a modal warning once per session instead of a passive
  console line; experimental modules are labeled ⚗️EXPERIMENTAL in the window.
- Internal consolidation: shared compat holders resolve each reflected member once, typed stats
  replace string parsing in the window, and estimator projections call the passes' own
  classification predicates.

## 0.1.0 — 2026-07-13

Initial release: full speed parity. FuryPlusPlus supersedes QuickFury with a fresh module
framework sized for the upcoming output-quality modules, and ships ports of all 21 QuickFury speed
patches (byte-for-byte patch bodies, scripted-diff verified against QuickFury 1.2.4).

- Module framework: explicit ordered registry, per-module kill switches (EditorPrefs), fail-closed
  installs, three compat tiers (Profiling on any VRCFury / PublicSdk / ExactVersion pinned to
  VRCFury 1.1363.0).
- Dedicated FuryPlusPlus window (Tools > FuryPlusPlus > Settings…) with per-category module groups,
  master switch, restore/panic buttons, and profiling controls.
- Always-on bake profiler with opt-in detailed tier and per-module stats footer; public
  `FuryPlusPlusProfilerApi.LastReport`.
- BuildPhaseHooks: register callbacks before/after any named VRCFury FeatureOrder phase
  (foundation for the quality modules).
- QuickFury coexistence refusal: FuryPlusPlus disables itself entirely while `com.quickfury.addon`
  is present.
- Verification on the reference avatar: warm bake 93.8 s stock → 12.6 s (86.5% faster);
  timing-equivalent to QuickFury 1.2.4 (12.0 s) with zero patch fallbacks; 25/25 EditMode tests.
