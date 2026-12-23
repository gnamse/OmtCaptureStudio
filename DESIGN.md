# DESIGN.md — OMT Capture Studio

Reference for building and changing UI in this app. Derived from the shipped
implementation (`App.axaml`, `StudioPalette.cs`, `MainWindow.axaml`, code-behind
and ViewModels), not aspirational — anything here that disagrees with the code is
a bug in this file.

**Surface:** desktop app shell + video monitoring viewport.
**Mode:** Operate. The user is completing a task (connect to a stream, broadcast,
record). Scanability, consistency and native expectations outrank expression;
brand lives in precise details, not decoration.
**Shell:** ADR-0011 mode picker — the window opens on **Capture vs Broadcast**,
then shows only that mode's content region (`ModeSelectionView` /
`CaptureModeView` / `BroadcastModeView`). Shared chrome (status / telemetry /
recording health / diagnostics) sits outside the content region. Do not revive
the old dual-mode top-bar Broadcast toggle.
**Non-goal:** this is not a marketing surface. Do not add gradients, hero
imagery, or display type to functional controls.

---

## 1. Platform & hard constraints

- Windows x64, **Avalonia 11** with `FluentTheme`, `RequestedThemeVariant="Dark"`.
- **Dark-only by design** (broadcast dim-use scene). Do not introduce a light theme.
- **Native AOT** (`PublishAot=true`): no reflection-driven styling, no dynamic resource lookups at construction time.
- Window: `Height="800" Width="1240" MinHeight="650" MinWidth="950"`. **950px is the floor for the picker and Capture layouts** — every layout must still read correctly there. Broadcast mode caps the ONE ADR-0011 window while shown: client 421×510 (content 421×478 + the 32px shared status bar), outer frame ~437×549; pre-switch Width/Height/Min/Max are saved and restored on exit, so maximised or resized Capture geometry returns intact.

---

## 2. Colour tokens (single source of truth)

Defined in `App.axaml`. Values are exact — do not approximate or "tidy" them.

| Token | Value | Use |
|---|---|---|
| `StudioBg` | `#0F0F12` | Window background, viewport letterbox |
| `StudioSurface` | `#18181B` | Top bar, recording bar |
| `StudioSurfaceElevated` | `#27272A` | Raised panels, inactive toggles |
| `StudioBorder` | `#27272A` | Default 1px borders |
| `StudioBorderSubtle` | `#3F3F46` | Dividers, the `·` separators |
| `StudioTextPrimary` | `#F4F4F5` | Live values, headings |
| `StudioTextSecondary` | `#A1A1AA` | Field labels, secondary status |
| `StudioTextMuted` | `#80808A` | Version, dormant readouts |
| `StudioTextOnAccent` | `#FFFFFF` | Text on any accent fill |
| `StudioAccentSuccess` | `#10B981` | Connect action |
| `StudioAccentDanger` | `#DC2626` | Record / destructive action |
| `StudioAccentPrimary` | `#4F46E5` | Test Signal active, host Broadcast active |
| `StudioHudScrim` | `#CC18181B` | Viewport HUD chips |
| `StudioModalScrim` | `#CC09090B` | Recording-close overlay |
| `StudioShadowModal` | `0 12 32 0 #CC09090B` | Recording-close modal drop shadow — a `BoxShadows`, not a colour |
| `StudioVuMeterGradient` | 7-stop, see §7 | VU meter bar fill |

> `App.axaml` declares each colour **twice** — once as `<Color x:Key="…Color">` and once
> as a `<SolidColorBrush x:Key="…">` with the same literal. If you add or change a
> colour you must update **both** entries or the layers drift.

