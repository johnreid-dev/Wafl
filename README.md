<p align="center"><img src="docs/header.svg" alt="Wafl: local push-to-talk dictation for Windows" width="100%"></p>

# Wafl

Local, offline push-to-talk dictation for Windows. Hold a key or mouse button, speak, and your
words are transcribed on your PC and pasted into whatever app has focus. It runs in the system
tray and starts with Windows.

No audio ever leaves your machine: transcription runs locally with NVIDIA's Parakeet speech model,
on the CPU or an NVIDIA graphics card. If you choose to, you can sign in to keep your glossary and
replacements the same on each PC you use; that's the only thing Wafl ever sends anywhere, and only once
you've signed in.

## Install

1. Download **`Wafl.App-win-Setup.exe`** from the
   [latest release](https://github.com/johnreid-dev/Wafl/releases/latest).
2. Run it. It isn't code-signed, so Windows SmartScreen warns the first time: choose
   **More info → Run anyway**.

It installs for your user only, with no admin rights needed, into `%LOCALAPPDATA%\Wafl.App\`, and
adds a Start menu entry. Wafl then starts in the tray and downloads its speech model (660 MB) the
first time; the tray icon shows the progress.

**You need** 64-bit Windows 10 or 11. A graphics card is **not** needed: the speech model runs on
any CPU. With an NVIDIA card it can run several times faster; see [GPU support](#gpu-support).

### Updates

Wafl checks for a new version shortly after it starts and once a day, and downloads it in the
background. When one is ready the tray menu offers **Restart to update to …**; otherwise it
installs the next time Wafl starts. **Check for updates** in the tray menu checks straight away,
and Settings can turn the automatic check off. What's new in each version is in
[CHANGELOG.md](CHANGELOG.md) and on its release page.

### Uninstall

Uninstall **Wafl** from **Settings → Apps → Installed apps** in Windows. Your settings, glossary,
replacements, speech models and logs are kept, in case you reinstall; to remove them too, delete
`%APPDATA%\Wafl` and `%LOCALAPPDATA%\Wafl`.

## GPU support

On a PC with an NVIDIA graphics card, **Settings → Speech model** offers **Download GPU support**:
a one-off 2.2 GB download of NVIDIA's CUDA runtime and cuDNN, and the GPU build of the speech
engine, each fetched from its publisher and checked before it's used. It downloads in the
background, showing its speed and time left, then **Installing** while it unpacks each part
(closing Settings doesn't stop it). Once it's ready, **Restart now** (or **Save & restart**, which
also keeps any other changes in the window) switches to the GPU model, which downloads its own
2.5 GB on first start.

GPU support is kept when Wafl updates. If it ever fails to load, Wafl says so in its log and
carries on with the CPU model.

## How it works

1. **Hold** the push-to-talk key (Right Windows key by default) or a mouse button
   (Mouse Button 4/5 or middle).
2. **Speak.** Wafl records while you hold it, from the Windows default microphone or the one
   chosen in Settings.
3. **Let go.** The speech model transcribes the clip, biased toward the spellings in your
   [glossary](#glossary), and your [replacements](#replacements) fix any words it always gets wrong.
4. **It's pasted** into the app you're typing in. Wafl restores your clipboard afterwards,
   even if it was empty. If you copy something else in the meantime, Wafl leaves it alone.
   Other apps can read the transcript while it's on the clipboard, but Wafl keeps it out of
   Windows clipboard history (Win+V) and cloud clipboard sync. In terminals or when Wafl
   can't read your clipboard, it types the text instead.

If the speech model leaves off the final punctuation, Wafl adds a question mark for common
question openings such as “Can you” or “How many do we”, even after another sentence.
Otherwise it adds a full stop. Wafl keeps punctuation the model already supplied.

Prefer to let go while you speak? In **Settings → General**, turn on **Press once to start dictation and again to stop**
and choose **Save & restart**. Press your key or mouse button once to start recording, then press it
again to transcribe and paste.

Dictating again into the same window within a minute, without typing or clicking in between,
continues the previous dictation: a space is added so the sentences don't run together. (Wafl
only watches the kind of input you dictate with, so with a key it doesn't see clicks, and with a
mouse button it doesn't see typing.)

If a paste lands in the wrong window, **Win+Alt+V** pastes the last transcript again wherever the
focus now is (configurable in Settings). To copy it, choose **History…** from the tray and click
**Copy** on the first entry.

Changed your mind? Press **Esc** while recording to discard it. Nothing is transcribed or pasted,
and Esc doesn't reach the app you're in. This works in both modes.

If Wafl hasn't heard anything 2 seconds into a recording, the recording indicator turns grey and
says **Can't hear you. Mic muted?** beside the pointer, so you find out while you're still talking
rather than at the end. It goes back to normal as soon as you're heard. (With the indicator turned
off, a notification says so instead.) Once you've started talking, pauses don't set it off. A
silent recording is never pasted; one too short to have shown the warning (a muted "yes") gets a
notification saying Wafl didn't hear anything instead.

Wafl ignores recordings shorter than the minimum length. When you press once to start, the length is
measured between presses, and a second press within a fifth of a second of letting go is ignored,
because worn mouse buttons can register one click as two. Recording stops automatically at 5
minutes. What you said is still transcribed, and a notification says so. If you press to stop within
2 seconds of that, Wafl ignores the press rather than starting a new recording.

## Tray menu

Everything is driven from the tray icon's right-click menu, top to bottom:

- **Wafl and its version**, with what the speech model is doing underneath: loading, downloading
  (with progress), ready on the CPU or the NVIDIA GPU, or failed.
- **History…** opens the **History** tab in Settings, with your latest dictation first.
- **Add replacement…**: open Settings on the **Words** tab with your last dictation's words, to
  click the one Wafl got wrong into a new [replacement](#replacements). Greyed out when history is empty.
- **Use Glossary**: switch the [glossary](#glossary) on or off, straight away.
- **Use Replacements**: switch the [replacements](#replacements) on or off, from the next dictation.
- **Discord Mode**: toggle the casual style for Discord (see [Discord Mode](#discord-mode)).
- **Settings…**: open the settings window.
- **Check for updates**: check for a new version now. Once one has downloaded it reads
  **Restart to update to …**.
- **Troubleshooting ▸ Verbose logging**: log in more detail until Wafl restarts. Detailed logs
  include what you dictated; normal logs never do.
- **Troubleshooting ▸ Open logs folder**: open the logs folder in Explorer.
- **Quit**: exit Wafl.

The icon shows what's happening. When idle it's Wafl's mark, a "w" with its last arm lifted off in
green, drawn to suit a light or dark taskbar. Recording, transcribing and downloading are
animated.

## Settings

Open **Settings…** from the tray menu. You can resize the window, and each tab scrolls when it
doesn't all fit. The four tabs are **General**, **Words**, **History** and **Sync**.
The microphone, sounds, clip saving, update checks, history preference, everything on the Words tab and **Sync
automatically** apply when you save, without a restart; for anything else the Save button reads
**Save & restart** and relaunches Wafl. Everything else on the Sync tab (signing in, **Sync now**,
the passphrase) happens at once, without Save. **Status** shows what
the running model loaded on.

**General**

| Setting | Default | What it does |
|---|---|---|
| **Push-to-talk** / **Key** | Right Windows key | The key, or mouse button (Mouse Button 4, Mouse Button 5 or middle), you use to dictate |
| **Press once to start dictation and again to stop** | Off | Turn this on to dictate without holding down your key or mouse button |
| **Microphone** | System default | The input to record from. Saved by name, so it's picked again when reconnected; while it's missing, the default is used |
| **Paste last** | Win+Alt+V | Shortcut that pastes the last transcript again. Needs at least one of Ctrl, Alt, Shift or Win; clear it to turn it off. If another app already uses it, a notification says so |
| **Show recording indicator near the pointer** | On | A pulsing dot beside the pointer while recording and transcribing |
| **Play a sound when recording starts and stops** | On | Windows' own *Speech On* and *Speech Off* sounds. On speakers, the microphone may catch the start sound |
| **Model** | The GPU model once GPU support is downloaded, otherwise the CPU model | The speech model; see [Models](#models) |
| **Start Wafl when I sign in to Windows** (Startup & updates) | On | Starts Wafl in the tray when you sign in |
| **Check for updates automatically** (Startup & updates) | On | Checks GitHub for a new version shortly after starting and once a day. The only network use besides downloading the speech model and GPU support, and syncing your words once you've signed in |
| **Ignore taps under** (Advanced) | 300 ms | Recordings shorter than this are ignored |
| **CPU threads** (Advanced) | Auto | How many CPU threads the model uses. Auto picks the performance cores on Intel's hybrid CPUs |
| **Save my dictation clips for benchmarking** (Advanced) | Off | Keeps the audio and transcript of everything you dictate, on this PC only, for testing speech models against real dictation. The oldest clips are removed past 500 MB. **Delete saved clips** removes them all |

**Words**

| Setting | Default | What it does |
|---|---|---|
| **Replacements** / **Use replacements** | `C sharp` → `C#`; on | Words to change after transcription; see [Replacements](#replacements) |
| **Suggestions** / **Suggest replacements** | On | Suggests replacements for words Wafl keeps being unsure of; see [Suggested replacements](#suggested-replacements). **Forget unsure words** deletes what it has counted |
| **Glossary** / **Use glossary** | A set of common .NET terms; on | Terms to spell your way, one per line; see [Glossary](#glossary) |

**Use glossary** and **Use replacements** are the same switches as **Use Glossary** and **Use
Replacements** in the tray menu: change either and the other follows. Discord Mode is switched
from the tray menu only. All of them are remembered.

**History**

**Keep the last 20 dictations** is on by default. Each entry shows when you dictated it.
History stays in memory on this PC until you quit or restart Wafl. It isn't saved or synced.
Turn the option off and click **Save** to discard older entries and keep only the latest one
for **Paste last**, **Copy** and **Add replacement…**.

- **Copy** puts the formatted text on the clipboard until you copy something else. Wafl keeps
  it out of Windows clipboard history and cloud clipboard sync.
- **Add replacement…** opens **Words** with the original words Wafl heard for that entry.
- **Delete** removes an entry straight away. **Clear history** removes them all, including
  the one used by **Paste last**. Neither action removes saved benchmarking clips or logs.

**Sync**

| Setting | Default | What it does |
|---|---|---|
| **Sign in with GitHub** | Signed out | Keeps your glossary and replacements the same on every PC signed in to your account; see [Syncing your words](#syncing-your-words). |
| **Sync automatically** (once signed in) | On | Syncs when Wafl starts, every 15 minutes, when you open Settings and when you save. Off, this PC syncs only when you click **Sync now**. Each PC has its own |
| **Sync now** (once signed in) | | Sends this PC's changes to your account and fetches your other PCs' straight away |

### Models

Both are NVIDIA's Parakeet Unified 0.6B (English), prepared two ways. Pick one in Settings; it
downloads the first time it's used.

| Model | Runs on | Download | Short sentence | 60 s of speech |
|---|---|---|---|---|
| Parakeet Unified — NVIDIA GPU | An NVIDIA card, once [GPU support](#gpu-support) is downloaded | 2.5 GB | ~0.14 s | ~0.6 s |
| Parakeet Unified — CPU | Any PC | 660 MB | ~0.4 s | ~3.8 s |

Times are without the glossary, on an RTX 4080 and 8 CPU threads; accuracy is the same. The GPU
model uses about 4 GB of the card's memory while Wafl runs.

### Glossary

The glossary steers the model toward words it would otherwise spell wrongly, such as product names
and jargon. It starts with common .NET terms (.NET, MediatR, EF Core and so on), and you edit it in
Settings (**Words** tab), one term per line. **Use glossary** there, or **Use Glossary** in the tray
menu, switches it on and off; either change takes a few seconds to apply, and dictation keeps
working meanwhile.

The glossary slows transcription, more so the longer you speak and far more on the GPU: 60 seconds
of speech takes ~11 s instead of ~4 s on the CPU, and ~12 s instead of ~0.6 s on the GPU. A
sentence at a time it's barely noticeable (about 1.5 s for an 8-second sentence); for long
dictation, turn it off. Terms with characters the model can't write (such as `C#`, or accented
letters) are skipped; a [replacement](#replacements) can do those instead.

### Replacements

Replacements fix words the speech model always gets wrong the same way: for each one, a word or
phrase as Wafl writes it (**Replace**) and what to write instead (**With**). For example `waffle` →
`Wafl`, or `C sharp` → `C#`. Edit them on the **Words** tab in Settings: **+ Add replacement** adds
a row, ✕ removes one, and a row with either side empty is ignored.

The quickest way to add one is straight after Wafl gets a word wrong: choose **Add replacement…**
from the tray menu. The **Words** tab opens with the words of your last dictation, as Wafl wrote
them before any replacements. Click the wrong word and it goes into **Replace**, with the cursor in
**With** to type what you meant. For a phrase, click the words after it too: clicking "new" then
"get" makes `new get`, ready to become `NuGet`. Then **Save**.

They're applied to the text after transcription, so unlike the glossary they cost no time and can
write anything, including characters like `#`. Matching is on whole words and ignores case:
`waffle` changes "Waffle." but not "waffles". When two replacements could apply at the same place,
the longer one wins. Replacements apply before Discord Mode, so in Discord their output is
lowercased too.

Tick **Join** to remove the spaces either side of the replaced word: with `slash` → `/`, "GPU slash
CPU" becomes "GPU/CPU" rather than "GPU / CPU". Only the spaces right next to it go, and a
dictation that starts with it joins straight onto the one before. **Join** ticks itself when
**With** is only symbols that usually go between words without spaces (`/ \ . @ _ -`); untick it
to keep the spaces, for a dash for example.

The two work well together. The glossary is best for a word the model hears in many different
ways; replacements for one it gets wrong the same way every time, for anything the glossary can't
spell, and when you keep the glossary off for speed. Be careful with a replacement for an everyday
word: `waffle` → `Wafl` also changes a breakfast waffle.

**Use replacements** in Settings, or **Use Replacements** in the tray menu, switches them on and off
from the next dictation.

#### Suggested replacements

Wafl also notices words it keeps getting wrong, so you don't have to. The speech model knows how
sure it is of each word it writes. When it's been unsure of a word in two or more dictations, and in
at least half the times you've said it, Wafl suggests a replacement for it under **Suggestions** on
the **Words** tab, with a notification the first time. It's usually a name or a piece of jargon
the model spells its own way, like `UberP` for `uber-p`. Words in the Windows dictionary aren't
suggested, and nor are single letters or words your replacements or glossary already cover.

**Add** puts the word in a new replacement with the cursor in **With**: type what you meant, then
**Save**. **Dismiss** means it's never suggested again.

This happens after your text has been pasted, so dictation is no slower. Wafl keeps only the words
the model was unsure of and how often, never what you said, on this PC in
`%LOCALAPPDATA%\Wafl\suggestions\`. **Suggest replacements** switches it off, and **Forget unsure
words** deletes everything it has counted, dismissed words included.

### Syncing your words

To keep your glossary and replacements the same on every PC you use, click **Sign in with GitHub**
on the **Sync** tab in Settings. Your browser opens; once you've approved it on GitHub, it hands
back to Wafl and the tab says who you're signed in as. Do the same on each PC. Without signing in,
you can copy `glossary.json` and `replacements.json` to the other PC by hand instead (see
[Where Wafl keeps things](#where-wafl-keeps-things)), with Wafl closed there.

**Your passphrase.** Your words are encrypted on your PC with a passphrase before they're sent, so
nobody can read them on the server, whoever runs it included. The first time you sign in, Wafl asks
you to **choose a passphrase**: type it twice, at least 12 characters. **Suggest one** fills in four
random words, with **Copy** beside them so you can keep them somewhere safe. On each other PC, Wafl
asks you to **enter** it once after signing in. A wrong one says so and lets you try again. After
that, Wafl remembers it on that PC, so you won't be asked again. Until a PC has it, its Sync tab
says **Waiting for your passphrase** and that PC doesn't sync.

Wafl can't recover a forgotten passphrase, but every PC keeps its own copy of your words. **Forgot
it?** (when you're asked to enter it) replaces the words in your account with this PC's, under a new
passphrase. Words only another PC had come back once you enter the new passphrase on it. **Change
passphrase…** picks a new one while you still know the old one; your other PCs then ask for the new
one.

The first time a PC signs in, its words are put together with the ones already in your account: terms
and replacements from both are kept, and where both have a replacement for the same words with a
different fix, the account's is kept. An account with nothing in it yet gets this PC's words.

From then on, **Save** on the Words tab sends your changes to the account, and Wafl fetches changes
made on your other PCs when it starts, when you open Settings and every 15 minutes, applying them
straight away (no restart). Wafl keeps working offline: changes saved then are sent the next time it
can reach the server. **Sync now** syncs straight away. Turn off **Sync automatically** and this PC
syncs only when you click **Sync now**: what you save waits until then, and the Sync tab says so.
Saving with it turned back on syncs at once. If two PCs changed the words before either synced, the two are put together:
additions from both are kept, and on a replacement both changed, the PC syncing last keeps its own. A
term or replacement deleted on one PC can come back that way.

What's synced is the glossary and the replacements. **Use glossary**, **Use replacements**,
suggestions and every other setting stay per PC.

**Sign out** stops syncing on this PC; your words stay on it. **Delete my account…** deletes your
account and the words kept in it on the server, and signs out every PC; the words on each PC stay.

The server keeps only your GitHub user id and user name, and your glossary and replacements encrypted
so that only your passphrase opens them. Wafl never sees your GitHub password or email address. If a problem stops a sync (no connection, say), the
Sync tab says so and Wafl tries again later (or when you click **Sync now**, with **Sync
automatically** off).

Wafl syncs only with wafl.fotm.io and accepts only encrypted words. If you used a different
server, updating signs you out on this PC. Your words stay on the PC. Sign in again if you'd
like to sync them with Wafl.

### Discord Mode

Discord is a lowercase, punctuation-light place, and perfectly punctuated sentences read stiffly
there. **Discord Mode** rewrites each dictation to suit: everything is lowercased and a single full
stop at the very end is dropped. Punctuation inside the message is kept, so several sentences stay
readable and numbers like `3.5` survive, and `?` and `!` are left alone since they carry tone.

It only applies while the Discord app (stable, Canary or PTB) is the window you're typing in, so
leaving it on is harmless everywhere else. It doesn't apply to Discord in a browser.

## Where Wafl keeps things

| What | Where |
|---|---|
| Settings | `%APPDATA%\Wafl\settings\settings.json` |
| Glossary | `%APPDATA%\Wafl\glossary\glossary.json` |
| Replacements | `%APPDATA%\Wafl\replacements\replacements.json` |
| The account this PC is signed in to, for syncing (its sign-in and your passphrase's key encrypted for your Windows user) | `%APPDATA%\Wafl\sync\sync.json` |
| Speech models | `%LOCALAPPDATA%\Wafl\models\` |
| Logs (daily, 14 days kept) | `%LOCALAPPDATA%\Wafl\logs\` |
| GPU support (once downloaded) | `%LOCALAPPDATA%\Wafl\gpu-runtime\` |
| Saved dictation clips (only when turned on) | `%LOCALAPPDATA%\Wafl\clips\` |
| Words Wafl was unsure of, for suggested replacements | `%LOCALAPPDATA%\Wafl\suggestions\unsure-words.json` |
| The app itself | `%LOCALAPPDATA%\Wafl.App\` |

## Building from source

Wafl is a .NET 10 WPF app. Building it, the development workflow, the architecture and the release
process are in [`CONTEXT.md`](./CONTEXT.md).

## License

Wafl is open source under the [MIT License](./LICENSE).

It bundles third-party components under their own licences (MIT and Apache 2.0), listed with their
notices in [`THIRD-PARTY-NOTICES.txt`](./THIRD-PARTY-NOTICES.txt), which ships beside `Wafl.exe`.
The speech models it downloads are NVIDIA's Parakeet (CC BY 4.0), in
[sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx)'s ONNX conversion; the optional GPU support is
NVIDIA's CUDA runtime, cuBLAS and cuDNN, downloaded from NVIDIA under its terms.
