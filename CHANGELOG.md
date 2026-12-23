# Changelog

What's new in each release of Wafl, written for people using it. Each version's section becomes its
GitHub release notes.

## Unreleased

- With **Press once to start dictation and again to stop** on, pressing just after a recording stops by itself no longer starts a new one.
- With the same setting on, a worn mouse button that registers one click as two no longer closes the microphone as soon as it opens, or opens it again as you stop.
- Wafl no longer adds a question mark to statements such as "What's interesting is…" or "Should you need anything, let me know", and recognises more questions, such as "Is the build broken".
- The **History** tab shows dates and times in your Windows region's format.

## 0.8.0 (19 Dec 2026)

- Wafl now adds a missing question mark to common questions, even when they end a longer dictation.
- **History…** replaces **Copy last transcription** in the tray. Copy, delete or add a replacement from any of your last 20 dictations. Wafl forgets them when it exits.
- You can now dictate without holding down a key or mouse button. In **Settings → General**, turn on **Press once to start dictation and again to stop**.

## 0.7.0 (19 Dec 2026)

- Wafl restores an empty clipboard after pasting and leaves anything you copied in the meantime alone.
- Sync now accepts only encrypted words from wafl.fotm.io. If you used a different server, Wafl
  signs you out on this PC and keeps your local words.
- Wafl limits how much data it downloads in each sync response.

## 0.6.5 (18 Dec 2026)

- Wafl now checks for updates at its new GitHub address.

## 0.6.4 (18 Dec 2026)

- The **Sync** tab has **Sync now**, to sync straight away, and **Sync automatically**: turn it off
  and that PC syncs only when you click **Sync now**.

## 0.6.3 (18 Dec 2026)

- The **Words** tab in Settings puts **Replacements** first, with **Suggestions** below them and the
  **Glossary** last.
- The **Sync** tab shows your account and when it last synced in a panel of its own, with **Change
  passphrase…** and **Sign out** beneath it. **Delete my account…** has its own section at the
  bottom, away from the everyday buttons.

## 0.6.2 (17 Dec 2026)

- Switching **Discord Mode** in the tray while Settings was open, then saving Settings, switched it
  back the next time Wafl started. It now stays as you set it.

## 0.6.1 (17 Dec 2026)

- **Sync** has its own tab in Settings, instead of sitting at the bottom of the Words tab.
- **Export…** and **Import…** are gone. Sync keeps your words the same on every PC; without signing
  in, copy `glossary.json` and `replacements.json` to the other PC by hand.
- **Start Wafl when I sign in to Windows** and **Check for updates automatically** have their own
  **Startup & updates** section on the General tab.
- The glossary box grows with your glossary instead of scrolling inside itself.

## 0.6.0 (17 Dec 2026)

- **Synced words are encrypted on your PC** before they're sent, with a passphrase only you know, so
  nobody can read them on the server, whoever runs it included. After signing in, Wafl asks you to
  choose a passphrase (**Suggest one** makes four random words), or to enter it if your account
  already has one. You type it once on each PC. **Change passphrase…** picks a new one, and
  **Forgot it?** starts again from this PC's words.
- A PC still on 0.5.0 stops syncing until it updates. Its words stay on it.

## 0.5.0 (17 Dec 2026)

- **Sync** on the Words tab: sign in with GitHub to keep your glossary and replacements the same on
  every PC you use. Changes saved on one PC reach the others within 15 minutes, or when you open
  Settings, and changes made on two PCs at once are put together. Nothing is sent anywhere until you
  sign in; **Sign out** and **Delete my account…** are in the same place.

## 0.4.0 (15 Dec 2026)

- **Join** on a replacement removes the spaces either side, so `slash` → `/` turns "GPU slash CPU"
  into "GPU/CPU". It ticks itself for symbols like `/`, `.`, `@` and `-`.
- **Export…** and **Import…** on the Words tab copy your glossary and replacements to Wafl on
  another PC. Importing lets you pick the glossary, the replacements or both, and only adds: what you
  already have is kept.
- Wafl no longer brings settings across from **Bishop Flow**, its old name. If you still have Bishop
  Flow, uninstall it before installing Wafl; your settings and glossary start fresh.

## 0.3.0 (15 Dec 2026)

- **Add replacement…** in the tray menu opens the Words tab with your last dictation's words: click
  the one Wafl got wrong to start a replacement for it.
- **Suggested replacements.** Wafl notices words it keeps being unsure of, usually names and jargon it
  spells its own way, and suggests a replacement for each on the Words tab, with one notification the
  first time. Only those words and how often are kept, on your PC, never what you said. Turn it off
  with **Suggest replacements**, or clear it with **Forget unsure words**.
- The Settings window can be resized, and each tab scrolls when it doesn't all fit.

## 0.2.1 (15 Dec 2026)

- If your microphone can't be heard 2 seconds into a recording, the indicator by the pointer turns
  grey with "Can't hear you. Mic muted?", so you find out before dictating at length.

## 0.2.0 (15 Dec 2026)

- **Replacements:** change a word Wafl always gets wrong into what you meant, such as `C sharp` →
  `C#`. They cost no time. Switch them on and off from the tray or Settings.
- Press **Esc** while holding the push-to-talk key or button to throw the recording away.
- A recording with nothing heard isn't transcribed; a notification says so.
- Settings is split into **General** and **Words** tabs.

## 0.1.2 (15 Dec 2026)

- The tray menu shows Wafl's version.

## 0.1.1 (15 Dec 2026)

- Wafl is now MIT licensed, and ships the licences of the software it includes.

## 0.1.0 (15 Dec 2026)

- First release as Wafl: local push-to-talk dictation for Windows, on the CPU or an NVIDIA GPU, with
  an installer and automatic updates.
