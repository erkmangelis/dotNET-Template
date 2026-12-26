# R14c (1.4.0), media: converting uploaded video and audio with FFmpeg

With `--storage s3`, an `ek-api` project can take uploads of any size and keep them private. That
is enough for documents and photos. Video and audio are different: a phone records a 200 MB
QuickTime file in HEVC that half the browsers cannot play, a laptop on hotel Wi-Fi cannot stream a
20 Mbit/s file, and two podcasts recorded on different microphones play at very different volumes.
Every product that takes user video ends up writing the same pipeline: check the file, convert it,
make smaller sizes, make a picture for the player, and hand out links.

This release adds that pipeline as one option, `--media`, on `ek-api`. It is the third part of R14:
R14a and R14b were a second template for live sessions; this one is a module of the API template,
because media conversion is something an ordinary API needs next to its other features.

| Piece | In one line |
| --- | --- |
| FFmpeg through our own process wrapper | One external program, called with an argument list, killed on time-out |
| ffprobe before anything else | Refuse files that are too long, too big or odd before spending minutes on them |
| One run for every size | HLS 360/720/1080 and an MP4 from one decode |
| Playlists through the API, segments from storage | Private bucket, cheap playback |
| Hangfire jobs, in the worker when there is one | Conversions survive restarts and stay out of the API |
| Hostile-input fences | Protocol and container allowlists, no shell, temp folder, limits |

## Contents

