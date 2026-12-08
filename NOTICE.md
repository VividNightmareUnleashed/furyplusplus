# Notices

FuryPlusPlus is an independent project. It is not affiliated with, endorsed by or supported
by VRCFury or its authors.

FuryPlusPlus contains no VRCFury code and does not redistribute VRCFury. It patches the
VRCFury already installed in your project, in memory, while the Editor runs. Some of its
replacement code paths mirror the logic of the VRCFury internals they replace so that the
result stays identical.

## Commercial use of VRCFury

Since VRCFury 1.1351.0 (2026-07-07), VRCFury's commercial license prohibits modifying or
patching VRCFury "through any third party, tool, plugin, script, build step, or service",
and prohibits bundling, linking to or directing users to such tools. FuryPlusPlus is such a
tool.

If you use VRCFury 1.1351.0 or later under its commercial license, for example to build or
sell avatars commercially, using or recommending FuryPlusPlus would likely violate that
license, which ends automatically on any violation. VRCFury's personal license allows
modification, so personal, non-commercial use is unaffected. Check which version and license
apply to you. This notice is not legal advice.

VRCFury is (c) Senky (https://vrcfury.com) and is licensed under its own terms:
https://github.com/VRCFury/VRCFury/blob/main/LICENSE.md

## QuickFury

FuryPlusPlus succeeds QuickFury and includes its bake-speed patches. Both patch the same
VRCFury methods, so they must not run together: while QuickFury is installed, FuryPlusPlus
removes QuickFury's patches and asks you to uninstall it.
