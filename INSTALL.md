# X-Plane 12 VR — Meta Quest 3/3S Installation Guide

## Requirements

- **Mac** with Apple Silicon (M1/M2/M3/M4)
- **X-Plane 12** (version 12.3.0 or newer)
- **Meta Quest 3** or **Quest 3S**
- **USB-C cable** (for first-time setup, wireless after)
- Mac and Quest on the **same WiFi network**

---

## Step 1: Install the X-Plane Plugin

### 1.1 Download

```bash
git clone https://github.com/turbo2871/XPlane-VR-Quest-Streaming.git
```

### 1.2 Copy to X-Plane

Find your X-Plane plugins folder:
- **Steam**: `~/Library/Application Support/Steam/steamapps/common/X-Plane 12/Resources/plugins/`
- **Standalone**: `/Applications/X-Plane 12/Resources/plugins/`

Then copy the prebuilt plugin:

```bash
# Set your X-Plane path (adjust if needed)
XPLANE="$HOME/Library/Application Support/Steam/steamapps/common/X-Plane 12"

# Create plugin folder
mkdir -p "$XPLANE/Resources/plugins/Mac_VR_Plugin/mac_x64"

# Copy plugin files
cp XPlane-VR-Quest-Streaming/prebuilt/mac_x64/Mac_VR_Plugin.xpl "$XPLANE/Resources/plugins/Mac_VR_Plugin/mac_x64/"
cp XPlane-VR-Quest-Streaming/prebuilt/mac_x64/libturbojpeg.0.dylib "$XPLANE/Resources/plugins/Mac_VR_Plugin/mac_x64/"
cp XPlane-VR-Quest-Streaming/prebuilt/settings.json "$XPLANE/Resources/plugins/Mac_VR_Plugin/"
```

### 1.3 Verify

1. Start X-Plane 12
2. Check menu: **Plugins → VR for Mac** should appear

---

## Step 2: Install the Quest App

### 2.1 Prerequisites

- **Android SDK Platform Tools** (for ADB): https://developer.android.com/tools/releases/platform-tools
  - Extract to `~/Library/Android/sdk/platform-tools/`
- **Meta Quest Developer Mode**: Enable via Meta app on your phone
  - Meta app → Devices → Your Quest → Settings → Developer Mode → ON
- **Unity Hub**: https://unity.com/download (Apple Silicon version)
- **Unity 6000.4.x** or newer: Install via Unity Hub with **Android Build Support** (includes SDK, NDK, OpenJDK)

### 2.2 Build and Install

```bash
git clone https://github.com/turbo2871/XPlane-VR-Quest-App.git
```

1. Open **Unity Hub** → **Projects** → **Add** → select the cloned folder
2. Open the project (accept version upgrade if prompted)
3. Connect Quest via **USB**
4. **File → Build Settings** → select **Android** → **Switch Platform**
5. Click **Build and Run**
6. If prompted about incompatible installation, click **Yes**

---

## Step 3: Connect and Fly

### First Time (USB required)

1. Connect Quest to Mac via **USB-C**
2. Accept **USB debugging** prompt on Quest
3. Start **X-Plane 12**, load any aircraft
4. Press **F6** — the plugin will:
   - Detect your Quest
   - Launch the VR app
   - Set up WiFi connection
   - Start streaming

### After First Time (Wireless)

1. Launch **XPlane VR** app on Quest manually
2. Start **X-Plane 12** on Mac
3. Press **F6**

No USB needed — connects via WiFi automatically.

---

## Controls

| Key | Action |
|-----|--------|
| **F6** | Start VR streaming |
| **F5** | Stop and reset view |
| **F7** | Show diagnostics |
| **F9** | Rotate heading 90° |

## Settings

**Plugins → VR for Mac** in X-Plane menu — adjust JPEG quality (default: 92).

## Tips

- Run X-Plane **full screen** at **native resolution** for sharpest instruments
- JPEG quality 90–95 is the best balance of sharpness and speed

---

## Troubleshooting

| Problem | Solution |
|---------|----------|
| Plugin not in menu | Check `mac_x64/` folder has both `.xpl` and `.dylib` files |
| Quest not detected | Enable Developer Mode, check USB cable supports data |
| WiFi stops working | Reconnect USB briefly, press F6 to re-establish |
| Blurry instruments | Increase X-Plane resolution and JPEG quality |
| "Quest 3/3S Not Detected" | Run `adb shell getprop ro.product.model` to verify |
