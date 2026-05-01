# X-Plane 12 VR — Meta Quest 3/3S Installation Guide

## What you need

- **Mac** with Apple Silicon (M1/M2/M3/M4)
- **X-Plane 12** (Steam or standalone) — version 12.3.0 or newer
- **Meta Quest 3** or **Quest 3S**
- **USB-C cable** (for first-time setup, can be wireless after)
- **Same WiFi network** for Mac and Quest

---

## Part 1: Install the X-Plane Plugin

### 1.1 Prerequisites

- **Xcode Command Line Tools**: Open Terminal and run:
  ```bash
  xcode-select --install
  ```

- **Homebrew** (if not installed):
  ```bash
  /bin/bash -c "$(curl -fsSL https://raw.githubusercontent.com/Homebrew/install/HEAD/install.sh)"
  ```

- **libturbojpeg** (for JPEG encoding):
  ```bash
  brew install jpeg-turbo
  ```

- **curl** (usually pre-installed on macOS)

- **Android SDK Platform Tools** (for ADB):
  Download from https://developer.android.com/tools/releases/platform-tools
  Extract to `~/Library/Android/sdk/platform-tools/`

### 1.2 Build the Plugin

```bash
git clone https://github.com/turbo2871/XPlane-VR-Quest-Streaming.git
cd XPlane-VR-Quest-Streaming
```

Download the X-Plane SDK 4.2.0 from https://developer.x-plane.com/sdk/plugin-sdk-downloads/ and extract it to the `SDK/` folder in the project.

Build:
```bash
make clean && make
```

This produces `Mac_VR_Plugin.xpl`.

### 1.3 Install the Plugin

1. Find your X-Plane plugins folder:
   - **Steam**: `~/Library/Application Support/Steam/steamapps/common/X-Plane 12/Resources/plugins/`
   - **Standalone**: `/Applications/X-Plane 12/Resources/plugins/`

2. Create the plugin folder:
   ```bash
   mkdir -p "<X-Plane>/Resources/plugins/Mac_VR_Plugin/mac_x64"
   ```

3. Copy the plugin and library:
   ```bash
   cp Mac_VR_Plugin.xpl "<X-Plane>/Resources/plugins/Mac_VR_Plugin/mac_x64/"
   cp libturbojpeg.0.dylib "<X-Plane>/Resources/plugins/Mac_VR_Plugin/mac_x64/"
   ```

4. Fix the library path:
   ```bash
   install_name_tool -add_rpath @loader_path "<X-Plane>/Resources/plugins/Mac_VR_Plugin/mac_x64/Mac_VR_Plugin.xpl"
   ```

5. Create the settings file:
   ```bash
   echo '{"ip_address": "127.0.0.1"}' > "<X-Plane>/Resources/plugins/Mac_VR_Plugin/settings.json"
   ```

### 1.4 Verify Plugin Installation

1. Start X-Plane 12
2. Check the menu bar: **Plugins → VR for Mac** should appear
3. The plugin log should show: `Plugin enabled; press F6 to start...`

---

## Part 2: Install the Quest App

### 2.1 Prerequisites

- **Unity Hub**: Download from https://unity.com/download (Apple Silicon version)
- **Unity 6000.4.x** (or newer): Install via Unity Hub with **Android Build Support** module (includes Android SDK, NDK, OpenJDK)
- **Meta Quest Developer Mode**: Enable on your Quest via the Meta app on your phone
  - Open Meta app → Devices → Your Quest → Settings → Developer Mode → ON

### 2.2 Build the Quest App

```bash
git clone https://github.com/turbo2871/XPlane-VR-Quest-App.git
```

1. Open **Unity Hub**
2. Click **Projects → Add** and select the cloned folder
3. Open the project (Unity may ask to upgrade — click **Continue**)
4. Wait for scripts to compile (check Console for errors)
5. Go to **File → Build Settings**
6. Select **Android** and click **Switch Platform**
7. Connect Quest via USB
8. Click **Build and Run**
9. If prompted about incompatible installation, click **Yes** to reinstall

