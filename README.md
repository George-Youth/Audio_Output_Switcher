# 音频输出切换器

一个 Windows 11 托盘应用，让不同软件同时使用不同的播放设备。例如，游戏走 USB 耳机，音乐播放器走扬声器。每个应用都有自己的设备优先级和音量。拔出耳机时，游戏会切到下一台可用设备。重新接入耳机时，游戏会优先用回耳机。

## 安装与启动

- **使用安装包**　在 Windows 11 x64 上运行 `AudioSwitcher-Setup-1.0.0-win-x64.exe`，按向导为当前用户安装，然后从开始菜单打开 **音频输出切换器**。安装包附带 .NET 桌面运行时，支持离线安装。卸载入口在 Windows **设置 → 应用 → 安装的应用**，卸载会保留个人配置。
- **使用仓库源码**　在 Windows 11 上安装 .NET 9 SDK，在仓库根目录执行下面的 PowerShell 命令即可启动。如需生成可分发的安装文件，见[生成安装包](#生成安装包)。

```powershell
dotnet run --project AudioSwitcher.csproj -c Release
```

## 让两个应用同时分流

1. 接好耳机和扬声器，确认它们在 Windows **设置 → 系统 → 声音** 中显示为两个独立的输出设备。
2. 打开切换器，在 **设置 → 默认输出设备** 中选中扬声器，再点击左下角 **主页**。未单独配置的应用将使用扬声器。
3. 让游戏播放一次声音，然后在左侧应用列表中选中它。也可以点击 **添加应用程序**，浏览或输入游戏的 EXE 完整路径，提前设置规则。
4. 点击 **添加输出设备**，从下拉框加入耳机，再加入扬声器。拖动设备行右端的把手，将耳机排在第一位。规则自动保存。
5. 同时播放游戏和音乐。游戏优先使用耳机，音乐播放器沿用扬声器。右侧应用状态会显示正在使用的设备，或提示正在等待应用切换音频流。

### 优先级与音量

| 操作 | 结果 |
| --- | --- |
| 调整设备顺序 | 程序从上到下选取第一台在线设备，全部离线时使用设置中的默认输出。拖动时按 **Esc** 可取消，聚焦设备把手后也可用 **Alt + ↑ / ↓** 调整。 |
| 在主页调整音量 | 调节当前应用在该设备上的音量。拖动滑块或输入 0–100 即自动保存。点击该行的重置按钮，会将应用音量设为设置页中该设备当前配置的主音量。 |
| 在设置中调整设备主音量 | 调节整台设备的输出音量，影响使用它的所有应用。初始值和重置值均为 **50%**。离线设备会在下次连接时应用设定值。 |
| 从应用的优先级列表移除设备 | 设备立即从列表移除。重新加入同一设备时，可以继续使用之前为该应用保存的音量。 |
| 对应用选择 **恢复默认配置** | 清除该应用的输出优先级和专属音量，保留手动排序。入口在应用右键菜单和右侧配置区。 |

应用列表同样支持拖动排序，也可以通过右键菜单上移、下移。两个列表的内容超过窗口高度时均可滚动。

### 默认设备与后台运行

- **自动识别**优先使用唯一可识别的扬声器，否则使用 Windows 当前的默认播放设备。手动指定的默认设备离线后，程序会自动切回并保存 **自动识别**。
- **设备主音量**列表允许删除离线设备。确认后会移除它的主音量记录，以及各应用中对它的优先级和音量配置。
- **开机自启动**控制是否在登录 Windows 后进入托盘。**关闭主面板时**单独控制关闭窗口后的行为，默认最小化到托盘，也可选择退出。点托盘图标可重新打开主面板，右击图标可退出。
- 应用和设备配置保存在 `%LOCALAPPDATA%\AudioSwitcher\settings.json`。程序退出后会停止跟踪设备变化，已写入 Windows 的应用输出偏好会保留。

## 生效范围

切换器接收设备变更通知，并每两秒检查进程和音频会话。首次发现的应用可能短暂使用原来的设备。如果界面显示“等待应用切换音频流”，请将该应用内部的输出选项设为“默认设备”，再重新开始播放或重启该应用。通过 ASIO 等接口直接访问硬件的软件可能会绕过 Windows 的应用输出设置。

设备枚举、热插拔通知和音量控制使用 Windows Core Audio，无需安装音频驱动。设置其他进程的首选输出依赖 Windows 内部接口 `Windows.Media.Internal.AudioPolicyConfig`，其兼容性可能随系统更新而变化。[Windows 音频接口实现](NativeAudio.cs) · [COM 接口声明](NativeInterop.cs)

## 开发与测试

项目用 C# 编写，WPF 实现界面，Windows Forms 承载桌面窗口与托盘。普通构建的目标框架为 `net9.0-windows`。在仓库根目录运行以下命令，可以生成依赖框架的便携目录，并运行自动化检查。

```powershell
dotnet publish AudioSwitcher.csproj -c Release --self-contained false -o dist/AudioSwitcher
dotnet run --project tests/AudioSwitcher.Checks.csproj -c Release
```

分发便携版时需复制整个 `dist/AudioSwitcher` 目录，目标电脑需安装 .NET 9 桌面运行时。默认检查使用模拟音频设备验证双应用分流、设备断开和重连、音量恢复及配置存储。如需进一步验证，可在 Windows 桌面会话中运行以下命令。

```powershell
# 使用临时配置验证界面、排序、音量和托盘操作
.\tests\bin\Release\net9.0-windows\AudioSwitcher.Checks.exe --ui

# 查询真实设备、进程和输出策略
.\tests\bin\Release\net9.0-windows\AudioSwitcher.Checks.exe --native

# 使用静音流验证实际路由与音量，结束时恢复测试进程的设置
# 有两个在线设备时，还会验证两个进程在不同设备上同时播放
.\tests\bin\Release\net9.0-windows\AudioSwitcher.Checks.exe --native-route
```

## 生成安装包

1.0.0 版的 Windows x64 安装包使用 .NET 10 SDK、.NET 10.0.16 桌面运行时和 Inno Setup 6.7.4 构建。安装 Inno Setup 后，将简体中文语言文件 `ChineseSimplified.isl` 放入其 `Languages` 目录，并将 `ISCC.exe` 所在目录加入 PATH。在仓库根目录打开 PowerShell，使用空的 `obj/installer-payload` 目录执行以下命令。首次还原运行时包需要网络。

```powershell
$ErrorActionPreference = 'Stop'
$runtime = '10.0.16'
$packages = Join-Path $PWD 'obj/installer-build-packages'
$payload = Join-Path $PWD 'obj/installer-payload'

dotnet publish AudioSwitcher.csproj -c Release -r win-x64 --self-contained true `
    -p:TargetFrameworks=net10.0-windows -p:TargetFramework=net10.0-windows `
    "-p:RuntimeFrameworkVersion=$runtime" "-p:RestorePackagesPath=$packages" `
    -p:DebugType=None -p:DebugSymbols=false -o $payload
if ($LASTEXITCODE -ne 0) { throw '发布失败' }

$notices = (New-Item -ItemType Directory -Force "$payload/licenses").FullName
$core = "$packages/microsoft.netcore.app.runtime.win-x64/$runtime"
$desktop = "$packages/microsoft.windowsdesktop.app.runtime.win-x64/$runtime"
Copy-Item "$core/LICENSE.TXT" "$notices/Microsoft.NETCore.App-LICENSE.txt"
Copy-Item "$core/THIRD-PARTY-NOTICES.TXT" "$notices/Microsoft.NETCore.App-THIRD-PARTY-NOTICES.txt"
Copy-Item "$desktop/LICENSE" "$notices/Microsoft.WindowsDesktop.App-LICENSE.txt"

ISCC.exe packaging/AudioSwitcher.iss
if ($LASTEXITCODE -ne 0) { throw '编译安装包失败' }
```

安装文件会生成在 `dist/AudioSwitcher-Setup-1.0.0-win-x64.exe`。安装路径、快捷方式与卸载行为见 [Inno Setup 安装脚本](packaging/AudioSwitcher.iss)。