> **Value-type tokens are declared once, as their own type.** Spacing (`Thickness`),
> radius (`CornerRadius`) and elevation (`BoxShadows`) have no colour half, so the
> double-declaration rule does not apply to them:
> `<BoxShadows x:Key="StudioShadowModal">0 12 32 0 #CC09090B</BoxShadows>`, consumed as
> `BoxShadow="{DynamicResource StudioShadowModal}"`. The XAML parser converts that text
> to the value type at compile time.
>
> A shadow **cannot** be tokenised as a string. `<x:String x:Key="X">0 12 32 0 #CC…</x:String>`
> consumed via `BoxShadow="{StaticResource X}"` does not work: Avalonia's resource path only
> converts `Color` → `IBrush` (`StaticResourceExtension` → `ColorToBrushConverter`), so a
> string resource is never parsed into a value type. Declare the token as the type itself.

### 2.1 The two-layer palette rule (critical)

There are exactly **two** sanctioned places colour may live:

1. **Declarative XAML** → the `Studio*` tokens above, consumed with `{DynamicResource …}`.
2. **Imperative code** (ViewModel / control code-behind) → `StudioPalette.cs` (`MainWindowViewModel` uses `ConnectBrush`, `TestSignalActiveBrush`, `RecordStartBrush`, …).

Both layers mirror the same hex values and cover different lookup contexts.

**`StudioPalette.cs` must stay `static`.** Never resolve brushes via
`Application.Current.Resources` at construction: the headless automated test suite
constructs `MainWindowViewModel` and controls from a plain console with **no Avalonia
`Application`**, and a runtime resource lookup throws there. This is a hard
constraint, not a preference.

**Banned:** inline hex literals in any `.axaml` other than `App.axaml`;
`Color.FromRgb` / `Color.Parse` anywhere outside `StudioPalette.cs`. Audit verified
0 violations — keep it that way.

### 2.2 Contrast floor (measured)

| Pair | Ratio | Result |
|---|---|---|
| `StudioTextOnAccent` on `StudioAccentPrimary` | **6.3:1** | AA text — pass |
| `StudioAccentPrimary` on `StudioBg` | **3.05:1** | Passes the 3:1 non-text floor — **only marginally** |
| `StudioTextMuted` on `StudioBg` | **4.90:1** | AA text — pass |
| `StudioTextMuted` on `StudioSurface` | **4.53:1** | AA text — pass, only **0.03 above** the 4.5:1 floor |

`StudioAccentPrimary` sits right at the edge for non-text use. If it is ever
lightened, it falls below the 3:1 floor — recheck rather than eyeballing.

`StudioTextMuted` on `StudioSurface` clears AA by 0.03 — the tightest pair in the app
(status bar, top bar, the `REC` chip). Any change to either token, or moving muted text
onto a different surface, must be re-measured, not eyeballed: `StudioTextMuted` on
`StudioSurfaceElevated` measures **3.81:1** and fails AA — do not put muted text there.

---

## 3. Spacing, radius, density

4px base scale — use the tokens, not raw numbers.

- **Spacing:** `SpaceXs` 4, `SpaceSm` 8, `SpaceMd` 12, `SpaceLg` 16, `SpaceXl` 24, `Space2xl` 32.
- **Bar padding:** `BarPadding` `16,8` for the top and recording bars; `StatusBarPadding` `16,0` for the status bar.
- **Radius:** `RadiusSm` 4 (chips, tags, brand badge), `RadiusMd` 8 (modals), `RadiusLg` 12.
- **Control height:** every toolbar control carries `MinHeight="30"`. Do not introduce a second height.
- Keep this dense. Broadcast operators read this at a glance across many hours; adding vertical air is a regression, not an improvement.

---

## 4. Typography

Two families only. No display fonts, no new weights beyond these roles.

