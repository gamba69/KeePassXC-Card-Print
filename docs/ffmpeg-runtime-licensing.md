# FFmpeg runtime licensing (12.2.37)

Card Print source remains MIT. The independently managed Windows x64 FFmpeg component is downloaded directly from FFmpeg-Builds. The recommended upstream distribution is LGPL Shared `n9.1-7-gb19b76de55` from the monthly release `autobuild-2026-11-30-12-45`; its exact archive digest is recorded in `FfmpegBuild.Recommended`. The user may explicitly select another compatible dated LGPL Shared stable-branch asset. There is no self-built FFmpeg, component mirror, or bundled FFmpeg in the application ZIP.

- [Recommended upstream release](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2026-11-30-12-45)
- [FFmpeg source](https://github.com/FFmpeg/FFmpeg/tree/b19b76de55)
- [FFmpeg legal information](https://ffmpeg.org/legal.html)
- [Provider source and build recipes](https://github.com/FFmpeg-Builds/FFmpeg-Builds)

The installer preserves provider license notices and records the exact archive URL, SHA-256 and build recipe location. Installed binary hashes are checked on startup. The installer validates the candidate in isolated processes before activation, and keeps the previous working version for rollback. Existing GPL Shared installations are not silently replaced; they remain subject to their GPL terms and can be explicitly migrated to LGPL Shared. No binaries are redistributed by this patch.

MIT applies to Card Print's own code, not to FFmpeg or other dependencies. Anyone redistributing the component must comply with its applicable LGPL/GPL and third-party notices, corresponding source obligations, and library replacement/relinking requirements. A source homepage alone is not a corresponding-source bundle. The component is dynamically loaded from a separate directory, and can be removed or replaced with a compatible verified build. Upstream retention is finite: the latest monthly archives are long-lived, not guaranteed permanent. Daily assets may disappear sooner.
