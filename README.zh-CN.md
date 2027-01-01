<p align="center">
  <a href="https://gamepadly.com/zh/desktop">
    <picture>
      <source media="(prefers-color-scheme: dark)" srcset="https://gamepadly.com/brand/gamepadly-desktop-lockup-dark.svg" />
      <source media="(prefers-color-scheme: light)" srcset="https://gamepadly.com/brand/gamepadly-desktop-lockup-light.svg" />
      <img src="https://gamepadly.com/brand/gamepadly-desktop-lockup-light.svg" alt="Gamepadly / Desktop" height="40" />
    </picture>
  </a>
</p>

<p align="center">
  <strong>在 Windows 上直连 Nintendo Switch 1 Pro、Switch 2 Pro 与 Joy-Con 2 手柄。</strong><br />
  通过蓝牙或 USB-C 连接手柄，可随时切换虚拟输出模式，支持 <strong>Joy-Con 2 无线光学鼠标</strong>、6 轴体感、双频 HD 震动、内置配对引导动画与反作弊自动释放。
</p>

<p align="center">
  <a href="https://github.com/gamepadly/gamepadly-desktop/releases/latest"><img src="https://img.shields.io/github/v/release/gamepadly/gamepadly-desktop?display_name=tag&style=flat&color=007AFF" alt="最新版本" /></a>
  <a href="https://github.com/gamepadly/gamepadly-desktop/releases"><img src="https://img.shields.io/github/downloads/gamepadly/gamepadly-desktop/total?label=downloads&style=flat&color=007AFF" alt="累计下载量" /></a>
  <a href="#快速上手"><img src="https://img.shields.io/badge/Windows-10%20%2F%2011%20x64-1C1C1E?style=flat" alt="Windows 10 / 11 x64" /></a>
  <a href="./LICENSE"><img src="https://img.shields.io/badge/license-MIT-34C759?style=flat" alt="MIT 许可证" /></a>
</p>

<p align="center">
  <a href="./README.md">English</a> ·
  <strong>简体中文</strong> ·
  <a href="./README.ja.md">日本語</a>
</p>

<p align="center">
  <a href="https://github.com/gamepadly/gamepadly-desktop/releases/latest"><strong>下载最新版</strong></a> ·
  <a href="https://gamepadly.com/zh/desktop">中文说明与在线测试</a> ·
  <a href="https://gamepadly.itch.io/gamepadly-desktop">itch.io（镜像与自愿支持）</a> ·
  <a href="./SECURITY.md">安全说明</a>
</p>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="./assets/hero-zh-dark.png" />
    <source media="(prefers-color-scheme: light)" srcset="./assets/hero-zh-light.png" />
    <img src="./assets/hero-zh-light.png" alt="Gamepadly Desktop 中文界面展示：Joy-Con 2 配对引导与已连接光学鼠标状态" width="860" />
  </picture>
</p>

## 内置交互式配对引导动画

在软件主界面点击对应手柄卡片，即可对照实时矢量动画找到精确的配对键位置与指示灯闪烁方式（完整覆盖 **Switch 2 Pro**、**Switch Pro** 与 **Joy-Con 2**）：

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="./assets/pairing-guides-zh-dark.gif" />
    <source media="(prefers-color-scheme: light)" srcset="./assets/pairing-guides-zh-light.gif" />
    <img src="./assets/pairing-guides-zh-light.gif" alt="Switch 2 Pro、Switch Pro 与 Joy-Con 2 三套实时配对引导动画" width="860" />
  </picture>
</p>

## 快速上手