- **UI / labels:** system sans. Field labels are `FontSize="12" FontWeight="SemiBold"` in `StudioTextSecondary` (e.g. `Source:`, `Target:`, `Audio:`, `Network:`). Section labels (`CONTAINER`, `ENCODER`, `QUALITY`, `SAVE FOLDER`) are `FontSize="10" FontWeight="Bold"` in `StudioTextSecondary`.
- **Numeric / telemetry:** `Consolas, monospace` — recording duration (`FontSize="15"`, bold), video specs (`FontSize="11"`), bitrate and drop counters. This makes live numbers scan as data, not prose.
- **Status / telemetry readouts:** `FontSize="11"` in `StudioTextSecondary`.
- **Empty-state:** `NO SIGNAL` is `FontSize="28" FontWeight="Black"` in `StudioTextMuted`, with a `FontSize="12"` instruction beneath it in `StudioTextSecondary`.

---

## 5. Layout rules

### 5.1 Cap every elastic control — and its column

This is the rule most easily broken and the one that made the header look
unprofessional when maximized. Star/proportional columns with
`HorizontalAlignment="Stretch"` and **no upper bound** absorb all leftover width:
at ~2560px the Source combobox stretched to roughly 1800px and Save Folder to
roughly 2200px, with the value stranded at the left edge.

**Cap the `ColumnDefinition` itself with `MaxWidth`** — capping only the control
is not enough, because the star column keeps growing and the capped control then
leaves dead space *inside* its column (measured: a 922px hole in the bottom bar).

Current caps (do not remove; raise only with a reason):

| Column | MaxWidth |
|---|---|
| Row 0 — Source | 340 |
| Row 1 — Target | 320 |
| Row 1 — Audio | 340 |
| Row 1 — Network | 280 |
| Recording bar — Save Folder | 460 |

Surplus space then falls at the **right edge** of the bar instead of inside or
between fields (measured maximized: Source row 53% right margin, broadcast toggle row 29%
pre-redesign). The recording bar's remaining gap is intentional — left settings, right
record actions.

> Controls may also carry their own `MaxWidth`; both are fine, but the column cap
> is what actually prevents the balloon.

### 5.2 Header structure (ADR-0011)

The window has **one swapped content region** plus **shared chrome** (status bar).
Do not put Capture and Broadcast controls in the same header again.

**Mode picker (`ModeSelectionView`)** — two large cards (Capture / Broadcast). Last-used
mode is pre-highlighted; the picker always shows at open (no auto-skip).

**Capture mode (`CaptureModeView`)** — operate path is pick source → connect → record:

- Top bar: brand, `Source:` picker, refresh, Connect/Disconnect, divider, Test Signal,
  **Change Mode** (disabled while a take or host broadcast is live — ADR-0011 decision 4).
- Below: viewport + VU meter, recording config bar.
- There is **no** Broadcast toggle or broadcast configuration row in this mode.

**Broadcast mode (`BroadcastModeView`)** — host path is select → start (NET-014, §5.5):

Broadcast is a **centered console card**, not a full-viewport toolbar. A `StudioBg` border at
`Padding="14"` centres one `StudioSurface` card — `2px StudioBorder`, `RadiusLg`, `Padding="28"`,
`MaxWidth="560"`, centre/centre, disabled with the rest of the main content. The card is a single
multi-row `Grid` of nine `Auto` rows; every direct child carries `Grid.Row`:

0. Header: `OMT` badge + 18px Bold `Broadcast` heading (no eyebrow) + LIVE/READY chip (LIVE on
   `IsDesktopCaptureActive`, READY otherwise) + **Change Mode** right.
1. Hairline divider.
2. `INPUTS` header + Refresh (`IconRefresh`).
3. `TARGET` picker.
4. `AUDIO` picker; the stereo input-pair ComboBox docks right and is hidden unless
   `IsAsioInputPairVisible` — hidden costs no width, selectors still lock while live (§5.6).
5. `NETWORK` picker.
6. `GOING OUT`, bound to `LiveSettingSummary`.
7. Full-width primary Start/Stop, `MinHeight="40"` — the visual focal point.
8. `ModeChangeBlockedHint`, visible only when `!IsModeChangeAllowed`.

