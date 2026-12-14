# ASCII Clownfish screensaver

This project extends the original work of [sapozhkov](https://github.com/sapozhkov): the
**Clownfish & anemone** scene from [ASCII Lab](https://github.com/sapozhkov/ascii-lab-public/tree/main/01-clownfish).
It packages that animation so you can use it directly on Windows, as a screensaver or as an animated desktop wallpaper.
The simulation, art and animation are sapozhkov's. This project adds the Windows screensaver, the widened 16:9 view and the wallpaper video.

The original is a tall 90-column frame. Here it is widened to 274 columns so it fills a 16:9 screen.
The fish, its 22-second route, the anemone and the camera that follows the fish (zoom included) are unchanged.
Every monitor gets a copy. Any key press, click or mouse movement closes it.

## Install

1. Copy the screensaver into the Windows system folder, so it is listed with the built-in ones (this asks for admin approval):
   ```powershell
   Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile', '-Command', "Copy-Item -LiteralPath '$PWD\saver\ClownfishSaver.scr' -Destination '$env:WINDIR\System32\Clownfish.scr' -Force"
   ```
   Run it from this folder. Do it again after every rebuild, because Windows runs the copy, not `saver\ClownfishSaver.scr`.
2. In **Settings → Personalization → Lock screen → Screen saver**, pick **Clownfish** from the list, set the wait time and click **OK**.

To try it straight away, double-click the `.scr` file.

## Animated wallpaper (Lively Wallpaper)

`wallpaper\clownfish_1080p30.mp4` is the same wide scene as a 22-second seamless loop: H.264 High, 1920x1080, 30 fps, about 26 MB.
In Lively Wallpaper, click **+** (Add wallpaper), choose the file, then set it as your wallpaper.

Rebuild it from the baked frames (needs FFmpeg, installed with `winget install Gyan.FFmpeg`):

```powershell
.\.venv\Scripts\python.exe -I bake\make_mp4.py upstream saver\data\wide.bin.gz wallpaper\clownfish_1080p30.mp4 "$env:LOCALAPPDATA\Microsoft\WinGet\Links\ffmpeg.exe"
```

## How it is built

The original is a Python/NumPy simulation that is too heavy to run live, so it is baked once:

| Path | What it is |
| --- | --- |
| `upstream/` | The unmodified `clownfish.py` and helpers from the ASCII Lab repo |
| `bake/bake.py` | Runs the simulation and records every frame's characters and colours to `saver/data/wide.bin.gz` |
| `bake/wide_preview.py` | Saves sample PNGs of the widened scene |
| `saver/ClownfishSaver.cs` | The screensaver. It plays the frames back, draws the letters with Consolas and recreates the original glow. |
| `saver/build.ps1` | Compiles both `.scr` files with the C# compiler built into Windows and embeds their data, so each screensaver is a single file. `-Only Clownfish` or `-Only Matrix` builds one. |

### Rebuild

```powershell
.\.venv\Scripts\python.exe -I bake\bake.py upstream wide saver\data\wide.bin.gz
.\saver\build.ps1
```

`ClownfishSaver.scr /r out.png <seconds> <width> <height>` renders one screensaver frame to a file.

The earlier three-panel version is still available from `bake.py`: `center` bakes the original 90 columns and `still` bakes a fish-less anemone.
The current screensaver code no longer uses them.

## Typewriter Rain (`saver/MatrixSaver.scr`)

A second screensaver: digital rain set on a typewriter. When it starts, the desktop dissolves grain by grain into beige paper (#C7C3A5).
Then strands of 15-50 ASCII characters scroll slowly down the screen as a whole, in EB Garamond, inked in charcoal (#171717).
As a strand falls, a few of its characters at a time blend into other characters, each flashing pure black and settling back to charcoal. Its top fifth thins out.
Each letter sits a pixel or so off its line and carries uneven ribbon ink.
Each strand fades out around a curved line, high on the left of the screen and low on the right, and every strand moves that point a little up or down.

Every 20-40 seconds a strand carries a phrase in pure black (#000000) bold capitals. Once the whole phrase is on screen the strand stops for 10-15 seconds. Then it falls on, and the phrase's letters break up one by one into ordinary characters, each with the same black flash, as it fades.

Install it the same way as Clownfish, under its own name:

```powershell
Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile', '-Command', "Copy-Item -LiteralPath '$PWD\saver\MatrixSaver.scr' -Destination '$env:WINDIR\System32\TypewriterRain.scr' -Force"
```

Colours, text size, speeds, the fade curve (`FadeCurve`), the phrases and their timing are constants in the `Look` class at the top of `saver/MatrixSaver.cs`.
`MatrixSaver.scr /r out.png <seconds> <width> <height> [seed]` renders one frame to a file and prints when phrases were held and released.

The typeface is [EB Garamond](https://github.com/octaviopardo/EBGaramond12) under the SIL Open Font License (`saver/fonts/OFL.txt`). It is built into the `.scr`.

## Credit and licence

The clownfish animation, simulation and art belong to the ASCII Lab author. Their repository has no licence file, so this
adaptation is for personal use. Ask the author before sharing the `.scr` or the baked frames.
