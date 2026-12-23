# Wafl — engineering context

A Windows tray app for local push-to-talk dictation: hold a key or mouse button, speak, and the
transcript is pasted into the focused app. Speech recognition runs entirely on-device — NVIDIA
Parakeet through sherpa-onnx, on the CPU or an NVIDIA GPU. [README.md](./README.md) is for people
using Wafl (installing, behaviour, settings, file locations); this file is for working on it: the
stack, building from source, the architecture, conventions and the release process.

## Priorities

- **It's a daily-driver tool for its author**, used all day for dictating into IDEs, terminals,
  chat and docs. Dictation latency and accuracy matter more than anything else; a regression in
  either is a real bug.
- **It must work well on two kinds of machine:** a desktop with an NVIDIA GPU, and a CPU-only
  machine with a modern hybrid Intel CPU (performance + efficiency cores, no discrete GPU). Each
  can be tuned differently through settings, but defaults should be good on both: the GPU model
  is the default wherever the GPU runtime is downloaded, the CPU model everywhere else.
- **Nothing leaves the machine.** No network calls on the dictation path; the only downloads are
  the speech models and, when asked for in Settings, the GPU runtime (both pinned, hash-verified).
  The one exception is opt-in: once someone signs in on the Sync tab, the glossary and replacements
  sync with their account (see Sync server), encrypted on the PC so the server can't read them. Signed out, the sync makes no network calls at all, and
  dictation never waits on it.
- **MIT-licensed** (LICENSE, since Dec 2026). There are no outside contributors. Bundled
  components are credited in THIRD-PARTY-NOTICES.txt, which ships beside the exe: a new package
  (or one that changes licence) needs its entry there.

## Tech stack

- **WPF** on `net10.0-windows` (`WinExe`, no main window: it lives in the tray), published as a
  self-contained, single-file `win-x64` exe.
- **[sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) 2.0.4** running NVIDIA Parakeet: CPU
  natives from the NuGet package, its CUDA build downloaded as GPU support (see GPU runtime).