All seven `x:Name` anchors, every `AutomationProperties.Name`/`ToolTip.Tip`, and every binding carry
over verbatim; no new colours, brushes, or palette changes.

**GUARD — exactly one multi-row Grid.** `BroadcastModeView.axaml` keeps one multi-row Grid (the
card root), with `Grid.Row` on every direct child. `AppModeShellTests`' anti-vacuity floor expects
6 across the five walked files; this file contributes exactly one. Adding or removing a second
multi-row Grid here reddens the gate.

Preview and metering stay receive-path concerns: no `VideoSurface`, no `NO SIGNAL` overlay, no
`AUDIO LEVELS` meter. The old full-viewport top-glued 8-column toolbar was the defect — ~700px of
dead `StudioBg` under a toolbar glued to the window top at 1240×800. Redesigned in
TASK-BROADCAST-REDESIGN, superseding the strip arrangement of TASK-BROADCAST-NO-SURFACE and the
chrome removed in TASK-BROADCAST-UI.

Recording-to-file is Capture-only: Broadcast has no record controls and no on-screen hint for it.

**TASK-BROADCAST-WINDOW-CAP** — while Broadcast is shown the window is a fixed **421×510 client panel**: content region 421×478 (the owner's red box) plus the 32px shared status bar; the outer frame measures ~437×549. The card's outer border padding is `14` (was `32`), so the card is 393×444 and stays centre/centre and fully visible inside 421×478. On exit the pre-switch Width/Height/Min/Max are restored, so the 950×650 Capture floor and any maximised or resized geometry return intact.

Preserve every `Grid.Column` assignment when editing mode bars — add to the row, do
not restructure it. The 950px floor and elastic-column lessons from NET-013 still apply **to the picker and Capture layouts**;
any control to the right of a `*` summary/hint column must be `Auto` so it cannot be
pushed past the window edge.

### 5.4 The recording bar is two tiers (NET-012)

The Operate-mode primary path is **pick source → connect → record**, so the bar shows only what
that path needs:

- **Defaults strip (always visible)** — PRESET, SAVE FOLDER (+ Browse/Open), duration, stats,
  Record, and the `Advanced ▾` disclosure.
- **Advanced tier (collapsed by default)** — CONTAINER, ENCODER, QUALITY, BACKUP FOLDER (+ Browse),
  ROLL OVER, OR SIZE, MAX LENGTH, START IN.

The defaults are already the right ones (MP4 / Auto Hardware / High / no rollover / no schedule),
so nothing is hidden that the primary path needs. Collapsing is **visibility only**: every control
still exists, still works, and still sits inside the `IsRecordingConfigEnabled` lock, so the
live-changing-selector rule is unchanged. Editing any control still switches the preset picker to
Custom from inside the tier.

The disclosure is a `ToggleButton` with a **drawn chevron** (`IconChevronDown` / `IconChevronUp`
`StreamGeometry`, §6 — no glyphs, no emoji), `MinHeight="30"` so it introduces no second control
height, named and tooltipped, and keyboard reachable. Expanded state is an observable
(`IsAdvancedRecordingOptionsExpanded`) so it is assertable headlessly.

**NET-013 P2-01 — the Advanced tier is ONE `StackPanel` at `Grid.Row="1" Grid.Column="0"
Grid.ColumnSpan="6`."** It holds all seven advanced pickers (CONTAINER, ENCODER, QUALITY,
ROLL OVER, OR SIZE, MAX LENGTH, START IN) in that order. Previously the codec pickers sat in
column 0, which the bar shares with the PRESET picker, so expanding Advanced widened that shared
`Auto` column by ~156px and starved Save Folder — measured: `TxtOutputDir` crushed to 64px and
overlapping `BtnBrowseDir` by 9px. Spanning six columns decouples row 1's width from column 0
entirely, so column 0 stays at the preset's width and Save Folder keeps its width in **both**
states. Do not put a row-1 control back into a single column.

