# Changelog

All notable changes to this project are documented here.
The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and this project
adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## [1.8.2] — 2026-12-15

### Changed

- **Button audit (the user asked what half of them are for): two are gone, one is
  conditional.**
  - *Hide to tray* removed from the Host actions tab: closing the window (X) and
    minimising both park Rz3 in the tray already, so the button duplicated the
    window's own gestures.
  - *Install to %LOCALAPPDATA%* now appears **only when Rz3 runs from a folder
    Windows does not treat as installed** - exactly when the user needs it; the
    installer does the same job for everyone else.
  - *Open Battery colours* removed from the Profile colour page: it only jumped to
    the sibling sub-tab, and the note under the locked controls already says where
    to go.
- **Stale labels fixed:** *Save/Load profile to file* said ".json" but the format is
  **.rz3p** (name, DPI, polling, both mapping layers); *Clone* claimed it copies
  lighting, which it does not (it copies mappings, DPI, polling and the name).
- **The polling diagnostics explain themselves now.** *Measure current rate* (~2.5 s
  count of real HID reports - the firmware echoes back any id it is given, so the
  measurement is the only truth about the selected rate) and *Calibrate all ids*
  (one-time per firmware unit: walks every id ~30 s so the combo and "Stored as"
  tell the truth for every setting) say what they do and why.
- **The Raw command tab is framed as the lab page** in its footer hint: it is how
  every protocol fact in docs/PROTOCOL.md was found; daily use never needs it.

## [1.8.1] — 2026-12-15

### Changed

- **The footer's master button is now "Save all".** The old permanent "Write mappings to
  device" belonged to the Buttons tab and moved there (as that tab's prominent green
  primary, next to the "Only rows I changed" filter that also belongs to its table).
  The footer keeps the two device-level actions - **Save all** (writes every tab's
  current values to the mouse in one quiet pass, then reports once) and **Reconnect**.
- **Every tab's backbone button is unmistakable now.** The primary action of each tab
  (Write mappings, Apply profile settings, Apply scroll settings, Apply lighting,
  Apply now, Apply power, Save actions, Send) is a bold Razer-green button; secondary
  buttons keep the neutral flat style. Button widths are measured from their labels
  with consistent padding instead of a grid of fixed 150 px boxes.
- **Selecting a profile activates it.** The Profiles tab's "Activate" button is gone:
  picking a profile in the list writes it to the mouse immediately. A refusal (asleep
  mouse) lands on the footer status line instead of a dialog, and the [active] markers
  refresh on success.
- **Headers tell one story.** The footer carries a bold green "\u25CF Editing: Profile N -
  name" badge, and the Buttons / Profile settings / Lighting banners all name the edited
  profile together from the first paint (`UpdateProfileHeaders`). The Lighting banner
  switches to master language while the Battery colours sub-tab is selected.
- **The Scroll feel header no longer covers the table.** Its banner was added before
  the Fill content, so WinForms docked it over the first rows; the content now goes in
  first and the banner last.

## [1.8.0] — 2026-12-15

### Changed

- **GUI overhaul: the footer became a guide.** A green hint line sits on top of the
  footer; by default it explains the selected tab, and while the cursor rests on any
  button, switch, combo box or input control it shows that control's own one-line
  explanation (kept in the control's `Tag`, wired once by `HookHovers` after all pages
  exist). Buttons are flat now and highlight with a green tint on hover (colour-swatch
  buttons keep their swatch). Keyboard focus gets the same guide. A logic test locks the
  invariant: a button, switch or combo box added without a hint fails `--logictest`.
- **"Power" existed twice.** The *Device (global)* tab carried a *Power* sub-tab that
  duplicated the standalone *Power* tab - including re-assigning the tray checkboxes in
  both places, which orphaned the first pair. The sub-tab is gone: *Device (global)* is
  now a plain **Scroll feel** tab, and everything power, battery and tray lives in one
  **Power & battery** tab. The live battery label it shows (`_charge`) is the one the
  worker snapshot already wrote to.
- **Tab order follows ownership:** per-profile pages first (Profiles, Buttons, Host
  actions, Profile settings, Lighting), then the global device pages (Scroll feel,
  Power & battery), then Raw command.
- The old sub-tab's unverified *Apply power settings* write path is gone; the merged
  tab's *Apply* is the verifying `ApplyPowerTab()` (write, read back, report what the
  device really kept), and its *Refresh* also refreshes the live battery.
- **The Lighting banner no longer contradicts its own sub-tab.** "Stored inside
  profile" used to sit above both sub-tabs while *Battery colours* is a master setting;
  the banner now switches to master language (orange) while that sub-tab is selected.
- In-page hint labels are grey now (secondary text) and the green/orange ownership
  banners are bold, so the primary controls stand out.

### Fixed

