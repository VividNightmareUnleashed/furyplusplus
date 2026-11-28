# Releasing and compatibility

## Before a release

1. Install the newest VRCFury in the test project and reload scripts. The Console should
   report every module installed (`Ready: N/N modules installed for VRCFury X`).
2. Run the EditMode tests (`FuryPlusPlus.Editor.Tests`).
3. Bake a large avatar three times, with every module off, with only the speed modules, and
   with the full configuration, and compare the built avatars (skin bone arrays, blendshapes,
   meshes, controllers and parameters): stock and speed must match, and the full bake may
   differ only by what the quality modules intend.
4. Set `Versions.TestedVrcfury` in `Editor/Core/Versions.cs` to the VRCFury version you
   tested. If the oldest supported VRCFury changes, update `Versions.MinimumVrcfury` and
   the `com.vrcfury.vrcfury` range in `package.json` together.
5. Bump `version` in `package.json`, add a CHANGELOG entry and run
   `build-unitypackage.ps1`. It regenerates the `.meta` files (commit them) and writes the
   package to `dist/`.

Publishing a GitHub release with `com.furyplusplus.addon-X.Y.Z.zip` attached (package.json
at the zip root) triggers the workflow that republishes the VPM listing.

## The blocklist

Each module checks the VRCFury members it patches when scripts load and turns itself off
if they are missing, so most VRCFury changes need nothing from you. When a VRCFury release
breaks Fury++ in a way those checks cannot see (same members, different behavior), add it
to `blocklist.json` on `master`:

```json
{
  "schemaVersion": 1,
  "blocked": [
    {
      "vrcfuryFrom": "1.1510.0",
      "vrcfuryBefore": "1.1512.0",
      "furyPlusPlusBefore": "1.4.1",
      "reason": "VRCFury 1.1510.0 changed how toggles are merged; update Fury++ to 1.4.1."
    }
  ]
}
```

A pair is blocked when `vrcfuryFrom <= VRCFury < vrcfuryBefore` and
`Fury++ < furyPlusPlusBefore`. Leave `vrcfuryBefore` out when every later VRCFury is
affected, and `furyPlusPlusBefore` out when no Fury++ release has a fix yet. Versions are
exact three-part releases. `reason` is shown to users, so say what breaks and what to do.

Clients read the file from GitHub at most once per Unity session, only with the user's
consent, and apply changes at the next script reload. A client that cannot download the
list keeps its last copy. An invalid file is ignored, so check the JSON before pushing.

`compatibility.json` is the approval list that Fury++ 1.3.6 and older still read. It is
frozen; newer releases ignore it.
