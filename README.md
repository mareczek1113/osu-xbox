<div align="center">

<img src="https://github.com/ppy/osu/blob/master/assets/lazer.png" width="100" alt="osu! logo">

# osu! Xbox

### Bringing osu!lazer to Xbox Series X|S.

An unofficial port bringing osu!lazer to Xbox Series X|S using UWP technologies.

<br>

![Status](https://img.shields.io/badge/STATUS-FIRST_BIG_UPDATE-ff66aa?style=for-the-badge)
![Platform](https://img.shields.io/badge/PLATFORM-XBOX_SERIES_X%7CS-ff66aa?style=for-the-badge)
![Language](https://img.shields.io/badge/LANGUAGE-C%23-ff66aa?style=for-the-badge)
![Project](https://img.shields.io/badge/PROJECT-OSU!LAZER-ff66aa?style=for-the-badge)

<br>

**The first public release is now available!**

The full game is running on Xbox Series S and Xbox Series X, with graphics, audio, controller pointer support, menu navigation, controller-based gameplay, USB mouse support, a launcher with update checks, and beatmap and skin importing working.

**[Download the latest release](https://github.com/mareczek1113/osu-xbox/releases)**

</div>

---

## **About**

osu! Xbox is an independent project bringing [osu!lazer](https://github.com/ppy/osu) to Xbox Series X|S.

The project adapts osu!'s existing codebase and framework to work within an Xbox environment using UWP.

The full game is running on both Xbox Series S and Xbox Series X, with graphics rendering and audio playback working.

Beatmaps and skins can be imported through Xbox Device Portal, and beatmaps can also be downloaded inside the app from the launcher's Import screen.

**Current milestone:** The first public release is available. osu!lazer runs on Xbox Series X|S with graphics, audio, controller input, USB mouse support, a launcher, and beatmap and skin importing working.

## **Testing and Bug Reports**

Testing is now greatly appreciated!

The first public release is available, and feedback from Xbox users is really important to help improve osu! Xbox.

If you use the app, please help test it and look out for:

- Bugs and unexpected behaviour.
- Performance issues, including lag or stuttering.
- Audio or graphics problems.
- Controller input issues.
- Problems importing beatmaps or skins.
- Crashes or other stability issues.

**Found a bug or performance issue?**

Please create a [GitHub Issue](https://github.com/mareczek1113/osu-xbox/issues) and include as much information as possible.

**Important: Please attach your `status.txt` file to the issue.**

You can find it in the game's `LocalState` folder through Xbox Device Portal:

```text
LocalAppData
└── osu! Xbox
    └── LocalState
        └── status.txt
```

## **Technology**

| Component | Technology |
|---|---|
| Original game | osu!lazer |
| Main language | C# |
| Framework | Modified osu!framework |
| Target platform | Xbox Series X\|S |
| Platform technology | UWP |
| Graphics | Working Xbox graphics implementation |
| Audio | Working Xbox audio implementation |
| Compilation | .NET / NativeAOT |

## **Development Status**

| Component | Status |
|---|---|
| Xbox application startup | Working |
| Full osu!lazer integration | Working |
| Graphics rendering | Working |
| Audio playback | Working |
| Xbox platform integration | Working |
| Framework adaptation | Working |
| Controller pointer and menus | Working |
| Controller-based gameplay | Working |
| Launcher and update check | Working |
| Beatmap importing (Device Portal) | Working |
| Beatmap download in the launcher | Working |
| Skin importing (Device Portal) | Working |
| USB mouse | Working |
| Xbox Series S testing | Tested |
| Xbox Series X testing | Tested |
| Xbox One testing | Tested by a user |
| First public release | Available |

**Status key**

- **Working:** Feature is functional.
- **In progress:** Further development or testing is needed.

## **Current Focus: Controller Support**

With the full game running on Xbox and graphics and audio operational, development is focused on polishing controller input.

### **Controller pointer and menus**

With a controller, the Xbox acts as a mouse-driven osu! machine:

| Input | Action |
|---|---|
| Left stick (default) | Move the cursor |
| Right stick (default) | Scroll menus |
| A | Left click |
| Left trigger (held) | Precision mode, slows the cursor down |
| Menu button | Pause while playing, back in menus (can be switched off) |
| View button | Open the on-screen keyboard when a text box is active |

Open **Settings → Input → Gamepad (UWP)** to configure controller input.

- **Move pointer with right stick:** Swaps the sticks, so the right stick moves the cursor and the left stick scrolls.
- **Pointer speed, response curve and precision speed:** Adjust cursor movement.
- **Menu button pauses:** Also sends Escape, which pauses a beatmap and goes back in menus.
- **Menu scroll speed and stick deadzone:** Adjust menu scrolling and stick sensitivity.

### **Controller-based gameplay**

Controller-based gameplay is working. Further development focuses on polishing input behaviour and ensuring a consistent gameplay experience.

## **Launcher**

When you open osu! Xbox, a small launcher checks for updates first. It then waits for you instead of starting the game on its own.

| Button | What it does |
|---|---|
| Play | Starts the game |
| Import | Opens the import screen, see below |
| Update | Only shown when a newer version is available |

### **Importing beatmaps from the launcher**

1. Select **Import**.
2. Paste a beatmap link, or just the beatmap set number, for example `https://osu.ppy.sh/beatmapsets/123456`.
3. Select **Download**.
4. Go back (**B**) and select **Play**. Downloaded beatmaps are imported when the game starts.

Downloads come from public beatmap mirrors, because the official osu! website needs a login for downloads. The list of mirrors can be edited in `LocalState\beatmap-mirrors.txt`.

Skins are imported through Xbox Device Portal, see below.

## **Technical Development**

### **Graphics**

The Xbox graphics implementation is working, allowing osu!lazer to render on Xbox Series S and Xbox Series X.

### **Audio**

Audio playback is working on Xbox, allowing the game to produce sound through its adapted audio implementation.

### **Platform compatibility**

The application and adapted framework are running in the Xbox environment using UWP.

The project targets Xbox Series X|S, and both consoles have now been tested successfully.

## **Performance Testing**

osu! Xbox has been tested across multiple Xbox consoles, with impressive reported performance results.

| Platform | Test result |
|---|---|
| Xbox Series S | Tested — working |
| Xbox Series X | Tested — approximately 500–600 FPS in-game |
| Xbox One | Tested by an independent user — approximately 100 FPS |

The Xbox Series X performance test achieved around **500–600 FPS in-game**, demonstrating the performance potential of the port on newer Xbox hardware.

The Xbox One test was performed independently by another user and reportedly achieved around **100 FPS**.

*Note: FPS figures are reported test results and may vary depending on gameplay situations and testing conditions.*

### **Input**

Controller pointer movement, menu navigation and controller-based gameplay are working.

A USB mouse works alongside the controller. The Xbox does not let UWP apps switch on native mouse input, so this is a workaround that follows the console's own pointer and keeps the controller cursor in sync with it, rather than true native mouse support. The mouse has its own speed setting under **Settings → Input**.

Development is focused on polishing the remaining input behaviour.

### **Beatmaps and skins**

Beatmaps and skins can be imported through Xbox Device Portal.

Supported import file types:

- `.osz` — Beatmap packages.
- `.osk` — Skin packages.

See the importing guide below for instructions.

## **Installation**

**[Download osu! Xbox from the GitHub Releases page](https://github.com/mareczek1113/osu-xbox/releases)**

The first public release is available. Download the installation package attached to the latest release.

### **Installation guide**

**1. Set up Xbox Developer Mode**

Enable Developer Mode on your Xbox Series X|S.

Follow this tutorial for help:

[Watch the Xbox Developer Mode setup tutorial](https://www.youtube.com/watch?v=ABdUwiBK1s0)

**2. Download the release**

- Open the [osu! Xbox Releases page](https://github.com/mareczek1113/osu-xbox/releases).
- Open the latest release.
- Download the installation package attached to it.

**3. Install osu! Xbox**

- Open Xbox Device Portal in a browser on your PC.
- Connect to your Xbox.
- Upload the downloaded installation package through Xbox Device Portal.
- Install the package on your Xbox.

**4. Launch osu! Xbox**

Once installed, launch osu! Xbox from your Xbox Developer Mode environment.

## **Importing Beatmaps and Skins**

You can import your own beatmaps and skins using Xbox Device Portal without needing to connect a USB drive.

### **1. Open Xbox Device Portal**

- Make sure your Xbox is running in Developer Mode.
- Open Xbox Device Portal on your PC.
- Connect to your Xbox.

### **2. Open the game's Local State folder**

In Xbox Device Portal:

1. Open **File Explorer**.
2. Navigate to **LocalAppData**.
3. Find and open **osu! Xbox**.
4. Open **LocalState**.
5. Open the **Import** folder.

The folder path is:

```text
LocalAppData
└── osu! Xbox
    └── LocalState
        └── Import
```

### **3. Add your files**

1. Upload your `.osz` beatmap files and `.osk` skin files into the **Import** folder.
2. Start osu! Xbox. Everything in the folder is imported when the game starts.

You can also download beatmaps without a PC from the launcher's **Import** screen, see the Launcher section above.
