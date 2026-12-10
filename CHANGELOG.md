# Changelog

All notable changes to this project are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and this project
adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## [Unreleased]

## [1.4.0] — 2026-12-10

### Changed

- **All device I/O now runs on a dedicated worker thread.** The UI (and the host engine) no
  longer blocks on HID feature reports: the rhythmic 2-second GUI stutter is gone. A new
  `DeviceWorker` owns the device exclusively (one handle, serialised commands), the UI reads an
  immutable `DeviceSnapshot`, and writes/loads run as async commands whose results are applied
  back on the UI thread. The hidden two-thread device access (UI timers + host-action device
  actions) is closed by construction.
- The Battery colours tab is now driven by a clear **"Enable battery colours"** switch: with it
  off the whole tab is greyed out, with it on everything is live.

### Added

- `IRzDevice` transport interface plus a `FakeDevice` so the worker, the snapshot and the command
  queue are tested headlessly (65 logic tests).
- `--workertest` lab switch: exercises the worker + proxy against the real device.
- The profile list, names and lighting/scroll/power loads now refresh asynchronously and a
  selection generation counter drops stale results after fast profile switches.

### Fixed

- **Battery colours lost on profile cycling.** Profile 1 used to double as the default ramp, so
  its own setting was rewritten whenever another profile saved and a profile's "off" mask was
  never stored. Profiles now keep independent masks and colours, and reading a profile no longer
  pollutes the saved config.
- **Battery LED dim/bright pumping.** The unconditional 60-second re-assert was removed; the
  drift check compares the effect (not the brightness), so the firmware's own idle dimming is no
  longer fought.
- Duplicate `GetSmartReel` device read removed.
- The tray icon is only re-rendered when its inputs (battery %, charging, battery display)
  change instead of on every battery poll.
- **Edits no longer "jump back".** Background loads never repaint a mapping row the user is
  editing, and a profile change no longer reloads over unsaved rows; the lighting, host-action
  and profile-settings tabs get the same protection. The 4-second status-label repaint timer was
  removed (labels now change only on real events).
- **The battery LED no longer fades to dark.** This firmware steps a zone's brightness down after
  every write; the 1.4 code wrote the battery colour on every sleep/wake reconnect and on every
  battery-percent jitter. Battery-colour applies are now paced by the "Check every" setting and
  the reconnect force-apply was removed (the drift check restores the colour after a wake).
- **"Assign bottom profile button" now writes NEXT PROFILE to every profile, both layers.** The
  old "cycle up" assignment only covered the selected profile and this firmware runs it as a
  first↔last toggle, which stalled the chain. Each profile's button now calls the next one, so
  pressing it always advances and wraps around the whole set.
- **Profile add/delete/rename/activate update the PROFILES tab instantly** (the row, the selection
  and the banners), and the newly created/cloned profile is selected right away again.

## [1.3.1] — 2026-12-09

### Fixed

- **Battery colour came back late (up to 60 s) after the mouse woke from sleep.** The firmware
  re-applies the profile's stored lighting when the mouse leaves sleep, which wipes the
  live-layer battery colour. Rz3 trusted its own last write and only re-asserted every 60 s, so
  the battery-coloured LED sat on the profile colour for up to a minute after every wake. The
  battery tick now reads the owned LEDs every tick and repairs a difference immediately, and a
  reconnect (the sleep → wake path, and the app start) re-applies the colour before the first
  timer tick. Repairs are recorded in `rz3_host.log` as `battery colour re-applied (...)`.

## [1.3.0] — 2026-12-09

### Changed

- **The Lighting tab is split into two pages** — *Profile colour* (zone, effect, colour, presets,
  Dominant, preview) and *Battery colours* (the ramp). One long table had grown hard to read;
  everything stays inside the Lighting tab.

### Added

- **Battery colours can drive a single LED.** Three checkboxes (scroll wheel / logo / base light)
  choose which LEDs follow the battery; the others keep the profile's colour. Dominant mode and
  the dim-on-battery policy now skip exactly those zones instead of standing down completely, so
  a battery-coloured logo and a Dominant underglow can coexist.
