# Security review and validation

This review covers the audio worker, graphical installer, local build scripts, Windows registration,
process termination, upgrade/removal recovery, and published release packaging. The original source was
reviewed at commit `75fa3ee` (1.0.0); the corrections below ship in **1.0.1**.

## Findings corrected

| Finding | Effect | Correction and evidence |
|---|---|---|
| Settings were read before explicit options and outside recovery. | An exclusive lock could crash playback/listing and block uninstall; empty files also escaped recovery. | Overrides bypass settings; the worker retries read failures; listing returns controlled errors; uninstall skips settings; Setup repairs empty selections. Tested with real locked/blank files and subprocesses. |
| A substring could outrank the output chosen in Setup. | A different speaker with a similar name could receive the keepalive. | Dropdown choices save the Windows endpoint identity. A missing chosen endpoint waits rather than retargeting. Exact names outrank substrings in name mode. Duplicate-name, missing-device and saved-name migration regressions pass. |
| A later shutdown failure could hide an earlier successful stop. | Failed upgrades or removal could leave the previous worker stopped. | Successful stops are tracked immediately; rollback attempts restoration and restart independently. Partial-stop regressions pass. |
| A predictable global setup mutex was trusted solely by name. | Another local account could reserve its name and block setup. | The primary lock is a file under a protected user directory. The old-version guard checks ownership and ignores untrusted, inaccessible or wrong-type objects. Exclusive-lock, old-version and event-name-collision regressions pass. |
| Removal launched a helper directly from the resolved temporary directory. | Shared or permissive temporary storage exposed executable, sidecar and dependency-search paths to other principals. | Helper and working directory now use protected per-user storage. A windowless executable probe verifies the actual copy/launch path. This was conditional exposure, not a demonstrated default elevation exploit. |
| Some log and shortcut writes followed linked files. | A writable alias could alter another file accessible to the same account. | Logging opens the leaf without following reparse points and rejects multi-link handles. Shortcut creation and restoration stage new files before replacement. Native hard-link tests verify original file contents remain unchanged. |
| A source-wrapper status message expanded an unquoted path. | Legal path metacharacters could become batch syntax. | The branch now uses a label and quoted output. A complete source build passes from a directory containing spaces, parentheses and an ampersand. |

## Security properties checked

- The manifest requests `asInvoker` with `uiAccess=false`; normal installation needs no elevation.
- Startup, uninstall registration and shortcuts are scoped to the current Windows user. No driver,
  service, scheduled task or machine-wide startup entry is installed.
- The shipped application has no downloader, telemetry, credential reader, microphone capture or
  project-file upload. Windows identity is used for access-control decisions.
- Process termination checks the executable path, terminates and waits on the same opened handle.
  The helper's parent-process wait never terminates the parent.
- Maintenance storage disables inherited permissions and grants access to the current user, SYSTEM
  and Administrators. Removal executes its helper outside the installed program directory.
- This assembly's explicit native imports resolve through System32. Framework and COM loading still
  rely on the normal Windows trust model.
- Executable replacements are fully staged and flushed before promotion; backups precede replacement.
  Expected exceptions trigger rollback. No application or log files are intentionally deleted.

No confirmed default privilege-escalation or remote-code-execution path was found in the reviewed source.
This is a bounded source and behavior review, not a certification or proof that no bugs exist.

## Validation

- **83 installer/security checks** pass under both 64-bit and 32-bit .NET Framework runtimes.
- **90 audio formats** pass signal-level, packet-continuity, long-counter and invalidation tests.
- Native checks cover registry entries, shortcut creation/removal, exact-path process handling, linked
  files, private storage, helper execution and source-wrapper quoting.
- Filesystem fixtures and maintenance locks use isolated scratch locations. Registry fixtures use
  unique test entries and leave the installed application's registrations alone.
- The installer is rendered offscreen for visual inspection without injecting desktop input.
- Release checks compare the embedded worker and license with their build inputs, verify AnyCPU and
  the non-admin manifest, and compare the public download with its published SHA-256 checksum.

## Expected constraints

- The installer is **unsigned**. A checksum from the same GitHub release checks downloaded bytes;
  it does not authenticate a publisher independently. SmartScreen, Smart App Control or organization
  policy can warn or block execution. The project does not disable these protections.
- Windows 10/11 is the target. Windows 11 on Arm is expected to use emulation, but Arm hardware has
  not been tested. Testing both CLR widths on Windows x64 does not cover every driver or OS build.
- Continuous Bluetooth audio can prevent automatic sleep and consume additional power. Explicit
  sleep remains available. The installer explains this tradeoff.
- The local WASAPI buffer duration does not measure sound leaving the Echo. Driver/firmware delay,
  long-session audible drift and Bluetooth profile changes require hardware observation.
- Real radio disconnects and pairing failures are outside an audio keepalive's control. Removing and
  re-pairing can create a new endpoint, which should be reselected in Setup.
- Normal profile redirection follows Windows filesystem behavior. Access remains limited by the
  caller's account; this program is not a sandbox against malicious code already running as that user.
- Archives and private maintenance copies are retained. External file locks can prevent an operation;
  handled failures restore the prior installation. Power loss can require rerunning Setup to repair.

## Version 1.0.2: optional targeted audio reconnect (removed in 1.0.3)

Reviewed the timer, endpoint-bound request file and native control path. Automatic reconnect defaults off.
The selected endpoint's topology identifies its audio adapter. Documented KSPROPSETID_BtAudio one-shot
properties disconnect and reconnect that audio device, with support checks and observed state transitions.
Reconnect is attempted even when disconnect reports an error. Setup and reset share a per-installation
lock so updates cannot terminate the worker mid-reset. A reset failure stops automatic retries for that
output during the worker session. No radio reset, service change, driver installation or admin requirement
was added. Reconnect interrupts audio and may trigger an Alexa announcement.

There are no new network requests, telemetry, credential reads or external packages. Settings participate
in installation rollback. Processed manual requests and replaced installation files are archived.
Validation passed 110 installer/control checks, including scheduling, endpoint binding, settings rollback
and reconnect after errors, plus 90 audio formats. A physical Echo disconnected and reconnected using this
API. Local endpoint state and buffer size do not measure acoustic latency or establish its cause.
## Version 1.0.3: keep the connection intact

Removed the reconnect timer, request CLI, native Bluetooth controls and installer controls. Their source is
archived and excluded from every build. Old settings and request files are archived transactionally during
upgrade, and restored on failure. The worker ignores them even if copied back. The setup/reset coordination
lock remains solely to upgrade safely from a 1.0.2 worker that might already be reconnecting.

The render loop performs no filesystem operations. A bounded asynchronous log queue handles diagnostics;
slow or locked storage cannot block rendering. Float signal samples are precomputed, removing per-pulse
allocations. The rendering thread registers for MMCSS Audio and reverts on exit. Only two quick retries
are allowed after an audio fault before normal backoff; no periodic stream restart was added.

Render-health logs measure local padding and wake gaps, not acoustic latency. Tests cover legacy-setting
migration and rollback, starvation counters and recovery backoff, in addition to audio formats and the
existing installer/security cases. No end-to-end long-session latency fix has been established by these tests.
No network calls, packages, credential reads or new persistence are added. avrt.dll loads from System32.