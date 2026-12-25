# Consuming the KhaozEngine updater (`KhaozEngine.Updates`)

The engine ships a signed, delta-based auto-updater in `KhaozEngine.Updates`. This is the guide for a
consuming game that wants a shipped desktop build to update itself on launch. The engine owns all of the
hard parts (check, diff, download, signature verification, staged apply with rollback, relaunch, and the
optional overlay UI); the game wires up a thin layer of glue plus a publish channel.

Audience: a game author standing up the updater for the first time, and a reviewer checking that a game
wired it correctly. For the threat model and where this sits in the wider security posture, see
[SECURITY-BASELINE.md](SECURITY-BASELINE.md). For hard consumer rules on how the engine is used, see
[USING-KHAOZENGINE.md](USING-KHAOZENGINE.md).

Each shipping game keeps its own per-game specifics (feed URL, storage account, Key Vault name, the exact
CI job) in its own `docs/UPDATER.md`. This doc is the generic mechanics; that doc is the concrete wiring.
The live examples are Nullwake and SpaceGame.

---

## What the game owns vs what the engine owns

The engine (`KhaozEngine.Updates`) owns: `UpdateService`, `HttpUpdateSource`, `UpdateManifest`,
`ManifestSigning`, `UpdateApplier`, `UpdaterShim`, `UpdateState`, and the headless `UpdateOverlayView`.
All check / diff / download / verify / staged-apply / rollback / relaunch logic lives there. The publish
tooling ships too, as the `ke-updater` dotnet tool (`KhaozEngine.Updates.Tool`, verbs `genkey`,
`manifest`, `sign`, `verify`).

The game owns, per head:

- The feed base URL and the RID-aware layout it points at.
- The **embedded trusted public key** (committed `.pem`, read at runtime, wired as
  `UpdateServiceOptions.TrustedPublicKeys`).
- A one-line shim executable that forwards `args` to `KhaozEngine.Updates.UpdaterShim.Main(args)`,
  published next to the game. Build it as `<OutputType>WinExe</OutputType>` so applying an update never
  flashes a console window over the game; `UpdaterShim.Main` attaches the parent console on launch, so its
  diagnostics still reach a terminal, and the `updater.log` file is written regardless.
- The check-on-launch wiring (constructing `UpdateService`, firing the startup check).
- The publish channel: an Azure Blob container and a CI job that builds, signs, and uploads a release.

A game typically factors its glue into an `Updates/` folder (config record + `trusted-public-key.pem`) and
a separate shim project. Nothing about the download, verify, stage, swap, or relaunch is reimplemented in
the game.

---

## Why Azure Blob storage, not GitHub Releases

The client must fetch update payloads **anonymously**: a shipped game cannot carry a credential to
authenticate a download, and you do not want to embed one.

The games are **private** repos. GitHub Releases assets on a private repo require an authenticated token
to download, so they cannot serve an unauthenticated client. That rules Releases out as the feed.

The house pattern is therefore an **Azure Blob container with anonymous blob read** (a storage account per
game, a `releases` container set to public blob access). The client fetches the version pointer, the signed
manifest, and the changed files straight from blob storage over plain HTTPS with no auth. The **signing
key never touches the client or the container**: it lives in Key Vault and is used only at publish time
(see below). Anonymous read is safe here precisely because every manifest is signed and the client is
fail-closed: a public feed cannot be used to push an unsigned or attacker-signed payload.

Container hardening: HTTPS-only, TLS 1.2 minimum, public access scoped to `blob` (blobs are readable,
container listing is not).

---

## Keys: generate once, embed the public half

Signing is **mandatory**. A client rejects any unsigned feed or a manifest whose signature does not verify
against the embedded public key. There is no unsigned code path to fall back to.

Generate the keypair once with the engine tool:

```sh
ke-updater genkey --out secrets/
```

That emits `private.pem` and `public.pem` (RSA-2048, SubjectPublicKeyInfo PEM for the public half).

