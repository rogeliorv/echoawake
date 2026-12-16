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
awake. EchoAwake is a separate, minimal reimplementation for this one problem: a single C# file you can read
in a few minutes, built on your own PC with the compiler that ships with Windows. You download no binaries.

## Install

1. Download this repository (Code → Download ZIP) and unzip it, or `git clone` it.
2. Pair and connect your Echo to the PC as usual. In the Alexa app, use Devices → your Echo → Bluetooth Devices → Pair a new device, or say "Alexa, pair".
3. Double-click `install.cmd`.

The installer builds `EchoAwake.exe` into `%LOCALAPPDATA%\Programs\EchoAwake`, prints the audio outputs with
the chosen one marked `*`, starts EchoAwake and adds it to your sign-in programs (no admin rights needed).
To upgrade, run `install.cmd` again.

To check that it works, leave the PC silent for a couple of minutes, then play a sound. The Echo should play it
without the announcement.

## Uninstall

Double-click `uninstall.cmd`. It stops EchoAwake, removes it from sign-in, and deletes its folder.

## Options

| Option | What it does |
|---|---|
| `--device <text>` | Use the output whose name contains this text. Default `(Echo`, which matches the standard Echo names such as `Speakers (Echo Dot-XYZ)`. |
| `--list` | Print the audio outputs and mark the one that would be used. Run as `EchoAwake.exe --list \| more`. |
| `--log` | Write connects and disconnects to `EchoAwake.log` next to the exe. The installer turns this on. |

Pass options to the installer and they are kept for every start, for example `install.cmd --device Kitchen`.
Use a single word without spaces.

## Troubleshooting

- **The installer says no device matches.** Your Echo is not connected, or Windows names it differently
  (for example, Windows uses a different language).
  Run `install.cmd --device <part of the name>` using a word from the `--list` output.
- **Still hearing "Playing from".** Open `%LOCALAPPDATA%\Programs\EchoAwake\EchoAwake.log`. It should show
  `WASAPI started` and no repeated `audio recovery` lines. Make sure the Echo is the output that `--list` marks.
- **The Echo disconnects and reconnects.** EchoAwake reopens the stream by itself, checking every 10 seconds.
  The Echo still says "Now connected to…" when Bluetooth reconnects, which EchoAwake can't prevent.
  After a power cut the Echo may come back paired but without audio. In that case, open Settings →
  Bluetooth & devices, choose the Echo and press Connect. EchoAwake picks it up within about 10 seconds.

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
  On a laptop, sleep it by hand or run `uninstall.cmd`.
- EchoAwake never opens the Echo's "Hands-Free" output, because that would switch the Echo into
  low-quality call mode.
- Other Bluetooth speakers that announce or chime when audio starts can use it too, with `--device`.
- It needs Windows 10 or 11 with .NET Framework 4, which is built in.

## License

MIT. See [LICENSE](LICENSE).

## Development

Run `powershell -NoProfile -File tests/run.ps1` to build and run the signal tests with Windows' built-in
compiler. They cover PCM and floating-point mix formats, packet continuity, signal levels, and long-running
frame counters, plus native buffer writes and device-invalidation errors. Hardware playback and long-session Bluetooth latency require testing with an actual Echo.
