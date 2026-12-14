# EchoAwake

Stops an Amazon Echo used as a Windows Bluetooth speaker from saying **"Playing from &lt;your PC&gt;"**
every time the computer makes a sound after a quiet spell.

![Without EchoAwake, Windows closes the Bluetooth stream after silence and the Echo announces "Playing from PC" before the next sound. With EchoAwake, an inaudible signal keeps the stream open and sounds play directly.](docs/how-it-works.svg)

## The problem

You pair an Echo (Dot, Pop, Studio, Show…) with a Windows PC and use it as the PC's speaker. Then:

- After a few seconds of silence, Windows stops sending audio over Bluetooth to save power.
- The next sound, even a tiny notification at 3 a.m., makes Windows start the stream again.
- The Echo treats every new stream as new playback and announces "Playing from &lt;your PC&gt;" before the sound.

There is no setting to turn this off. The Alexa app has none, and neither Do Not Disturb nor Brief Mode
stops it, because the Echo itself makes the announcement.

## The solution

Never let the stream stop. EchoAwake runs in the background and plays a continuous, inaudible signal to the
Echo, so Windows keeps the Bluetooth stream open. With the stream already open, real sounds play straight
through and the Echo has nothing to announce.

The signal is a single sample at the smallest possible level (±1 step out of 32,768 in 16-bit audio) every
1/50 of a second. Every other sample is zero. That is a peak of −90 dBFS and an average (RMS) level of about
−120 dBFS, far below what humans, dogs, cats or any other animal can hear, even with the Echo at full volume.
At normal volumes, Bluetooth compression most likely rounds it down to pure silence.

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
  (for example, another language puts a long prefix before it and the name gets cut at 31 characters).
  Run `install.cmd --device <part of the name>` using a word from the `--list` output.
- **Still hearing "Playing from".** Open `%LOCALAPPDATA%\Programs\EchoAwake\EchoAwake.log`. It should show
  `playing on device N` and no repeated `closed` lines. Make sure the Echo is the output that `--list` marks.
- **The Echo disconnects and reconnects.** EchoAwake reopens the stream by itself, checking every 10 seconds.
  The Echo still says "Now connected to…" when Bluetooth reconnects, which EchoAwake can't prevent.
  After a power cut the Echo may come back paired but without audio. In that case, open Settings →
  Bluetooth & devices, choose the Echo and press Connect. EchoAwake picks it up within about 10 seconds.

## Things to know

- Windows does not go to sleep on its own while an audio stream is open. This suits a PC that stays on.
  On a laptop, sleep it by hand or run `uninstall.cmd`.
- EchoAwake never opens the Echo's "Hands-Free" output, because that would switch the Echo into
  low-quality call mode.
- Other Bluetooth speakers that announce or chime when audio starts can use it too, with `--device`.
- It needs Windows 10 or 11 with .NET Framework 4, which is built in.

## License

MIT. See [LICENSE](LICENSE).