- **`private.pem` never enters the repo.** `.gitignore` guards `secrets/`, `*private*.pem`, and the like.
  It becomes a **Key Vault secret** (the game's own vault). CI downloads it at publish time and wipes it
  after. It is never a GitHub secret and never committed.
- **`public.pem` is committed** into the game (e.g. `<Game>/Updates/trusted-public-key.pem`), embedded as
  a resource (`LogicalName` / `EmbeddedResource`), and read at runtime by the game's updater config, which
  wires it into `UpdateServiceOptions.TrustedPublicKeys`.

The client verifies `manifest.json.sig` (a detached RSA-2048 / SHA-256 / PKCS#1 v1.5 signature over the
exact manifest bytes) against that embedded public key before it trusts any remote manifest. A missing or
mismatched signature aborts the check. Losing the private key means minting a new keypair and shipping a
build with the new embedded public key, so treat the Key Vault secret as the root of trust.

---

## Feed layout and the signed manifest

The client reads a small **per-RID pointer** to find the current version, then the **signed manifest** for
that version, then only the files that differ from what it has locally.

```
releases/
  latest-<rid>.json                         <- {"version","buildVersion","manifestUrl","required"}
  <version>/<rid>/manifest.json
  <version>/<rid>/manifest.json.sig
  <version>/<rid>/<game files...>           (game + shim + content)
```

`latest-<rid>.json` is a tiny JSON pointer per RID (at minimum `{"version": "..."}`). Its `required`
field is informational only: the client decides mandatoriness from the `required` bit in the SIGNED
manifest (see [Required (mandatory) updates](#required-mandatory-updates) below), never from this
unsigned pointer. Desktop RIDs are `win-x64`, `osx-arm64`, `linux-x64` and `linux-arm64`, the four the
engine ships its native library for (a game ships the subset it targets).

The manifest lists every file in the build with its install-relative path, SHA-256, and byte size, sorted
by path, plus a publish timestamp:

```json
{
  "version": "1.2.3",
  "platform": "win-x64",
  "publishedAtUtc": "2026-03-27T12:00:00Z",
  "required": false,
  "files": [
    { "path": "Game.dll", "sha256": "a1b2c3d4...", "size": 524288 }
  ]
}
```

`required` (default `false`) is the mandatory bit; because it rides inside the signed manifest it is the
value the client trusts. Set it with `ke-updater manifest --required`.

`ke-updater manifest` (publish side) and `UpdateManifest.GenerateFromDirectory` (client side) produce the
identical structure from the same hashing logic, so the client can diff the remote manifest against its own
install and download only new-or-changed files. Path is forward-slash relative to the install root; sha256
is lowercase hex; files are ordinal-sorted.

**How the client resolves the feed.** A game can either point the client straight at the blob host (the
client reads `latest-<rid>.json` and the manifest URL itself) or front it with a tiny server endpoint that
returns the resolved manifest URL from the pointer. Either way the signed `manifest.json` and its `.sig`
are fetched by the client directly from blob storage; the server, if any, only resolves the pointer and is
never a trusted intermediary for the payload.

---

## Publish flow (CI)

Publishing turns a tagged release into a signed feed entry. It runs on a `vX.Y.Z` tag (matching the game's
`<Version>`), typically in `.github/workflows/publish-clients.yml`, across a per-RID matrix.

Per platform, the job:

1. **Auth into Azure via OIDC.** `azure/login` with a **federated credential**, not a stored secret. The
   game's GitHub app / service principal has a federated credential scoped to the repo and the release
   environment (`repo:<owner>/<repo>:environment:release`), plus `Storage Blob Data Contributor` on the
   storage account and `Key Vault Secrets User` on the vault. No long-lived Azure secret in GitHub.
2. **Install `ke-updater`** from the vendored engine feed (usually with no version pin so it tracks the
   vendored engine version): `dotnet tool install --global KhaozEngine.Updates.Tool --add-source <feed>`.
3. **Download the signing key from Key Vault** to a temp file (`az keyvault secret download ...`), not from
   a GitHub secret. An `always()` step wipes the key file afterward.
4. **Build, manifest, sign, upload:**
   ```sh
   dotnet publish -c Release -r <rid> --self-contained     # the game + shim
   ke-updater manifest --dir <build-dir> --platform <rid> --version <version> [--required] --output manifest.json
   ke-updater sign --manifest manifest.json --key <private-key-pem>
   az storage blob upload-batch ... -d releases/<version>/<rid>/     # files + manifest + .sig
   ```
5. **Flip the pointer** by uploading `latest-<rid>.json` last, so the new version only becomes visible once
   its payload is fully uploaded.

A game usually wraps steps 4-5 in a `scripts/publish-update.sh <rid> <version>` so the same script runs in
CI and locally (after an `az login` / `aztoken`). The build directory to hash is the flat payload dir on
Windows/Linux, and on macOS it is `Contents/MacOS` inside the `.app` (see the caveat below).

The key facts a reviewer checks: the private key comes from Key Vault (never a GitHub secret, never
committed), Azure auth is OIDC federated (no stored cloud secret), and the pointer flip is last.

---

## Client flow: check, apply, rollback

The game constructs `UpdateService` (feed URL, `TrustedPublicKeys`, current version, app-data dir, the
shim executable name, and an optional `OnBeforeForcedExit` hook to flush persistence before exit) and fires
a check on launch. The check is **non-fatal**: a network failure, a 404 before the first publish populates
`latest-<rid>.json`, or an offline machine all return quietly to idle and the game keeps running on its
current build.

On a check the engine:

1. Reads the RID pointer and compares versions numerically.
2. If newer, downloads `manifest.json` + `manifest.json.sig` and **verifies the signature against the
   embedded public key**. A missing or invalid signature enters `UpdateState.Untrusted` with no download
   or apply. Its localized overlay can be dismissed and a later check can recover after feed/key repair.
3. Diffs the remote manifest against the local install, downloads only changed files to a staging dir
   (SHA-256 verified, resume-aware), then stages the manifest.
4. Hands off to the shim to apply.

**The shim and rollback.** A running process cannot overwrite its own binaries, so a standalone shim does
the swap while the game is stopped. The game's shim project is one line forwarding to
`KhaozEngine.Updates.UpdaterShim.Main(args)`, built as a `WinExe` (no console flash; the shim attaches the parent
console itself so terminal diagnostics still work); the staged-apply core (`UpdateApplier`) lives in the engine.
On apply the shim waits for the game to exit, writes an `apply-in-progress` marker, pre-flights that every
staged file exists (aborting before touching the install if staging is incomplete), then **atomically
swaps** each staged file over the install (copy-to-temp + same-volume rename, so the on-disk image is
never half-written) **after backing up the existing file into a rollback area**. Any copy or backup
failure restores every backed-up file, leaves the old version intact, and relaunches it: the install is
never left half-new. On success it applies deletions, installs the new manifest, cleans up staging and the
rollback area, and relaunches. The relaunch is **resilient on Windows**: the freshly-written exe can still
be blocked from executing by an in-flight antivirus scan even after it is openable, so instead of a
fire-and-forget launch the shim starts the game, watches for a fast startup failure (`0xc0000142` and
friends), and retries with back-off until it boots (logging each attempt to `updater.log`); if it never
boots the update still stands and the next launch picks it up. For the uncatchable case (power loss
mid-copy) the marker survives and the next launch detects the interrupted apply, so the player can
re-download. This is the fail-closed, crash-safe contract the game inherits for free.

---

## Verify and repair a damaged install

The flow above is blind to a corrupted install, in two compounding ways. Step 1 short-circuits: a client whose
version already equals the published one never reaches step 2, so it never fetches a manifest and never hashes
a byte. And step 3's "local install" picture is the cached `update-manifest.json`, which records the hash each
file is *supposed* to have, so a file damaged AFTER the update that wrote it still reports the correct hash and
the diff comes back empty. The result is a client that reports the right version, says "up to date", and is
rejected by the server's content handshake with nothing the player can do about it.

`UpdateService.VerifyAndRepairAsync` is the deliberate, explicitly invoked way out (a "Verify game files"
button, or a targeted recovery after a handshake rejection). It hashes what is actually on disk, diffs that
against the signed manifest for the current build, and re-downloads plus re-applies whatever does not match,
through the same staging, signature check, download loop, and shim handoff as an ordinary update. It is never
automatic: hashing a real install (~117 files including an 88 MB executable) is far too expensive for the
launch path.

The result is structured, so a game can tell "all 117 files verified, nothing wrong" apart from "3 files were
damaged and have been repaired", and an unreachable feed apart from a clean bill of health. Extraneous files
(present in the install, absent from the manifest) are reported and deliberately never deleted: a fresh scan
cannot tell a leftover from a superseded release apart from the player's own log, screenshot, config, or mod.
Full API, outcomes, and progress reporting: the `KhaozEngine.Updates` README, "Verify and repair a damaged
install".

---

## The in-game overlay and the shim window

Two separate surfaces report update status, and the engine keeps them in one palette with localized text.

- The **in-game overlay** (`KhaozEngine.Gui.UpdateOverlayView` / `UpdateOverlayScreen`, themed by
  `UpdateOverlayTheme`) is the popup drawn inside the running game: it announces an available update, shows
  download progress, prompts the restart-and-apply, and takes a dismiss on a second key. It is a pure
  presenter over the service's `IUpdateStatus`.
- The **shim progress window** (`UpdaterUiOptions`, in `KhaozEngine.Updates`) is the small native window the
  standalone shim shows during the file swap, after the game has exited. Windows-only, a no-op elsewhere.

### Localized overlay text (no subclass needed)

The default `UpdateOverlayTheme` resolves every line through the ambient `LocalizationContext.Catalog`
(`KhaozEngine.App`) against engine-owned `StringId` keys, and falls back to built-in English
(`UpdateOverlayStrings.EnglishDefaults`) when no catalog is wired or a key is absent. A game therefore localizes
the overlay just by adding these keys to its catalog and wiring `LocalizationContext.Catalog` at startup, with no
`UpdateOverlayTheme` subclass. A game that wires a catalog WITHOUT these keys, or wires none at all, still sees
the historical English, never a raw key. Overriding `TitleFor` / `BodyFor` on a theme subclass still fully
replaces this resolution (the override never routes through the catalog).

The standard keys (`UpdateOverlayStrings`), one title and one body per `UpdateState`, with their format
arguments and the English default:

| State | Key | Format args | English default |
|---|---|---|---|
| UpdateAvailable (title) | `update.overlay.available.title` | `{0}` = remote version | `Update Available - v{0}` |
| UpdateAvailable (body) | `update.overlay.available.body` | `{0}` = trigger-key label | `Press [{0}] to download` |
| Downloading (title) | `update.overlay.downloading.title` | none | `Downloading Update...` |
| Downloading (body) | `update.overlay.downloading.body` | `{0}` files, `{1}` total files, `{2}` MB, `{3}` total MB | `Downloading {0}/{1} files ({2:0.0}/{3:0.0} MB)` |
| ReadyToApply (title) | `update.overlay.ready.title` | `{0}` = remote version | `Update v{0} Ready` |
| ReadyToApply (body) | `update.overlay.ready.body` | `{0}` = trigger-key label | `Press [{0}] to restart and apply` |
| Applying (title) | `update.overlay.applying.title` | none | `Applying Update...` |
| Applying (body) | `update.overlay.applying.body` | none | `Game will restart shortly` |
| Failed (title) | `update.overlay.failed.title` | none | `Update Failed` |
| Failed (body) | `update.overlay.failed.body` | `{0}` = trigger-key label | `Press [{0}] to retry` |
| Failed (body, no retry left) | `update.overlay.failed.body.exhausted` | none | `This update could not be installed` |
| Dismiss hint (any dismissible state) | `update.overlay.dismiss.hint` | `{0}` = dismiss-key label | `Press [{0}] to dismiss` |

The overlay resolves through the wired catalog with culture-aware formatting. The English fallback formats with
the invariant culture, so an unlocalized build renders exactly as it did before this feature. The shim window's
own status lines (`InstallingText` / `FinishingText` on `UpdaterUiOptions`) are NOT in this set: they are
separate, game-supplied, already-localized strings.

### One palette for both surfaces

`UpdateOverlayTheme.ToUpdaterUiOptions(...)` (a `KhaozEngine.Gui` extension) derives the shim window palette
from the overlay theme, so a game configures colours once instead of hand-syncing two colour sets. It maps
accent from `ProgressFill`, background from `PanelFill`, and text from `BodyText` (alpha dropped, the native
window is opaque), and takes the window title, heading, logo, and localized status lines as optional arguments:

```csharp
UpdaterUi = theme.ToUpdaterUiOptions(
    windowTitle: BuildConfig.DisplayName,
    installingText: strings.Get("update.installing"),
    finishingText: strings.Get("update.finishing"));
```

The helper lives on the Gui side because `KhaozEngine.Updates` (which owns `UpdaterUiOptions`) has no Gui
dependency: Gui references Updates, so the edge points the right way and `Updates` stays renderer-free.
`UpdaterUiThemeExtensions.ToRgb(Vector4)` exposes the RGBA-float to `(R, G, B)`-byte conversion on its own for
any other hand-mapping a game still needs.

### Dismissing the overlay, and the apply cap

Visibility used to be a pure function of `UpdateState`, so once the flow left `Idle` the panel was on screen
for the rest of the session. An environment that cannot apply (a read-only install dir, an AV lock on the
shim, a full disk) fails the same way on every attempt, which put a player on a loop of retry, download,
failed apply, with closing the game as the only exit (#739). Two mechanisms close that off.

**A dismiss key.** `UpdateOverlayTheme.DismissKey` (default `Escape`, plus `DismissButton`, default gamepad
`B`, and `DismissKeyLabel`) is bound the same way as the trigger and rebound the same way. Pressing it on a
panel the player may decline records that state as dismissed and hides the panel, and the frame is consumed
so the press does not also reach the game below. `UpdateOverlayView.OnDismiss` reports it.

- **Dismissible states** (`UpdateOverlayView.IsDismissible`): `UpdateAvailable`, `ReadyToApply`, `Failed`, `Untrusted`.
  Those are the states waiting on a decision. `Downloading` and `Applying` are not: both report an operation
  the player already started, and the second is a process on its way out.
- **A required update is never dismissible.** The key is refused while `IUpdateStatus.IsRequired`, and
  `UpdateOverlayView.IsShowing` re-checks it, so even a direct `Dismiss(state)` call from game code cannot
  hide a mandatory update that is installing itself.
- **A dismissal is remembered per state**, which is what makes it stick: an in-session recheck cycles through
  `Checking` and lands back on the same offer, and re-showing there would be the same nag in slow motion. The
  panel returns on its own only when the flow reaches a state the player has NOT declined, e.g. a
  `ReadyToApply` after a background download.
- **`UpdateOverlayView.ResetDismissed()`** is the explicit way back, for a game whose own UI re-engages with
  the updater (a Check for updates menu entry). Dismissals otherwise last the session: the view is built once
  per session, so a relaunch already starts with nothing declined.

**A per-session apply cap.** `UpdateService` counts failed apply attempts (`FailedApplyAttempts`) and reports
`ApplyAttemptsExhausted` once the count reaches `UpdateServiceOptions.MaxApplyAttemptsPerSession` (default 2,
non-positive turns the cap off). From that point `UpdateOverlayActions.ResolveAction(IUpdateStatus)` maps
`Failed` to `None` instead of `Retry`, so the overlay stops offering a retry that keeps failing, and the
default theme swaps the failed body for `update.overlay.failed.body.exhausted`. The service logs the spent
budget once at warning, not on every failure. A failed DOWNLOAD is not an apply attempt and does not count.
The cap is an offer policy only: `ApplyUpdate` itself still runs when a caller (the startup gate, a staged
repair) asks for it.

---

## Required (mandatory) updates

A build can be published as a **required** update: the client then installs it with no player interaction
instead of waiting for a keypress. This is the remote-rescue path, a mandatory update reaches a client whose
update UI is otherwise idle, so a stranded build can be pulled onto a fixed version.

**Trust boundary.** Mandatoriness is decided from the `required` bit in the **signed** manifest, never from
the unsigned `latest-<rid>.json` pointer (which the client ignores for every security decision). `UpdateService`
reads `Required` off the verified manifest and exposes it as `IUpdateStatus.IsRequired`.

**Publishing.** Add `--required` to the manifest step so the bit lands in the signed manifest:

```sh
ke-updater manifest --dir <build-dir> --platform <rid> --version <version> --required --output manifest.json
```

A game's `scripts/publish-update.sh` typically gates this behind a `UPDATE_REQUIRED=true` env / workflow input
so normal releases stay optional and only a deliberate re-publish is marked required.

**Client behaviour (auto-download + auto-apply).** Wire the engine's auto-advance policy once, alongside the
player-driven `Trigger`:

```csharp
overlay.OnTrigger += _ => UpdateOverlayActions.Trigger(service);   // optional updates: player-driven
// ...once per frame in the game loop (keeps ApplyUpdate + forced exit on the caller's thread):
UpdateOverlayActions.AutoAdvanceRequired(service);
```

`AutoAdvanceRequired` is a no-op unless `IsRequired`, so optional updates are unchanged. For a required update
it downloads with no keypress and then applies (restart) as soon as files are staged. It does NOT auto-retry a
failed download (that would hot-loop). The overlay still offers the player a keypress retry on `Failed`, until
the session's apply cap is spent (see the apply-cap section above).

**Overlay text.** The default theme swaps in `update.overlay.*.required` variants for a required update (drawn
via `UpdateOverlayTheme.TitleFor(UpdateState, IUpdateStatus)`), which convey mandatoriness and drop the now
inapplicable keypress prompt:

| State | Required key | English default |
|---|---|---|
| UpdateAvailable (title) | `update.overlay.available.title.required` | `Required Update - v{0}` |
| UpdateAvailable (body) | `update.overlay.available.body.required` | `A required update is downloading` |
| Downloading (title) | `update.overlay.downloading.title.required` | `Downloading Required Update...` |
| ReadyToApply (title) | `update.overlay.ready.title.required` | `Required Update v{0} Ready` |
| ReadyToApply (body) | `update.overlay.ready.body.required` | `Restarting to apply` |
| Applying (title) | `update.overlay.applying.title.required` | `Applying Required Update...` |
| Failed (title) | `update.overlay.failed.title.required` | `Required Update Failed` |

A theme that overrides `TitleFor` / `BodyFor` adds its own `IsRequired` branch to localize these; a game using
the default theme just adds the keys above to its catalog.

---

## In-session recheck (long-running games)

The launch-time check only catches a release that already exists when the game boots. A session that
stays open for hours (an MMO client, a server, a game left running) can miss a build published mid-session.
`UpdateService` can re-check on an interval while it is idle, so the same overlay / auto-advance flow then
picks the update up without a restart.

Opt in with `UpdateServiceOptions.RecheckInterval` (a `TimeSpan?`, default `null` = off) and drive it by
calling `UpdateService.Tick(dt)` once per frame from the game loop, right next to the existing
`AutoAdvanceRequired` call:

```csharp
using var service = new UpdateService(new UpdateServiceOptions
{
    // ...Source / CurrentVersion / AppDataDir / TrustedPublicKeys as usual...
    RecheckInterval = TimeSpan.FromMinutes(30),   // opt-in. null (default) keeps existing behaviour
});

// ...once per frame in the game loop, on the same thread as CheckForUpdateAsync:
service.Tick(dt);
UpdateOverlayActions.AutoAdvanceRequired(service);
```

Semantics that matter for a reviewer:

- **Resting-state accumulation.** `Tick` accrues time while the service is `Idle` or `Untrusted`. An
  offered, downloading, ready, applying or failed update zeroes the clock. A whole interval must pass
  before the next check, including recovery from an untrusted feed response.
- **Offline-safe, non-overlapping.** On reaching the interval it starts one fire-and-forget
  `CheckForUpdateAsync`. An unreachable feed returns to `Idle`, and failed trust stays visible as
  `Untrusted`. The service enters `Checking` synchronously so a second Tick cannot overlap the check.
- **A manual check resets the clock.** `CheckForUpdateAsync` zeroes the accumulator, so a gate-driven or
  player-driven check does not get double-fired moments later. Call `Tick` and `CheckForUpdateAsync` from
  the same (game-loop) thread: the clock is owned by that thread.
- **No-op by default.** Leaving `RecheckInterval` null (or non-positive) makes `Tick` a no-op, so a game
  that does not opt in is unchanged. A negative or NaN `dt` counts as zero.

A throwing `StateChanged` subscriber can no longer wedge the service: `SetState` writes the state field
first, then swallows and logs a subscriber exception, so a recheck (or the recovery transition back to
Idle) is never blocked by a broken handler.

---

## Detecting a post-update relaunch

When the shim applies an update it relaunches the game, so the next boot is not an ordinary launch. The
updater records that: right after the apply commits (new binaries verified, manifest installed) and before
it relaunches, the shim writes an `update-applied.json` marker into the game's app-data dir holding the
applied `Version` and the UTC `AppliedAtUtc`. The write is best-effort, so a failure to write it never
fails or rolls back the committed update, and it is written only on a committed apply, never on a rollback
or a deferred (game-still-running) apply.

The `UpdateService` constructor reads that marker once and deletes it, exposing it as the nullable
`PostUpdateRelaunch` (`PostUpdateRelaunchInfo`, with `Version` and `AppliedAtUtc`). This mirrors the
interrupted-apply detection: read once, then delete, so it is non-null only on the boot that immediately
follows an auto-applied update and null on every ordinary launch (a corrupt or unreadable marker is
tolerated as null and still deleted, so a bad file never persists).

The consumer pattern is to suppress a boot-time interruption when the version gap is small, e.g. skip a
"welcome back" / "what's new" prompt on the boot that the game restarted itself into:

```csharp
if (service.PostUpdateRelaunch is { } applied)
{
    // auto-relaunch into applied.Version, completed at applied.AppliedAtUtc: skip the boot prompt
    SkipWelcomeBack();
}
```

---

## macOS: the `.app` re-sign caveat

On macOS the game ships as an `<Game>.app` bundle (for the Finder / Dock icon, see each game's own
`docs/ICONS.md`, which is a per-game file with no engine copy to link to). The updater still patches the **flat payload inside `Contents/MacOS/`** (that directory is
`AppContext.BaseDirectory`, so the engine's default install dir), and the feed stays flat: only the
hand-distributed zip is a bundle.

The engine is **fail-closed** and re-runs `codesign --verify --deep --strict` after applying. A
`--deep --strict` verify checks the whole bundle seal, and an in-place file swap **breaks that seal**. So
before verifying, the applier **re-seals the bundle** (`IUpdaterEnvironment.ResealCodeSignature`, run after
the swap and before the verify): the real environment re-signs the enclosing `.app` **ad-hoc**
(`codesign --force --sign -`, inner-to-outer, no `--deep`), which rebuilds `CodeResources` so the verify
passes again. The re-seal is ad-hoc because an end-user Mac has no Developer ID private key (only CI does),
so it **drops Developer ID / notarization** from the updated bundle. That is acceptable: the updater has
already cleared quarantine and the app has already launched once, so Gatekeeper's quarantined-first-launch
gate is past. If the re-seal (or the verify) fails, the update rolls back exactly as before.

That closes the engine half. The remaining requirement is **consumer-side**: the game's publish CI must
**Developer ID sign + notarize the original `.app`** so its very first launch passes Gatekeeper (a
freshly downloaded, unsigned bundle would be quarantined-blocked on first launch, before the updater ever
runs). Once the original is signed + notarized, in-place self-update completes on macOS the same as
`win-x64` and `linux-x64`. A consuming game whose macOS head is not yet Developer ID signed should document
that first-launch limitation rather than treat a macOS rollback as a bug.

---

## Wiring checklist for a new game

1. Stand up the feed: a storage account + `releases` container (anonymous blob read, HTTPS-only, TLS 1.2),
   and a Key Vault for the signing key.
2. `ke-updater genkey`; upload `private.pem` to Key Vault; commit + embed `public.pem`; wire it into
   `UpdateServiceOptions.TrustedPublicKeys`.
3. Add the one-line shim project (`<OutputType>WinExe</OutputType>`) forwarding to `UpdaterShim.Main`, published next to the game.
4. Construct `UpdateService` and fire the on-launch check (non-fatal on failure). For a long-running
   session, set `RecheckInterval` and call `Tick(dt)` per frame (see [In-session recheck](#in-session-recheck-long-running-games)),
   and read `PostUpdateRelaunch` at startup to suppress a boot prompt after an auto-relaunch (see
   [Detecting a post-update relaunch](#detecting-a-post-update-relaunch)).
5. Add the OIDC federated credential + role assignments and the `publish-clients.yml` CI job (or
   `scripts/publish-update.sh`) that builds, manifests, signs from Key Vault, uploads, and flips the
   pointer last.
6. Tag `vX.Y.Z`; the first publish populates `latest-<rid>.json`. Verify end-to-end on desktop: a running
   older build detects the new version, downloads, applies via the shim, and relaunches, and confirm an
   unsigned or wrong-key manifest is rejected (fail-closed).
7. Record the per-game specifics (feed URL, account, vault, exact CI job) in the game's own
   `docs/UPDATER.md`.
