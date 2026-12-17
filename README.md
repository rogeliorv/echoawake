# EchoAwake: stop Echo Dot "Playing from" announcements on Windows

Stop Alexa saying **"Playing from my computer"** or **"Now playing from Desktop"** whenever audio resumes
after silence. EchoAwake is a free, open-source utility for using an Amazon Echo Dot as a Bluetooth speaker
on Windows 10 or Windows 11.

It keeps the Bluetooth audio stream awake with an inaudible signal, preventing repeated playback-start
announcements when you play a video, music, or a notification sound after inactivity.

![Without EchoAwake, Windows closes the Bluetooth stream after silence and the Echo announces "Playing from PC" before the next sound. With EchoAwake, an inaudible signal keeps the stream open and sounds play directly.](docs/how-it-works.png)

## Why does my Echo Dot keep saying "Playing from"?

You pair an Echo (Dot, Pop, Studio, Show…) with a Windows PC and use it as the PC's speaker. Then:

- After a period of silence, Windows can stop the audio stream even while Bluetooth stays connected.
- The next sound, even a tiny notification at 3 a.m., makes Windows start the stream again.
- The Echo treats every new stream as new playback and announces "Playing from &lt;your PC&gt;" before the sound.

There is no setting to turn this off. The Alexa app has none, and neither Do Not Disturb nor Brief Mode
stops it, because the Echo itself makes the announcement.

## Keep the Echo Bluetooth audio stream awake

Never let the stream stop. EchoAwake runs in the background and plays a continuous, inaudible signal to the
Echo, so Windows keeps the Bluetooth stream open. With the stream already open, real sounds play straight
through and the Echo has nothing to announce.

The signal is a tiny pulse in each channel every 1/50 of a second, alternating in sign. Its amplitude is
equivalent to one step in 16-bit audio (a peak of about -90 dBFS and RMS around -120 dBFS); all remaining
samples are zero. EchoAwake uses the output's native Windows mix format, including floating-point audio.
At normal volumes, Bluetooth compression most likely rounds the signal down to pure silence.

Audio is sent through event-driven, shared-mode WASAPI. EchoAwake requests the endpoint's smallest default
buffer and writes only the frames Windows reports as available, rather than queuing seconds of keepalive
audio. Other applications share the output normally. This limits EchoAwake's own queued audio; it does not
measure or guarantee the Echo's end-to-end Bluetooth latency.