- **Smooth gradient.** The ramp blends *Low → Medium → High* between the thresholds instead of
  jumping: on the default ramp 40 % is a real red-to-amber mix, 60 % is exactly *Medium* and
  80 % a *Medium*-to-*High* mix. A *Blend the colour smoothly* switch restores the old
  step-at-threshold behaviour. `BATTZONES` and `BATTGRAD` are stored in `rz3_rgb.json`.

## [1.2.0] — 2026-12-09

### Added

- **Battery colours.** The lighting can follow the mouse's own charge state — the same idea as
  OpenRGB's Hardware Sync, with the mouse's battery as the sensor instead of the CPU. One colour
  for *charging* (cable or dock), one for *full*, and a three-step ramp on battery
  (*high* / *medium* / *low*) with adjustable thresholds and brightness. It writes the **live
  layer only** (`slot 0`), so the profile's stored colour is never overwritten; switching the
  feature off puts that colour straight back. While it is on it owns the live LEDs: Dominant
  mode and the dim-on-battery policy step aside instead of fighting it every few seconds.
  Colours, brightness and thresholds are stored in `rz3_rgb.json` (`BATTERY`, `BATTBRIGHT`,
  `BATTTHRESH`, `BATT` lines).

## [1.1.0] — 2026-12-01

### Added

- **Lighting is per profile now.** The firmware stores one lighting record per onboard profile
  and switching profiles switches the colours — measured on the device, see
  `docs/RGB-MEKENIZMA.md`. The Lighting tab edits the selected profile (whether or not it is
  active), shows which record it is editing, and reports what the mouse read back. Previously
  every write went to profile 1, which is why lighting looked device-global and why colours
  "came back" after a profile switch.
- **Colour presets.** Twelve built-in combinations (static colours, spectrum, wave, coloured
  breathing, reactive) plus *Save colour as preset*; stored in `rz3_rgb.json`.
- **Dominant mode.** With it on, Rz3 watches the active profile's live LEDs and re-applies the
  profile's stored lighting when another RGB program (OpenRGB, Synapse, a game) changes it.
  It reacts to effect/colour changes only, so the Power tab's dimming does not fight it.
- **Live preview.** Writes the LEDs without storing anything in the profile (`slot 0`), useful
  for trying a colour before committing it.

### Fixed

- **Reactive was accepted but did nothing useful:** Rz3 sent the 6-byte form without a colour.
  The 9-byte form (`05, 00, speed, 01, r, g, b`) is now used, so "glow on click" actually works.
- **Coloured breathing** now uses the 9-byte form too; the old 6-byte write stored no colour.
- **Power-tab lighting** (dim / off on battery) wrote to profile 1 only, and "off" replaced the
  effect record with *Off*. It now writes the active profile's brightness only, so the stored
  colour survives and Dominant mode has nothing to fight.

## [1.0.2] — 2026-12-01

### Fixed

- **Clutch DPI could not be saved.** The "Clutch DPI" field in *Profile settings* was read from
  the device (so it showed the value the mouse really held, e.g. 600) but nothing ever wrote it
  back: *Apply profile settings* only wrote DPI, polling and debounce, and *Write mappings* only
  writes rows the user changed — changing the number does not touch a row, so with "Only rows I
  changed" ticked the clutch row was skipped. The number looked accepted and came back on the
  next start. The field is the clutch button's own mapping record (`class 0x02 / cmd 0x0C`,
  `outType 0x06`, data `05, x16, y16`), so *Apply* now writes that record, reads it back and only
  reports success when the device stored the new value. The field also states which record it is
  editing (`profile N, normal/Hypershift layer`) and whether that record carries an explicit DPI
  yet; a row that holds the firmware's default clutch (`06 05`) is only pinned to a number when
  the number is actually edited.

- Editing the number now marks the clutch row as changed, so *Write mappings to device* carries
  it too instead of silently writing nothing.

- The clutch field is refreshed from its own record instead of relying on the full mapping read,
  which occasionally comes back short — after a short read the field used to keep the value of
  the previously selected profile.

## [1.0.1] — 2026-11-20

### Fixed