- The tray checkboxes on *Device (global) > Power* were dead controls: `UpdateTray` and
  `SyncAutoStartUi` wrote to the Power tab's pair, so the sub-tab pair could show a
  stale state forever. One pair exists now.

## [1.7.2] — 2026-12-15

### Added

- **Serial number readout (00/82)** in the footer's device-state line.

### Changed

- Consolidates the uncommitted 1.5.0-1.7.1 work: AppPaths settings migration to
  `%LOCALAPPDATA%\Rz3`, the BatteryColours/BatteryDriver rewrite, the master ramp and
  the 1.7.1 long-sleep LED-off fix. Logic tests 109 -> 110.

## [1.7.1] — 2026-12-11

### Fixed

- **The battery LED went dark after a long sleep and never came back** - sleep of the mouse or of
  Windows. The writer compared only the effect record and the colour with what the LEDs showed, so a
  zone left at brightness 0 with its record intact looked "already correct" and was never written
  again; the LED stayed off until a profile switch changed the record. A zone at or below brightness
  2 now counts as **off** and is re-asserted. The firmware's own idle dim (it parks around 42) is
  still deliberately not fought, so the LED cannot start pumping again.
- A write that lands on a still-dark LED is now reported as a failure instead of a success.
- If the battery percentage cannot be read while the mouse is still waking but the owned LEDs are
  dark, the last colour that was known is re-applied instead of leaving the LED off.

## [1.7.0] — 2026-12-10

### Changed

- **Battery colours are master settings now.** One colour ramp, one brightness and one LED selection
  apply to **every** profile: the ticked LEDs follow the battery whatever onboard profile the mouse
  is running. The per-profile ramp and the per-profile zone mask are gone - they were what let the
  same battery level show two different colours depending on the profile, which no single tab can
  explain honestly.
  - Existing configuration is still read, but the per-profile `BATT=<profile>|...` and
    `BATTZONES=<profile>|<mask>` lines are ignored and dropped the next time the file is saved. The
    master ramp is the old default (`BATT=<state>|...`) plus the global `BATTZONES=<mask>`.
  - A profile that used to switch battery colours **off** for itself now follows the master
    settings like every other profile - that is the point of a master setting.
- **The two lighting tabs agree about who owns an LED.** When the battery owns a zone, the *Profile
  colour* tab disables that zone's controls, says which tab controls it and offers an *Open Battery
  colours* shortcut; with *All zones* selected it names the battery-controlled LEDs. "Apply
  lighting" and "Apply preset" now skip the battery-owned zones, so they can no longer wipe the
  battery colour and force the battery writer to re-assert it - which is what made the LED fade.

## [1.6.0] — 2026-12-10

### Changed

- **Battery colours were rewritten from scratch.** The old implementation mixed "which colour
  should this be" with "may I write it right now", and five releases of patches never fixed the
  symptom the user actually reported: *the colour never changed as the battery drained; only
  plugging the cable changed it*. Measured causes, all now removed:
  - **The colour moved 2-4 RGB units per battery percent**, which is invisible. Each band is now
    divided into eight visible steps, so the colour is stable for a few percent and then steps by
    a clearly visible amount (about 22 units). Measured on the device: 10 visible changes across
    100 % → 45 % instead of two changes at the thresholds.
  - **"Apply now" did nothing.** It cleared the "already applied" key but not the rate-limit
    timestamp, so the write was silently swallowed for up to `Check every` seconds. Pacing now
    applies to automatic writes only; every user action is immediate.
  - **Changing a threshold, the brightness or the gradient did not apply at all** - three
    spin-box handlers never triggered the tick.
  - **No write was ever compared with what the LEDs showed**, so the firmware's "every write steps
    the brightness down" behaviour was fed forever and the LED faded. The writer now reads the
    owned LEDs first and does nothing when they already show the wanted colour.
  - **The sleep/wake repair never ran** (its own test had reported `wakeRestore ok=False` for
    months because the test tripped over the same gate). It now passes.
- Battery colours are decided by a pure function (`BatteryColours.Decide`) with no device, clock or
  thread, and written by one place (`BatteryDriver`) that owns read-before-write, the write gap and
  the read-back verification. The whole 0..100 range is pinned by unit tests.
