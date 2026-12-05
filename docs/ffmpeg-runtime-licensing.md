# FFmpeg runtime licensing (12.2.6)

Card Print source remains MIT. The optional runtime is the unmodified GPL Shared Windows x64 distribution of FFmpeg (commit `836df4e858`, release tag `autobuild-2026-11-26-12-56`). The user obtains it directly from the upstream build provider through the component installer. The installer verifies the published SHA-256 and preserves the provider's licensing notices plus `SOURCE.txt`. The existing LGPL component is replaced atomically, not installed alongside it.

- [Pinned upstream release](https://github.com/FFmpeg-Builds/FFmpeg-Builds/releases/tag/autobuild-2026-11-26-12-56)
- [FFmpeg source](https://github.com/FFmpeg/FFmpeg/tree/836df4e858)
- [FFmpeg legal information](https://ffmpeg.org/legal.html)
- [x264 source](https://code.videolan.org/videolan/x264)
- [x265 source](https://bitbucket.org/multicoreware/x265_git)

The MIT notice on Card Print's own code does not override GPL terms for a combined distribution. Anyone redistributing Card Print together with the GPL runtime must satisfy the applicable GPL requirements for that combined distribution, including the exact corresponding source (including enabled third-party libraries, modifications and build scripts), applicable license notices, and any required installation information. A link to a project homepage alone is not an exact corresponding-source bundle. Verify the provider's source availability and license terms before redistributing the binaries; do not describe the combined distribution as MIT-only. This patch does not add FFmpeg binaries to Card Print's release archive or change the original MIT copyright notice.

The legacy RTSP/SRT executable engine remains available and uses the executable from the same pinned component. The benchmark generator uses only native DLL calls; it never starts that executable or an external one.
