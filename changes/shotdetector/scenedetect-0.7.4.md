### New

- scenedetect 0.7.4 (issue #795), now the default compatibility mode (`PySceneDetectVersion.V0_7_4`, `--compat
  0.7.4`); 0.7.3 stays selectable (`V0_7_3`, `--compat 0.7.3`). Following a new scenedetect release changes default
  results, as README's "Versions" describes (CI checks both modes). Without a crop, detection is 0.7.3's:
  - With `Crop` (`--crop`), the automatic downscale factor comes from the crop's own size; earlier releases took a
    pixel more each way. The analysed size can change by a pixel, and scores and cuts with it.
  - save-images picks a shot's last image `FrameMargin` frames before its last frame, so with the default margin a
    frame earlier than before, and no image past the shot's last frame (`Export.SaveImages`, contact sheets and the
    HTML page's thumbnails).
  - `Weights` that are negative, not finite or all zero are refused (`ArgumentException`).
  - The config file's `[detect-threshold] fade-bias` is a percentage (-100 to 100), as scenedetect documents it; 0.7.3
    gave the detector the number undivided. `--fade-bias` and `DetectionOptions.FadeBias` stay -1 to 1.
- `PySceneDetectVersion.V0_7_2` and `V0_7_1` are `[Obsolete]`: they still work, but CI no longer checks them against
  those releases, and the next major version removes them (docs/decisions/2026-10-31-retiring-scenedetect-modes.md).

### Fixed

- `SplitOptions.Args` (`--split-args`): spaces at the ends or doubled no longer give ffmpeg an empty argument, which
  failed the split; blank means no encoding arguments, as in scenedetect 0.7.4.
- save-images' `$TIMECODE` in a file name template is the nearest frame's, as scenedetect's, in every compatibility
  mode; it was the picked time's own, up to half a frame off. The frames and the other variables were right.
- save-images through the ffmpeg executable could fail ("Invalid pts") on variable frame rate video when it picked
  neighbouring frames (a short `--image-interval`, or `--frame-margin 0`).
