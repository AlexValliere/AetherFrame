# AetherFrame

A studio for checking Final Fantasy XIV outfits in the real game engine, without logging in. Drop a Penumbra package (`.pmp`) on the window to see it worn, in motion, in any light, and measure where it doesn't fit.

It runs a copy of the Dawntrail benchmark in its own window. It only reads from your installed game and never changes it. The character editor can save a character, on your click, where the game's character creator finds it: in the game's folder under Documents. If you replace one there, the old file stays beside it as `.old`.

## Install

You need Windows x64, about 9 GB of free space and:

- your installed copy of Final Fantasy XIV,
- the original Dawntrail benchmark v1.1 as a ZIP (4 GB),
- the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) for Windows x64.

Then:

1. From [Releases](https://github.com/AlexValliere/AetherFrame/releases/latest), download the ZIP whose name starts with `AetherFrame-Friend`, and extract all of it. The other files there are for updates.
2. Run `Setup.cmd`. It asks for the benchmark ZIP and the game folder, checks every benchmark file, and makes a copy of its own.
3. Open `AetherFrame.exe` and drop an outfit on it.

[START-HERE.txt](tools/share/START-HERE.txt) comes with the ZIP and says where to find the benchmark.

## What it does

- **Outfits**: all clothes with their dyes and options, over the game's own gear if you like. Saved looks bring all of it back.
- **Character**: haircut, face and body, skin, hair, poses, and rain or water on the character.
- **Scene**: a glass winter garden at dusk, a black stage under an eclipse, a desert court at sunset, a neon street in the rain, a lake with a cherry tree or a palace gallery with mirrors, these two in the morning, by day, at sunset, in the evening or at night, all six with a camera's lens, a salon, a plain studio or a place of the game, with its weather, the time of day and ray-traced light.
- **Check fit**: one button looks for skin that shows through in five poses from four sides, and brings you to the worst spots. More tools below it measure a whole motion, the room under the cloth, how a collar or a hem sits all the way round, skin that shows between two pieces, where one layer of the clothes comes through another, what is inside out, or two versions of an outfit.
- **My views**: stay on one shoe in every pose, look through a longer lens, from further away or from near the ground, or keep views of your own.
- **Save picture**: in the shape of the window, 4:5, square or 16:9, and up to three times larger than on the screen.

Ctrl+Z undoes what you changed, up to 100 steps back, and Ctrl+Y redoes it. [News.txt](app/News.txt) says what is new in each version.

The line at the bottom left says when there is a newer version, what is new in it, and installs it. AetherFrame asks GitHub for the newest version when it opens and with every picture run, and sends nothing about you or your outfits. It only installs updates signed by its makers.

## For AI agents

`pictures.cmd` takes pictures of an outfit and measures its fit without opening a window, so an agent that builds outfits can check its own work:

```powershell
.\pictures.cmd "preview" "my-outfit.pmp" --moments Idle "Sprint 14" --views "front hips" "back hips" --materials Real Clipping
```

To try the same outfit on both female Roegadyn clans and both female Hrothgar clans, choose **Body** under **Check fit** or run the following command. The samples use the game body or the installed Bibo+ Medium and leave your character unchanged.

```powershell
.\pictures.cmd "bodies" "my-outfit.pmp" --bodies Roegadyn Hrothgar --moments Idle --views front back --materials Real Clipping
```

For a finished outfit, `--showcase` takes the pictures of its release in the Winter Garden, under the Eclipse, in the Sun Court, in Neon Rain, at the Lake or in the Golden Gallery:

```powershell
.\pictures.cmd "release" "my-outfit.pmp" --showcase
```

```powershell
.\pictures.cmd "release" "my-outfit.pmp" --showcase Eclipse
```

```powershell
.\pictures.cmd "release" "my-outfit.pmp" --showcase "Sun Court"
```

```powershell
.\pictures.cmd "release" "my-outfit.pmp" --showcase "Neon Rain"
```

```powershell
.\pictures.cmd "release" "my-outfit.pmp" --showcase Lake --time Night
```

```powershell
.\pictures.cmd "release" "my-outfit.pmp" --showcase "Golden Gallery" --time Sunset
```

The [guide for AI agents](tools/share/AGENTS.md) says which check answers which question, and how to read it. It comes with every release. The other files beside the pictures hold folder names of your PC, so share the PNG files alone.

## Build it yourself

You need Visual Studio 2022 or its Build Tools with **Desktop development with C++** and a Windows 11 SDK, and the .NET 10 SDK. Run:

```powershell
.\build.cmd
```

This makes `AetherFrame.exe` and `build\engine\dinput8.dll`. To try them, close AetherFrame, copy the program over the one in a folder that `Setup.cmd` prepared, and the DLL over the one in its `benchmark\game` folder. Copy both, because a released program puts its own engine back. A program you built yourself never looks for updates.

- `app/` is the window and the pictures, in C# with WPF.
- `engine/` is the component that the benchmark loads, in C++. Its addresses fit benchmark v1.1 only.
- `tools/make_skin.py` makes `skin.bin`, the small shapes of the skin, with Python and NumPy. You don't need it, because every release has the file.
- `tools/share/` has the setup and the guides that come with a release.

Run `dotnet run --file tools/TestRaceSkin.cs` to test skin selection without game files. To check a build in a prepared copy, see [TestBodyPreviews.ps1](tools/TestBodyPreviews.ps1). When testing an upgrade, copy `Setup.ps1` and `Install-Body.ps1` from `tools/share/` too.

This is the source of the program and the engine in each release. The files of AetherFrame's own places, the Studio, Stripes, the Salon, the Winter Garden, the Eclipse, the Sun Court, Neon Rain, the Lake and the Golden Gallery, come with the releases only.

## Good to know

AetherFrame is made by fans. It isn't affiliated with or endorsed by Square Enix. FINAL FANTASY XIV is a trademark of Square Enix Holdings Co., Ltd. No files of the game or the benchmark are included, here or in the releases. Small parts of the engine component, such as light passing through surfaces and leaves bent by the wind, follow how the game's own shaders work, so that its rays match the game's picture. Walking and jumping use the game's own numbers. Square Enix licenses the benchmark for performance testing only, and other uses require its permission.

Outfits belong to their authors. Follow their terms before you share pictures or changed versions. The pictures also show Square Enix's work, without the benchmark's logo and copyright line, so credit Square Enix when you share them.

## Licence

Copyright 2026 AlexValliere. AetherFrame is under the [Apache License 2.0](LICENSE.txt). You may use it, change it and publish it, also in a changed version. Whoever gets it from you must also get the licence and what [NOTICE.txt](NOTICE.txt) says. Keep the copyright notices, and mark the files that you changed. The licence doesn't include the name AetherFrame, so give a changed version a name of its own.

AetherFrame uses [MinHook](https://github.com/TsudaKageyu/minhook) ([licence](engine/minhook/LICENSE.txt)) and [Lumina](https://github.com/NotAdam/Lumina). The body mod Bibo+ isn't included. Setup can install the [Bibo+ package](https://www.xivmodarchive.com/modid/29029) that you downloaded yourself. Most clothes made for Bibo+ are invisible without it.
