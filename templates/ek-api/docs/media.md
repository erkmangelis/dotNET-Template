# Media

Uploaded video and audio, converted with [FFmpeg](https://ffmpeg.org) into files every browser and
phone can play. A client uploads the file as usual (see `docs/files.md`), asks for a conversion,
and polls or listens until it is ready:

```http
POST /v1/media            { "fileId": "<id of an uploaded file>" }   -> 202 Accepted
GET  /v1/media/{id}       -> status, progress, metadata, and playback links once ready
DELETE /v1/media/{id}     -> removes the conversion and its outputs; the uploaded file stays
```

Asking twice for the same file returns the conversion that already exists (200), unless that one
failed. A file whose detected type is not video or audio gets 422.

## What comes out

| Input | Outputs | Stored under |
| --- | --- | --- |
| Video | HLS at 360p, 720p and 1080p (no size above the source) with a master playlist; an MP4 (H.264 and AAC, `faststart`); a JPEG poster | `media/{id}/hls/`, `video.mp4`, `poster.jpg` |
| Audio | AAC in an `.m4a`, loudness normalised to EBU R128 (`Media:LoudnessTarget`, -16 LUFS by default) | `media/{id}/audio.m4a` |

All sizes come from one FFmpeg run, so the source is decoded once. Segments are 6 seconds with a key
frame every 2 seconds, so players can switch sizes cleanly. The row in `MediaAssets` keeps the kind,
duration, width, height, the sizes made, status, progress and the reason for a failure.

## Playback

`GET /v1/media/{id}` returns `links` when the status is `ready`:

- `hls`: `/media-playlists/{id}/master.m3u8?token=...` on the API. The token is signed with Data
  Protection, names this media only and expires after `Media:LinkMinutes`. The API rewrites each
  playlist on the way out: size playlists carry the token, and segment lines become signed storage
  links. Players fetch segments straight from storage, so the API only serves a few kilobytes of
  text per viewer. Any other path under `/media-playlists` is 404.
- `mp4`, `poster`, `audio`: signed storage links that play inline.

Hand the `hls` link to [hls.js](https://github.com/video-dev/hls.js) in browsers (Safari and phones
play it natively) or to the platform player in apps. The bucket stays private throughout.

## Progress and events

FFmpeg reports progress with `-progress pipe:1`; the job saves it every 2 seconds.

- Always: `progress` on `GET /v1/media/{id}` (0 to 100).
- With `--realtime`: `media.progress` events to the owner while it runs.
- With `--realtime` or `--webhooks`: `media.ready` and `media.failed` when it ends. Subscribe to
  them like any other webhook event.

## Hostile files

An upload is untrusted input to a large C codebase, so the job treats FFmpeg as something to fence in:

- **Probe first.** `ffprobe` reads the file before any conversion. Files longer than
  `Media:MaxDurationSeconds`, larger than `Media:MaxWidth` x `Media:MaxHeight`, with more than
  `Media:MaxStreams` streams, or in a container outside `Media:AllowedFormats` are refused with a
  reason and never converted. Files ffprobe cannot read fail the same way.
- **No network, no surprises.** Every input is opened with `-protocol_whitelist file` and the
  container allowlist, so a crafted playlist cannot make FFmpeg fetch URLs or read other local files.
- **No shell.** Arguments go to the process as a list; nothing a client sends is ever part of a
  command line. The file is copied to a temporary folder per job (`media-{id}`) under a fixed name.
- **Time limit.** After `Media:TimeoutSeconds` the whole process tree is killed and the conversion
  fails as "took longer than allowed".
- **Limits.** `Media:MaxConcurrent` conversions run at once in each process; compose caps the
  container at `MEDIA_CPUS` and `MEDIA_MEMORY`. The container runs as a non-root user.
- **Retries.** A refused or timed-out file is marked failed and not retried. Any other error (storage
  down, a restart) puts it back in the queue for Hangfire to retry.

## Where it runs

Conversions are Hangfire jobs, so they survive restarts. Without `--worker` they run in the API
container; with `--worker` they run only in the worker, and the API never starts FFmpeg. FFmpeg comes
from the Ubuntu package in the Dockerfile. That build is GPL (it includes x264), which is fine for a
service you run yourself; if you ship FFmpeg to others inside a product, check its licence terms.

For development, install FFmpeg (`apt install ffmpeg`, `brew install ffmpeg` or
`winget install ffmpeg`) or set `Media:FfmpegPath` and `Media:FfprobePath`.

## Settings

| Setting | Default | Meaning |
| --- | --- | --- |
| `Media:MaxDurationSeconds` | 7200 | Longest file accepted |
| `Media:MaxWidth`, `Media:MaxHeight` | 3840, 2160 | Largest picture accepted |
| `Media:MaxStreams` | 8 | Most streams (video, audio, subtitles) accepted |
| `Media:TimeoutSeconds` | 3600 | Time limit for one conversion |
| `Media:MaxConcurrent` | 1 | Conversions at once per process |
| `Media:Threads` | 0 | FFmpeg threads (0 = FFmpeg decides) |
| `Media:Renditions` | 360, 720, 1080 | HLS heights |
| `Media:Preset` | veryfast | x264 preset: slower is smaller and takes longer |
| `Media:LoudnessTarget` | -16 | Audio loudness in LUFS |
| `Media:LinkMinutes` | 60 | How long playback links work |

`Files:MaxSizeBytes` is 1 GB with media on; uploads above a few megabytes should use the signed
upload link or tus (see `docs/files.md`).

## Cleanup and data requests

A recurring job (`media-cleanup`, every hour) removes conversions whose uploaded file is gone, with
their outputs. Deleting a conversion keeps the uploaded file.

## Tests

The tests make their clips with FFmpeg's built-in test sources at run time, so FFmpeg must be on the
PATH (CI installs it). They cover a real video and audio conversion played back from storage, a
corrupt file, a file over the limits, a time-out, playlist tokens and another user's media.