Gaps between adjacent toolbar controls are **not** implicit: `BtnAdvancedRecording` carries
`Margin="8,0,0,0"` and `BtnTestSignal` carries `Margin="0,0,10,0"`, because two controls that abut
at 0px read as one control (NET-013 P2-02).

### 5.5 Broadcast mode is select → start (NET-014, ADR-0011)

Under the mode shell, Broadcast **is** its own view — there is no Capture-mode reveal toggle.
Inside `BroadcastModeView` the console card is still a **select → start** sequence (not
"toggle = go live"):

| State | Pickers | Primary action |
|---|---|---|
| **Selecting** (entered mode, not live) | **enabled** | `Start Broadcasting` |
| **Live** | **locked** | `Stop Broadcasting` |

The live-lock key is the **live state**: pickers lock when a send is running, because a
mid-flight change drops receivers. `BroadcastSessionState.IsCaptureSelectorEnabled`
(`!IsBroadcasting`) is already correct for this.

**Change Mode** is disabled while live (ADR-0011 decision 4) — a mode switch must never
silently tear down a send. Stopping returns to Selecting in the same Broadcast view so the
operator can adjust and restart.

The start still routes through `SetDesktopCaptureActiveAsync` /
`OmtDesktopCaptureGenerator` — UI state vs send lifecycle stay separated (ADR-0001 /
ADR-0005 analog).

The primary action is full-width, `MinHeight="40"`, the visual focal point, named with the
action it will perform (`BroadcastActionAutomationName`), tooltipped, and keyboard reachable. It
is **always enabled** — binding `IsCaptureSelectorEnabled` here would disable *Stop* exactly when
it is needed. There is no separate selecting-state hint (removed in TASK-BROADCAST-UI); the button
itself carries the label and tooltip. The card is `MaxWidth="560"`, so nothing can be pushed past
the window edge.

### 5.6 Stereo input-pair selection (TASK-AUDIO-STEREO-PAIR)

Some audio devices expose more than two input channels. After the operator picks a device, the AUDIO
row offers a **second, capped ComboBox** (`MinWidth="84"`, `MaxWidth="130"`, docked right) that
chooses which stereo pair goes out: `In 1/2`, `In 3/4`, … with a trailing odd channel duplicated
to L+R. It is the **same picker for both device kinds** — there is one `AsioInputPairSelector`,
one `BuildPairs` derivation and one `AsioPairProjection` (five observables, no tri-state flag).
The historical `Asio*` names were kept deliberately: renaming plumbing the operator never sees
would churn the headless suite for zero behavioural gain.

| Device kind | Visibility | Probe | Pair stored on |
|---|---|---|---|
| ASIO driver | immediately on selection (as before) | `AsioInputChannelProbe` | `AsioFirstInputChannelIndex` |
| WASAPI endpoint | **hidden** until the probe resolves, then only when `BuildPairs` yields >1 pair | `WasapiInputChannelProbe` (metadata only) | `WasapiFirstInputChannelIndex` |

Cache keys are `asio:{clsid}` / `wasapi:{deviceId}`; the five `Guid` wrappers delegate to their
string-key counterparts so `AsioAudioTests.cs` stays untouched. `SuppressUserChoice()` keeps its
ref-counted scope semantics — the mutate-and-reselect dance (replace the entry inside
`CaptureAudioOptions`, then re-select so `SetAudioSource` hot-swaps a live send) is indistinguishable
from an operator pick. WASAPI must **not** gain a pair suffix in its dropdown `DisplayName`
(the endpoint name already says it; suffixes would accumulate); instead `GOING OUT` appends the
active pair when it is not the device's first.

For WASAPI, a non-zero pair index forces native-mix-format initialization: `AUTOCONVERTPCM` asks
Windows for 2-channel 48 kHz float and **downmixes away channels 3+**. `ReadFrameStereo` then reads
`pSamples[first]` / `[first+1]` across all four sample-format branches before resampling.