### 2.3 Gradle Build Errors

If you get Gradle namespace errors with Meta SDK:

The project includes custom Gradle templates that fix known Meta SDK compatibility issues with Unity 6. If you still get errors:

1. Go to **Edit → Project Settings → Player → Android → Publishing Settings**
2. Ensure these are checked:
   - ✅ Custom Main Gradle Template
   - ✅ Custom Launcher Gradle Template
   - ✅ Custom Base Gradle Template
   - ✅ Custom Gradle Properties Template
   - ✅ Custom Settings Gradle Template

---

## Part 3: Connect and Use

### 3.1 First-Time Setup (USB Required)

1. Connect Quest to Mac via **USB-C cable**
2. Put on Quest and **Allow USB debugging** if prompted
3. Start **X-Plane 12** on Mac
4. Load any aircraft
5. Press **F6** on the keyboard

The plugin will:
- Detect your Quest 3/3S via ADB
- Launch the VR app on the Quest
- Set up WiFi ADB forwarding (so you can unplug USB later)
- Start streaming

### 3.2 Subsequent Sessions (Wireless)

After the first USB setup, WiFi ADB is cached:

1. Start the **XPlane VR app** on Quest manually (from app library)
2. Start **X-Plane 12** on Mac
3. Press **F6**

The plugin will connect via WiFi ADB automatically. **No USB needed.**

### 3.3 Controls

| Key | Action |
|-----|--------|
| **F6** | Start VR camera syncing |
| **F5** | Stop syncing and reset view |
| **F7** | Show diagnostics |
| **F9** | Rotate aircraft heading 90° |

### 3.4 Settings

- **Plugins → VR for Mac** in X-Plane menu bar
- Adjust JPEG quality (default: 92)
- Higher quality = sharper instruments, slightly more latency

### 3.5 Tips for Best Quality

- Run X-Plane in **full screen** at **native resolution** (higher resolution = sharper instruments)
- On Retina displays, ensure X-Plane uses the full resolution (Settings → Graphics)
- JPEG quality 90-95 gives the best balance of sharpness and speed

---

## Troubleshooting

### Plugin not appearing in X-Plane
- Check that `Mac_VR_Plugin.xpl` is in the `mac_x64/` subfolder
- Check that `libturbojpeg.0.dylib` is next to the `.xpl` file
- Check X-Plane's `Log.txt` for `dlerror` messages
- Run `install_name_tool -add_rpath @loader_path` on the `.xpl` file

### Quest not detected
- Ensure USB cable supports data (not charge-only)
- Enable Developer Mode on Quest
- Accept USB debugging prompt on Quest
- Check `adb devices` shows your Quest serial

### "Unable to detect Quest 3/3S"
- The plugin checks `adb shell getprop ro.product.model`
- Must return "Quest 3" or "Quest 3S"

### Connection fails after unplugging USB
- The WiFi ADB IP may have changed (DHCP)
- Reconnect USB briefly and press F6 to re-establish WiFi ADB
- Or delete `quest_wifi_ip.txt` in the plugin folder and retry

### Poor image quality / can't read instruments
- Increase X-Plane window size / resolution
- Increase JPEG quality in plugin settings
- Run X-Plane full screen at native display resolution

---

## Architecture

```
Quest 3/3S                          Mac (X-Plane 12)
┌─────────────┐                    ┌──────────────────┐
│ VR App      │◄── ADB WiFi ────►│ Plugin           │
│ (Unity)     │    TCP Binary     │ (C++ / .xpl)     │
│             │    Protocol       │                  │
│ Head pose ──┼──► /get_camera    │ Move X-Plane     │
│             │                   │ camera            │
│ Display  ◄──┼─── /upload_image  │ Capture screen   │
│ texture     │    (JPEG)         │ JPEG encode      │
└─────────────┘                    └──────────────────┘
```

- **Transport**: TCP binary protocol over ADB WiFi forwarding
- **Encoding**: JPEG (quality 92, turbojpeg)
- **FPS**: Up to 30 frames per second
- **Port**: 4598 (TCP)
