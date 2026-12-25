<div align="center">

# Magpie 额度悬浮窗

**像原生系统组件一样融入 Windows 11 的 [Magpie](https://usemagpie.ai) 实时额度监控插件**

任务栏直嵌 · 四边贴缘直线 / 圆环 · 多显示器自由切换 · 呼吸式鼠标穿透 · 75%~135% 无级缩放

[![Platform](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D4?style=flat-square&logo=windows11&logoColor=white)](#环境要求)
[![Tech](https://img.shields.io/badge/WPF-.NET%204.x%20·%20零第三方依赖-512BD4?style=flat-square)](#从源码构建)
[![Plugin](https://img.shields.io/badge/Magpie-Community%20Plugin-16A34A?style=flat-square)](#快速上手)
[![License](https://img.shields.io/badge/License-MIT-374151?style=flat-square)](LICENSE)

[核心亮点](#-核心亮点) · [效果预览](#️-效果预览) · [快速上手](#-快速上手) · [交互速查](#️-交互速查) · [隐私与数据](#-隐私与本地数据) · [从源码构建](#️-从源码构建)

<br />

<table>
  <tr>
    <td align="center" width="50%">
      <img src="https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-popover-dark.png" alt="任务栏与磨砂详情浮层" /><br />
      <sub><b>任务栏直嵌 + 单击磨砂详情浮层</b></sub>
    </td>
    <td align="center" width="50%">
      <img src="https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/card.png" alt="桌面玻璃悬浮卡片" /><br />
      <sub><b>桌面 Liquid Glass 嵌套玻璃卡片</b></sub>
    </td>
  </tr>
</table>

<sub>* 所有截图均使用合成桌面背景与演示数据，不含任何真实账号信息。</sub>

</div>

---

## ✨ 核心亮点

<table>
  <tr>
    <td width="50%" valign="top">
      <h3>🧩 原生任务栏直嵌</h3>
      自动探测 Windows 11 任务栏可用空位（避开天气、应用图标与通知区），跟随系统深/浅色主题自然融合。支持<b>直线进度条 / 同心圆环</b>一键切换、悬停 HUD 完整读数、单击展开锚定详情卡、溢出 <code>+N</code> 滚轮翻页与上拖脱离回桌面。
    </td>
    <td width="50%" valign="top">
      <h3>💎 Liquid Glass 质感与统一语义色</h3>
      采用系统级实时亚克力模糊叠加双面光学折射高光边与嵌套玻璃子卡，纯白窗口上依然清晰锐利。全局统一健康语义色阶：<b>翡翠绿</b>（≥30% 充足）、<b>琥珀橙</b>（&lt;30% 偏低）、<b>绯红</b>（≤10% 告急，0% 红点提示），0.2 秒即可扫视定位状态。
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>📐 四边贴缘直线 &amp; 多形态切换</h3>
      支持<b>卡片、顶/底横条、左/右竖条、极简圆环</b>四种桌面形态。贴边支持「直线进度条 / 圆环」切换，直线样式下进度线始终紧贴停靠边缘（顶贴顶、底贴底、左右贴侧边竖线），兼顾美观与极低屏幕占用。
    </td>
    <td width="50%" valign="top">
      <h3>🖥️ 原生多显示器协同</h3>
      任务栏支持主屏与副屏自由使用（默认单屏去重，支持横向跨屏拖移、右键一键移屏及可选「所有屏幕同步显示」）；桌面拖拽快划零阻力跨屏，慢速靠近两块屏幕交界公共边（22px 内）也可柔和磁吸贴边。
    </td>
  </tr>
  <tr>
    <td width="50%" valign="top">
      <h3>📌 置顶穿透 &amp; 呼吸式靠近渐隐</h3>
      单击图钉即可置顶并让图钉之外的区域完全穿透鼠标，下层应用文字与按钮保持清晰可点；指针靠近时由显示器 VSync 驱动柔和羽化渐隐、移开平滑恢复（可在托盘/右键菜单随时开关），再次点击金色图钉即可解除。
    </td>
    <td width="50%" valign="top">
      <h3>🔍 无级矢量缩放 &amp; 纯本地零依赖</h3>
      支持 <b>75% ~ 135%</b> 无级缩放（右键内置步进器、<code>Ctrl + 滚轮</code> 或托盘预设），矢量重绘不发虚。同时兼容周期额度与充值余额型账户，顺序同步 Magpie 托盘额度页；仅访问本机环回网关，无外部网络请求、无遥测。
    </td>
  </tr>
</table>

---

## 🖼️ 效果预览

### 1. 任务栏模式（自适应深色 / 浅色系统主题）

| 直线进度条 · 深色任务栏 | 直线进度条 · 浅色任务栏 |
| :---: | :---: |
| ![任务栏直线进度条（深色）](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-linear-dark.png) | ![任务栏直线进度条（浅色）](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-linear-light.png) |

| 单击展开详情卡 · 深色 | 单击展开详情卡 · 浅色 |
| :---: | :---: |
| ![任务栏详情卡片（深色）](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-popover-dark.png) | ![任务栏详情卡片（浅色）](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-popover-light.png) |

<details>
<summary><b>展开查看更多任务栏样式与交互截图（同心圆环 / 圆角右键菜单 / 悬停 HUD 读数）</b></summary>

<br />

| 同心圆环 · 深色 | 同心圆环 · 浅色 |
| :---: | :---: |
| ![任务栏同心圆环（深色）](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-ring-dark.png) | ![任务栏同心圆环（浅色）](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-ring-light.png) |

| 右键菜单 · 深色 | 右键菜单 · 浅色 |
| :---: | :---: |
| ![任务栏右键菜单（深色）](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-menu-dark.png) | ![任务栏右键菜单（浅色）](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-menu-light.png) |

| 悬停完整读数 · 深色 | 悬停完整读数 · 浅色 |
| :---: | :---: |
| ![任务栏悬停完整读数（深色）](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-hover-dark.png) | ![任务栏悬停完整读数（浅色）](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/taskbar-hover-light.png) |

</details>

---

### 2. 桌面悬浮窗、贴缘直线与无级缩放

| 贴边直线进度条（顶部贴顶） | 右键菜单：贴边样式与实时缩放 |
| :---: | :---: |
| ![贴边直线顶部](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/strip-top-linear.png) | ![右键菜单](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/card-menu.png) |

| 贴边直线进度条（右侧贴右竖线） | 钉住穿透（透过窗口操作下层应用） |
| :---: | :---: |
| ![贴边直线右侧](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/strip-right-linear.png) | ![卡片钉住](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/pin-on.png) |

<details>
<summary><b>展开查看更多桌面形态（贴边圆环 / 130% 矢量缩放 / 贴边穿透效果）</b></summary>

<br />

| 贴边圆环样式（右侧） | 130% 矢量缩放效果 |
| :---: | :---: |
| ![贴边圆环](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/strip-right-ring.png) | ![130% 缩放](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/card-130.png) |

| 贴边竖条钉住穿透 | 贴边横条钉住穿透 |
| :---: | :---: |
| ![贴边竖条钉住](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/strip-right-pinned.png) | ![顶部横条钉住](https://raw.githubusercontent.com/nobugd/magpie-quota-widget/main/docs/screenshots/strip-top-pinned.png) |

</details>

---

## 🚀 快速上手

### 环境要求

- **操作系统**：Windows 10 / 11（实时亚克力模糊需 Windows 11 且系统开启「透明效果」）。
- **运行时**：Windows 自带 .NET Framework 4.x（仓库已内置编好的单文件 `widget/bin/QuotaWidget.exe`）。
- **Node.js 22**（仅本地设置页服务或插件源码安装需要，零第三方 npm 依赖）。

### 方式一：作为 Magpie 插件安装（推荐）

先退出已运行的独立悬浮窗，然后执行：

```sh
# 从本地源码目录安装
magpie plugin add ./magpie-quota-widget

# 或在发布到 npm 后直接按包名安装
magpie plugin add magpie-quota-widget
```

安装后可在 Magpie 的 **Plugins › Quota Widget（额度悬浮窗）** 中调整背景浓度与显示账号，由 Magpie 插件宿主自动托管启停。

> [!TIP]
> 若需上架至 Magpie **Plugins › Discover** 市场，请先发布到 npm，再向 [`magpie-community/plugins`](https://github.com/magpie-community/plugins) 的 `registry.json` 提交包含包名、图标与中英文简介的条目。

### 方式二：直接双击 EXE（免 Node.js，开箱即用）

直接双击 [`widget/bin/QuotaWidget.exe`](widget/bin/QuotaWidget.exe) 即可独立运行。若窗口已在后台运行，再次双击会自动唤回、恢复置顶并关闭鼠标穿透。

### 方式三：独立运行设置服务

```sh
npm start
```

会启动 `http://127.0.0.1:3511/` 本地设置页并自动拉起悬浮窗。

> [!NOTE]
> 请勿同时运行「独立设置服务」与「Magpie 插件宿主」；服务仅管理其自身拉起的窗口进程。

---

## ⌨️ 交互速查

### 桌面悬浮窗 & 贴边模式

| 操作 | 效果 |
| :--- | :--- |
| **左键拖动** | 自由移动或跨屏拖动；靠近屏幕外缘 `36px` 或慢速靠近双屏交界 `22px` 自动磁吸并预览落点，松手缓出贴边 |
| **拖到任意屏幕任务栏松手** | 悬停任务栏上方即显示落点胶囊，松手直接嵌入该屏幕任务栏 |
| **单击贴边横条 / 竖条 / 圆环** | 平滑展开完整悬浮卡片 |
| **右键悬浮窗 / 贴边条** | 打开圆角菜单：嵌入任务栏、切换「贴边直线 / 圆环」、实时步进缩放（`− / 100% / +`）、开关穿透与靠近渐隐、隐藏到托盘 |
| **`Ctrl + 滚轮` / `Ctrl + +/-/0`** | 在 `75% ~ 135%` 之间实时无级缩放，点击菜单百分比或按 `Ctrl + 0` 恢复 `100%` |
| **方向键 / `Esc` / `P`** | 获得焦点后：方向键贴靠对应屏幕边，`Esc` 展开卡片，`P` 切换置顶穿透 |
| **单击图钉 / 托盘小猫右键** | 一键置顶并穿透点击（再次点击金色图钉解除）；托盘菜单提供尺寸预设、显示/隐藏、靠近渐隐开关与退出 |

### 任务栏模式

| 操作 | 效果 |
| :--- | :--- |
| **单击任务栏额度条** | 在当前屏幕任务栏正上方平滑展开磨砂详情卡片（点击外部或按 `Esc` 收起，不脱离任务栏） |
| **按住左右拖动** | 在任务栏可用空位间平滑换位并记住该屏偏好；单屏模式下可直接拖过双屏交界移到另一块屏幕 |
| **向上拖离任务栏** | 向上拖出超过 `44px` 自然脱离并回到当前屏幕桌面悬浮窗 |
| **鼠标悬停 / 滚轮** | 悬停弹出含精确重置倒计时的 HUD 卡片；账号溢出显示 `+N` 徽标时，滚轮可切换翻页 |
| **右键任务栏额度条** | 查看完整详情、返回桌面、切换「直线进度条 / 同心圆环」、移到另一块屏幕、开启「所有屏幕同步显示」、恢复默认位置 |

---

## 🔒 隐私与本地数据

- **纯本机环回，零外部网络**：每 5 秒请求 `MAGPIE_ADDR`、`~/.config/magpie/gateway.json` 中的 `addr` 或默认 `http://127.0.0.1:3425/v1/magpie/quotas?kept=1`；强制校验本机环回地址并禁用代理与重定向，不发送任何遥测。
- **最小字段读取**：仅解析账号名称、额度周期、剩余比例（优先 `remaining`，缺失时按 `100 - used` 换算）、重置时刻、账户余额及读数时间；同步读取 `~/.config/magpie/settings.json` 中的 `usageOrder` 与 `panelUsageHidden` 对齐账户展示顺序（余额为 0 的充值账户默认收起）。**绝不读取或保存登录令牌、邮箱、密码或消费明细。**
- **本地状态目录**：`$XDG_STATE_HOME/magpie-quota-widget`（默认 `~/.local/state/magpie-quota-widget`）：
  - `position.json`：任务栏模式、多屏位置、贴边边缘、直线/圆环样式、缩放比例、靠近渐隐开关与桌面坐标。
  - `settings.json`：背景浓度与自定义隐藏账号。
- **断线与旧读数提示**：超过 30 分钟未更新的数据自动标注为旧读数；网关离线时保留最近读数并在标题与任务栏给出柔和状态提示。

---

## 🛠️ 从源码构建

```sh
npm run build
```

等价于执行 `powershell.exe -NoProfile -File widget/build.ps1`，直接调用系统自带的 `.NET Framework 4.x csc.exe` 编译输出单文件 `widget/bin/QuotaWidget.exe`。

> [!IMPORTANT]
> 构建前请先从系统托盘退出正在运行的旧悬浮窗，否则 `widget/bin/QuotaWidget.exe` 被占用会导致写入失败。

### 项目结构

```text
magpie-quota-widget/
├── widget/
│   ├── Widget.cs         # 网关轮询、卡片与嵌套玻璃分组、托盘菜单与生命周期
│   ├── Dock.cs           # 多显示器工作区、边缘/公共边磁吸、贴边直线/圆环、缩放、穿透与渐隐
│   ├── Taskbar.cs        # 多屏任务栏枚举与嵌入、Liquid Glass 胶囊、直线/圆环、浮层与右键菜单
│   ├── Glass.cs          # Windows 合成器实时模糊层、光学折射玻璃底图与超椭圆裁剪
│   ├── build.ps1         # 零依赖单文件编译脚本
│   ├── widget.manifest   # Windows 分层子窗口清单
│   └── bin/QuotaWidget.exe
├── server/               # Magpie 插件宿主与本地设置 HTTP 服务
├── page/                 # Magpie 插件入口页与本地设置页
└── docs/screenshots/     # 合成背景演示截图
```

---

## ⚠️ 已知限制

- 仅支持 **Windows 10 / 11**；鼠标穿透依赖 `WS_EX_TRANSPARENT`，实时亚克力背景依赖 Windows 11 的 `DWMWA_USE_HOSTBACKDROPBRUSH` 与 `HostBackdropBrush`。
- 系统关闭「透明效果」、高对比度模式或远程桌面会话下，自动回退为高可读性深色半透明玻璃底图。
- 多显示器坐标已完整兼容左侧/上方负坐标；若多块屏幕使用不同 DPI 缩放比例，建议按实际排布测试反馈。

---

## 📄 License

本项目基于 [MIT](LICENSE) 协议开源。