- Threshold labels say what they mean: **"Medium from %" / "Low from %"**, not "at %" (the old
  wording described the band's upper edge and read like its start).
- The band model is otherwise unchanged for existing configs: `BATTTHRESH` now means the bands'
  lower bounds and `BATTGRAD` switches the visible steps on or off. **No config migration.**
- The power policy's dim/brightness writes now target the **live** layer instead of the profile
  record: writing the stored slot made the firmware re-apply the whole profile, which wiped the
  battery colour and forced another write.
- A reconnect (the sleep → wake path) applies the battery colour immediately; read-before-write
  makes that free when the LEDs are already right.

### Added

- `--battdiag`: a read-only table of band, colour and brightness for every 5 %, plus what the
  device currently shows and whether it matches. It stops the timers first, so it really is
  read-only.
- `--battcolortest2`: sweeps 100 % → 45 % through the real apply path, reads every level back and
  counts the visible colour changes.

### Fixed

- The battery tick no longer reports a scary "live read failed" once at every start while the
  worker's first lighting poll is still pending.

### Documentation

- `docs/PROTOCOL.md` §12 and §14 now state that lighting is **per profile** — one stored record per
  onboard profile plus a live-only slot `0`. The page had claimed "effects are device-wide" since
  1.0.0, which was an artefact of Rz3 always addressing slot `0x01`; 1.1.0 measured and implemented
  the per-profile behaviour. §13 also spells out the battery byte (raw `0..255` → percent) and §12
  records the write-steps-brightness-down behaviour that constrains every re-apply.
- `README.md` had claimed since 1.0.0 that the settings live in `%LOCALAPPDATA%\Rz3` while the code
  put them next to the executable. The claim is true now; *Install*, *Architecture* and *Known
  limits* describe the folder and what an uninstall does with it.
- Fixed the dangling `docs/RGB-MEKENIZMA.md` reference in the 1.1.0 entry (that file is a project
  note, not part of this repository) and the `[Unreleased]` compare link, which still pointed at
  `v1.3.1`.

## [1.5.0] — 2026-12-10

### Changed

- **Rz3's own settings now live in one shared, version-independent folder: `%LOCALAPPDATA%\Rz3`.**
  Host actions, locally remembered profile names, the DPI wish list, lighting and battery colours,
  the power policy, the UI preferences and both logs used to sit next to `Rz3.exe`. That had two
  consequences the user could feel: a newly installed version started with a fresh configuration,
  and uninstalling a version deleted the host actions with it — the installer's "keep my settings"
  answer asked about `%LOCALAPPDATA%\Rz3`, a folder no older build ever created. The program still
  installs per version (`%LOCALAPPDATA%\Programs\Rz3\<version>`); only the state moved.
  - **Nothing is lost on upgrade.** On the first start after upgrading, state found next to the old
    executable — or in any installed version folder, newest first — is copied into the shared
    folder. The copy is one-way and never overwrites: a file already in the shared folder always
    wins, and the old copies stay where they are.
  - `--datadir <folder>` points the program at another state folder. The lab switches need it:
    copying `Rz3.exe` into a scratch folder used to isolate a test run, and with shared state it no
    longer does. `scripts/build-release.ps1` passes it for the automatic `--logictest` run.
- "Install to %LOCALAPPDATA%" installs the program into `%LOCALAPPDATA%\Programs\Rz3\<version>` like
  the installer does, instead of dropping the whole program into the shared state folder. It no
  longer copies the settings, which would fork them.

### Fixed

- The uninstaller no longer deletes user configuration. The `rz3_*.json` copies inside a version
  folder are legacy (pre-1.5) files that were migrated on first start, and an uninstaller must not
  be the thing that destroys data it cannot verify. The shared folder is kept unless the user asks
  for it to be removed.

### Documentation

- `docs/PROTOCOL.md` §12 and §14 now state that lighting is **per profile** — one stored record per
  onboard profile plus a live-only slot `0`. The page had claimed "effects are device-wide" since
  1.0.0, which was an artefact of Rz3 always addressing slot `0x01`; 1.1.0 measured and implemented
  the per-profile behaviour. §13 also spells out the battery byte (raw `0..255` → percent) and §12
  records the write-steps-brightness-down behaviour that constrains every re-apply.
- `README.md` had claimed since 1.0.0 that the settings live in `%LOCALAPPDATA%\Rz3` while the code
  put them next to the executable. The claim is true now; *Install*, *Architecture* and *Known
  limits* describe the folder and what an uninstall does with it.
- Fixed the dangling `docs/RGB-MEKENIZMA.md` reference in the 1.1.0 entry (that file is a project
  note, not part of this repository) and the `[Unreleased]` compare link, which still pointed at
  `v1.3.1`.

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
  `docs/PROTOCOL.md` §12. The Lighting tab edits the selected profile (whether or not it is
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

[Unreleased]: https://github.com/cemozkeser/rz3/compare/v1.4.0...HEAD
[1.7.1]: https://github.com/cemozkeser/rz3/releases/tag/v1.7.1
[1.7.0]: https://github.com/cemozkeser/rz3/releases/tag/v1.7.0
[1.6.0]: https://github.com/cemozkeser/rz3/releases/tag/v1.6.0
[1.5.0]: https://github.com/cemozkeser/rz3/releases/tag/v1.5.0
[1.4.0]: https://github.com/cemozkeser/rz3/releases/tag/v1.4.0
[1.0.0]: https://github.com/cemozkeser/rz3/releases/tag/v1.0.0
[1.0.1]: https://github.com/cemozkeser/rz3/releases/tag/v1.0.1