- **A lab test could delete your host actions.** `--tabtest` flips the first configured row to
  *Disabled* to prove that choosing Disabled really clears the stored value — and on a machine
  with real actions in the table, that row was your action, not a scratch one. Running the test
  silently removed it from `rz3_host.json`. Measured on a real install where `F13 -> thispc`
  disappeared. The test now snapshots the whole table first, restores it in a `finally` block,
  and reports `user table restored=ok` in its output. No behaviour change outside the tests.

- Choosing *Disabled* still clears a row's value on purpose: that remains the documented
  behaviour, and the test still verifies it — it just no longer damages the user's own table.

## [1.0.0] — 2026-11-20

The first version intended for use by people other than the author.

### Added

- **Wireless mouse support, end to end.** Everything is driven over the mouse's own vendor HID
  control channel: no Razer driver, no Razer service, no administrator rights.
- **Profiles** — list, activate, create, clone, rename, delete up to 5 onboard profiles;
  save/load a profile to a file; reset to Razer factory defaults.
- **Button mapping** — 13 physical inputs, per profile, in two independent layers (normal and
  Hypershift), to keyboard keys with modifiers, mouse buttons, DPI actions, profile switching,
  media keys, lighting toggles, side scroll or scroll-mode switching. Written into the mouse's
  firmware, so mappings keep working with Rz3 closed and on other computers.
- **Windows shortcut presets** — 26 Windows shortcuts (`Win+D`, `Alt+Tab`, `Ctrl+Shift+Esc`, …)
  emitted by the mouse itself, requiring no software to be running.
- **Host actions** — the layer for everything the firmware cannot do: key sequences with delays,
  typed text, held keys, turbo, toggles, launching programs/documents/URLs, 23 Windows commands.
  Driven by `F13`…`F24` trigger keys the firmware emits per button.
- **Per-profile settings** — DPI stages, DPI-clutch value, polling rate.
- **Device-wide settings** — scroll feel (tactile / free-spin / micro), acceleration, Smart Reel,
  lighting (zone, effect, direction, rate, brightness, colour), power (sleep timeout,
  low-battery threshold).
- **Tray mode** — battery gauge drawn in the icon, optional battery tooltip, optional start with
  Windows, single-instance enforcement.
- **Raw command tab** — send any `class/cmd/args` triple and read the reply, which is how the
  protocol was discovered and how it can be extended.
- **Self-test harness** — 20+ command-line switches covering logic, layout, icon rendering, the
  device, the host engine, the tray and autostart.
- **Installer** — per-user, no elevation, side-by-side version installs, optional autostart,
  optional Razer Synapse shutdown, uninstall that can keep or remove configuration.
- **Documentation** — [`docs/PROTOCOL.md`](docs/PROTOCOL.md), the full protocol reference for the
  Basilisk V3 Pro 35K, and [`docs/RELEASING.md`](docs/RELEASING.md).

### Fixed

- The window/tray icon fell back to an in-code drawing after installation because `Rz3.ico` was
  not copied alongside the executable.
- Shift-on-close is now honoured: closing the window parks Rz3 in the tray unless Shift is held,
  which matches the documented behaviour.
- Unexpected errors now write a full stack trace to `rz3_crash.log` instead of showing a bare
  message box, so a bug report from another machine carries evidence.
- The installed copy no longer forgets `rz3_power.json` during install.
- **Key sequences with a spaced repeat count now work.** `tab x3` — the exact form the UI hint
  and the docs have always advertised — used to fail with `unknown token: x3`, because the
  sequence is split on spaces and the repeat suffix was accepted only when glued to its key
  (`tabx3`). Both spellings work now, and a test pins it.

### Known limits at this version

See the “Known limits” section of the [README](README.md). The most important ones: one device
model tested, unsigned binaries (SmartScreen warning), host actions need Rz3 running, 1000 Hz
polling ceiling on this hardware, and some firmware commands simply do not exist on this
revision and are reported as unsupported rather than faked.

[Unreleased]: https://github.com/cemozkeser/rz3/compare/v1.3.1...HEAD
[1.4.0]: https://github.com/cemozkeser/rz3/releases/tag/v1.4.0
[1.0.0]: https://github.com/cemozkeser/rz3/releases/tag/v1.0.0
[1.0.1]: https://github.com/cemozkeser/rz3/releases/tag/v1.0.1
