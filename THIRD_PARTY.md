# Third-party software

The Unlicense applies to original Y2Kable material the author can dedicate. Files with their own notices retain those terms. A software license does not grant rights to third-party programs, catalog artwork, broadcasts, media, marks or online services.

## Included source and notices

| Component | Terms and origin |
| --- | --- |
| Y2Kable native VLC filters | LGPL-2.1-or-later. Each role's NativePlugins folder contains the C sources and build instructions. See [LGPL 2.1](docs/licenses/LGPL-2.1.txt). |
| hls.js 1.7.2 | [Upstream](https://github.com/video-dev/hls.js/tree/v1.7.2). The Portal includes the browser build, [license](Development/Y2Kable.Portal/wwwroot/vendor/hls.LICENSE) and [checksums](Development/Y2Kable.Portal/wwwroot/vendor/provenance.json). |
| NVIDIA NVAPI declarations | [NVIDIA notice](docs/licenses/NVIDIA-NVAPI-LICENSE.txt). Settings loads the driver provided by the system. |
| NAudio | [License](StreamingDependencies/NAudio-LICENSE.txt). Package versions are pinned in the project files. |
| FFmpeg for AUX 3 | [Build manifest](StreamingDependencies/dependency.json), [notice](StreamingDependencies/NOTICE.txt) and [license](StreamingDependencies/LICENSE.txt). The executable is obtained separately. |

## Other dependencies

| Component | Versions and notices |
| --- | --- |
| .NET and Windows Desktop | [Runtime](https://github.com/dotnet/runtime) and [WPF](https://github.com/dotnet/wpf). Retain Microsoft and third-party notices in self-contained builds. Check [WebView2 runtime redistribution](https://learn.microsoft.com/microsoft-edge/webview2/concepts/distribution) separately. |
| VideoLAN | [LibVLCSharp 3.10.1](https://github.com/videolan/libvlcsharp/tree/3.10.1) uses LGPL terms. The [Windows GPL package 3.0.23.1](https://www.nuget.org/packages/VideoLAN.LibVLC.Windows.GPL/3.0.23.1) includes GPL plugins. Preserve notices, separate libraries and matching source, including build inputs required by the applicable licenses. |
| FFmpeg and ffprobe | The TV tools use revision c2184b65d2. AUX 3 uses ae9f4540cb. Both builds include GPL components. Record configuration and provide the corresponding sources for each distributed build. See [FFmpeg licensing](https://ffmpeg.org/legal.html). |
| Tunarr 1.3.13 | [Upstream](https://github.com/chrisbenincasa/tunarr) under zlib terms. The Y2Kable build is altered for library scanning and stream lifecycle management. Preserve the license, mark changes and identify the matching patched source. |
| Meilisearch 1.30.0 | [Upstream](https://github.com/meilisearch/meilisearch/tree/v1.30.0) includes MIT and Business Source License components. The bundled 1.30.0 Windows x64 executable matches the Community release. Preserve all three accompanying notices. |
| Station and hardware helpers | Retain [SDL](https://github.com/libsdl-org/SDL) and [controller database](https://github.com/mdqinc/SDL_GameControllerDB) notices. Keep the USB clock helper notices with the helper. The installer includes the FLIRC SDK terms in `Docs/Licenses/FLIRC-SDK-LICENSE.txt`. Verify permission for each hardware library before redistribution. |
| Weather | [WeatherStar 4000+](https://github.com/netbymatt/ws4kp) version 8.2.2 includes MIT-licensed software. Check each font, sound, track and other resource separately. |

Before sharing an installer, check that the licenses, notices and source files match the versions you included.

## Matching source download

Extract Y2Kable Dependency Sources.zip and open the README. It covers the changes to Tunarr, both FFmpeg builds, VideoLAN and the native VLC filters. You may need to download some tools and libraries separately. See [the installer notice](<Documentation/THIRD PARTY SOFTWARE.txt>) for versions and license locations.
