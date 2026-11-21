# M1 使用与构建

本页保留 M1 的窗口控制命令。当前版本的设置界面、纯黑外围和精简模式操作见[便携版使用说明](portable.md)。

## 构建

在 PowerShell 中执行：

```powershell
Set-Location E:\DshProject\lights-out
.\scripts\build.ps1
```

脚本使用项目内 `.tools\dotnet` 的 .NET SDK 10.0.404；首次运行从微软下载 SDK 并核对 SHA-512，不安装到系统、不修改全局 PATH。NuGet 包和 HTTP 缓存位于 `.nuget`，构建临时文件、CLI 状态和日志位于 `.tools`，编译产物位于各工程 `bin/obj` 与 `artifacts`。构建进程的 TEMP/TMP 也重定向到本项目。

需要走本机 Clash 时可指定代理，SDK 与 NuGet 下载都会使用它：

```powershell
.\scripts\build.ps1 -Proxy http://127.0.0.1:7897
```

代理端口按本机实际设置填写。该参数只设置当前构建进程的网络环境，不改变系统代理配置。

依赖版本由 `global.json`、项目文件及各项目的 `packages.lock.json` 锁定。普通构建使用 locked mode；有意更新依赖时使用 `build.ps1 -UpdateLock` 并审阅锁文件变化。

默认构建四个工程并发布 Host。只构建和发布 Host 可以使用 `build.ps1 -HostOnly`。这些脚本不会运行自动测试，也不会启动应用或调整任何游戏窗口。

Host 开发构建的输出目录为 `artifacts\host`，与同目录下的 .NET 运行时一起使用。便携包内的 Host 则位于 `app`。

生成带 WinUI 界面的当前便携包请运行 `scripts\package.ps1`。

## 列出显示器与窗口

```powershell
Set-Location E:\DshProject\lights-out\artifacts\host
.\LightsOut.Host.exe displays
.\LightsOut.Host.exe windows
```

`windows` 显示窗口标题、十六进制 HWND、PID、物理客户区、DPI 和进程启动标记。只有用户明确传入的 HWND/PID 会被修改。窗口标题只用于显示，不作为自动匹配依据。

需要结构化输出时，在这两个命令后添加 `--json`。未能读取身份或权限的窗口不列为可选对象。

## 只计算布局

以下命令只读取显示器并计算几何位置：

```powershell
.\LightsOut.Host.exe plan --preset diagonal --target-inches 24 --ratio 16:9
.\LightsOut.Host.exe plan --preset fit --ratio 21:9 --align bottom
.\LightsOut.Host.exe plan --preset custom --width 2560 --height 1440 --align top-right
```

默认目标为主显示器，面板对角线按 31.5 英寸估算。`--display` 接受 `displays` 输出的设备名称或设备标识。`--panel-inches` 用于校准面板，`--target-inches` 用于设置模拟区域的对角线。

在 3840×2160、31.5 英寸的面板上，24 英寸 16:9 约为 2928×1647，最大近 21:9 为 3840×1646。程序会根据所选显示器计算布局，超出屏幕时显示原因。

九种对齐：`top-left`、`top`、`top-right`、`left`、`center`、`right`、`bottom-left`、`bottom`、`bottom-right`。所有布局按客户区物理像素计算。

自由定位时，将 `--align` 替换为 `--position-x 0.25 --position-y 0.75`。两个参数均为 0 到 1，表示画面在水平和垂直可移动范围内的相对位置。本例将左边距设为水平余量的 25%，上边距设为垂直余量的 75%。

## 应用与正常恢复

先在游戏中选择普通窗口模式，并保持窗口可见、非最小化。下面的 HWND 和 PID 是占位示例，必须替换为你刚才选择的窗口：

```powershell
.\LightsOut.Host.exe apply --hwnd 0x123456 --pid 1234 --windowed --preset diagonal --target-inches 24 --ratio 16:9
```

也可以按比例铺满或指定固定像素。

```powershell
.\LightsOut.Host.exe apply --hwnd 0x123456 --pid 1234 --windowed --preset fit --ratio 21:9 --align bottom
.\LightsOut.Host.exe apply --hwnd 0x123456 --pid 1234 --windowed --preset custom --width 2560 --height 1440
```

`--windowed` 表示游戏已经选择窗口模式，不会强制转换独占全屏。可追加 `--started` 和窗口列表中的启动标记，进一步拒绝已经重启的目标进程。

命令会保存原状态、启动恢复组件、等待就绪，然后才修改窗口。成功后显示请求和实际客户区，并保持运行。此时不要把命令保持运行误认为程序卡住。

按 Ctrl+C 恢复并退出，或者在另一个 PowerShell 窗口运行：

```powershell
.\LightsOut.Host.exe restore
```

M1 不安装全局快捷键或托盘。M1 不设置置顶、不调用鼠标约束，也不会修改桌面分辨率或游戏配置文件。

## 会话和异常恢复

```powershell
.\LightsOut.Host.exe status
```

配置/恢复资料位于本项目的 `local\sessions\当前用户SID`，不使用 AppData。脱离源码单独分发时，使用程序目录内的 `local`。`status` 显示活动会话、原 Host 是否存活、待处理恢复记录和实际数据目录。

主 Host 退出时，恢复组件会在不依赖 WinUI 的情况下恢复原窗口。窗口操作子进程受 Job Object 保护，控制进程退出时会终止尚未完成的操作子进程；恢复组件本身独立于主进程的 Job。

如果同时强制结束整个进程树，恢复组件也可能被终止；下次启动仍保留恢复记录，可使用下面的命令重试。

遇到超时、权限拒绝或游戏拒绝恢复时保留原始恢复记录。原 Host 与恢复组件退出后，可用记录中的会话 ID 重试：

```powershell
.\LightsOut.Host.exe recover --session 这里替换为status显示的会话ID
```

存在待处理记录时，新会话会拒绝启动，防止把尚未恢复的窗口状态再次记为原始状态。原窗口退出或身份已变时不会修改新窗口；已修改的窗口如果会话标记丢失，也不会强行恢复其他对象。

## 当前边界

- 应用时最多三次布局调整，短时间回读稳定后结束调整；没有常驻纠正循环。
- M1 的 Host 等待退出请求或游戏进程结束，窗口重建、后续尺寸变化、焦点和显示变化的完整事件联动在 M2 接入。
- 客户区一致只说明系统窗口布局一致，不证明游戏内部渲染分辨率、HDR、VRR 或延迟。
- 窗口使用更高权限或不响应时会拒绝操作；不自动提权。
- 默认面板对角线是计算基准，实际物理尺寸由用户校准。
- 本阶段仅进行源码审阅、依赖还原、编译和发布；应用行为与游戏效果由用户亲自体验。