The idea comes from [Sound Keeper](https://github.com/vrubleg/soundkeeper), which keeps any audio device
awake. EchoAwake is a separate, minimal reimplementation for this one problem: a small C# application
using only Windows audio APIs. Download the installer below, or build it locally
with the compiler that ships with Windows.

## Download and install

**[Download EchoAwake for Windows](https://github.com/rogeliorv/echoawake/releases/latest/download/EchoAwake-Setup.exe)**

1. Pair and connect the Echo in Windows Bluetooth settings.
2. Open **EchoAwake-Setup.exe**, choose your Echo audio output, and click **Install**.
3. Close the setup window. EchoAwake runs quietly in the background.

The installer works offline and needs no administrator access. It installs for your account in
`%LOCALAPPDATA%\Programs\EchoAwake`, adds an EchoAwake shortcut to Start, and offers a **Start when I sign in**
checkbox. Open **EchoAwake** from Start to change the output or startup setting. To upgrade, download and
run the new installer; previous program files are archived and existing device selection is retained.

One AnyCPU download covers 32-bit and 64-bit Windows 10/11 with the included .NET Framework runtime.
Windows 11 on Arm is expected to work through emulation but has not been tested on Arm hardware.

### Download verification and Windows warnings

Releases include **SHA256SUMS.txt**. In PowerShell, run `Get-FileHash .\EchoAwake-Setup.exe -Algorithm SHA256`
and compare its hash with that file to verify the downloaded bytes.

The installer is currently unsigned. Windows SmartScreen may show a warning, and Smart App Control or
organization policy may block it. Verify the source and download before deciding whether to run it; this
project does not ask you to disable Windows security. Building from source is also available below.

### Build and install from source

Download the repository ZIP from **Code → Download ZIP**, extract it, then double-click **install.cmd**.
It builds the app and installer locally using Windows' built-in C# compiler, then opens the same setup window.
No SDK, package manager or external libraries are downloaded. You can also run
`powershell -NoProfile -File build.ps1`; output is placed in `dist/<version>/`.

To check playback, leave the PC silent for a couple of minutes, then play a sound. The Echo should play it
without the playback-start announcement.

## Uninstall

Open **Settings → Apps → Installed apps → EchoAwake → Uninstall**, or open **EchoAwake** from Start and click
**Uninstall**. On Windows 10, use **Apps & features**. The source checkout's **uninstall.cmd** also opens the
uninstaller, including for older source-built installations.

After confirmation, EchoAwake stops, removes its sign-in and Windows app entries, and moves its program files
and logs into `%LOCALAPPDATA%\Programs\EchoAwake-Archive`. Files are archived rather than deleted.

## Options

| Option | What it does |
|---|---|
| `--device <text>` | Use the output whose name contains this text. Default `(Echo`, which matches the standard Echo names such as `Speakers (Echo Dot-XYZ)`. |
| `--list` | Print the audio outputs and mark the one that would be used. Run as `EchoAwake.exe --list \| more`. |
| `--resync-now` | Request a reconnect of the saved Bluetooth audio output. |
| `--log` | Write connects and disconnects to `EchoAwake.log` next to the exe. The installer turns this on. |

Choosing a listed output binds EchoAwake to that Windows audio endpoint; it waits for that output instead
of switching to another speaker with a similar name. Typed names and older saved name matches retain
their matching behavior. After removing and re-pairing an Echo, reselect it in Setup if it stays offline.

Setup keeps the readable name in `device.txt` next to the installed app. You can also preselect it when
building from source: `install.cmd --device "Kitchen"`. Names containing spaces are supported.

## Periodic audio resync

If sound gradually falls seconds behind video and reconnecting restores sync, Setup offers
**Reconnect Bluetooth audio every** (1–1440 minutes) and **Resync now**. Automatic reconnect is off by
default. Both controls briefly interrupt the selected Bluetooth audio output; Alexa may announce the
connection again. Other Bluetooth devices remain connected. The driver must support targeted audio
reconnect; unsupported outputs are rejected.

This is a workaround, not a confirmed diagnosis or guarantee of long-session sync. Windows' buffer size
does not measure the Echo's playback delay. The timer restarts when a stream opens. A failed reset disables
automatic resets for that output during the current worker session and records the reason in the log.
Setup stores the interval in `resync-minutes.txt` next to the app (`0` disables it); use Setup to apply changes.
Explicit `--device` overrides do not inherit the saved timer.

## Troubleshooting

- **My Echo is not listed.** Your Echo is not connected, or Windows names it differently
  (for example, Windows uses a different language).
  Open EchoAwake from Start, connect the speaker and click **Refresh**, or enter part of its output name.
- **Still hearing "Playing from".** Open `%LOCALAPPDATA%\Programs\EchoAwake\EchoAwake.log`. It should show
  `WASAPI started` and no repeated `audio recovery` lines. Make sure the Echo is the output that `--list` marks.
- **The Echo disconnects and reconnects.** EchoAwake reopens the stream by itself, checking every 10 seconds.
  The Echo still says "Now connected to…" when Bluetooth reconnects, which EchoAwake can't prevent.
  After a power cut the Echo may come back paired but without audio. In that case, open Settings →
  Bluetooth & devices, choose the Echo and press Connect. EchoAwake picks it up within about 10 seconds.

- **Saved settings are locked or empty.** Explicit `--device` options still work. Background playback
  retries unreadable settings rather than choosing a different speaker. Uninstall remains available;
  Setup can repair empty settings once you choose an output.
- **Audio becomes delayed.** The log includes the local buffer duration and any recovery errors. The local
  buffer duration is not a measurement of Bluetooth latency. After upgrading, EchoAwake uses the native
  WASAPI output path instead of the previous fixed-rate, two-second waveOut queue.

## Frequently asked questions

### Can I disable Alexa's "Now playing from Desktop" notification?

EchoAwake prevents the repeated "Playing from" announcement by keeping the Windows audio stream active.
It is a workaround for playback resuming after idle; it does not change Alexa's notification settings.
The Echo can still announce "Now connected to" when the actual Bluetooth connection is established.

### Does this fix an Echo Dot that disconnects after inactivity?

If audio stops streaming after silence but the Echo remains connected in Windows Bluetooth settings,
EchoAwake is intended to keep that stream alive. It does not repair pairing failures, wireless interference,
or a Bluetooth connection that drops entirely. After Bluetooth reconnects, it reopens the audio stream.

### Where have other Echo users reported this problem?

- [Echo announces "Playing from" whenever audio resumes](https://www.reddit.com/r/amazonecho/comments/g1413l/anyone_know_how_to_get_echo_to_stop_announcing/) — Windows laptop audio after idle.
- [Disable "Now playing from Desktop" and Bluetooth notifications](https://www.amazonforum.com/s/question/0D56Q000086Kua6SAC/how-can-i-disable-alexa-system-notifications-ie-now-playing-from-desktop-bluetooth-connected) — videos, music and system sounds after desktop inactivity.
- [Can't turn off "Playing from" notification](https://in.amazonforum.com/s/question/0D5at000012Yd0UCAS/cant-turn-off-playing-from-notification) — Echo Dot playback-start announcements after Bluetooth inactivity.

## Things to know

- Windows does not go to sleep on its own while an audio stream is open. This suits a PC that stays on.
  On a laptop, sleep it by hand or uninstall EchoAwake through Windows Settings.
- EchoAwake excludes outputs whose names identify them as "Hands-Free". Other applications using
  a Bluetooth microphone can still make Windows switch to a lower-quality call profile.
- Other Bluetooth speakers that announce or chime when audio starts can use it too, with `--device`.
- It needs Windows 10 or 11 with the included .NET Framework 4.x runtime.

## License

MIT. See [LICENSE](LICENSE).

## Development

Run `powershell -NoProfile -File tests/run.ps1` to build and run the signal tests with Windows' built-in
compiler. They cover PCM and floating-point mix formats, packet continuity, signal levels, long-running
frame counters, native buffer writes and device-invalidation errors. Installer tests cover fresh installs,
upgrades, rollback, Windows registration, exact-path process handling and archive-based removal in isolated
test locations. Hardware playback and long-session Bluetooth latency require an actual Echo.

## Security and validation

See the [security review and known limitations](docs/SECURITY-REVIEW.md) for the reviewed scope, fixes,
validation evidence and remaining platform constraints.