1. **下载软件**：前往 **[Latest Release](https://github.com/gamepadly/gamepadly-desktop/releases/latest)** 下载 `GamepadlyDesktop.exe`（单文件自包含，免额外安装 `.NET` 环境；同时提供内嵌驱动的离线安装包 `GamepadlyDesktop-Setup.exe`）。
2. **首次安装虚拟 USB 驱动（一次性）**：在软件内点击 **一键安装驱动**，会自动校验固定 SHA-256 并静默安装微软 WHQL 签名的开源 `usbip-win2` 驱动。*首次安装后可能需要重启一次电脑。*
3. **连接手柄**：
   - **Switch 2 Pro（无线 BLE / USB-C）**：长按顶部 **配对键（Sync）** 至顶部指示灯闪烁，在软件内点击 **连接**（或 **扫描**）即可。无需在 Windows 系统蓝牙里添加设备，也不会覆盖 Switch 2 主机原有配对。使用 USB-C 有线模式时请先关闭 Steam，避免其独占硬件接口。
   - **Joy-Con 2（仅无线 BLE：双柄 L + R / 单边横握 / 光学鼠标）**：拆下左右手柄，先后或同时长按内侧滑轨 **配对键**，然后点击 **连接**。支持双柄合体、单边横握、单侧热加入，也可在主界面直接打开 **光学鼠标** 开关。
   - **Switch 1 Pro（经典蓝牙 / USB-C）**：首次配对时，长按顶部 **配对键**，点击 **连接**。如需替换 Windows 中已有的配对记录，长按配对键后点击 **扫描**，选中标有 **SYNC** 的目标手柄，再点 **连接**。用 USB-C 直连可保留主机配对。软件会过滤过期蓝牙记录，只读获取 SPI 校准数据。
4. **选择输出模式**。软件会按手柄型号分别记住选择。Switch 2 Pro 默认输出同型号，一代 Switch Pro 默认输出 Switch Pro。所有型号均可选择 **Switch Pro** 或 **Xbox 360（XInput）**。可在 [gamepadly.com/zh](https://gamepadly.com/zh) 测试输入。

**Joy-Con 2** 默认使用「左右独立」下的 **Joy-Con 2**。连接一只就输出一只，左右都连接时显示为两个独立设备。模拟器只识别一代时，选 **Joy-Con（模拟器推荐）**。两种独立模式都保留各自的摇杆、SL、SR、体感和震动，支持模拟器通过原生 USB / SDL 直接识别，无需额外配置 DSU 端口。在「合体输出」下选 **Switch 2 Pro**、**Switch Pro** 或 **Xbox 360** 可将左右合为一只，单独连接一侧时可开启横握。Joy-Con 2 和 Switch 2 Pro 两种输出都保留独立的右柄 C 键。

## 核心功能

| 功能 | 说明 |
| :--- | :--- |
| **Switch 2 Pro（BLE 与 USB-C）** | 原生 WinRT BLE 与 WinUSB/HID 直连，只读 SPI 摇杆校准，原生 `0..9` 电量显示，GL、GR 和 C 键可独立输出或映射为标准按键，保留主机原有配对 |
| **Joy-Con 2（双柄与光学鼠标）** | 支持单侧横握、双柄连接、分侧状态显示和中途加入。左右柄可独立用作光学鼠标，按 5 ms 间隔平滑移动，停手即停，并结合距离和导轨朝向防止误触。 |
| **Switch 1 Pro（蓝牙与 USB-C）** | 应用内经典蓝牙一键发现配对（自动跳过 Windows 过期经典蓝牙缓存）及 USB-C HID，支持只读出厂/用户 SPI 摇杆与陀螺仪校准 |
| **交互式配对引导动画** | 主界面内置 Switch 2 Pro（无线/有线）、Switch Pro（无线/有线）与 Joy-Con 2（无线）实时矢量配对演示 |
| **在线切换输出** | 切换时保留蓝牙连接。Xbox 360 模式可按位置或字母切换 ABXY 布局 |
| **6 轴体感与双频 HD 震动** | 2 秒静止陀螺仪零偏校准；实时 Switch Pro 与 Switch 2 / Joy-Con 2 双频 HD 震动转译及 XInput 双马达合成，具备安全振幅上限与断开/休眠停震保护 |
| **反作弊自动释放** | 检测到严格内核级反作弊游戏（如《无畏契约》/《英雄联盟》）启动时自动断开并释放虚拟 USB 手柄，运行期间阻止误连 |
| **10 国语言、本地日志与自动更新** | 支持 10 种界面语言、系统休眠自动断开保护、本地轮转诊断日志（`%LocalAppData%\GamepadlyDesktop\desktop.log`）以及 SHA-256 校验更新 |

**Switch 2 Pro 输出**会把 GL、GR、C 作为三个独立按键交给支持二代手柄的软件。切到 **Switch Pro** 或 **Xbox 360** 后，展开「扩展键映射」可为这三个键指定标准按键，例如把 C 设为 R3。只有 Switch Pro 模式可将截图键用作映射目标。切回 Switch 2 Pro 后，映射设置会保留，但不生效。暂不支持 3.5 mm 耳机孔音频。

## 信任与安全

- **严格只读与马达保护**：绝不向手柄 Flash 或 NVRAM 写入数据，并在断开、休眠或退出程序前固定发送零振幅停震包保护马达。Switch 2 Pro / Joy-Con 2 无线 BLE 及各型号 USB-C 连接均保留主机配对；Switch 1 Pro 经典蓝牙会使用 Windows 标准蓝牙配对并替换其唯一的主机配对槽位（如需保留主机配对，请使用 USB-C）。
- **仅本机回环与零遥测**：本地 USB/IP 服务严格绑定 `127.0.0.1`，不收集任何遥测数据。可选版本检查仅通过 HTTPS 只读访问 GitHub Releases，可在设置内关闭。
- **未签名安装包提示（SmartScreen）**：当前预编译发布包（约 82 MB，内置 .NET 10）暂未购买商业代码签名证书。首次运行如遇 Windows 提示，点击 **更多信息 -> 仍要运行** 即可，也可核对 `SHA256SUMS.txt` 或自行从源码构建。
- **Switch 2 Pro 和 Joy-Con 2 蓝牙回报率**　Windows 11 下，每只手柄优先请求 7.5 ms 连接间隔，目标为 133 Hz。请求失败、持续低速或输入不稳定时，该手柄会自动回退到 Windows 预设。Joy-Con 2 左右柄独立协商，合体输出时也分别显示每侧的实测回报率。
- **排障日志**　打开 `%LocalAppData%\GamepadlyDesktop\desktop.log`，便携版的日志在程序旁边。搜索 `[BLE] FD2`（Switch 2 Pro）、`[JC2-L] FD2`（左柄）或 `[JC2-R] FD2`（右柄），查看实际连接间隔（`interval`）和每秒有效报告数（`parsedHz`）。分享日志前请隐去设备地址。
- **完整安全模型**：驱动校验、更新验证与漏洞反馈见 [`SECURITY.md`](./SECURITY.md)。

<details>
<summary><strong>工作原理、便携模式、哈希校验与彻底卸载</strong></summary>

```text
Switch 1 Pro / Switch 2 Pro / Joy-Con 2（WinRT BLE / 经典蓝牙 / USB-C）
  └─► Gamepadly Desktop（单托盘进程，127.0.0.1 USB/IP v1.1.1 服务）
        ├─► usbip-win2（微软 WHQL 签名，BSD-2-Clause 开源虚拟 USB 驱动）
        │     ├─► 虚拟 Switch 2 Pro（057E:2069，Switch 2 Pro 手柄或 Joy-Con 2 合体）
        │     ├─► 虚拟 Joy-Con 2 (L 057E:2067 / R 057E:2066)
        │     ├─► 虚拟 Joy-Con   (L 057E:2006 / R 057E:2007)
        │     ├─► 虚拟 Xbox 360（045E:028E -> Windows xusb22.sys / XInput）
        │     └─► 虚拟 Switch Pro（057E:2009 -> Steam、SDL、模拟器与 WebHID）
        └─► Joy-Con 2 光学鼠标（BLE 位移 -> 约 200 Hz / 5 ms Windows 鼠标输入）
```

- **便携模式**：默认情况下 `GamepadlyDesktop.exe` 会归位到 `%LocalAppData%\Gamepadly\Desktop\`，以便在版本升级时保持 Windows 11 托盘图标唯一。如需原地绿色运行，在 EXE 同级目录放置空文件 `gamepadly-desktop.portable`（或在独立文件夹内放 `portable`），也可加 `--portable` 参数启动。
- **校验 SHA-256**（与 Release 页面 `SHA256SUMS.txt` 逐位比对）：
  ```powershell
  (Get-FileHash .\GamepadlyDesktop.exe -Algorithm SHA256).Hash.ToLowerInvariant()
  ```
- **彻底卸载**：从托盘退出程序后，删除 `%LocalAppData%\Gamepadly\Desktop\` 与 `%LocalAppData%\GamepadlyDesktop\`（使用安装包安装的可在 **Windows 设置 -> 应用** 中直接卸载）。如需同时移除虚拟驱动，在 **Windows 设置 -> 应用** 中卸载 **USBip**（若本次开机曾连接虚拟手柄，建议先重启电脑再卸载）。

</details>

<details>
<summary><strong>从源码构建、CLI 与项目结构</strong></summary>

需要 Windows 10（Build 19041+）或 Windows 11 x64，以及 [.NET 10 SDK](https://dotnet.microsoft.com/)。

```powershell
# 运行全部单元测试与本机回环协议测试（无需实体手柄）
dotnet test

# 直接运行桌面客户端或命令行工具
dotnet run --project src/Gamepadly.Desktop.App
dotnet run --project src/Gamepadly.Desktop.Cli -- run --ble --controller pro2 --output pro1 --gl l3 --gr r3 --c plus
dotnet run --project src/Gamepadly.Desktop.Cli -- run --ble --controller joycon2 --output joycon1
dotnet run --project src/Gamepadly.Desktop.Cli -- run --ble --controller joycon2 --output pro2

# 打包单文件 EXE（去掉 -SkipInstaller 可配合 Inno Setup 6 同步生成离线安装包）
.\installer\build-installer.ps1 -Version <version> -SkipInstaller
```

在 GitHub Actions 手动运行 [Build & Release](./.github/workflows/ci-release.yml) 即可测试 Setup。[安装测试](./installer/test-setup.ps1)仅在临时 Windows 虚拟机中执行，覆盖安装 USBip、旧版升级、驱动故障和卸载 Desktop。手动运行不会发版。

- `src/Gamepadly.Desktop.Core/`：协议解析、Joy-Con 2 光学鼠标与配对动画规格、摇杆/陀螺仪 SPI 校准、HD 震动转译、虚拟 HID 状态机与本机回环 USB/IP 服务
- `src/Gamepadly.Desktop.Platform/`：WinRT BLE、经典蓝牙、WinUSB/HID、驱动工具、进程检测、日志与鼠标输入
- `src/Gamepadly.Desktop.Ui/`：WPF 主题、图标与矢量配对动画
- `src/Gamepadly.Desktop.Windows/`：桥接会话、设置与自动更新
- `src/Gamepadly.Desktop.App/`：WPF 托盘应用
- `src/Gamepadly.Desktop.Cli/`：命令行诊断与脚本入口（`doctor`、`scan`、`run`）
- `installer/` 与 `tests/`：Inno Setup 打包脚本与 xUnit / 集成测试套件

迁移时引用对应工程，传输与驱动类型的命名空间前缀从 `Gamepadly.Desktop.Windows` 改为 `Gamepadly.Desktop.Platform`，配对控件从 `Gamepadly.Desktop.App` 改为 `Gamepadly.Desktop.Ui`。图标使用 `Gamepadly.Desktop.Ui.Branding.AppIconFactory`。迁移后重新编译调用方。

</details>

---

Gamepadly Desktop 完全免费、无广告且按 MIT 开源。如果它帮你顺利在 PC 上用起了手柄，欢迎顺手给本仓库点一颗 **Star**，让更多玩家看到它；也欢迎在 **[itch.io](https://gamepadly.itch.io/gamepadly-desktop)** 自愿支持，用于添置更多新手柄做真机适配测试。

**[Gamepadly](https://gamepadly.com/zh)** 生态成员 · [`@gamepadly/sdk`](https://github.com/gamepadly/gamepadly-sdk) · 基于 [MIT](./LICENSE) 许可开源（[`NOTICE.md`](./NOTICE.md)）
