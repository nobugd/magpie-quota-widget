<div align="center">

# Magpie Quota Widget

**A native-feeling Windows 11 taskbar & desktop quota monitor for [Magpie](https://usemagpie.ai)**

[![English](https://img.shields.io/badge/Language-English-16A34A?style=flat-square)](README.en.md)
[![简体中文](https://img.shields.io/badge/语言-简体中文-374151?style=flat-square)](README.md)
[![Windows](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4?style=flat-square&logo=windows11&logoColor=white)](#quick-start)
[![License](https://img.shields.io/badge/License-MIT-6B7280?style=flat-square)](LICENSE)

<br />

| Taskbar Mode + Click Popover | Desktop Glass Card |
| :---: | :---: |
| ![Taskbar popover](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-popover-dark.png) | ![Desktop card](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/card.png) |

<sub>* All screenshots use synthetic backgrounds and demo data with no real account info.</sub>

</div>

## ✨ Highlights

- **Native Taskbar Embedding**: Fits cleanly into Windows 11 taskbar gaps, follows light/dark system theme, supports Linear Bar & Concentric Ring styles, hover HUD, click popover, and multi-monitor switching.
- **Four-Edge Docking & Scaling**: Card, Top/Bottom bar, Left/Right rail, and Ring modes. Switch between edge-hugging linear bars and rings, with smooth `75% – 135%` vector scaling.
- **Click-Through Pin Mode**: One-click always-on-top pin lets clicks pass through to underlying apps, with smooth VSync hover-fade (toggleable).
- **Clear Semantic Colors & Reset Times**: **Emerald** (≥30%), **Amber** (<30%), **Crimson** (≤10%), plus balance-based API accounts. Each period shows its exact local reset time alongside the remaining countdown; 7-day and monthly periods include the date (with the year when it changes), while 5-hour periods show time only.
- **Local & Zero-Dependency**: Polls only the local Magpie loopback gateway every 5s. No telemetry, no external requests, single-file ready to run.

## 🖼️ Preview

| Taskbar · Dark | Taskbar · Light |
| :---: | :---: |
| ![Taskbar linear dark](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-linear-dark.png) | ![Taskbar linear light](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-linear-light.png) |

| Top Edge Linear Strip | Right Edge Linear Rail |
| :---: | :---: |
| ![Top edge linear](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/strip-top-linear.png) | ![Right edge linear](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/strip-right-linear.png) |

<details>
<summary><b>More screenshots (Ring style / Context menus / Hover HUD / Scaling & Pin mode)</b></summary>

<br />

| Taskbar Ring · Dark | Taskbar Ring · Light |
| :---: | :---: |
| ![Taskbar ring dark](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-ring-dark.png) | ![Taskbar ring light](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-ring-light.png) |

| Taskbar Menu · Dark | Taskbar Menu · Light |
| :---: | :---: |
| ![Taskbar menu dark](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-menu-dark.png) | ![Taskbar menu light](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-menu-light.png) |

| Taskbar Hover HUD · Dark | Taskbar Hover HUD · Light |
| :---: | :---: |
| ![Taskbar hover dark](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-hover-dark.png) | ![Taskbar hover light](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-hover-light.png) |

| Taskbar Popover · Light | Desktop Context Menu (Style & Size) |
| :---: | :---: |
| ![Taskbar popover light](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-popover-light.png) | ![Desktop menu](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/card-menu.png) |

| Docked Ring Style (Right) | 130% Vector Scaling |
| :---: | :---: |
| ![Docked ring](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/strip-right-ring.png) | ![130% scaling](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/card-130.png) |

| Click-Through Pin · Card | Click-Through Pin · Side Strip |
| :---: | :---: |
| ![Pin card](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/pin-on.png) | ![Pin side strip](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/strip-right-pinned.png) |

**Click-Through Pin · Top Strip**

![Pin top strip](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/strip-top-pinned.png)

</details>

## 🚀 Quick Start

- **Install as a Magpie plugin** (recommended):
  ```sh
  magpie plugin add ./magpie-quota-widget
  ```
- **Run standalone**: Double-click [`widget/bin/QuotaWidget.exe`](widget/bin/QuotaWidget.exe) (Windows 10/11, no Node.js required).
- **Display settings**: Right-click the tray cat, taskbar widget, or desktop widget. Choose accounts under 显示账号 and drag 背景浓度 to adjust the background. Changes apply immediately and save automatically. Existing settings carry over.

## ⌨️ Controls

| Action | Gesture / Shortcut |
| :--- | :--- |
| **Dock / Multi-Monitor** | Drag near screen edges to snap; swipe fast across monitors, or approach the shared border slowly to snap; drop onto any taskbar to embed |
| **Taskbar Mode** | Starts to the left of centered icons. Drag horizontally to reposition or switch screens, click for details, press `Esc` to dismiss, or drag up to detach |
| **Crowded taskbar** | Stays on the same side. Scroll to switch accounts. Narrow slots show the current account’s lowest remaining percentage or balance. If space runs out, the widget waits in the tray and returns automatically |
| **Switch Style** | Right-click the widget or tray icon to switch between Linear Bar and Ring styles or toggle multi-screen sync |
| **Accounts and background** | Recheck hidden accounts in the menu. Background opacity ranges from `40%` to `100%` and affects the desktop widget and detail card only |
| **Resize** | Use `− / 100% / +` in the right-click menu, or `Ctrl + Scroll` / `Ctrl + +/-/0` (`75%–135%`) |
| **Pin & Click-Through** | Click the pin icon (or press `P`) to toggle click-through; toggle hover-fade in the tray or right-click menu |

## 🛠️ Build & Privacy

- **Build from source**: Quit any running widget from the tray, then run `npm run build` (uses Windows' built-in `.NET 4.x csc.exe` to output `widget/bin/QuotaWidget.exe`).
- **Privacy**: Connects only to the local loopback gateway (`MAGPIE_ADDR` / `~/.config/magpie/gateway.json` / `127.0.0.1:3425`). Reads only display quota fields and tray order—never tokens, emails, or billing details. Local state is stored in `~/.local/state/magpie-quota-widget`.

## 📄 License

[MIT](LICENSE)