1. [Why an option on ek-api, not a template](#1-why-an-option-on-ek-api-not-a-template)
2. [FFmpeg, and how we call it](#2-ffmpeg-and-how-we-call-it)
3. [Treating every upload as an attack](#3-treating-every-upload-as-an-attack)
4. [Probe first, convert later](#4-probe-first-convert-later)
5. [HLS, MP4 and a poster from one run](#5-hls-mp4-and-a-poster-from-one-run)
6. [Loudness normalisation for audio](#6-loudness-normalisation-for-audio)
7. [Playback from a private bucket](#7-playback-from-a-private-bucket)
8. [Durable jobs, and which failures retry](#8-durable-jobs-and-which-failures-retry)
9. [Progress and events](#9-progress-and-events)
10. [FFmpeg in the image, and its licence](#10-ffmpeg-in-the-image-and-its-licence)
11. [Rules: media needs storage and Hangfire](#11-rules-media-needs-storage-and-hangfire)
12. [Testing with clips made at test time](#12-testing-with-clips-made-at-test-time)
13. [Gotchas worth remembering](#13-gotchas-worth-remembering)

## 1. Why an option on ek-api, not a template

**The choice.** `--media` is a module of `ek-api`, like `--storage` or `--webhooks`. The R14 plan
first listed "media" as a specialized template candidate, next to the session server.

**Why.** A session server is a different kind of program: long-lived connections, rooms, a tick. A
media pipeline is not. It needs everything an API already has (accounts, files, a database, jobs,
webhooks, tenancy) and adds one feature on top. As its own template it would have to copy all of
that, and drift from it.

**Alternatives.** A separate media microservice template. That is the right shape for a company
with a video team; most products start with "users can upload a clip" and grow from there.

**Trade-offs.** The API image gets FFmpeg (about 100 MB) when there is no worker. With `--worker`,
only the worker image carries it, which is the setup we recommend for anything real.

## 2. FFmpeg, and how we call it

**The choice.** FFmpeg and ffprobe as external programs, started through a small static class
(`FfmpegRunner`) over `System.Diagnostics.Process`. Arguments are built by `FfmpegArguments` as a
`string[]` and passed with `ProcessStartInfo.ArgumentList`.

**Why.** FFmpeg is the tool everyone uses, for good reason: it reads nearly every format ever made
and its H.264 and AAC encoders are excellent. The question is only how to call it from .NET.

**Alternatives.**
- **Xabe.FFmpeg**: a fluent wrapper, but its licence requires payment for commercial use, which our
  standing rule (no default dependency that needs a commercial licence) rules out.
- **FFMpegCore** (MIT): a good wrapper, but it builds a command string for you, and we want to see
  and test every argument, because the arguments are the security boundary (section 3).
- **Native bindings** (FFmpeg.AutoGen): FFmpeg would run inside our process, so a crash in a decoder
  takes down the API or worker, and we could not kill it on time-out. A separate process is a
  sandbox we get for free.

**Trade-offs.** We parse ffprobe's JSON and FFmpeg's `-progress` output ourselves (about 60 lines,
with unit tests). In return the whole command line is visible in one file, and a test asserts on it.

## 3. Treating every upload as an attack

**The choice.** FFmpeg is a huge C codebase that parses untrusted binary formats; it has had
memory-safety bugs every year. So the job fences it in on every side:

- `-protocol_whitelist file` and `-format_whitelist <allowed containers>` before **every** input.
  Without them, a file that is really an HLS playlist can tell FFmpeg to fetch URLs (server-side
  request forgery) or read `/etc/passwd` as a "segment", and copy it into the output for the
  attacker to download. This is a known attack on video sites, not a theory.
- An argument list, never a shell. A client's file name never reaches the command line: the job
  copies the upload to `input` inside a fresh temp folder (`media-{id}`) and works there.
- A time limit (`Media:TimeoutSeconds`) on a linked cancellation token; when it fires, the runner
  kills the whole process tree.
- `Media:MaxConcurrent` slots per process, and compose CPU and memory limits on the container that
  runs FFmpeg. The container runs as the non-root `app` user, like the rest of the images.

**Alternatives.** A seccomp or gVisor sandbox per conversion. That is stronger, and worth it at
scale, but it depends on the host; we kept to what works on any Docker host and noted it in the
guide.

**Trade-offs.** The container allowlist must list the demuxer *names* FFmpeg reports. A gotcha we
hit: FFmpeg checks the allowlist against each name in a list like `mov,mp4,m4a,3gp,3g2,mj2`, so the
setting holds names like `mov` and `matroska`, not file extensions.

## 4. Probe first, convert later

**The choice.** `ffprobe` reads the file and returns JSON before anything else. `MediaProbe` turns
that into duration, width, height, stream count and container, and `Refusal` checks them against
`Media:MaxDurationSeconds`, `MaxWidth`, `MaxHeight`, `MaxStreams` and `AllowedFormats`.

**Why.** Converting a ten-hour file or an 8K video ties up a worker for hours. A probe takes
milliseconds and gives a clear reason the client can show ("The file plays for longer than 2 hours").
A file ffprobe cannot read fails the same way, without a conversion.

**Alternatives.** Trust the upload's size limit. File size says little: a 10 MB file can hold hours
of a still picture, or a "decompression bomb" with a huge declared picture size.

**Trade-offs.** The probe also runs FFmpeg's parsers on the hostile file, so it gets the same fences
as the conversion. Cover art inside audio files shows up as a video stream; the parser skips streams
marked `attached_pic`, or every MP3 with a cover would be treated as video.

## 5. HLS, MP4 and a poster from one run

**The choice.** For video, one FFmpeg run decodes the input once, `split`s it into one branch per
size, and writes an HLS master playlist with a variant per size (`-var_stream_map`) plus an MP4 of
the largest size. A second short run takes the poster frame.

**Why HLS.** HLS is the format every iPhone, Android phone, smart TV and (with hls.js) browser plays,
and it switches sizes as the connection changes. Sizes are 360p, 720p and 1080p, never above the
source; segments are 6 seconds with a key frame every 2 seconds (`-force_key_frames`), so a player
can switch at any segment boundary.

**Why also an MP4.** Some places want one file: a download button, an email, a social preview.
`-movflags +faststart` puts the index at the front, so it starts playing before it finishes loading.

**Alternatives.** DASH (similar, less supported on Apple devices); CMAF segments (one set of files
for both HLS and DASH, worth it when you need DASH); one run per size (simpler commands, but decodes
the input three times).

**Trade-offs.** H.264, not HEVC or AV1: it plays everywhere, and its encoder is fast on a CPU. The
`veryfast` preset trades some file size for speed; `Media:Preset` changes it. Output must be
`yuv420p`: a phone video in 10-bit colour otherwise produces a "High 10" stream many devices refuse.

## 6. Loudness normalisation for audio

**The choice.** Audio is converted to AAC at 160 kbit/s, 48 kHz, through FFmpeg's `loudnorm` filter
at -16 LUFS (EBU R128 measurement, the level most streaming services use for speech and music).

**Why.** Listeners notice volume jumps between tracks more than anything else. Normalising once on
upload fixes it for every player.

**Alternatives.** Peak normalisation (cheap, but loudness is not peaks); two-pass `loudnorm`
(slightly more accurate; doubles the time).

**Trade-offs.** One-pass `loudnorm` adjusts dynamically, which can squash very dynamic music a
little. Change `Media:LoudnessTarget`, or switch to two passes, if that matters for your product.

## 7. Playback from a private bucket

**The choice.** The bucket stays private. `GET /v1/media/{id}` returns an `hls` link to the API:
`/media-playlists/{id}/master.m3u8?token=...`. The token is a Data Protection time-limited token that
names this media. The API reads the playlist from storage and rewrites it: size playlists get the
token, and each segment line becomes a presigned storage URL. The player fetches segments straight
from storage.

**Why.** A presigned URL works for one object. HLS is many objects that refer to each other by
relative path, so presigning the master playlist alone does not work: the player would ask for
`0/index.m3u8` without a signature. Rewriting playlists gives every object its own signature while
the heavy bytes (segments) never pass through the API.

**Alternatives.**
- A public bucket or CDN path. Simple, but anyone with the link has the video forever.
- Proxy every segment through the API. Works, but every viewer streams through your API process.
- CDN signed cookies (CloudFront). Good at scale, tied to one provider.

**Trade-offs.** The playlist endpoint is anonymous (players cannot send bearer tokens), so the token
is the only check: it names one media, expires after `Media:LinkMinutes`, and the endpoint answers
404 to anything that is not a playlist name it made. A player that keeps a page open longer than the
link time needs a fresh link from `GET /v1/media/{id}`.

## 8. Durable jobs, and which failures retry

**The choice.** A conversion is a Hangfire job (`ProcessMediaJob`). With `--worker`, only the worker
runs it. The job is safe to run twice: a conversion already ready or failed is skipped, and outputs
are written under keys from the media id, so a second run overwrites the first.

**Why.** A conversion can take many minutes. An in-process queue (`--jobs hosted`) loses it on every
deploy; Hangfire keeps it in the database and picks it up after a restart.

**Which failures retry.** A refused file, an unreadable file and a time-out are the file's fault:
running again gives the same answer, so they are marked failed with a reason and not retried.
Anything else (storage down, the process stopped) puts the row back to `queued` and rethrows, so
Hangfire retries it.

**Trade-offs.** Hangfire's retry count is global. A file that always crashes FFmpeg (not a
time-out, a crash) is retried up to `Jobs:MaxAttempts` times before it lands in failed jobs.

## 9. Progress and events

**The choice.** FFmpeg writes `out_time_us=` lines to `-progress pipe:1`. The job turns them into a
percentage, saves it every 2 seconds (through `TimeProvider`, so tests control the clock), and
publishes `media.progress` to the owner with `--realtime`. `media.ready` and `media.failed` go
through `AppEvents`, so real-time clients and webhook subscribers both get them.

**Why.** A user watching a progress bar waits; a user staring at "processing" for five minutes
reloads the page and uploads again.

**Trade-offs.** In the worker there is no real-time hub, so progress reaches clients only by
polling `GET /v1/media/{id}`. `media.ready` still reaches webhooks: the worker registers the webhook
event sink, which writes deliveries the API sends.

## 10. FFmpeg in the image, and its licence

**The choice.** The Dockerfile installs `ffmpeg` from the distribution's package (the .NET 10 images
are Ubuntu 24.04) in the stage that runs conversions.

**Why.** It is patched with the distribution, needs no download script, and builds on arm64 for a
Raspberry Pi the same as on x64.

**Alternatives.** Static builds from johnvansickle.com or BtbN (newer FFmpeg, but we would have to
update them by hand); building FFmpeg ourselves (smallest image, slowest build, our own patching).

**Trade-offs.** Ubuntu's FFmpeg is built with GPL components (x264). Running it on your own servers
is fine under the GPL; shipping it inside a product you distribute to others brings GPL duties. The
template does not link FFmpeg (it runs a separate program), so the generated code stays under your
own licence. The guide says this plainly.

## 11. Rules: media needs storage and Hangfire

**The choice.** Two catalog rules: `media-needs-storage` (turns on `--storage s3`) and
`media-needs-hangfire` (turns on `--jobs hangfire`), each with the reason `ek` prints.

**Why.** Media is converted from an uploaded file and stored next to it, so it cannot exist without
storage. A conversion outlives a deploy, so the in-process job queue is not enough. Following the
existing pattern, the template itself also treats `--media` as turning those on, so `dotnet new`
without `ek` still gives a project that builds.

## 12. Testing with clips made at test time

**The choice.** No video files in the repository. `TestClips` runs FFmpeg's built-in sources
(`testsrc` pictures and a `sine` tone through `-f lavfi`) to make a 3-second 720p MP4 or a WAV in
milliseconds. Storage is RustFS in Testcontainers, as for files.

**What the tests prove.** A video becomes HLS whose master playlist, size playlist and first segment
(starting with the MPEG-TS sync byte `0x47`) all load, plus an MP4 and a JPEG; audio becomes an
`.m4a`; a corrupt file fails with a reason; a 12-second clip fails against the test limit of 10; an
endless source is killed when its time runs out; playlists need the right token; another user gets
404; asking twice gives the same conversion. Unit tests cover argument building, probe parsing,
progress parsing, tokens and the new file signatures.

**Trade-offs.** The tests need FFmpeg on the PATH, so CI installs it. The generated project's
`tests/AGENTS.md` says so.

## 13. Gotchas worth remembering

- The container allowlist is matched per demuxer name (`mov`, not `mp4` alone); a playlist input is
  refused as "Format not on whitelist", which is the point.
- `split` plus `-var_stream_map` writes the master playlist and every variant in one run; give each
  variant its own folder (`%v/index.m3u8`) or segment names collide.
- 10-bit sources need `format=yuv420p` in the filter, or the H.264 "main" profile fails.
- A media type list makes the "files of this type are not accepted" reason longer than the 200
  characters its column holds; the stored reason is now cut to fit (a bug any long `AllowedTypes`
  could hit).
- The worker needs the storage settings and the webhook event sink registered itself; a test that
  starts the real worker caught the missing storage settings.

## Try it

```bash
ek new Clips --media true --worker true --webhooks true
cd Clips && docker compose up --build
# upload a video to POST /v1/files, then POST /v1/media {"fileId": "..."}
# poll GET /v1/media/{id}; open links.hls in a page with hls.js, or in Safari
```

## Further reading

- [FFmpeg documentation](https://ffmpeg.org/documentation.html), especially the `hls` muxer and
  `-protocol_whitelist`
- [RFC 8216, HTTP Live Streaming](https://www.rfc-editor.org/rfc/rfc8216)
- [EBU R 128, loudness normalisation](https://tech.ebu.ch/publications/r128)
- [hls.js](https://github.com/video-dev/hls.js)
- [FFmpeg security page](https://ffmpeg.org/security.html) and the HLS local-file-read issue
  reported against many video sites
- [FFmpeg licence and legal considerations](https://ffmpeg.org/legal.html)