- **[NAudio](https://github.com/naudio/NAudio) 2.2.1** for microphone capture.
- **[Hardcodet.NotifyIcon.Wpf](https://github.com/hardcodet/wpf-notifyicon) 2.0.1** for the tray
  icon.
- **[Serilog](https://serilog.net/) 4.3.1** for logging; **SharpZipLib** to unpack the GPU runtime's
  `.tar.bz2`; **[Velopack](https://velopack.io)** for the installer and self-updates.
- **Konscious.Security.Cryptography.Argon2 1.3.1** for the sync passphrase's key (.NET 10's BCL has
  no Argon2; this one is managed code, so nothing native can drop out of the single-file publish).
- **xUnit v3** on the
  [Microsoft Testing Platform](https://learn.microsoft.com/dotnet/core/testing/microsoft-testing-platform-intro),
  with AwesomeAssertions.

The solution is `Wafl.slnx`: `src/Wafl/` (the app, organised by domain: `Audio`, `Input`,
`Pipeline`, `Transcription`, `Injection`, `Words`, `Settings`, `Status`, `Tray`, `Overlay`, `Startup`,
`Infrastructure`, `Clips`, `Suggestions`, `Sync`), `tests/Wafl.Tests/` (mirroring those folders) and `tools/Wafl.Bench/`
(the speech benchmark). `src/Wafl.Words/` is a plain `net10.0` library holding the glossary and
replacements format (`ReplacementRule`, `SharedWords`, the cleaning in `WordLists`, and
`WordsDocument`'s read, write, compare and merge, used by sync, and the sync encryption: `WordsEnvelope`,
`WordsCipher`), shared by the app and the sync server so the format can't drift; the app has `Wafl.Words` as a global using. `src/Wafl.Sync/` is the sync server
(ASP.NET Core, Linux container) with its tests in `tests/Wafl.Sync.Tests/`; see Sync server below.

## Architecture

`App.xaml.cs` is the WPF host: it loads settings, builds the tray, and owns lifetimes.
`Startup/AppBootstrapper.cs` is the manual composition root (no DI container): it picks the speech
engine from the configured model and wires capture → transcription → injection into
`Pipeline/DictationPipeline`.

One dictation, end to end:

1. **Input** (`Input/`) — a low-level keyboard hook (`PushToTalkHook`) or mouse hook
   (`MousePushToTalkHook`) raises press/release on the UI thread. The hook handler only enqueues;
   the pipeline's background worker does the real work, because a slow hook callback makes Windows
   time the hook out and leaves the PTT key logically stuck (see `DictationPipeline` remarks).
   With `ToggleDictation` on, the pipeline alternates start and stop on presses and ignores releases.
   Both hooks use its `CanCancel` callback for Esc between presses. The pipeline counts queued starts
   until `Start` returns, then checks `IsRecording` so a failed start or automatic stop resets the toggle.
   `TakeLateStop` swallows one press within 2 s of an automatic stop, since it was meant to stop.
   `IsBounce` ignores a press within 200 ms of the button's last release (switch chatter: a worn mouse
   button reports one click as two), logged as "Ignored a toggle press". Toggle mode only: when holding,
   dropping the second press would lose the rest of the dictation.
   The foreground process is snapshotted at the starting press for Discord mode. Esc during dictation
   raises `PttCancelled` (`EscapeCancelGate`, which swallows the whole Esc press); the mouse hook
   installs a keyboard hook too, for that alone. A cancel goes through the same ordered queue and
   calls `IAudioCaptureService.Cancel`, which discards the clip.
2. **Audio** (`Audio/`) — NAudio records 16 kHz mono until release or the second press. `CaptureClip` drops clips under
   the minimum duration, drops silent ones (no sample over the speech threshold; the app then shows
   a "didn't hear anything" balloon via `SilentRecording`, unless the live warning below already
   flagged that recording). While recording, `AudioCaptureService`
   raises `NotHearingChanged(true)` if nothing speech-level has arrived by `NoSpeechWarningAfter`
   (2 s of audio), and `false` once it does or the recording ends; it stops watching after the first
   speech. The overlay shows it as a grey, still ring with a label (`OverlayMetrics.WithLabel` widens
   the window on the side away from the pointer). trims silence, peak-normalises (capped
   gain) and pads 200 ms of silence either side.
3. **Transcription** (`Transcription/`) — `ILocalTranscriptionService`, implemented by
   `ParakeetTranscriptionService` (sherpa-onnx, CPU or CUDA). It downloads its model on first use
   (`ParakeetModelDownloader`: pinned, size- and SHA-256-verified, file by file), warms it at
   startup and serialises decodes.
   `TranscriptText` cleans the output. When it ends in a letter or digit, `EnsureTerminalPunctuation`
   checks the last sentence for a direct question opening and appends `?` or `.`. This happens before
   clips are saved, so a saved full stop may come from Wafl. The benchmark ignores punctuation.
   `DictationPipeline` then applies the user's replacements
   (`TranscriptReplacer`: one case-insensitive, whole-word, longest-first regex over all rules,
   rebuilt by `WordsService` whenever they change and read per dictation, `None` while switched off; a
   **Join** rule's output is wrapped in a `\u0001` marker that a second pass deletes with the spaces
   beside it, and a transcript that starts with one is injected with `joinsPrevious`, so
   `DictationSpacing` adds no continuation space), and
   `DiscordModeFormatter` restyles the result when Discord is focused. Saved clips keep the model's
   raw text. The pipeline's `TranscriptionHistory` keeps the latest 20 non-empty dictations in
   memory, or one with `HistoryEnabled` off (applies on Save). Each entry pairs formatted text
   for Copy and Win+Alt+V with raw text for Add replacement… and the Words tab's
   `ReplacementWordPicker`. The History tab reads snapshots on the UI thread. Changes refresh
   the tab and the tray's Add replacement… state via the dispatcher. Deleting the newest entry
   makes the next one the shortcut target. Clearing the list also empties the shortcut.
   **Replacement suggestions run after the paste, never before it.** `ParakeetTranscriptionService`
   keeps each dictation's decoded `OfflineStream` instead of disposing it (under the transcribe lock;
   a glossary swap or Dispose drops it, since it belongs to the old recognizer). After `Inject` (and
   the clip recorder), and only while **Suggest replacements** is on, the pipeline hands
   `TakeLastWords` to `IUnsureWordRecorder.RecordAsync`, which calls it on a pool thread: reading the
   native JSON (`SherpaResultJson`, `WordConfidence`), counting, the spell check and the save all
   happen there. `Suggestions/`: `UnsureWordRules` is the pure rule (under 70% in ≥2 dictations and
   ≥half its uses; a word is only stored once it's been unsure, and its sure uses are counted from
   then; capped at 1,000 words, least recently seen first); `ReplacementSuggestions` holds
   `unsure-words.json` in `%LOCALAPPDATA%\Wafl\suggestions`, spell-checks a word once, when it first
   meets the counts (`WindowsDictionary`, COM, created on the pool thread), and raises
   `SuggestionAdded` once per word for the app's balloon. What replacements and the glossary already
   cover is read live, so it's filtered out of `Current()` for the Words tab rather than stored.
   A word's confidence (`WordConfidence`) is exp of the lowest log-probability among its pieces in
   the native result's `ys_log_probs` (which sherpa-onnx's C# result doesn't expose), skipping
   punctuation pieces, since the model is often unsure of a full stop rather than the word. Real
   words are left out because most low-confidence words turn out right, and the misses worth a
   replacement are invented spellings of jargon and names. Confident mistakes ("NuGet" heard as
   "new get") and jargon split into two real words are invisible to it: that's what Add
   replacement… is for.
   Words are dictation content: log them at Debug at most.
4. **Injection** (`Injection/`) — `TextInjector` pastes via clipboard + synthesised Ctrl+V and
   restores or clears the clipboard after 250 ms if its sequence number still matches. Overlapping
   pastes share the original snapshot. Terminals (Windows Terminal, conhost) and sessions where
   the clipboard can't be read get Unicode keystrokes. Clipboard writes carry the
   `ExcludeClipboardContentFromMonitorProcessing` / `CanIncludeInClipboardHistory` /
   `CanUploadToCloudClipboard` formats so transcripts stay out of Win+V history and cloud sync.
   `DictationSpacing` prefixes a space when a dictation continues the last one (same window,
   within 60 s, no other key or click — the PTT hook's `OtherInput` event resets it).

Around it: `Status/` (what the app is doing, `AppStatus` — each service reports through its own
`StatusMachine.CreateSource()` and the highest-priority status wins, so an overlapping recording
isn't hidden by a transcription going idle; the tray icon, the recording indicator and the sounds
follow it), `Tray/` (icon, menu, balloons), `Overlay/` (the pulsing recording dot at
the cursor), `Words/` (the glossary and replacements: their files and stores, the Words tab's form
logic and `WordsPanel` (the tab itself), `TranscriptReplacer`, and `WordsService`, which holds the words in use and is the one place
they change — a Settings save, the tray's Use Glossary toggle, or a sync — applying each change the
same way), `Settings/` (JSON-persisted settings and the settings window —
General, Words, History and Sync tabs in one resizable window whose page scrolls as a whole; each tab is a
UserControl in its own slice (`Settings/GeneralPanel`, `Words/WordsPanel`, `Settings/HistoryPanel`, `Sync/SyncPanel`) that the
window collects into the view-model on Save, and they share `Settings/SettingsStyles.xaml`, which each
merges itself since a control's `StaticResource`s resolve before it is in the window: the lists and
the glossary box inside have no height caps or scrollers of their own, since an inner ScrollViewer
swallows the mouse wheel; the Sync tab's actions take effect at once rather than on Save, though its
Sync automatically checkbox waits for Save — and its
view-model), `Infrastructure/` (paths, `JsonFileStore`, Serilog, single-instance mutex, fatal-exception handler,
P-core detection), `Input/GlobalHotkey` (the Win+Alt+V "paste last transcript" chord), and
`Clips/` (opt-in saving of dictation clips for benchmarking: `DictationPipeline` hands each finished
dictation to `ClipRecorder` after the paste, which writes a `.wav` + `.json` pair through
`ClipLibrary` into `%LOCALAPPDATA%\Wafl\clips`, capped at 500 MB; clips with a
`reference` — the corrected text — are never pruned).

Settings live in `AppSettings` (the `settings.json` keys are its property names; README's table
names each by its label in the Settings window). They are read once at startup, with these live
exceptions: clip saving and replacements (read on each dictation),
the microphone (read on each press), Sync automatically
(handed to `WordsSync` on Save),
the start/stop sounds (`Audio/RecordingCues`, which follows the Recording status and plays
`%WINDIR%\Media\Speech On/Off.wav` through `WindowsCuePlayer`), and the glossary, which `WordsService` swaps into the running model through `IGlossaryModel.SetGlossaryAsync`
(Parakeet builds a new recognizer in a few seconds and swaps it in while the old one keeps
serving). The tray's Use Glossary toggle and the Words tab (its terms and Use glossary checkbox)
both use it. Use Glossary / Use Replacements exist in both the tray and Settings; the app keeps them
in step (`TrayIconController.SetWordToggles`, `SettingsWindow.SetWordToggles`) so saving an open
window never undoes a tray toggle; Discord Mode, in the tray only, is mirrored the same way
(`SettingsWindow.SetDiscordMode`) since Save writes every setting. Changing anything else saves and relaunches the app (`Startup/RelaunchCoordinator`);
the settings window's Save button turns into "Save & restart" when a change needs it
(`SettingsFormLogic.RequiresRestart`).

Code style: classes keep logic out of WPF/Win32 glue behind small seams (`ITextInjectionPlatform`,
`IStatusReporter`, `ITrayIconSurface`, `ICaptureDevice`, …) so it is unit-testable; the remaining
glue is marked `[ExcludeFromCodeCoverage]`. Pure form logic lives in static `*FormLogic` classes.
Comments explain *why*, including the measurement or incident behind a decision — keep that up when
changing behaviour.

## Working on it

```powershell
dotnet tool restore                      # slopwatch + Stryker (once per clone)
dotnet build
dotnet test                              # ~1,130 tests (app and sync server), a few seconds (+~11 s for the real-model test; the GPU one skips: the test process doesn't activate the GPU runtime)
dotnet tool run slopwatch -- analyze     # must report 0 issues
pwsh install.ps1                         # publish + install + launch, to try a change for real
```

- **Run every check before calling work done:** build, the full test suite, and slopwatch.
- **`dotnet test` hides failure details.** To see why a test failed, run the test exe directly:
  `tests/Wafl.Tests/bin/Debug/net10.0-windows/Wafl.Tests.exe --filter-method "*Name"`
  (add `--show-live-output on` for test output).
- **Trying a change means reinstalling.** The app is single-instance: a `dotnet run` copy exits at
  once (with an "already running" balloon) while the installed app is running. `install.ps1` stops
  the running app, wipes `bin`/`obj`, republishes and relaunches it.
- **Logs** are in `%LOCALAPPDATA%\Wafl\logs\wafl-<date>.log` (14 days kept). Tray →
  Troubleshooting → Verbose logging turns on debug logging, which includes transcript text; Information level never logs
  transcripts.
- **Coverage and mutation testing:** `pwsh coverage.ps1` (needs the global
  `dotnet-reportgenerator-globaltool`) writes `TestResults/coverage-summary.json` and an HTML
  report; `pwsh mutation.ps1` runs Stryker.NET and writes `TestResults/mutation-summary.json`. Both
  are occasional health checks, not part of the everyday loop. Dec 2026: 94% line coverage, 92%
  mutation score; most surviving mutants are log lines.
- **Real-model test:** `ParakeetRealModelTests` runs the downloaded Parakeet model through live
  glossary swaps, on the synthetic clip in `tests/Wafl.Tests/Assets`. It hard-links the
  installed model files into a temp folder (never writing to the real one), and is skipped when the
  model hasn't been downloaded.
- **Startup log:** the first lines give the version (`Wafl 0.1.1 starting`) and what the model
  loaded on (`Parakeet inference backend: CPU (8 threads)` or `... NVIDIA GPU (CUDA)`).

### Benchmarking on real dictation

With **Save my dictation clips for benchmarking** on (`SaveClips`), every dictation is kept as a
test clip. `bench.ps1` runs `tools/Wafl.Bench` on them through the app's own
`ParakeetTranscriptionService`, so a change to transcription is measured as it ships. Measure
before and after any change to models, decoding or chunking.

```powershell
pwsh bench.ps1                    # the bench window: every command below as a button
pwsh bench.ps1 help               # every command and option
pwsh bench.ps1 clips              # how many clips are saved and reviewed
pwsh bench.ps1 review             # the review window: play each clip, see its unsure words, correct its text
pwsh bench.ps1 review --console   # the same in the terminal: Enter if right, or fixes (Roslin = Roslyn; new get = NuGet) or the full text
pwsh bench.ps1 run --label before # transcribe every clip with the model the app would pick
pwsh bench.ps1 run --model parakeet-unified --glossary --label cpu-glossary
pwsh bench.ps1 run --glossary --beam 4 --label wide-beam   # glossary beam width (the app: 2 on the GPU, 4 on the CPU)
pwsh bench.ps1 results            # every run so far, side by side
pwsh bench.ps1 uncertain          # words the model is unsure of, and how well that finds real mistakes
pwsh bench.ps1 compare            # other engines over every clip, then every engine scored
pwsh bench.ps1 review --disagreements   # second pass: only clips another engine disagrees on
```

A run reports speed (median, 95th percentile and slowest transcription, and the real-time factor)
over all clips, and the word error rate over the reviewed ones; the text typed in `review` is the
right answer. Case, punctuation, filler words and digits versus number words don't count as
errors. Runs are saved to `%LOCALAPPDATA%\Wafl\bench\`. The bench activates the same GPU runtime
as the app (see GPU runtime), so `--model parakeet-unified-gpu` works once it's downloaded. Each
clip's `.json` holds the model, backend, timings, transcript and, once reviewed, a `reference` with
the corrected text, or `unclear` for a clip nobody could say for sure (a mumble, a made-up word),
which every score leaves out (`ClipReview.ScoredReference`).

**Comparing other engines on your own dictation.** `compare` runs other engines through sherpa-onnx
(`OtherEngine`: Cohere Transcribe 14-lang, Qwen3-ASR 0.6B and Parakeet TDT v2, all int8, on the CPU
unless `--gpu`) over every clip they haven't done, downloading each model the first time to
`%LOCALAPPDATA%\Wafl\bench\models\` (unpacked by Windows' `tar`), and keeps their text in
`bench\compare\<engine>.json`. It then scores every engine, the app's text as dictated included,
on the reviewed clips. **References made by proof-reading the app's text favour the app**: where
the app's guess was plausible it became the answer, and a mumble or made-up word left as the app
wrote it counts against every other engine. So `review --disagreements` is a second pass over only
the clips another engine disagrees on, most disputed first (where all three disagree, the saved
text is likeliest to be wrong), its version shown beside the saved text with the differing
words highlighted and a **Use** button, and **Unclear** (Ctrl+U) for clips nobody can settle.
Clips every engine agrees on are very likely right and aren't revisited. Checked clips are kept in
`bench\compare\checked.json` (`SecondOpinions`), so the pass resumes. Whisper isn't included: it
needs its own runtime and process, and it trailed Parakeet in the Dec 2026 spike, whose harness
and LibriSpeech findings are on the `spike/asr-models` branch (`spikes/AsrBench`, `FINDINGS.md`).

`uncertain` scores each word with the model's confidence (`ParakeetTranscriptionService.TranscribeScoredAsync`,
`WordConfidence`) and lists the words replacement suggestions would offer: under `--below` (70%) in
`--min-clips` (2) clips and in half their uses, real words left out. It's the app's rule
(`UnsureWordRules`) with the thresholds open to tuning; change both together. Over reviewed clips it also shows,
for each threshold from 50% to 90%, how many words are flagged, how many of those are really wrong
and what share of all mistakes that catches, plus the mistakes the model was sure of.

With no command, `bench.ps1` opens `BenchWindow`: a button per command with the clip counts at the
top. Review windows open beside it; the measuring commands run one at a time on a worker thread,
their console output redirected into the window's pane (so a command must not read the console).
The bench's windows share `BenchTheme.xaml`, and `WindowHost` gives each its STA thread.

`review` opens a WPF window (`ReviewWindow`, on its own STA thread via `WindowHost`; its list and
saving are `ReviewSession`): every clip, oldest first, marked unreviewed, confirmed or corrected; the
selected clip plays at once, its text shows with words under `--below` highlighted (the model loads
in the background and each clip is scored when first shown), and an edit box holds the text to save.
Enter saves and moves to the next unreviewed clip. It's a developer tool in the bench only: it keeps its
own copy of the app's palette, and borrows the app's icon, dark title bar (`DarkTitleBar`) and mark
(`TrayIconImageFactory`) to look like part of Wafl. In `review --console`, fixes are whole-word and case-insensitive, an
empty right side deletes, and the result is shown for Enter to save.

### Tests

- xUnit v3 on the Microsoft Testing Platform, with AwesomeAssertions (`.Should()`). Tests mirror
  the source folders. Production types are `internal`, visible to the tests via
  `InternalsVisibleTo`.
- Test classes are `public`, so internal types can't appear in a test method's signature (CS0051):
  pass ids/strings to `[Theory]` data and resolve inside the test.
- Tests must not touch the real machine: no real hooks, keystrokes, audio devices or model loads.
  Use the seams. Temp files go under `Path.GetTempPath()` and are cleaned up in `Dispose`.
- No test creates a WPF window. To check a layout change without reinstalling, a throwaway test
  can render the window off-screen: on an STA thread, `new App().InitializeComponent()`, point the
  private static `Application._resourceAssembly` at the app assembly (for `pack://` resources),
  show the window off-screen and save it with `RenderTargetBitmap`. Delete the test afterwards.

### Conventions

- Work on `master`; the GitHub remote is named `Wafl` (`git push Wafl master`).
  Commit or push only when asked.
- Conventional-commit subjects (`feat:`, `fix:`, `chore:`, `docs:`, `test:`) in the imperative,
  with a body explaining why for anything non-trivial.
- Keep the docs true, in the same change. README.md is for users: a change to a setting, tray
  item or user-visible behaviour updates it, written for someone using the app (labels as the UI
  shows them, no class names). This file is for developers: architecture, workflow, build,
  release and internals go here.
- No task board: work is tracked in conversation. (The repo was once managed with a tool called
  Bishop; old commits mention "card N" — ignore them.)

### Gotchas

- The default push-to-talk key is **Right Windows**, swallowed by the keyboard hook — so global
  chords must be pressed with the left Windows key.
- The GPU model is only offered when `GpuRuntime.Activate` loaded the GPU runtime at startup (see
  below). Without the redirect, the CPU-only natives beside the exe accept a `cuda` provider and
  silently run on the CPU, so never offer the GPU model on anything but `GpuRuntime.IsAvailable`.
- Without `cudnn_conv1d_pad_to_nc1d=1` (`ParakeetTranscriptionService.CudaOptions`), the GPU model
  costs ~1.4 s a clip whatever its length: ONNX Runtime's default layout sends Parakeet's 1-D
  depthwise convolutions down a slow cuDNN path. Profile with `ProfilingFilePrefix` in the CUDA
  options file before blaming the GPU.
- sherpa-onnx hotwords have a narrow safe band. The bonus is per word piece, so a term the model
  already hears well (Claude, Azure, Risk) can be repeated: a real 24-term glossary at 3.5 gave
  "Claude Claude Claude Claude". `ParakeetHotwords.Score` is 3.0, and `CollapseRepeats` removes
  back-to-back repeats of a glossary term after decoding. 5+ floods ordinary speech with glossary
  terms. Benchmark with names and plain sentences, not just jargon, before changing it.
- Native DLLs can drop out of a single-file publish silently (the .NET 11 SDK did this to
  Whisper's, warning NETSDK1236), and leftovers from an older install hide it. Don't suppress that
  warning. `install.ps1` clears the old `runtimes` folder before publishing and stops if any of
  the native files it lists in `RequiredNativeFiles` is missing afterwards.
- Source files use CRLF; git warnings about LF→CRLF on commit are harmless.

- The push-to-talk press handler runs inside the low-level hook callback. Keep anything it calls
  cheap: the Discord foreground check is skipped unless Discord mode is on, and resolves the process
  with `QueryFullProcessImageName` (not `Process.ProcessName`, which snapshots every process).
- A UI-thread exception no longer exits the app: `FatalExceptionHandler.HandleRecoverable` logs it
  and carries on, unless more than 3 arrive within a minute. Startup and background-thread failures
  are still fatal.
- If the Parakeet model fails to load, its files are hash-checked; damaged ones are deleted and
  re-downloaded once (`ParakeetModelDownloader.RemoveDamagedFiles`). Launch only checks sizes, to keep startup fast.

## Building and installing from source

Users install from the release's `Setup.exe` (README → Install). From a clone, with the
[.NET 10 SDK](https://dotnet.microsoft.com/download):

```powershell
git clone https://github.com/johnreid-dev/Wafl.git
cd Wafl
pwsh install.ps1
```

`install.ps1` is the one-command path from a fresh clone to a running, auto-starting install. It publishes a self-contained, single-file exe to
`%LOCALAPPDATA%\Programs\Wafl\` (a per-user, non-world-writable location; override with
`-InstallDir`), creates a Start menu shortcut, and launches the app. Autostart is the app's own:
`Infrastructure/AutoStart` keeps a per-user Run key entry (`Wafl`) in step with the
`StartWithWindows` setting at startup and on every save; `install.ps1` removes the Startup-folder
shortcut older installs made.
Re-running republishes cleanly over an existing install. `uninstall.ps1` reverses install.ps1's
side effects — resolving `InstallDir` the same way — by stopping the app, removing the install
folder, the Run key entry and the shortcuts, and (with confirmation) deleting the
`%APPDATA%\Wafl` and `%LOCALAPPDATA%\Wafl` app data. It stamps the build's version from
`git describe` (`0.1.1`, or `0.1.1-2-g3ad0900` past a tag) for the tray menu and log. Building by hand: `dotnet publish src/Wafl` self-contained for
`win-x64`; the script is the supported path, as it also checks the native DLLs made it.

Both kinds of copy share the same app data, so run only one of the two on a machine. An
`install.ps1` copy isn't installed to Velopack, so it shows no update UI.

### Installer and updates (Velopack)

The release path is a Velopack installer. `pack.ps1` publishes the same single-file build stamped
with a version and runs `vpk pack` (the CLI is a local tool pinned in `.config/dotnet-tools.json`
to the `Velopack` package's version; keep them in step), producing `Wafl.App-win-Setup.exe`, a
full package, a delta against the previous release when it's in the output folder, and the
releases index the update check reads. It isn't code-signed, so SmartScreen warns on first run.

**To release,** rename `## Unreleased` in `CHANGELOG.md` to the version and date (e.g.
`## 0.3.0 (16 Dec 2026)`), start a fresh empty `## Unreleased` above it, commit, and push a version
tag. `.github/workflows/release.yml` then runs the tests, downloads the previous release (for the
delta) and runs `pack.ps1 -RequireReleaseNotes` with read-only repository access. A separate job
downloads the packaged files and publishes automatically with contents write permission. Actions
are pinned to commits and Dependabot groups updates monthly. `pack.ps1`
passes the version's changelog section to `vpk pack --releaseNotes` (wrapped lines joined, since
GitHub shows a release's line breaks), and `vpk upload github` makes that the release's description;
with no section for the version the workflow fails before publishing. Installed copies only see full
releases, not pre-releases.

```powershell
git tag -a v0.3.0 -m "Wafl 0.3.0"
git push Wafl v0.3.0
```

**To try the installer or an update without publishing,** run `pwsh pack.ps1 -Version 0.1.0` (output
in `releases\`, gitignored) and run its `Setup.exe`; then pack a higher version into the same
folder and start the installed app with `WAFL_UPDATE_FOLDER` pointing at it. Use an existing absolute local
folder on a drive letter. Network shares, mapped network drives and reparse points are rejected.
Wafl logs a warning when it uses the override or ignores an invalid one and falls back to GitHub.

- **Entry point.** `App.xaml` is a `Page`, not the `ApplicationDefinition`, and `App.Main` (the
  `StartupObject`) calls `VelopackApp.Build()…Run()` before WPF starts: the installer and updater
  run the exe with hook arguments, handled there and exited. Its uninstall hook removes the Run key
  entry. `vpk pack` checks that `Run()` is in `Main`.
- **Updates.** `Startup/AppUpdates` checks (1 min after start, then daily, while `CheckForUpdates`
  is on, or from the tray) and downloads through `IAppUpdateSource`; `VelopackUpdateSource` is the
  thin Velopack adapter (GitHub releases, or a local folder via `WAFL_UPDATE_FOLDER`).
  "Restart to update" hands over with `WaitExitThenApplyUpdates` and shuts down; otherwise Velopack
  applies a downloaded update on the next start. An `install.ps1` copy isn't "installed" to
  Velopack, so it shows no update UI.
- **Identity.** `pack.ps1`'s `PackId` (`Wafl.App`) names the install folder
  (`%LOCALAPPDATA%\Wafl.App\`) and the update feed. Changing it after a release ships strands
  installed copies. It isn't plain `Wafl` because that's the local data folder, and Velopack's
  uninstall deletes the whole install folder. App data stays in `%APPDATA%` /
  `%LOCALAPPDATA%\Wafl\`, outside the install folder Velopack replaces.

## Speech engines

The only engine is NVIDIA Parakeet Unified 0.6B through sherpa-onnx (`ParakeetTranscriptionService`),
in two exports (`ParakeetModel`): **`Cpu`**, the int8 export, and **`Gpu`**, the full-precision
export on CUDA (int8 gets no speed-up from CUDA). `SpeechModels` offers the GPU model, and makes it
the default, only when `GpuRuntime.IsInstalled`; a saved id that isn't offered (a retired Whisper
model, or the GPU model without its runtime) resolves to the default. Model files download per-file
from a Hugging Face repo pinned to an exact commit, each SHA-256-verified before it is moved into
place. The glossary becomes sherpa-onnx hotwords (`ParakeetHotwords`): a non-empty glossary switches
decoding to `modified_beam_search` with a generated `hotwords.txt` and a `bpe.vocab` derived from
`tokens.txt`, written beside the model. Beam width is 2 on the GPU and 4 on the CPU
(`BeamWidthFor`).

Glossary terms the model's tokenizer can't spell (e.g. `C#`, accented or non-Latin text) are
skipped. The glossary costs far more on the GPU than the CPU, since beam search makes many small
decoder calls: on 8 synthetic clips with the real glossary (Dec 2026), GPU beam 4 took a median
3.6 s, beam 2 1.6 s and beam 1 0.9 s, at 5.9%, 5.9% and 9.9% WER (greedy: 0.14 s, 11.2%), against
1.5 s at beam 4 on the CPU. Hence 2 on the GPU. Running the encoder on the GPU and the beam search on
the CPU isn't possible through sherpa-onnx's API.

Whisper was removed in Dec 2026: Parakeet was faster on both CPU and GPU and matched or beat it for
accuracy (`spikes/AsrBench/FINDINGS.md` on the `spike/asr-models` branch). Old Whisper models
(`ggml-*.bin`) are left in `%LOCALAPPDATA%\Wafl\models` for users to delete by hand.

## GPU runtime

The NuGet package's natives beside the exe are CPU-only. On an NVIDIA machine (`NvidiaGpu`, which
runs `nvidia-smi`), Settings offers the GPU runtime (`GpuSupport` tracks the offer and download;
`GpuRuntimeDownloader` does it). It's downloaded from the publishers, each archive checked against
a pinned size and SHA-256, assembled in a `.partial` folder and moved into place only when
complete, in `%LOCALAPPDATA%\Wafl\gpu-runtime\<GpuRuntime.Build>\`:

- the CUDA 13 runtime and cuBLAS (`cudart64_13.dll`, `cublas64_13.dll`, `cublasLt64_13.dll`);
- cuDNN 9 (`cudnn*64_9.dll`);
- sherpa-onnx's CUDA build of the **same version** as the NuGet package: `onnxruntime.dll`,
  `onnxruntime_providers_cuda.dll`, `onnxruntime_providers_shared.dll` and `sherpa-onnx-c-api.dll`.
  That build runs the CPU model too. Bump `GpuRuntime.Build` and the pins in
  `GpuRuntimeDownloader.Archives` with the package; a new build's download removes the old one.

It lives outside the install folder so an app update (which replaces that folder) keeps it.
`GpuRuntime.Activate`, first thing at startup, loads it: `SetDllDirectory` to the runtime folder,
`NativeLibrary.Load` of its `sherpa-onnx-c-api.dll` by full path (so its `onnxruntime.dll` resolves
from the same folder, not the CPU one beside the exe), and a `DllImport` resolver on the sherpa-onnx
assembly that returns that handle. It must run before anything calls sherpa-onnx: a bound native
library stays bound for the process. A runtime downloaded mid-run takes effect after the restart
Settings offers ("Restart now", which also switches the saved model to the GPU one; every save
stores the chosen model explicitly). If loading fails, the error is logged and the CPU model is used.

`install.ps1` doesn't download the runtime; it only reports whether one is there. `<IncludeNativeLibrariesForSelfExtract>false</IncludeNativeLibrariesForSelfExtract>`
still keeps the CPU natives beside the exe as plain files.

The GPU model is configured with a CUDA options file the app writes beside it
(`cuda-options.txt`, passed as sherpa-onnx's `cuda:<path>` provider string); see the gotcha about
`cudnn_conv1d_pad_to_nc1d` above. Long clips can fill the card's memory: in the benchmark a 16 GB
card reached 15.9 GB and some 120 s clips took 4–10 s instead of ~1 s.
`arena_extend_strategy=kSameAsRequested` (also in `CudaOptions`) reduced it but didn't remove it;
nothing was seen at 60 s, and hold-to-talk dictations rarely pass 30 s.

## Sync server

`src/Wafl.Sync` is a small ASP.NET Core minimal API (`SyncServer`) for keeping an account's glossary
and replacements on a server: GitHub sign-in, and one words document per account with a version.
The app's side is `src/Wafl/Sync` (see Syncing in the app).

- **Signing in.** The app listens on a loopback port and opens `GET /signin?port=<n>&state=<s>` in
  the browser; the server remembers the port and state and sends the browser to GitHub (an OAuth app
  with no scopes: only the user's id and login are read). GitHub calls back to `GET /signin-github`,
  which creates the account on first sign-in and redirects to
  `http://127.0.0.1:<port>/callback?code=…&state=…`, or `error=denied` (declined on GitHub),
  `error=github` (GitHub refused the code) or `error=full` (the user cap). The app swaps the one-time
  code for its token at `POST /signin/token` (`{"code"}` → `{"token", "login"}`), so the token never
  sits in the browser's history. Sign-ins in progress live in memory (`SignInFlow`: 10 minutes to
  finish on GitHub, 2 to collect the code, each usable once).
- **Words.** `GET /words` returns the document as stored, with its version as the ETag (`"3"`), or
  204 with `"0"` when nothing's been uploaded. `PUT /words` needs `If-Match` with the version it was
  based on (428 without, 412 with the current ETag when it's stale), and a body `WordsEnvelope.Read`
  accepts (400) within `WordsEnvelope.MaxBytes`, 384 KB (413). The words are encrypted on the PC (see
  Encryption below), so the server can't read or validate them beyond the envelope's shape: it stores
  what it's sent, and all merging happens in the app. Plain words documents, as Wafl 0.5.0 uploaded
  them, are refused; one already stored is still returned by `GET`.
- **Account.** `POST /signout` revokes the token it's called with; `DELETE /account` deletes the user,
  their words and every PC's token. `GET /health` checks the database.
- **Storage.** Postgres, behind `ISyncStore`: `PostgresSyncStore` is plain Npgsql (three tables don't
  need EF Core), creating its tables on startup if they aren't there. `users` (GitHub id, unique, and
  login; created and last-seen times), `tokens` (SHA-256 of each token) and `words` (document and
  version), deleting with the user. No email address or GitHub token is kept. An upload is one
  `UPDATE … WHERE version = $n` (or an insert that does nothing on conflict), so of two based on the
  same version only one lands; first sign-ins take an advisory lock so two at once can't both get
  under the user cap.
- **Limits.** `Sync:UserCap` accounts (default 100; sign-up is refused past it, existing accounts
  sign in as before); 30 requests to the sign-in endpoints per address and 30 uploads per token, per
  10 minutes.
- **Settings.** The `Wafl` connection string, `GitHub:ClientId` and `GitHub:ClientSecret` (all
  required) and `Sync:UserCap`; as environment variables, `ConnectionStrings__Wafl`,
  `GitHub__ClientId` and so on.

**Running it locally:** `dotnet run --project src/Wafl.Sync` listens on `http://localhost:5199`. The
Development settings point it at a `wafl_dev` database on a local Postgres as `wafl_user`; create
them, and put the password in user secrets (`dotnet user-secrets set ConnectionStrings:Wafl
"Host=localhost;Database=wafl_dev;Username=wafl_user;Password=…"` in `src/Wafl.Sync`). Signing in
needs a GitHub OAuth app of its own with callback `http://localhost:5199/signin-github`; its id and
secret go in user secrets too (`GitHub:ClientId`, `GitHub:ClientSecret`).

**Tests** host the server in memory (`SyncServerHost`) on `MemorySyncStore`, with a fake GitHub and
clock, so `dotnet test` needs no database. `SyncStoreContract` holds both stores to the same
behaviour, concurrent sign-ups and uploads included; its Postgres run is skipped unless
`WAFL_SYNC_TEST_POSTGRES` holds a connection string (each test works in a schema of its own and
drops it). Run it after changing `PostgresSyncStore`.

### Encryption

The words are encrypted end to end, so whoever runs the server (or breaks into it, or gets a backup)
can't read them; replacements work as text expanders, so they can hold email addresses and phone
numbers. What's uploaded is a `WordsEnvelope`, JSON with base64 fields:
`{ v: 1, kdf: "argon2id", memoryKiB, iterations, parallelism, salt, nonce, ciphertext }`.

- **The key** comes from the account's passphrase (trimmed, NFC) through Argon2id
  (`WordsCipher.DeriveKey`), with a random 16-byte salt per account, made when the passphrase is chosen
  and kept until it's changed. `KdfSettings.Default` is 128 MiB, 3 passes, 1 lane: 0.95 s on a Ryzen 7
  5800X3D in Dec 2026 (64 MiB took 0.44 s). Memory-hardness is what slows GPU guessing against a
  stolen database, and it runs once per PC, so it can be slow. The settings travel in each envelope,
  so they can be raised later without breaking old ones; `KdfSettings.InBounds` (8–512 MiB, ≤10
  passes, ≤8 lanes) keeps a hostile envelope from making a PC exhaust its memory.
- **Each upload** is AES-256-GCM with a new 12-byte nonce; `ciphertext` is the encrypted words
  document followed by the 16-byte tag. The version, settings and salt are the associated data, so
  they can't be altered. A wrong passphrase is simply a tag that doesn't verify; there's no separate
  check value. The server can't see the size of the words inside, so the app refuses to upload more
  than `WordsDocument.MaxBytes` itself.
- **The key is kept on each PC** in `sync.json` (DPAPI, like the token), with its salt and settings,
  so the passphrase is typed once per PC. Signing out deletes it with the rest of the file.
- **No recovery key:** every PC keeps a full copy of the words, so **Forgot it?** (replacing the
  account's words with this PC's under a new passphrase) covers a lost passphrase.
- **Suggest one** is four words from the EFF long word list (7,776 words, about 51 bits), embedded as
  `Sync/PassphraseWords.txt` and picked with `RandomNumberGenerator` (`PassphraseSuggestion`). New
  passphrases need 12 characters and nothing else: length is what matters.

### Syncing in the app

`Sync/WordsSync` keeps the glossary and replacements in step with the account; `App` creates it at
startup, and `Words/WordsService` is its `IWordsHost` (the words as saved, and applying new ones: saved
to the stores and applied as a Save is, with an open Settings window shown them through
`ShowSyncedWords`). The server
holds the truth and `glossary.json` / `replacements.json` are its cache.

- **State.** `SyncStateStore` keeps `%APPDATA%\Wafl\sync\sync.json`: the server, login, token
  (DPAPI, CurrentUser), the version the local words were last in step with (0 before the first sync
  after signing in), `Dirty` (changes here the server hasn't had, so an offline Save is uploaded later)
  and the last sync time, and the passphrase's key (`WordsKey`, DPAPI) with its salt and settings, or
  none until the passphrase is chosen or entered here (a 0.5.0 file has none). Signed in or not is
  whether that file loads. A file that won't decrypt counts as signed out. Only the official
  origin is accepted. The client discards legacy custom accounts before unprotecting credentials
  and leaves both local word lists in place.
- **Transport.** `SyncClient.Origin` is shared by browser sign-in and all API calls. The API client
  disables redirects and caps responses at 4 KiB for sign-in and `WordsEnvelope.MaxBytes` for words,
  with one 30-second deadline for headers and body. Other responses need only headers.
- **When.** At startup and every 15 minutes (a `TimeProvider` timer), when Settings opens, and after a
  Save that changed the words (`WordsSavedAsync` sets `Dirty` first), all through `AutoSyncAsync`, which
  does nothing while the **Sync automatically** setting (`AppSettings.SyncAutomatically`, live) is off.
  `App` passes the setting to `WordsSync.SetAutomatic` at startup and after each Save, before the
  Save's words are synced; turning it back on syncs at once. **Sync now** calls `SyncAsync` whatever
  the setting; signing in and the passphrase panel sync either way too, being things the user did. `SyncStatus.Syncing` and `Pending`
  (`Dirty`) let the tab say "Syncing…" and that changes are waiting for Sync now. Syncs run one at a time behind a
  semaphore, off the UI thread; `WordsService` applies what they bring on the dispatcher, so a sync can't
  interleave with a Save.
- **Waiting for the passphrase.** Each sync opens what `GET` returned (`Open`). Without a key, it
  stops with `PassphraseNeed.Choose` (an empty account) or `PassphraseNeed.Enter`
  (an envelope), and nothing is uploaded until the Sync tab's passphrase panel calls
  `ChoosePassphraseAsync` or `EnterPassphraseAsync`; saves meanwhile only set `Dirty`. An envelope the
  key doesn't open (another salt: the passphrase was changed or reset on another PC) makes it forget
  the key and ask for the passphrase again. Entering it sets `Dirty`, so words only this PC has are
  merged back in after a Forgot it? elsewhere; the cost is that after a plain Change passphrase… a word
  deleted on the changing PC can come back, as after any conflict. Plaintext documents are rejected
  before any merge or upload.
- **Changing and resetting.** `ChangePassphraseAsync` derives a key with a new salt and runs a sync
  that decrypts with the old key, merges as usual and always uploads under the new one, which becomes
  this PC's key only once the upload lands. `ResetPassphraseAsync` (Forgot it?) can't read the
  account's words, so it uploads this PC's under the new key on whatever version is there, without
  merging.
- **One sync** (`SyncOnceAsync`): fetch the words and version. Not dirty and a newer version: it
  replaces the local words. Otherwise this PC's words are uploaded with `If-Match` on the version
  they're based on, after merging with the server's when the server has moved on: `WordsDocument.Compare`
  and `Merge`, additions from both kept, this PC's replacement winning, except on the first sync
  after signing in, where the account's wins. Nothing is uploaded when the result is what the server
  already has. A 412 (another PC uploaded in between) goes round again, up to 3 times. On the same
  version, local words that differ from the server's are uploaded even without `Dirty`, which covers a
  Save just before a restart that never got to write it.
- **Conflicts merge without asking**, and the Sync tab says so. Handing the merged words back to
  the form for another Save doesn't work: Save closes the window before the upload answers, and pulls
  and offline Saves have no form at all. The cost: a deletion on one PC can come back after a
  conflict, which needs edits on two PCs between syncs.
- **Words arriving while Settings is open.** If the Words lists are untouched since the window opened
  (or last updated), they show the new words; otherwise the edits stay and Save keeps what arrived
  alongside them (`WordsSync.Reconcile`, the form's replacement winning).
- **Failures** (offline, server errors, a file that won't save) are logged and shown on the Sync line,
  with no balloon; the next sync retries. A 401 means the account was deleted or this PC signed out
  elsewhere: the state is forgotten and the Sync tab says why. Sign out revokes the token (forgetting it
  here even if the server can't be reached); Delete my account needs the server, and signs out after.
- **Signing in** (`LoopbackSignIn`, glue over `HttpListener`): a random `127.0.0.1` port, found by
  binding a `TcpListener` to port 0, and a random state; the browser opens the server's `/signin`, and
  the first `/callback` with the right state (`SignInCallback.Parse`) ends it, with a short page telling
  the user to go back to Wafl. It gives up after 10 minutes, as the server does. Non-admin users can
  listen on `127.0.0.1` without a URL reservation.
- **Tests.** `WordsSync` runs against `FakeSyncApi` and `FakeWordsHost` (`tests/Wafl.Tests/Sync`),
  with the cheapest Argon2 settings allowed (`FakeSyncApi.Cheap`, 8 MiB and 1 pass) so each key takes
  milliseconds; the fake keeps the document as uploaded and opens it with `FakeSyncApi.Passphrase`.
  The server's tests upload envelopes made by `Envelopes.Of`.
  `SyncClient` (`Sync/SyncApi.cs`) is also compiled into `Wafl.Sync.Tests` and run against the server
  in memory (`AppClientTests`), so the client and server can't drift apart on the wire.

### Hosting

It runs at `https://wafl.fotm.io` on the Hetzner box that hosts FotM.IO, in the same Docker Compose
project (`~/fotmio`) behind its Caddy, which terminates TLS, with its data in a `wafl` database
(role `wafl_user`) on the `postgres` service FotM.IO and bishop.homes share. `deploy/` has the pieces
set up by hand there: the compose service (`wafl-sync`, no published ports) with how to create the
database, the Caddy site block, and the line `deploy-from-ci.sh` needs. That script is kept in
bishop.homes' `deploy/`. The server trusts Caddy's `X-Forwarded-*` headers from any address (Caddy
is the only way in), so the OAuth redirect URI is `https` and the rate limits see real addresses.

- **Secrets** in `~/fotmio/.env`: `WAFL_DB_PASSWORD`, and the GitHub OAuth app's
  `WAFL_GITHUB_CLIENT_ID` / `WAFL_GITHUB_CLIENT_SECRET` (callback `https://wafl.fotm.io/signin-github`).
- **Plain words** have been refused since `sync-v2` (Dec 2026, with Wafl 0.6.0); every stored
  document is an envelope.
- **To deploy,** push a `sync-v*` tag (`git tag -a sync-v1 -m "Wafl sync 1"`, `git push Wafl sync-v1`).
  `.github/workflows/sync.yml` runs the server's tests, pushes `ghcr.io/johnreid-dev/wafl-sync` (tagged
  `latest` and the number) and runs the deploy over SSH with the repository's `SSH_PRIVATE_KEY`, a key
  restricted on the server to `deploy-from-ci.sh wafl`, which pulls the image and restarts only
  `wafl-sync`. `SSH_KNOWN_HOSTS`, `SSH_USER` and `SSH_HOST` as in FotM.IO. App releases (`v*` tags)
  don't deploy the server.
- **Removing a user by hand:** `docker compose exec postgres psql -U wafl_user -d wafl -c "DELETE
  FROM users WHERE github_login = 'someone'"` takes their tokens and words too.
- **Backups:** bishop.homes' `backup-databases.sh` dumps every database in the shared Postgres
  nightly, `wafl` included.