**Verification limit.** On the development host all 29 WASAPI endpoints report 2 channels, so only
the *hidden* WASAPI branch is demonstrable there ("audio device exposes 2 input channel(s):
1 pair(s) available"). The ASIO path is fully exercisable (VASIO-64A → 32 pairs, VASIO-128 → 64).
A >2-channel WASAPI device must be checked on first sight: if it refuses native-format init in
shared mode, the operator gets silence rather than a downmix — that fallback was deliberately skipped.

### 5.3 The VU meter is a fixed column

`Grid.Column="1" Width="130"` beside the viewport. It must not stretch with the
window; its scale is calibrated.

---

## 6. Components

- **ComboBox** — used for every selection (sources, targets, audio devices, network, container/encoder/quality). Item templates are a single `TextBlock` bound to `DisplayName` with `TextTrimming="CharacterEllipsis"`.
- **ToggleButton** — only for state that is *live* inside Capture (Test Signal, Advanced recording). Background binds a `StudioPalette` brush; they are never plain buttons. Host Start/Stop Broadcasting is a **Button**, not a toggle (NET-014).
- **Button** — actions (Connect, Record, Refresh, Browse, Change Mode, Start/Stop Broadcasting). Command-bound, never click-handlers.
- **Progressive disclosure** — the Broadcast stereo input-pair picker is hidden unless `IsAsioInputPairVisible`; a hidden control costs no width, and the live-lock plus the Change Mode gate still apply. It appears for ASIO drivers immediately on selection, and for a specific WASAPI endpoint only after a lazy probe proves that endpoint exposes more than one pair (§5.6).
- **Icon set** — drawn `StreamGeometry` in `App.axaml` (`IconRefresh`, `IconFolder`, `IconWarning`, `IconDownload`), rendered as `Path` at 14–15px with `StrokeThickness="1.8"`, `Stretch="Uniform"`. Add new icons the same way — no image files, no emoji, no font icons.

---

## 7. Feedback & state (Operate-mode essentials)

- **Status bar** is the primary channel for what just happened and why — never trade the message away for telemetry. In Broadcast mode the receiver telemetry group (`TxtAudioTelemetry` / `TxtBitrate` / `TxtDroppedFrames` + separators) is hidden with `!IsBroadcastModeVisible`: those readouts are `_session.IsConnected`-only and dead on the host/send path, so `TxtStatus` regains its `*` width while `TxtVersion` and the update banner stay visible. STATUS TEXT REMAINS THE PRIMARY CHANNEL.
- **Live regions are mandatory.** `AutomationProperties.LiveSetting="Assertive"` on status / LIVE / record-stats text; `"Polite"` on high-frequency telemetry (bitrate, dropped frames, audio). Screen readers announce nothing without this.
- **Update notification** lives in the 32px shared status bar as a compact elevated chip: `StudioSurfaceElevated`, 1px `StudioBorderSubtle`, `RadiusSm`, 8px content rhythm (`Padding="8,2"`, `Spacing="8"`). A 22×22 `StudioAccentPrimary` tile carries the white drawn `IconDownload` (`StudioTextOnAccent`, 12×12, `StrokeThickness="1.8"`); the release text is 11px `SemiBold` `StudioTextPrimary`. **Install** is the primary action (`StudioAccentPrimary` / `StudioTextOnAccent`); **Release notes** is the quiet secondary action (`Transparent` / `StudioTextSecondary`); status-bar actions stay 22px high. At the 421px Broadcast cap the duplicate `UpdateBannerText` is hidden with `!IsBroadcastModeVisible` — the shared status text carries the release message while the icon, both actions, and `TxtVersion` remain visible, so the version is never pushed off-screen. Semantic tokens only; there is no `StudioAccent` token.
- **Contrast is computed, not eyeballed.** On `StudioSurface`: `StudioTextSecondary` 6.91:1, `StudioTextMuted` 4.53:1 (thin margin). As text, `StudioAccentPrimary` is 2.82:1 — fill only; white on it is 6.29:1. White on `StudioAccentSuccess` is 2.54:1 — fail, so never use it as text. `StudioTextMuted` on `StudioSurfaceElevated` is 3.81:1 — fail, hence state-chip text is `StudioTextPrimary`. State dots: success 6.98:1, muted 4.53:1, both ≥3:1 for indicators.
- **Lock what cannot change mid-flight — and not a moment before.** In Broadcast mode, Target / Audio / Network are disabled while a send is **live**; while Selecting they stay **enabled** (NET-014 §5.5). Source is disabled while connected in Capture. Mid-stream edits would silently drop receivers — reuse the existing enabled-flag pattern.
- **VU meter** uses `StudioVuMeterGradient` (`#10B981` → `#22C55E` → `#84CC16` → `#EAB308` → `#F59E0B` → `#EF4444` → `#DC2626`), calibrated −60 dBFS to 0 dBFS. Do not restyle it freely; it communicates level by colour.
- **Modals must trap focus.** The recording-close overlay cycles Tab/Shift+Tab between its two buttons so focus cannot reach the controls behind it.

---

## 8. Accessibility baseline

Non-negotiable for every interactive control:

1. `AutomationProperties.Name` — all 20 current controls have one. Keep it at 100%.
2. `ToolTip.Tip` — every control also carries one.
3. Keyboard reachability. Touch-target sizing (44pt) is a *mobile* rule and does not apply here.
4. New modals: focus trap + an initial focus target + `Name`/`HelpText` on the overlay.
5. New status text: choose `Assertive` vs `Polite` deliberately.

---

## 9. Pitfalls (learned the hard way)

- **Never let `AsioHostAudioSource`'s category drive layout.** Pro-audio complexity must not leak into the shell.
- **Do not structure the header by pixel-polishing at one width.** Verify at both `MinWidth` 950 and maximized, and the 421×510 Broadcast cap.
- **Nothing may probe hardware in a ViewModel constructor.** The headless suite constructs ViewModels; ASIO driver probing is lazy and guarded for exactly this reason. The WASAPI channel probe is metadata-only (no `Initialize`/`Start`) and runs on the selector's `Task.Run` thread.
- **A probe on a thread-pool thread is MTA.** `CoInitializeEx(APARTMENTTHREADED)` there fails `RPC_E_CHANGED_MODE` (0x80010106); treat that as "COM already initialized, proceed" and do **not** call `CoUninitialize` (no reference count was taken). `S_OK`/`S_FALSE` do take a count.
- **The WASAPI channel probe must not widen the big COM capture file's private surface.** It deliberately duplicates the few proven vtable slots; the mix format is freed with `CoTaskMemFree`, not `Release`.
- **Static brushes only** in ViewModels (see §2.1).

---

## 10. Checklist before calling UI work done

- [ ] No new hex literals outside `App.axaml`; no `Color.FromRgb` outside `StudioPalette.cs`
- [ ] Every new interactive control has `AutomationProperties.Name` **and** a tooltip
- [ ] New status text has a deliberate `LiveSetting`
- [ ] Every new elastic control has a `MaxWidth`
- [ ] Verified at `MinWidth="950"` **and** maximized, not just the default 1240px (Broadcast: verify the capped 421×510 client panel separately)
- [ ] `MinHeight="30"` on any new toolbar control
- [ ] Headless test suite still passes (ViewModel constructs with no Avalonia `Application`)
- [ ] Progressive disclosure: anything hidden behind a disclosure is **visibility only** — the
      control still exists, still works, and is still inside its enable/disable lock
- [ ] Any collapsed row still surfaces the live/selected information it hid (a compact summary),
      and its visibility is keyed to the axis that owns it (broadcast, not recording)
