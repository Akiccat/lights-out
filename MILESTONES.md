# Lights Out 里程碑

制定日期：2026-11-17（Asia/Shanghai）。按交付物推进，不预估未经确认的工期。

首版目标：Windows 11 x64 上的游戏窗口管理、纯黑关灯模式与覆盖整个游戏期间的 shrink mode。

## 总览

| 里程碑 | 交付内容 | 当前状态 |
| --- | --- | --- |
| M0 仓库与架构 | 独立 Git、范围、技术选择、模块与开发顺序 | 已完成 |
| M1 窗口管理与恢复 | 显示器/窗口识别、物理像素布局、预设、去边框、原状态恢复 | 已交付，待用户实机体验 |
| M2 关灯模式 | 四边黑色窗口、焦点联动、有限修正、紧急恢复、精简状态控制 | 已实现，待实机体验 |
| M3 WinUI 操作界面 | 窗口选择、预设、自定义、九宫格对齐、保存、“应用并精简” | 已实现，待实机体验 |
| M4 托盘与便携交付 | 精简模式仅退出菜单、异常恢复补齐、快捷键、版本化便携包 | 已打包 v0.1.0，待实机体验 |

所有阶段只表示代码与交付进度，不表示真实游戏效果已经得到确认。没有自动测试阶段；用户自行进行实际游戏体验。

## M0 · 仓库与架构

交付物：

- `E:\DshProject\lights-out` 独立仓库，`main` 分支与初始提交。
- 确定 WinUI 3 设置界面和独立 Win32 常驻进程的边界。
- 明确首版只有关灯模式；外围显示预留简单接口，不实现看板功能。
- 记录不使用 subAgent、不编写或运行自动测试的要求。

完成条件：仓库与上述文档已落盘。M0 不包含应用程序，也不代表构建已完成。

## M1 · 窗口管理与恢复

实施内容：

- 建立 `LightsOut.Core`、`LightsOut.Windows`、`LightsOut.Host` 与 `LightsOut.App` 工程。
- 配置项目使用的 .NET 10 SDK；锁定 Windows App SDK 稳定包及依赖，不使用浮动版本。
- SDK、依赖缓存、临时文件、编译产物和运行数据全部放在项目目录内，不写入 C 盘缓存或 AppData。
- 枚举显示器和用户明确选择的窗口，记录进程 ID、启动时间与 HWND。
- 使用 PMv2 DPI 和物理客户区坐标，支持多屏负坐标。
- 实现两个默认预设、自定义正整数尺寸、屏幕边界限制、九种对齐与面板尺寸校准。
- 首次修改前保存样式、位置、窗口状态与置顶状态；提供恢复命令。
- 去边框、调整客户区并回读实际结果；请求失败时恢复并报告原因。
- 在首次修改游戏窗口前启动独立恢复组件，并确认恢复记录已被接收。

交付物：可编译的窗口控制层和 Host 命令入口，可应用布局并恢复原窗口。此阶段不产生外围遮罩。

2026-11-18 已按依赖锁文件完成四个工程的 Release 构建，0 个警告、0 个错误。可执行文件位于 `artifacts/m1/host/LightsOut.Host.exe`。操作方式见 [M1 使用指南](docs/m1-usage.md)。

## M2 · 关灯模式

实施内容：

- 定义外围显示接口，仅实现 `BlackoutSurface`。
- 根据显示器和游戏实际客户区计算最多四块互不重叠的黑色区域。
- 黑色窗口不激活、不进入 Alt+Tab，只在必要时绘制。
- 通过进程外 WinEvent 处理前台、位置、最小化和窗口销毁事件。
- 失焦立即隐藏外围并撤销工具添加的临时置顶；返回时重新核对窗口和布局。
- 单次布局最多有限次数修正，游戏持续拒绝时停止并恢复。
- 注册紧急恢复快捷键；屏幕、DPI、会话或电源状态变化时暂停。
- 只使用用户明确选择的窗口；窗口重建时先暂停，不凭标题自动改动其他窗口。
- 增加独立的普通/精简控制状态；进入精简模式后拒绝更改布局、预设和手动暂停，只接受退出及必要的状态查询。
- 精简状态保留自动焦点联动和恢复保护；游戏退出或管理失效时恢复并结束会话。

交付物：可通过 Host 控制的关灯功能，包含启用、暂停、恢复和停止。黑色区域不会代替游戏进行图像缩放或渲染。

## M3 · WinUI 操作界面

实施内容：

- 原生 WinUI 3 设置窗口，中文界面。
- 目标游戏窗口与显示器选择、刷新列表。
- 目标英寸、最大宽高比和自定义像素预设，各自记忆对齐位置。
- 宽高输入、九宫格对齐、静态布局预览、估算物理尺寸与面板校准。
- “应用关灯”“暂停/继续”“恢复窗口”操作。
- 明确显示请求客户区、实际客户区、运行状态与失败原因。
- JSON 配置保存、版本号、原子替换；配置损坏时保持未启用状态。
- 命名管道连接 Host，关闭设置窗口时退出 WinUI 进程。
- 增加“应用并精简”入口：Host 完成布局、回读和精简状态确认后，退出 WinUI 进程。
- 进入精简失败时保留界面和明确原因；不在布局尚未成功时关闭设置。
- 设置界面退出时停止状态订阅、释放预览与枚举缓存；重复启动不能把精简会话切回普通模式。

交付物：可以通过图形界面操作的首个完整版本。预览为几何示意，不捕获游戏画面。

## M4 · 托盘与便携交付

实施内容：

- 普通模式 Host 托盘菜单：打开设置、暂停/继续、恢复并退出。
- Shrink mode 托盘仅保留“恢复并退出”；双击托盘不打开设置，普通启停快捷键停用，紧急快捷键执行恢复退出。
- 精简模式保持到整个游戏会话结束；修改配置需先恢复退出，再重新启动。
- 单实例处理、启停与紧急恢复快捷键冲突提示。
- 完成主进程崩溃恢复、恢复记录清理、游戏退出与显示器断开处理。
- 可选鼠标区域约束，默认关闭；只释放本工具仍持有的约束。
- 配置中保留游戏匹配信息；首次使用与目标变化仍由用户明确选择窗口。
- 简洁本地诊断，不记录截图、键入内容或账号信息。
- 固定依赖和版本，输出 WinUI 与 Host 的完整 x64 便携目录。
- 提供启动、窗口模式要求、紧急恢复、配置位置与已知限制说明。

交付物：`v0.1.0` 便携目录/压缩包、源码、构建脚本和使用说明，交由用户亲自体验。

## 资源占用原则

- Host 不依赖 WinUI、WebView、Electron 或浏览器内核。
- 设置窗口关闭后不保留隐藏的 WinUI 进程。
- Shrink mode 停止 UI 状态推送和配置相关后台工作，仅保留事件驱动的关灯、恢复及退出路径。
- 精简模式只保留最小的状态查询与停止通信，Host 在服务端阻止重新打开设置或修改会话参数。
- 稳态由系统消息驱动；只允许事件合并、有限重试等短时计时器。
- 黑色窗口没有动画、透明合成层、逐帧渲染和持续刷新。
- 恢复进程只在有会话时存在，阻塞等待主进程退出，不用循环轮询。
- Native AOT 可在交付阶段按构建条件评估，不作为首版功能的前置依赖，也不预先承诺固定内存占用。
- 不使用周期性强制 GC、清空工作集或取消恢复组件来伪装低占用。

## Shrink mode 交付边界

该功能已由用户确认：在应用游戏客户区尺寸后进入，覆盖整个游戏期间。对用户只提供退出操作；内部焦点变化、锁屏释放、窗口身份核对、黑边绘制和故障恢复仍然运行。正常退出包含恢复游戏原窗口，不修改系统桌面分辨率。

M2 建立状态与命令限制，M3 接通“应用并精简”，M4 完成仅退出托盘、进程退出与便携交付。`dist/LightsOut-0.1.0-win-x64/LightsOut.exe` 为本版入口，同级 ZIP 可完整解压后使用。[操作说明](docs/portable.md)

## Git 与范围管理

v0.1.1 已将画面尺寸改为可编辑的预设列表，支持按英寸、近似铺满、严格整数比例铺满和固定像素。每项可独立保存、另存及删除。0.1.0 的自定义尺寸、预设对齐和面板校准可迁移。便携包在 `dist/LightsOut-0.1.1-win-x64.zip`。

v0.1.2 将八种指定的屏幕形态排在出厂列表前八项，加入最大 16:10、4:3 和 24:10。下拉列表按当前面板估算尺寸，预览显示四边黑边的厘米数。便携包在 `dist/LightsOut-0.1.2-win-x64.zip`。

v0.1.3 的出厂预设按当前尺寸参数显示，用户可另行命名。导入旧版设置时会清理原有的出厂前缀。

v0.1.4 在普通和精简关灯会话里临时隐藏目标屏幕的任务栏。失焦、暂停及退出时恢复，独立恢复进程也可识别本次会话隐藏的任务栏。

v0.2.0 重绘设置窗口、标题栏、布局预览和图标。设置页使用连续曲率面板、短暂的入场与扫线动画，并遵循系统动画开关。图形入口改为默认请求管理员权限。

v0.2.1 设置窗口使用泛黄纸白底色，标题和盒带纸标印有砖红、橙、金黄三道色带。磁带中央开窗显示实际布局比例，尺寸印在标签上，调整布局时左右卷芯短暂转动。

v0.2.2 将布局预览改为正面 CRT 显示器，使用绿磷校准图呈现游戏区域，尺寸和黑边沿用实际显示器的比例。标题栏三色带改为等宽水平直线。

v0.2.3 扩大布局预览中的屏幕开口和展示尺寸。使用离线渲染的 ABS 外壳、曲面玻璃和荧光纹理，游戏区域仍按显示器和当前预设实时定位。

v0.2.4 将尺寸预设按英寸、宽高比和固定像素分组，列表并排显示参数和换算结果。预设编辑与保存收进同一入口，画面对齐并入预览，标题栏三色条收在字标下方。

v0.2.5 移除标题栏的“游戏窗口布局”副标题。

v0.2.6 针对最小化设置窗口时的崩溃，移除窗口状态变化期间读取标题栏边距的回调，采用系统标题栏拖动区。

v0.2.7 支持在 CRT 预览中拖动游戏画面，实时查看四边黑边。自由位置随尺寸预设保存，普通和精简关灯都使用选定位置。CRT 外观移除了底座。

v0.2.8 在布局预览标题旁使用深绿色底、金色四向箭头和加粗文字提示画面可拖动。

v0.2.9 统一设置页和预设弹窗的字体与字重。中英文、数字优先使用微软雅黑 UI 常规体，标题通过字号区分层级。

v0.2.10 将普通和精简模式的恢复快捷键简化为 Ctrl+F10。选择游戏时只显示当前操作提示，关灯后可在恢复按钮或托盘菜单看到快捷键。

v0.3.0 新增独立的显示器手动控制面板。支持 DDC/CI 调节、局域网设备发现、ADB 连接与配对、手动画质预设、游戏辅助、显示器原生菜单、灯光、信号源、音量和遥控。连接组件仅在工具面板使用期间运行。

v0.3.1 修复 Windows 版 ADB 无法启动本机监听的问题。首次连接会等待显示器上的调试授权，确认后继续读取型号。

v0.3.2 将画质、游戏辅助和屏幕灯分类改为电脑端直接操作。背光、色温、运动补偿与分区控光按固件监听项开放。自有 Android 组件读取厂商接口，区分可读与可控。手动实机读取确认 MiTV-MFFU1 的分区控光为 3，灯光模式为屏幕同色。画质及灯光写入效果待手动体验。

v0.4.0 在主窗口侧栏分设窗口缩放与显示器工具。显示器工作区显示连接状态和各项分类，支持按设备新建、预览、更新、应用与恢复预设。无线预设可包含画质、游戏辅助、可控灯光和媒体音量，有线预设保存 DDC/CI 亮度及对比度，沿用原有设备画质预设文件。

v0.4.1 在设备维护页显示 Android 系统界面的实际分辨率和 DPI，分别识别默认值和覆盖值，沿用原尺寸恢复记录。

v0.4.2 在连接设置中检测、安装或更新显示器直调组件。无线会话支持心跳和断线重连。设备维护按固件的当前硬件配置显示面板信息，设备公开工厂菜单时提供打开按钮。

v0.4.3 首次无线连接后显示「电视端组件」，可检测安装状态和通信、安装、更新及确认卸载。电视端组件 1.1 专用于画质读数。移除屏幕灯和面板配置展示，旧预设中的其他设置仍可使用。

v0.4.4 按固件存储档位修正色温及自定义 RGB 增益。画质页通过电视端组件 1.2 读取当前 HDR 映射并按固件能力提供选项，支持保存至画质预设。

v0.4.5 设置窗口标题显示运行版本。启动另一版本时会提示保存并关闭原窗口，可点「重试」继续启动所选版本。

v0.4.6 修复 REDMI MiTV-MFFU1 选择 HDR 档位报错。电脑端通过已授权 ADB 保存电视画质档位并回读，画质页可打开电视原生设置。实机核对明亮、动态及恢复明亮的设置读数。

v0.4.7 将连接设置与电视端组件合并为显示器工具的首个页面。画质、游戏辅助、输入与声音、遥控器、设备维护和预设改为左侧二级导航。

v0.4.8 按无线调试和有线 DDC/CI 实际连接状态显示调节菜单，断开后返回连接页。侧栏以固定标记显示当前选项。

v0.4.9 侧栏共用一个选中标记；连接页按无线调试和显示线切换，主按钮随连接状态更新，上次无线地址自动填入。

v0.4.10 移除显示线调节和连接方式选择，显示器工具直接通过已保存或手动输入的地址连接。

- 每个里程碑分开提交，完成时更新本文件；必要时使用 `m1` 等本地标签标记开发节点。
- 二进制、SDK、NuGet 缓存、日志、用户配置和恢复记录不入库。
- 本地初始化 Git，不自动创建远程仓库或推送。
- OBS 式看板单列为后续版本：届时再设计组件、素材、布局与场景保存，本版只保留外围显示接口。

v0.4.11 移除 HDR 菜单跳转和只保存偏好的写入路径。电视端组件 1.3 核对 MTK 配置与小米 HDR 属性，画质页和预设共用硬件能力判定。MiTV-MFFU1 的当前固件限制组件访问实时接口。

v0.4.12 画质页的 HDR 色调映射改为直接调节。随包小工具经电视自身服务以系统身份写入 MTK 配置和小米 HDR 属性，回读两端一致后同步电视保存的档位并刷新画质，不打开电视菜单。MiTV-MFFU1 实测四档可切换并复原，硬件读数与保存值一致。

v0.4.13 侧栏新增「屏幕灯」，直接切换照明、屏幕同色、纯色、七彩梦境和关闭，照明可调亮度与色温，纯色可调亮度与颜色。每次切换先写灯效设置，再经电视自身服务调用 PM2 灯控接口下发动作，只保存设置不会点亮或熄灭实体灯。两个电视端工具合并为 PanelTool.jar，首次使用时推送一次。MiTV-MFFU1 上屏幕同色、关闭、屏幕同色的调用均被灯控接受。

v0.4.14 补齐电视端其余直调能力。「输入与声音」新增声音输出切换：本机扬声器、HDMI eARC 和耳机孔，按 AudioService 路由、Android 输出设备、TvService 保存三步执行，并回读电视确认的设备。RGB 增益改为三通道一次提交，避免固件把未改动的通道还原成默认值。背光改为分步写入，大幅调整不再让面板过冲。电视端工具新增 SoundTool 与 PictureTool，与 HDR、屏幕灯共用一个包。MiTV-MFFU1 实测声音输出重放当前设备确认、三通道增益写入 status=0、背光渐变到位。

v0.4.15 画质页的响应时间和色域从只读读数改为可调。这两项在固件里没有设置监听，只写保存值面板不会变化，因此改为写 MTK 原生键（`g_video__vid_od_response_time`、`g_video__vid_gamut_mapping_mode`），再同步保存值和 OSD 键并刷新画质。色域选项按固件实际档位改为自动、sRGB、DCI-P3、AdobeRGB、BT2020、BT709。两项都可存入预设。MiTV-MFFU1 实测两个原生键写入与回读一致，并已还原。

v0.4.16 画质项对齐上游：新增「动态清晰度」（`g_video__vid_insert_black`），色温、分区控光、运动补偿、环境光感应改为写面板原生键后再同步保存值，运动补偿按当前画面模式选择普通或游戏寄存器并写入保存标记。新增「恢复当前模式默认值」（`g_fusion_picture__pic_reset_def_bypicmode`）。电视端工具改为按需加载厂商接口，并在写完后结束进程：此前每次调用都会留下一个不退出的小工具进程，累积十几个后厂商画质服务不再接受新调用。画质调用改由常驻小工具处理，宿主经 adb 端口转发与它通信，连续写入不再逐次启动进程；常驻进程在断开连接时退出。调用端仍保留逐次启动的退路。
v0.4.17 声音输出切换补上失败处理：目标输出没有接设备时，电视仍会停在原来那一路，此前切换会把音频路由留在没有声源的接口上。现在确认失败会立即切回原输出，并说明停在哪一路。画质、HDR、屏幕灯和声音四个电视端工具都改由常驻进程处理，连续操作不再逐次启动进程。
v0.4.18 新增 ADB 保活：电视端组件 1.4 注册开机、唤醒与安装更新广播，开机后检查 5555 端口，只有 ADB 服务不在时才通过 TvService 以系统身份写入 development_settings_enabled、adb_enabled、adb_wifi_enabled、service/persist.adb.tcp.port 与 persist.appcontrol_w_mask，再重启 adbd；之后每 30 分钟复查一次，不会定时重连。「设备维护」新增保活状态与手动恢复入口。
v0.4.19 常驻工具改用共享的厂商类加载器。画质、HDR、屏幕灯、声音原本各自新建一个 PathClassLoader，同一进程里第二个工具加载厂商 JNI 时会报库已被另一个 ClassLoader 打开，现在统一由 PanelLoader 提供。设备维护页的保活状态改为按实际结果描述。
v0.4.20 保活改为拨动开关而不是重写相同的值。实测发现两处独立问题：一是开机广播没有送达电视端组件（开机日志里 55 个接收者派发完毕，组件进程到人工调用才首次启动，组件记录未被改写）；二是原实现只把三个开关写成 1，而开机时它们本来就是 1，系统没有状态变化可观察，且应用经 TvService 下发的命令被固件静默忽略（同一 touch 命令从 shell 有效、从应用无效）。现在恢复时把 adb_enabled 等开关按 0→1 拨一遍，再等待端口就位，最后才退回 TvService。自启动白名单掩码 persist.appcontrol_w_mask 已按上游取值写入，随重启保留。开机自启是否放行仍未验证。
v0.4.21 保活链路实测打通。关键结论：`service.adb.tcp.port` 连 shell 都无权写，固件里也没有任何开机设置它的代码，所以只能靠 `adb_wifi_enabled`——它变化时由系统服务设端口并重启 adbd。组件 1.9 把三个开关按 0→1 拨一遍，实测 adbd 以新进程重启并保持 5555，返回 `switches=ok tvservice=skipped adbd=up`，TvService 完全没用到。由于这台固件拦截第三方应用的开机广播（开机日志有派发记录但没有为该包启动进程），保活改由持久化定时任务兜底，每 15 分钟检查一次，另保留开机与唤醒广播。开机后能否自动恢复尚未实测。
v0.4.22 开机恢复不再先探测。重启后 `service.adb.tcp.port` 必然为空、adbd 只走 USB，所以检测只会多一个可能误判的环节：开机广播直接执行恢复，其余触发与定时任务才做“端口空闲才动手”。另外补注册 `USER_UNLOCKED`、`TIME_SET`、`TIMEZONE_CHANGED`、`LOCALE_CHANGED` 四个系统广播，它们走普通广播通道，不经过固件过滤 `BOOT_COMPLETED` 的那一层，可以更早触发。定时任务在开机 15 分钟内同样按“必定掉线”处理，之后每小时段的巡检才按需恢复。

v0.4.28 完成桌面、Host 和电视组件的资源清理修改。断开、关窗及精简退出都释放本次 ADB 会话；电视端工具空闲 5 分钟后退出，厂商画质回读同时最多运行一个线程。电视组件 1.15 避免手动与后台检查重叠，取消后在安全边界退出，持续失败时退避。桌面 Release 和两组 Java 源码已编译，长时间占用与真机退出行为待手测。

v0.4.29 将电视画质回读的 2.5 秒上限用于回收卡住的读取线程。超时后，常驻工具关闭监听，向桌面端回报结果并终止自身进程；单次调用也在回报后终止。写入已返回状态时保留该状态，桌面端清除常驻状态，不重发本次操作。桌面 Release 与电视画质工具 Java 源码已编译，未做真机验证。

v0.4.30 复查 Windows 设置程序、Host、电视 APK、面板工具和下载脚本。电视组件 1.16 的慢操作共用一个执行名额，固件调用有进程级期限；保活取消旧服务回退，失败间隔遵守用户设置。桌面取消电视工具启动失败后的第二条执行路径，收紧启动探测、局域网发现与 Host 等待，流式校验 ADB 安装包。窗口和设备事件复用已核验的显示器信息。SDK 下载保留两次重试，并限定重试时间窗。桌面 Release 和两组 Android 源码编译通过，资源曲线和固件兼容性待真机确认。

已生成 Windows x64 便携包 `LightsOut-0.4.30-win-x64-standard`，入口为根目录的 `LightsOut.exe`。此包使用电视应用的标准权限，包含已签名的电视组件 1.16。HDR 调节取决于电视组件报告的能力，屏幕灯、声音输出等面板原生直调请使用电视菜单。已逐文件校验 ZIP 与便携目录，游戏及电视行为留待手测。

v0.4.31 重做连接页。原来的「连接设置」与折叠的「连接选项」合并为一张卡片，不再有展开步骤：未连接时先点「查找显示器」，程序同时用 SSDP 设备广播、adb 无线调试 mDNS 和局域网 5555 端口扫描三种方式查找，每个候选端口再用 ADB 的 CNXN 握手校验，只有真正应答 AUTH 或 CNXN 的设备才会列出，避免把其他占用 5555 的服务误报成显示器。结果按设备名排序，每行直接「连接」；上一台显示器会固定显示在顶部供一键重连。手动输入地址和六位配对码降为「找不到？」之后的次要入口，默认不展开。设备名优先取广播里的型号名，其次反查主机名，实测 3.1 秒找到「REDMI智能显示器 · 192.168.0.112」。桌面 Release 编译通过，界面外观与连接流程待手测。

v0.4.32 修正声音输出显示。原先以 TvService 保存的档位为准，而它只跟随电视菜单的切换：手动把音响插到耳机孔后，设置值已是 5、`dumpsys audio` 里各音频流也路由到 `headphone(8)`，工具却仍报告 0（本机扬声器）。现在改为读取 `AudioSystem.getDevicesForStream(STREAM_MUSIC)` 的实时输出掩码，耳机孔优先于 HDMI、HDMI 优先于扬声器；只有拿不到实时路由时才退回 `xmGetForceUse`，最后才用 TvService 的保存值。切换后的确认同样改为轮询实时路由（最多 1.2 秒），避免音频路径异步迁移被误判为失败而回退。MiTV-MFFU1 实测：插入耳机孔时 `get` 返回 `device=5 forceUse=2`，`set 0` -> `set 5` 往返均 `confirmed=1`，结束后停留在耳机孔。需要电视端工具随新版本重新部署。

v0.4.33 画质页的 HDR 区块只在电视处于 HDR 画面模式时出现。此前 SDR 下也会显示「HDR 色调映射」，并附一句「进入 HDR 后生效」，但这个值在 SDR 下没有任何可见效果，属于不该出现的选项。现在先读 `picture_mode` 判断是否处于 HDR，只有确认在 HDR 里才显示标题与档位；读不到 HDR 状态时同样不显示。MiTV-MFFU1 当前 `picture_mode=14`（标准），区块已隐藏。桌面 Release 编译通过，HDR 画面下的显示待接 HDR 片源确认。

v0.4.34 显示参数页改为三级折叠分组。「画质」更名为「显示参数」，页内的画面与亮度、色彩、细节与运动、面板响应与色域各自成为可收起的独立小节，HDR 在有 HDR 画面时单独一节，所有小节仍显示在同一页、默认展开。分组卡片用浅色底与细边框区分，行间分隔线保留；「恢复当前模式默认值」留在页面底部。预设分类中的「画质」同步改为「显示参数」。桌面 Release 编译通过，实际排版观感待手测。

v0.4.35 修正上一版分组样式。0.4.34 用带边框的折叠卡片包住每组，实际显示为卡片套卡片、标题与页面标题同级，层次反而更乱。现在去掉第二层边框，只保留浅色标题条和展开箭头，组内容用一条左侧细线表示从属关系，行分隔线仍在组内；分组标题字号降到 14，页面标题保持 20。「恢复当前模式默认值」仍在全部组之后。桌面 Release 编译通过，观感待手测。

v0.4.36 重新划分显示参数页并补齐高级画质项。原来的「面板响应与色域」被拆掉：色彩空间回到「色彩」组，灰阶响应时间并入「运动与响应」，其余分组改为画面与亮度、色彩、清晰度与细节、运动与响应、HDR。新增动态对比度、局部对比度、黑色校正、颜色增强、精密细节、降噪、AI 超分辨率、去除轮廓八项。这些键名取自电视自身的 TvServices 映射表：动态对比度写入 `tv_picture_video_adaptive_luma_control`（原生 `g_video__vid_luma`）、局部对比度 `tv_picture_video_local_contrast_control`（`g_video__vid_local_contrast`）、颜色增强 `tv_picture_video_auto_color`（`g_video__vid_auto_color`）、精密细节 `tv_picture_video_precision_detail`、降噪 `tv_picture_video_noise_reduction`（`g_fusion_picture__noise_reduction`）、AI 超分辨率 `tv_picture_video_aisr`、去除轮廓 `tv_picture_video_de_counter`，都已逐项实测被电视设置监听接收并写入对应原生资源。黑色校正没有设置监听，走原生 gamma 寄存器：低字节是 gamma 模式、次字节是校正档位，写入时保留模式字节。色彩空间的取值顺序按电视自己的数组修正为 0 自动 / 1 屏本体 / 2 sRGB / 3 Adobe RGB / 5 DCI-P3 / 6 BT.709 / 4 BT.2020，此前按 3=sRGB、6=DCI-P3 显示，与实际寄存器值不符；同时改用电视监听的 `tv_picture_video_color_space`，不再依赖原生写入。MiTV-MFFU1 实测 `g_video__vid_gamma_mode` 写 256 回读 256（黑色校正 1 档），已恢复为 0。桌面 Release 编译通过，打包为 `LightsOut-0.4.36-win-x64`，界面观感待手测。

v0.4.37 修正黑色校正接错寄存器。0.4.36 把它接到了打包的 gamma 寄存器（`g_video__vid_gamma_mode`，低字节 gamma 模式、次字节暗场增强），于是界面读到的是「暗场增强」的档位：设备上该寄存器为 512，界面显示「中」，而真正的黑色校正是关闭。电视里这是两项独立设置——`black_stretch_title`（暗场增强）走 gamma 打包，`str_display_black_check`（黑色校正）走 `picture_black_stretch` / `g_video__vid_black_stretch` 的独立 0-3 档。现在黑色校正改用后者，写入前先写原生寄存器再同步保存值，读回即真实档位。MiTV-MFFU1 实测 `g_video__vid_black_stretch` 写 2 回读 2，随后连同 gamma 寄存器一并复位为 0，保存值同为 0。打包为 `LightsOut-0.4.37-win-x64`。

v0.4.38 补齐电视菜单里其余可直调的画质项，并修正色彩空间取值。对照 MiTVSettings 的两个页面逐条核对：高级设置有 AI 画质、MEMC、超分辨率、降噪、峰值亮度、增强色彩、动态对比度、局部对比度、动态色彩、颜色增强、色彩空间、去除轮廓；专家级画质有 Gamma、黑色校正、11 点白平衡、色彩管理、蓝延伸、动态清晰度。本机 `mitv.config_product.xml` 声明支持降噪、动态对比度、局部对比度、颜色增强、色彩空间、黑色校正、色彩管理、动态清晰度、蓝延伸；AI 画质（`mitv.display.ai_pq` 特性缺失）、峰值亮度、增强色彩、去除轮廓的开关未定义，电视菜单本身也不显示。据此新增 Gamma（`picture_gamma` → `g_disp__disp_gamma`，偏亮/标准/偏暗）、暗场增强（gamma 打包寄存器、保留 gamma 模式字节）、蓝延伸，以及「色彩管理 · 逐色」一节：开关加七种颜色的色调/饱和度/亮度共 22 项，全部实测落到 `g_fusion_picture__color_tuner_*`。11 点白平衡未做，它是「先选灰度点再调 RGB」的标定子页，平面列表无法表达。色彩空间改回厂商映射：界面档位经 `convertColorSpaceToMtk` 转换后才能写入，所以寄存器值 6 对应 DCI-P3 而非上一版写的 BT.709；0.4.36 的「修正」是错的，本次纠正。打包为 `LightsOut-0.4.38-win-x64`。

v0.4.39 按电视菜单校正四项的名称与有无。核实结果：精密细节（`support_precise_details=YES`，菜单同名，在画面快捷弹窗与自定义画面里）、降噪（`noise_reduction=YES`，菜单「降噪」，档位是强/中/弱/关闭而非低/中/高）、超分辨率增强（`support_display_AISR=YES`，菜单叫「超分辨率增强」，分级 `support_display_AISR_level=NO` 故只有开关）、去色阶（`support_decontour` 与 `support_decontour_on_off` 在 `/system/etc/mitv.config_product.xml` 与 `/vendor/odm/etc/mitv.config.xml` 中均未定义，`AdvancedDisplayView` 因此把 mSupportDeContour 置为 false，菜单里根本没有这一项）。据此把「AI 超分辨率」改为「超分辨率增强」、降噪档位改为「关闭/弱/中/强」，并移除「去除轮廓」。打包为 `LightsOut-0.4.39-win-x64`。

v0.4.40 核对显示参数当前值是否为出厂默认，并修正色彩空间档位名。方法：先把全部 454 项全局设置快照，再调用电视自己的「按画面模式恢复默认」（`g_fusion_picture__pic_reset_def_bypicmode`）与「视频重置」（`g_fusion_picture__pic_reset_def`），对比前后差异；随后故意把背光、锐度改乱再重置，确认重置确实覆盖这两项并把它们带回 40 与 0。结论：背光 40、锐度 0、色彩空间 6、对比度/黑色级别/饱和度/色调 50、色温 2、Gamma 2、黑色校正 0、暗场增强 0、灰阶响应 1、各项增强全部 0，均为默认；分区控光与颜色增强不在重置范围内，无法用此方法验证，已按电视同名键 `picture_local_dimming`（值 0，关闭）统一为关闭。重置顺带改动的画面格式（11→1）、HDMI 色彩范围（1→0）、杜比游戏模式标记（1→0）已按原值写回。色彩空间档位名此前标错：`convertColorSpaceToMtk` 把菜单七项映射为 0/1/3/4/5/6/7，所以寄存器值 6 对应 BT.709、5 对应 DCI-P3、7 对应 BT.2020，界面原来把 6 标成 DCI-P3、5 标成 BT.2020。已改正。打包为 `LightsOut-0.4.40-win-x64`。

v0.4.41 修正 0.4.40 对色彩空间档位名的错误结论。0.4.40 把「6 = BT.709、5 = DCI-P3」写进了界面，实机菜单显示的却是 DCI-P3，两者矛盾。重新查设置应用源码后定位：`AdvancedDisplayView.initColorSpaceView()` 里的档位表是 `iArr = {0, 1, 2, 3, 5, 6, 4}`，也就是菜单上的「自动/屏本体/sRGB/Adobe/DCI-P3/BT.709/BT.2020」并不对应连续的 0~6，而是依次取 0/1/2/3/5/6/4，再由 `convertColorSpaceToMtk` 转一次写进寄存器。最终映射为：0 自动、1 屏本体、3 sRGB、4 Adobe RGB、5 BT.2020、6 DCI-P3、7 BT.709。也就是说重置后的默认值 6 是 DCI-P3，与屏幕菜单一致；0.4.37 的定义原本是对的，0.4.38 与 0.4.40 两次「修正」都是错的，本次改回。教训：带顺序的档位表不能按序号推断，必须读菜单自己的取值数组，或用实机菜单核对。

v0.4.42 显示参数改为以桌面端上游 Mimonitor_Toolbox 的页面定义为准。之前「补齐」画质项时，参考的是电视自身的 `mitv.config_product.xml` 与 TvServices 的键映射表，那张表说明的是能力与底层寄存器，并不等于菜单上的名字和档位值，因此出现了名字对不上（我们把「精密控光」叫分区控光、把「对比度增强」叫动态对比度、把「动态降噪」叫降噪）以及多出菜单里根本没有的「精密细节」。本次按用户实拍菜单与上游 `pages.py` 对齐：色域/色彩空间取 自动 0、sRGB 3、AdobeRGB 4、DCI-P3 6、BT709 7、BT2020 5（菜单无「屏本体」，故移除该项）；精密控光取 关 0/低 1/中 2/高 3；对比度增强对应 `tv_picture_video_adaptive_luma_control`（`g_video__vid_luma`）；动态降噪对应 `tv_picture_video_noise_reduction`；删除「精密细节」；背光下限按上游改为 1；色温名称改为冷色/暖色。实拍菜单同时确认：背光 40、锐度 0、黑色级别 50、黑色校正 关闭、对比度增强 关闭、局部对比度 关闭、饱和度 50、色调 50、色温 标准、颜色增强 关闭、色彩空间 DCI P3、暗场增强 关闭、响应时间 普通，与设备读数一致。打包为 `LightsOut-0.4.42-win-x64`。

v0.4.43 所有显示参数的名称与档位值统一按上游 `mimonitor_toolbox/pages.py` 对齐。画面页：环境光感应改名为上游的「自动调整亮度」（键仍是 `tv_picture_light_sensor` + 原生 `g_video__light_sensor_switch`，isUpdate=1）；背光范围 1–100；色温冷色 1/标准 2/暖色 3/原色 6/自定义 0；精密控光 关 0/低 1/中 2/高 3；动态清晰度 关 0/低 1/中 2/高 3；灰阶响应时间 普通 1/快速 2/高速 3；色彩空间 自动 0/sRGB 3/AdobeRGB 4/DCI-P3 6/BT709 7/BT2020 5；HDR 色调映射 HGiG 0/层次 1/动态 2/明亮 3。游戏页：准星 关 0/1–5；动态准星 关 0/开 1；狙击镜 关 0/1.1x 1/1.3x 3/1.5x 5/1.7x 7/2.0x 10；狙击镜夜视 关 0/开 1（原名「夜视」）；FPS计数器 关 0/刷新率 1/柱状图 2（原名「帧率计数器」）；秒表 关 0/开 1；定时器 关 0/1分钟 60/5分钟 300/30分钟 1800/60分钟 3600。上游还有 320Hz竞技模式与 FreeSync Premium Pro，它们不是设置项，而是通过切换 HDMI EDID 版本实现，Lights Out 尚未接入，界面文案已改为如实说明。打包为 `LightsOut-0.4.43-win-x64`。

v0.4.44 补完其余页面的名称同步。屏幕灯：「灯效模式」改为上游的「炫彩灯模式」，档位不变（关闭 4/照明 0/纯色 2/屏幕同色 1/七彩梦境 3），亮度挡位 1–15、照明色温 2700K 0/4000K 1/6500K 2、纯色颜色 冰蓝 0/流金 1/天青 2/草地 3/日落 4 均与上游一致。输入与声音：声音输出改为上游写法「HDMI(eARC)」（值仍为 0 本机扬声器 / 8 HDMI(eARC) / 5 耳机孔，3 作 ARC 兼容读作 HDMI(eARC)）；信号源改为上游的「DP」「USBC」（值 23 HDMI 1 / 24 HDMI 2 / 29 DP / 30 USBC）。打包为 `LightsOut-0.4.44-win-x64`。上游还剩 320Hz竞技模式与 FreeSync Premium Pro 未接，二者需切换 HDMI EDID 版本（`g_fusion_picture__hdmi_edid_version`）并在 DP 输入下改 `g_video__dp_adaptive_sync`，属于会短暂中断信号的操作，待确认后再做。

v0.4.45 接入 320Hz竞技模式与 FreeSync Premium Pro，放在「显示参数 · 运动与响应」。编码照上游：HDMI 下两者共用一个 EDID 枚举 `g_fusion_picture__hdmi_edid_version`（1 都关 / 3 只开 FreeSync / 6 只开 320Hz / 5 都开），FreeSync 另有 `g_video__freesync_switch`（3 开 / 0 关）；DP/USB-C（输入源 29/30）改 `g_fusion_picture__dp_edid_version`（3 开 / 2 关）与 `g_video__dp_adaptive_sync`（1/0），切换后照旧广播 `PIC_MODE_CHANGED`。本机实测（MiTV-MFFU1，OS3.0.120.0，HDMI 1）：EDID 写 6 与 5 均被接受并保持；写 3 后 `g_video__freesync_switch` 变 3、画面模式自动从 14（标准）切到 18（游戏），关闭后不会自己切回，界面上已提示。踩坑记录：`PictureTool` 的最后一个参数是结果文件，`set` 漏写结果文件时 `value` 会取默认 -1，把 `g_video__freesync_switch` 写成 -1 之后固件会连带拒绝 EDID 写入并读回 255 —— 读写原生键时必须带结果文件路径。切换 EDID 会重新协商 HDMI，屏幕瞬时黑屏，写入后延迟 800 毫秒再回读确认。打包为 `LightsOut-0.4.45-win-x64`。

v0.4.46 补上「FreeSync 模式记忆」，开关在「运动与响应」里 FreeSync 下面。打开后：从关到开时先把当前画面模式记下来（一开就锁游戏模式，所以必须在写入前取），关闭时把它写回 `picture_mode` 并刷新画面；重复打开不会覆盖记忆。开关和记忆值存在 `local/monitor/devices/<设备>/freesync-memory.json`，每台显示器一份，断开连接时重置。记忆关闭时行为不变，界面提示仍提醒用户自己选回模式。实测已确认 `settings put global picture_mode 14` 能把 18（游戏）恢复成标准。打包为 `LightsOut-0.4.46-win-x64`。

v0.4.47 修「颜色增强」的读写并删掉「蓝延伸」。实测标定：在电视菜单把「颜色增强」调到「低」之后，`g_video__vid_auto_color` 变成 1，而设置库里的 `tv_picture_video_auto_color` 仍是 0 —— 菜单只写原生键、不回写设置库，所以原先只读设置库会一直显示旧档位。现在该项读写都以原生键为准（`NativeRead`），`PictureSettings.AutoColor` 绑定 `g_video__vid_auto_color`。另外所有走设置库的普通项在写完后补了一条 `PIC_MODE_CHANGED` 刷新广播（上游每次写都补），保证画质引擎重新取值。「蓝延伸」（`tv_picture_video_blue_stretch` / `g_video__vid_blue_stretch`）不在上游画面页里，是早先自己从固件翻出来的项，按用户要求从界面和代码里移除。打包为 `LightsOut-0.4.47-win-x64`。

v0.4.48 把「颜色增强」验证出来的规则推广到其余增强项：电视的画质菜单直接写原生键、不回写设置库，所以对比度增强（`g_video__vid_luma`）、局部对比度（`g_video__vid_local_contrast`）、黑色校正（`g_video__vid_black_stretch`）、暗场增强（`g_video__vid_gamma_mode`）、动态降噪（`g_video__vid_nr`）、超分辨率增强（`g_video__vid_aisr`）全部改成按原生键读写（`NativeRead`）。打包位寄存器（暗场增强与 Gamma 共用 `g_video__vid_gamma_mode`）的打包基准也从原生值取，避免用设置库里的旧值把相邻字节写错。实测六个原生键都返回 0（关闭），读取正常。Gamma 没有独立原生键，仍走设置库；色彩管理逐色保持原样。打包为 `LightsOut-0.4.48-win-x64`。

v0.4.49 「清晰度与细节」按电视菜单「清晰度」页重排：锐度、超分辨率增强、动态降噪、MPEG降噪。新增 MPEG降噪（`tv_picture_advance_video_mpeg_nr` / `g_video__vid_mpeg_nr`，实测两个键都存在且为 0）。「动态清晰度」移到「运动与响应」，因为菜单的清晰度页没有它；同时删掉"精密细节降噪"的渲染引用（上游没有、菜单也没有，而且这个键在画面数组里根本没定义，从来没显示过）。电视菜单的「平滑渐变」底层键尚未确认：`g_video__vid_deblocking` 存在但值为 1 与菜单显示的"关闭"对不上，`g_video__vid_smooth_gradation` / `vid_banding` / `vid_deband` 都不存在，写 `settings smooth_gradient` 也不影响任何已知寄存器，等实测标定后再接。打包为 `LightsOut-0.4.49-win-x64`。

## 0.4.50 — 显示参数页收敛到上游

按用户要求，把无法与上游 `mimonitor_toolbox/pages.py` 对齐的项全部删除：对比度增强、局部对比度、黑色校正、暗场增强、Gamma、颜色增强、动态降噪、MPEG 降噪、超分辨率增强，以及「色彩管理 · 逐色」整页（含 21 个逐色滑块）。这些值需要时再单独提出来加。

页面重排为三组，组内顺序贴上游：画面与亮度（画面模式、自动调整亮度、背光、黑色级别、对比度、锐度、精密控光）、色彩（色温、色彩空间、饱和度、色调、RGB 增益）、运动与响应（动态清晰度、灰阶响应时间、运动补偿、320Hz、FreeSync）。

代码侧同时删掉 `Enhancements` 数组、`ColorTuneFields`、`Shift`/`WritePackedAsync` 的打包写入路径。打包为 `LightsOut-0.4.50-win-x64`。

## 0.4.51 — 电视端组件卡片合并画质读取工具

原来「电视端组件」卡片的文案写的是"为电脑端读取响应时间、HDR 色调映射和色域等画质参数"，容易被理解成组件就是画质通道。实际分工是：APK 负责 ADB 保活（ADB 掉了只有电视本地应用能把它拉回来）+ 读 4 项画质；`PanelTool.jar` 负责读写全部原生寄存器，且只能由电脑端通过 TvService 部署。

卡片改为同时管理两件事：新增「画质读取工具 已部署/未部署」状态行、说明文字和「重新部署画质读取工具」按钮。探测用 `TvService ls <jar>><sdcard文件>` 再看内容，注意带 `2>&1` 会被 TvService 的字符串解析吞掉、探测永远为空。`MonitorTool` 新增 `DeployedAsync` / `RedeployAsync`（后者先停 daemon，再清部署标记重推）。打包为 `LightsOut-0.4.51-win-x64`。

## 0.4.52 — ADB 随包内置

platform-tools 37.0.3 的 `adb.exe`、`AdbWinApi.dll`、`AdbWinUsbApi.dll`、`source.properties` 放进 `assets/adb/`，由 csproj 复制到 `Assets/Adb/`。`MonitorAdb.InstallAsync` 先尝试 `CopyBundled`（本地复制，瞬间完成、不需要网络），缺失时才回落到原来的 Google 下载路径。仓库体积增加约 9 MB，压缩包里约 3 MB。

首次使用的提示面板文案从「首次使用需要下载 Google 的 Android 连接组件，约 8 MB」改为「连接组件已随软件附带…不需要联网」，按钮从「同意条款并下载」改为「启用连接组件」。打包为 `LightsOut-0.4.52-win-x64`。

## 0.4.53 — HDR 区块不再被 FreeSync 误触发

现象：开 FreeSync 后，界面下面冒出「HDR 色调映射」。原因是 FreeSync 会把画面模式切到 18，而 HDR 判定用的是 `15–19 || 25–34 || 76` 的区间，18 正好落在里面。

上游 `core.py` 的 `HDR_TONE_MAPPING_PICTURE_MODES` 里 18 是 Dolby Vision IQ，但这台固件（MiTV-MFFU1 / OS3.0.120.0）实际把它当 FreeSync 游戏模式用，`picture_mode=18` 时 `picture_hdr_tone_mapping` 仍报 5、`dumpsys` 里没有任何 HDR 信号标记，说明模式编号与上游表不是一套。

改为逐个列出真正的 HDR 场景（11/12/13/15/16/17/19/22/23/29–33/39–44/76），22 号以后按项写死，18 排除。APK 侧 `PanelControl.hdrScene` 未同步（这台机器缺 JDK/Android SDK，重建 APK 会失败），桌面端实际走 jar，不受影响。打包为 `LightsOut-0.4.53-win-x64`。

## 0.4.54 — 画面模式显示名称而非编号

画面模式的下拉框只有标准/游戏/电影三项，系统自己切到 18 之类的内部编号时，原来显示「当前固件档位 · 18」。改为维护一张编号到名称的表（照上游 `PICTURE_SCENE_NAMES`），下拉框和提示行都显示名称。

18 在上游表里是 Dolby Vision IQ，但这台固件实测是 FreeSync 切过去的游戏变体，命名为「游戏（FreeSync）」；表里没有的编号仍显示「未知模式 N」，不猜。打包为 `LightsOut-0.4.54-win-x64`。

## 0.4.55 — HDR 判定改用 Windows 输出状态

0.4.53 把 18 号从 HDR 场景里排除是错的：实测 EDID=1、`freesync_switch`=0（FreeSync 根本没开），`picture_mode` 仍是 18，背光 100。说明这台固件在 HDR 信号下不改画面模式，18 只是「游戏」在两种信号下的共同编号。同时 `g_video__vid_hdr_type/status/mode/hdr10/dolby_vision/signal_hdr/pq_mode` 全部返回 -1，电视不暴露 HDR 状态。

改为参考上游 `windows.py` 的思路，用 Windows 的显示配置判断：`DisplayConfigGetDeviceInfo(GET_ADVANCED_COLOR_INFO)` 的 `advancedColorEnabled` 位（实测 HDR 时 supported=1/enabled=1/encoding=RGB/bits=10）。Windows 说开了 HDR 就算 HDR；说 SDR 时只认固件自己的 HDR 专属场景（不含 18）；读不到才退回上游 `display_features.py` 的模式集合兜底（含 18）。

18 的名称同时改回「游戏」。打包为 `LightsOut-0.4.55-win-x64`。

## 0.4.56 — 18 号模式更正为「HDR 标准」

0.4.55 把 18 命名成「游戏」是错的。用户电视菜单实测为「HDR 标准」，与上游 `core.py` 的 `memc_mode_display_name()`（18 → HDR 标准）一致；`PICTURE_SCENE_NAMES` 里 18 = Dolby Vision IQ 是另一套机型的表，本机不适用。

顺带在「画面与亮度」下加一行提示：HDR 信号下电视自己切到 HDR 标准/游戏/电影（18/15/17），下拉里的标准/游戏/电影是 SDR 档位。打包为 `LightsOut-0.4.56-win-x64`。

## 0.4.57 — 画面模式随信号切换档位

电视菜单在 HDR 下换一套档位：HDR 标准 / HDR 游戏 / HDR 电影（18 / 15 / 17），SDR 下是标准 / 游戏 / 电影（14 / 10 / 9）。界面原来只摆 SDR 三项，HDR 里点「标准」会写进 14。

现在 `ModeChoices()` 先问 Windows 的 HDR 状态，读不到再看当前档位是否属于 HDR 场景；HDR 下下拉变成 18/15/17，标签统一带 HDR 前缀区分。`PictureSettings.Mode` 的 Choices 同时容纳两套值，写入校验和预设回放都能通过。真机实测 18 → 15 → 17 → 18 全部被接受并读回一致，测试后已还原 18。打包为 `LightsOut-0.4.57-win-x64`。

## 0.4.58 — 补上运动补偿的生效条件提示

「运动与响应」里运动补偿下面加了上游原文提示：仅支持电影/游戏等非标准模式，需关闭 FreeSync、320Hz/DLG 且输入信号 ≤ 120Hz。依据 `pages.py` 的 hint 与 `core.py` 的 `MEMC_DISALLOWED_PICTURE_MODES`（14/18/22、30–43、69–73 等不生效，当前 HDR 标准 18 就在其中）。只加提示，不改任何写入逻辑。打包为 `LightsOut-0.4.58-win-x64`。

## 0.4.59 — 运动补偿按当前模式显隐

新增 `PictureSettings.SupportsMemc(mode)`，逐条对应上游 `core.py` 的 `MEMC_DISALLOWED_PICTURE_MODES`：2、14、18、22、30–43、69–73 不支持。当前 `picture_mode` 落在这些档位时，「运动与响应」里不再渲染运动补偿，只留一句「当前画面模式（X）不支持运动补偿，该项已隐藏」。模式读不到时照常显示，避免误藏。打包为 `LightsOut-0.4.59-win-x64`。

## 0.4.60 — 画面模式跟随遥控器改动

现象：电视上切到 HDR 游戏（`picture_mode` = 15）后，显示页仍显示「HDR 图片」（16）。原因是页面只在进入/点刷新时读一次，遥控器改动不会通知电脑端。

显示页开着时每 3 秒读一次 `picture_mode`（只读这一个键）：新值仍在当前下拉列表里就只改选中项（`syncingModeBox` 抑制 SelectionChanged，避免回写），换成另一套档位（HDR↔SDR）才整页重绘。定时器在 `Dispose` 里停掉。打包为 `LightsOut-0.4.60-win-x64`。

## 0.4.61 — HDR 判定改用 DXGI ColorSpace

两个真问题：

1. `DisplayConfigGetDeviceInfo(GET_ADVANCED_COLOR_INFO)` 的 advancedColorEnabled 位在这台机器上关掉 HDR 后仍是 1（10-bit 高级色还开着），于是 HDR 区块和 HDR 档位一直挂着。改用上游 `windows.py` 的做法：DXGI `IDXGIOutput6.GetDesc1().ColorSpace == RGB_FULL_G2084_NONE_P2020` 才算 HDR。实测关 HDR 后 colorSpace=0（SDR），开 HDR 时是 12。
2. 画面模式下拉只在进页面时读一次，遥控器改动后不刷新。显示页每 3 秒读一次 `picture_mode` 和 Windows HDR 状态：模式仍在列表里就只挪选中项，HDR 状态变化或模式换套（HDR↔SDR）才整页重绘；`syncingModeBox` 抑制程序化选中触发的写回。

`ModeChoices` 改成和 `MonitorHdr.InSceneAsync` 同一套三级判断（Windows 明确 SDR 时 18 不再按 HDR 处理）。打包为 `LightsOut-0.4.61-win-x64`。

## 0.4.62 — 修正本机 HDR 档位编号（16 = HDR 游戏）

用户电视菜单显示「HDR 游戏」时，`picture_mode` 实际是 **16**，我们按上游表当成「HDR 图片」，下拉里因此出现灰掉的「HDR 图片」。

证据：MiTVSettings 的资源里只有 HDR标准 / HDR游戏 / HDR电影 / HDR艳丽，**没有「HDR 图片」**；这台固件的枚举是 16 游戏、17 电影、18 标准（15 才是图片，菜单未暴露）。上游 `PICTURE_SCENE_NAMES` 的 15/16 是另一套机型。

改为：HDR 下拉 = 18 HDR 标准 / 16 HDR 游戏 / 17 HDR 电影；`PictureModes` 的 15/16 对调。打包为 `LightsOut-0.4.62-win-x64`。

## 0.4.63 — 画面模式名称全部换成本机固件叫法

不切 EDID 时菜单看不到全部模式，所以名称以解包结果为准。从 `MiTVSettings.apk` 的 `resources.arsc` 取出 `scene_mode_*` 共 25 条，再从 `classes.dex` 里 `ColorDetailView` 的 `SparseIntArray`（`const/4 v1, N` + `const v2, rid` + `SparseIntArray.put`）解出键位，得到本机固件自带的模式名全集：

| 键 | 名称 | 键 | 名称 |
|---|---|---|---|
| 0 | 标准模式 | 14 | HLG模式 |
| 1 | 用户模式 | 15 | HDR游戏 |
| 2 | 显示器模式 | 16 | HDR艳丽 |
| 3 | 电影模式 | 17 | HDR电影 |
| 4 | 游戏模式 | 18 | 杜比视界IQ |
| 5 | 艳丽模式 | 19 | 杜比视界游戏 |
| 6 | 运动模式 | 20 | IMAX模式 |
| 8/9 | HDR标准 | 21 | FILMMAKER MODE |
| 9 | HDR10 | 22 | HDR显示器 |
| 10 | HDR10+ | 23 | HDR FILMMAKER MODE |
| 11 | 杜比视界明亮 | 24 | 杜比视界FILMMAKER MODE |
| 12 | 杜比视界柔和 | 44 | HDR VIVID |
| 13 | 自定义 | | |

结论：上游 `PICTURE_SCENE_NAMES` 里的 24-28（SDR 游戏 FPS/RPG/RTS/MOBA/SPT）、29-33（HDR 游戏子模式）、34-43（PC AdobeRGB/DCI-P3/CG/暗房/sRGB）、64-68（标准预设）在本机固件里**没有任何对应字符串**，是上游那台游戏电视的产品线专属场景，已从表和 HDR 场景集合里删掉。名字逐条改为本机叫法：`Dolby Vision 暗场`→`杜比视界柔和`、`Dolby Vision 自定义`→`自定义`、`HDR 图片`→`HDR 艳丽`、`Filmmaker`→`FILMMAKER MODE`、`HDR Filmmaker`→`HDR FILMMAKER MODE`、`HDR Vivid`→`HDR VIVID`，并补上 20 IMAX、24 杜比视界 FILMMAKER MODE。

需要说明的边界：这张 `SparseIntArray` 是 Android 层 `getSceneMode()` 的编码（0/3/4/14/18…），与我们读的原生键 `g_video__vid_pic_mode`（实测 9/10/14/16/17/18）并不是同一套编号。所以 9/10/14/16/17/18 用实机确认值，其余编号仍借用上游的编号位置，只把名字换成本机官方叫法；`MonitorHdr` 的 HDR 场景集合同步收敛到本机存在的档位。打包为 `LightsOut-0.4.63-win-x64`。

## 0.4.64 — 撤销 0.4.63 的删除（24-43 是预制场景）

0.4.63 把 24-43、64-68 当成「上游别的机型才有的模式」删掉了，这是错的。24-43 不是画面模式，是 **`picture_preset_scenario`（预制场景）**：在 HDR 标准 / HDR 游戏 / HDR 电影之下再选一层，游戏类 24-28（SDR）/ 29-33（HDR），PC 类 34-38（SDR）/ 39-43（HDR），PC 项就是菜单里的 AdobeRGB / DCI-P3 / CG / 暗房 / sRGB。它们和 `picture_mode` 是两个字段、两套取值，不能因为 `picture_mode` 里读不到就判它们不存在。

本版把 24-43、64-68 全部加回 `PictureModes`，`IsHdrScene` / `IsHdrOnlyScene` / `MonitorHdr` 的 29-33、39-43、76 一并恢复。仍保留 0.4.63 里更贴合本机固件的名字修正（杜比视界柔和 / 自定义 / HDR 艳丽 / FILMMAKER MODE / HDR FILMMAKER MODE / HDR VIVID）和新增的 20 IMAX。

待确认：用户口述 PC 预制场景是 6 项（AdobeRGB / DCI-P3 / CG / 暗房 / sRGB / 自定义），上游表只有 5 项，第 6 项「自定义」的编号还没核对。打包为 `LightsOut-0.4.64-win-x64`。

## 0.4.65 — 画面模式下面加预制场景下拉

预制场景不是独立设置项，**它就是 `picture_mode` 自己的档位**：实测写 `picture_mode=36` 后 `g_video__picture_mode` 跟着变成 36，而 `g_video__preset_picture_mode` 回到 0（那是 0-5 的场景序号，不是编号）。写入路径和电视菜单相同。

固件里的对应关系（`DisplayDetailView` 的四个 `int[]`，结构 `[画面模式, 预制场景×5]` + `str_preset_scenario_*` 文案）：

| 一级 | 编号 | 预制场景 |
|---|---|---|
| 标准（SDR） | 14 | sRGB 38、AdobeRGB 34、DCI P3 35、CG 设计 36、暗室 37 |
| 游戏（SDR） | 10 | FPS 24、RPG 25、RTS 26、MOBA 27、SPT 28 |
| HDR 标准 | 18 | sRGB 43、AdobeRGB 39、DCI P3 40、CG 设计 41、暗室 42 |
| HDR 游戏 | 16 | FPS 29、RPG 30、RTS 31、MOBA 32、SPT 33 |
| 电影 / HDR 电影 | 9 / 17 | 固件无对应数组，不显示这一行 |

改动：`PictureControl` 增加 `AnyValue`（画面模式允许写 24-43）；`ParentMode()` 把预制值映射回父档位，一级下拉和 3 秒轮询都按父档位显示；`PresetRow()` 渲染第二行，「个人设定」等于回到父档位本身。

这一版没有对电视做任何写入验证，交给用户实测。打包为 `LightsOut-0.4.65-win-x64`。

## 0.4.66 — 撤掉预制场景下拉

用户实测 0.4.65：「除了个人设定，其他一个也对不上」。预制场景下拉整行删除，`PresetRow` / `PresetChoice` / 四个场景表 / `PictureControl.AnyValue` 全部回退，写入面回到只有 14/10/9/18/16/17 六个档位。

保留的只有纯显示逻辑：`ParentMode()` 把 24-43 映射回父档位，电视自己停在预制场景时一级下拉显示「标准 / 游戏」而不是「未知模式 36」，不提供任何写入入口。`PictureModes` 里 24-43 的名字映射照旧保留（菜单里存在的项不删）。打包为 `LightsOut-0.4.66-win-x64`。

## 0.4.67 — SDR 档位编号纠正：18/16/17，不是 14/10/9

现象：Windows 是 SDR、电视菜单显示「标准」，软件里却写着「HDR 标准」。

实测：那一刻 `picture_mode` 是 **18**，Windows DXGI ColorSpace 不是 HDR（`WindowsHdrState=False`）。18 不在旧的 SDR 列表（14/10/9）里，于是下拉退回「当前固件档位」灰色项，而名字查的是 HDR 表，就显示成「HDR 标准」。

根因：**这台固件的画面模式编号不区分 SDR / HDR**，只有 18/16/17 一套，菜单按信号给名字加「HDR」前缀。上游 `PICTURE_SCENE_NAMES` 的 9/10/14 是另一套机型，0.4.57 把它当成本机 SDR 档位，之后一直没被菜单文字核过。

改动：
- `SdrModeChoices` = 标准 18 / 游戏 16 / 电影 17；`HdrModeChoices` 同编号，标签加 HDR 前缀。
- `ModeChoices` 不再用编号猜信号，只信 `WindowsHdrState`；读不到时才用纯 HDR 专属档位兜底。
- `IsHdrOnlyScene` / `MonitorHdr.HdrOnlyScenes` 去掉 16/17/18，它们不再是 HDR 专属。
- 「当前是 HDR 信号」那句提示也改为只看 Windows 状态。
- `PictureSettings` 里画面模式的合法值收敛为 18/16/17/15。

18 = 标准 是实测确认的；16/17 在 SDR 下叫游戏/电影是按同一套编号推断，等用户切一次核对。打包为 `LightsOut-0.4.67-win-x64`。

## 0.4.68 — 停在预制场景时只显示父档位

0.4.67 里 `ParentMode` 还留着旧编号（24-28→10、34-38→14），电视停在 MOBA（27）时匹配不上，仍然冒出灰色的「SDR 游戏 MOBA」。

按用户要求，预制场景不细分，只表示「在哪个一级档位下」：24-33 → 16（游戏），34-43 → 18（标准），所以停在 MOBA 时下拉显示「游戏」或「HDR 游戏」，具体是 MOBA 还是 RPG 不再出现在界面上。打包为 `LightsOut-0.4.68-win-x64`。

## 0.4.69 — 画面模式一变就整页重读

现象：从 MOBA 之类的预制场景切回「个人设定」，软件不刷新，页面上的背光、对比度、色彩还停在切换前的数值。

原因：3 秒轮询只在新值能匹配下拉项时「挪一下选中项」，不重读数值。27 → 16 这类切换父档位没变，界面上看不出差别，但固件给每个档位各存一套参数，实际数值整套换了。

改为 picture_mode 一变就 `RenderAsync()` 整页重读。`syncingModeBox` 随之失去用途（整页重绘时选中项在事件挂载前就设好，不会回写），一并删除。打包为 `LightsOut-0.4.69-win-x64`。

## GitHub Actions：自动构建与发布

`.github/workflows/release.yml`：推 `v*` 标签时在 `windows-latest` 上构建便携包并创建 Release；`workflow_dispatch` 只跑构建、把 zip 作为 artifact 留下，用来验证。

- 电视端 `LightsOut.Monitor.apk` / `PanelTool.jar` 只有 25 KB 和 13 KB，已随源码放进 `artifacts/monitor/`，CI 不需要 JDK 与 Android SDK。
- `LightsOut.App.csproj` 的两个 Android 构建 Target 加了 `Condition="'$(SkipCompanionBuild)' != 'true'"`，CI 传 `-p:SkipCompanionBuild=true` 跳过。
- 构建步骤与 `scripts/package.ps1` 对齐：publish 两次 → 编译 `PortableLauncher.cs` → 写 `.portable` → 拷使用说明 → 校验 17 个必需文件 → 压缩 → 上传 / 发版。
- 首次验证：tag `v0.4.70` 触发 run `46900647808`，产出 `LightsOut-0.4.70-win-x64.zip`（73.7 MB）并挂到 Release 上。

发版流程：改 `Directory.Build.props` 的 `Version` → 提交 → `git tag vX.Y.Z` → 推 tag。

仓库只保留项目代码。`AGENTS.md` 这类本地 AI 协作约定不进版本库（`.gitignore` 里连同 `.claude/`、`.cursor/`、`.workbuddy/` 等一起忽略），并且已经从全部历史里重写掉，远端任何提交都查不到它。

## 0.4.70 — 画面模式改走原生键直写，避免切换闪屏

现象：在软件里切画面模式会闪一下屏，电视自己的菜单不闪。

原因：原来只写设置库 `picture_mode` 再发 `com.xiaomi.mitv.action.PIC_MODE_CHANGED --ei picmode 7`，这条路径会让面板把整套 PQ 重载一次。官方菜单是直接改原生值，只生效一次。

改为 `Native = g_video__picture_mode` 直写（`PictureTool set`），设置库同步写入但不发广播（`Refresh = false`），避免二次重载。

这一版没有实机验证：如果 `g_video__picture_mode` 不接受写入，界面会直接报「电视没有接受这项设置」，不会静默失败。打包为 `LightsOut-0.4.70-win-x64`。

打包收尾：包里那份说明文件去掉了。`package.ps1` 没有 BOM，`使用说明.md` 这个中文目标名被当成 ANSI 解码，产物里一直是乱码文件名；文档留在 `docs/portable.md`，不再复制进发布包。tag `v0.4.70` 重建过一次，Release 附件已换成不含该文件的包。

## 0.4.71 — 保活照上游重做，能扛住关机

现象：电视开着一整天，PC 端仍然连不上；手动打开 ADB 之后保活也不自己恢复。

根因（电视 events 日志）：`12-03 23:49:15 PowerManagerService killAllThirdApp forcestop packageName:lightsout.monitor`。这台固件在关机/待机时 force-stop 所有第三方应用，force-stop 会取消该包的全部 JobScheduler 任务（包括 `setPersisted(true)`）并把包标记成 stopped；stopped 不会因为开机自动清除，只有应用被再次启动才会。原来只有一条持久任务，被清掉之后就再没有入口。日志里 12-03 22:57 之后到 12-04 21:32 完全空白，21:32 是桌面端 `content call` 把进程拉起来的。

附带发现：`WRITE_SECURE_SETTINGS: granted=false`，从未授权，所以即便任务跑起来，恢复 ADB 也会直接 `SecurityException`。

对照上游 `com.yihoooong.monitorguardian`：无障碍服务 + 多个开机广播（含 `miui.intent.action.BOOT_COMPLETED`、`mitv.action.STR_BOOT_COMPLETED`）+ 前台服务 + AlarmManager，安装时 `pm grant`、`cmd deviceidle whitelist`、写 `enabled_accessibility_services`；`adb_wifi_enabled` 明确不参与（固件按 BSSID 管理，5G 下会反复置 0，不影响 5555）。

改动：
- APK 1.17：新增 `BootReceiver`、`GuardianService`、`AdbGuardianAccessibilityService`（带 `res/xml/accessibility_service.xml`）；`SWITCHES` 去掉 `adb_wifi_enabled`；同一结果 55 秒内不重复记历史。
- 桌面端：安装后自动 `pm grant` + `cmd deviceidle whitelist` + 绑定无障碍 + 首次 `content call`；组件卡片和「ADB 保活」里都显示恢复能力，异常时给「修复保活」按钮。
- `build-monitor.ps1` 支持 `res/` 资源（aapt2 compile + `-R`），清理临时目录失败不再让构建失败。

限制：这台固件拒绝第三方应用转前台（`AppsRelaunchController: Refused to start foreground service`），所以服务以普通 started service 运行，靠无障碍绑定维持进程优先级；通知只在允许时出现。

打包为 `LightsOut-0.4.71-win-x64`。电视端已装 1.17，四个条件（grant / 白名单 / 无障碍 / 服务）实测齐全；重启后的实际恢复能力还要等一次真正的关机验证。

## 0.4.72 — 去掉前台通知，任务队列降级成兜底

这台固件只给系统应用或厂商白名单（`MitvConfigParser.isAppInWhiteList(32, pkg)`）转前台，第三方永远拿不到，所以 `startForeground()` 每次启动都只是抛一次异常再被吞掉，留着的唯一产物是一条永远发不出去的通知。

- 删掉 `GuardianService` 里的通知渠道、`startForeground()` 和全部 Notification 引用；服务只做两件事：跑检查、把兜底任务挂着。
- 服务循环是唯一节拍器，每 `interval` 检查一次，值就是「检测间隔（秒）」里那个（默认 120，范围 30–3600）。
- `GuardianJobService` 只在服务不在时干活：`onStartJob` 发现 `GuardianService.isRunning()` 就只补排下一次，不检查。改之前服务与队列各跑一遍，实际频率是设定值的两倍。
- APK 1.18（versionCode 19），随包分发。

打包为 `LightsOut-0.4.72-win-x64`。

## 0.4.73 — 确认弹窗改成自绘按钮

截图里三处问题，根因都在 `ContentDialog` 的默认行为：

- **强调色落在「取消」上**：模板只给「默认按钮」上强调色，而为防 Enter 误触卸载设了 `DefaultButton = ContentDialogButton.Close`，于是被涂成砖色的是取消，真正要执行的卸载反而是灰的。
- **两个按钮各占一半**：WinUI 3 的内置按钮行是等分整行的 Grid，不随文字收缩。
- **弹窗是半透明的**：默认背景是亚克力，在这套浅色主题里没生效模糊，背后的「MiTV-MFFU1」直接透过来。

改动：

- `App.xaml` 覆盖 `ContentDialogBackground`、`ContentDialogBorderBrush`、`ContentDialogSeparatorBorderBrush`、`ContentDialogSmokeFill`：不透明纸色 `#FBF6E7` + 暖色遮罩 `#55241C12`。
- `ConfirmActionAsync` 不再用内置按钮：标题 19 SemiBold、正文 13 次级色、右下角一行按钮，动作按钮砖色实心 `#AC4736`（hover `#BB533F`、pressed `#93392B`，16 圆角），取消用默认浅色按钮。Esc 关闭，点空白处不关闭。
- 预设保存 / 资料编辑这两个弹窗还是内置按钮，只跟着换成了不透明表面。

打包为 `LightsOut-0.4.73-win-x64`。

## 0.4.74 — 电视端组件带版本号，确认弹窗改回设计令牌

组件版本：

- `version` 方法现在返回 `versionCode` / `versionName`（`PackageManager.getPackageInfo`）。1.19 起才上报，旧组件读回 0，界面显示「未知（组件较旧，建议更新）」。
- 期望版本不再手写：csproj 在构建时从 `src/LightsOut.Monitor/AndroidManifest.xml` 正则取版本号，写进 `AssemblyMetadata`，升级 APK 不用改 C#。
- 组件卡片新增「组件版本」：`1.19 · 最新` / `1.18 · 可更新到 1.19` / `比电脑端新`；落后时安装按钮直接变成「更新组件到 1.19」。

弹窗：

- 按钮改用 `AccentButtonStyle` + 默认按钮：强调色 `#9C402C`、圆角走 `ControlCornerRadius`（11），hover / pressed 全部来自主题，不再自带一套 `#AC4736` 和 16 圆角。
- 标题 20 号（与卡片标题一致），正文 13 号次级色，弹窗表面仍是 `#FBF6E7` + `#C5BCA4` 描边、`OverlayCornerRadius`（15）。

顺手清掉清单里已无用的前台服务权限（`FOREGROUND_SERVICE`、`FOREGROUND_SERVICE_DATA_SYNC`、`POST_NOTIFICATIONS`）和 `foregroundServiceType`。

打包为 `LightsOut-0.4.74-win-x64`。

## 0.4.75 — 给电视端组件一个界面（真正能自救的入口）

现象：电视待机一夜后，电脑端连不上，扫描不到 5555；用户按提示“打开电视端组件”也无从下手。

实测（地址已变成 192.168.0.105）：

- `/proc/uptime = 474754` 秒 ≈ 5.5 天，**没有重启**，是待机。
- `12-04 23:57:40 am_kill [0,24967,...,stop lightsout.monitor due to from pid 6580]`，随后再无任何进程启动记录。
- `dumpsys package`：`stopped=true`；`accessibility_enabled=0`、`enabled_accessibility_services=null`。
- `cmd package resolve-activity --brief lightsout.monitor` → **No activity found**。APK 里只有 provider、广播、三个服务，用户想“打开”也没有东西可点。

所以四个入口同时失效：force-stop 取消任务、杀服务、断无障碍绑定；stopped 状态收不到开机广播，系统也不会重绑无障碍。包内无法自救，唯一出路是用户显式启动一个组件——而我们没提供。

改动：

- 新增 `MainActivity`（LAUNCHER + LEANBACK_LAUNCHER）：显示 ADB 端口、保活配置与最近一次检查；打开即启动服务、写回无障碍、跑一次检查，把 `adb_enabled` 拨回 1。
- 新增 `GuardianSetup.ensureAccessibility()`：把本应用补回 `enabled_accessibility_services` 并置 `accessibility_enabled=1`，`GuardianService.onCreate` 也会调用，任何启动路径都会自修。
- 桌面端「组件版本」之后新增按钮「在电视上打开组件界面」（`am start -n lightsout.monitor/.MainActivity`），保活状态不全时出现。
- `CompanionHealth.Describe()` 改成能指路的文案：被系统停止 → 打开一次电视端界面；无障碍未启用 → 打开时会写回。

注：待机 force-stop 是固件行为，包内改不掉；有了界面之后，恢复路径变成“电视待机回来 → 点一下电视上的 Lights Out → 电脑端几秒后能连”。

打包为 `LightsOut-0.4.75-win-x64`，APK 1.20（versionCode 21）。

## 0.4.76 — 找到固件自己的待机豁免名单

上一版结论“force-stop 无法避免”是错的。反汇编 `services.jar` 后确认：

`MitvActivityManagerService.killAllThirdAppSkipFgPkg` 里有两条豁免：

1. `MitvConfigParser.isAppInWhiteList(0x08000000, pkg)` → 日志 `Skip kill ... because of white str bg apps`
2. `strKillWhiteList.contains(pkg)` → 日志 `in strKillWhiteList`

`strKillWhiteList` 在 systemReady 时从 **`Settings.System` 的 `str_killbackgroud_pkg_white_list`**（逗号分隔包名）读入，另外硬编码 `com.xiaomi.mitv.light`。这个键普通安装就能写，不需要 root。

上游那套 `setprop persist.appcontrol_w_mask -134250497` 是另一条路：`-134250497` = `0xF7FF7FFF`，正好清掉 bit27（`0x08000000`），使第 1 条对所有应用都返回“在白名单”，属于整机级豁免。我们只把自己写进第 2 条，范围小得多。

本机实测：`str_killbackgroud_pkg_white_list` 为 `null`、两个掩码都为空，所以从未进过任何名单。

改动：

- `ConfigureAsync` 新增 `EnsureKillExemptAsync()`：读现有名单、追加 `lightsout.monitor`、写回并复核（不覆盖已有条目）。
- `HealthAsync` 增加第 5 项 `KillExempt`，「恢复能力」会显示“不在待机豁免名单”，安装组件或点「修复保活」时自动补。
- 该键只在 systemReady 读一次，**改完要重启电视一次才生效**。

打包为 `LightsOut-0.4.76-win-x64`。

## 0.4.78 · 显示器的身份识别（2026-12-05）

这台 REDMI 智能显示器重启后会随机化 Wi-Fi MAC，DHCP 给的地址也会变，所以原先「记住 IP 重连」的链路一旦地址变化就彻底断掉。实测里它从 `48-bc-0e-72-b7-ca`（旧）变成 `f8-83-06-c2-a5-0e`，按旧 MAC 全段扫描会误判为「设备不在网络上」。

改动：

- 身份改为显示器的 `ro.serialno`（实测 `76226171600021170`），存在 `local/monitor/identity.json`，`address.json` 继续保留以兼容旧版本。
- `MonitorDiscovery` 的 SSDP 查询同时问 `MediaRenderer` 和 `upnp:rootdevice`，并从 `USN` 取出 UUID——小米设备把序列号写进了 UUID 前 17 位，所以**还没连上 ADB 也能先认出是谁**。
- 重连失败时按身份在局域网里重新找一遍（至少间隔 45 秒）：先用 SSDP UUID 匹配，匹配不到才退回 5555 端口扫描 + ADB 握手，连上后再核对一次序列号，绝不连错旁边的设备。全网只有一台候选时才直接当它是。
- 电视端 1.22 增加开机记录：`BootReceiver` 收到广播就写一条，`status` 里带上 `boot=时间/动作#次数`、`restore=时间#次数`，历史长度 10 → 20。包一旦被 force-stop 就收不到隐式广播，所以「开机广播 N 次」是保活是否真生效的直接证据。
- 桌面端「ADB 保活」新增「开机与自愈」一栏，把上面的记录翻成中文。

打包为 `LightsOut-0.4.78-win-x64`（组件 `1.22 / versionCode 23`）。

## 0.4.79 · 轮询与残留清理（2026-12-05）

三处「反复触发」的开销收敛：

- 画面模式轮询 3 秒 → **5 秒**，并且**只在「画面」页且已连接时才启动定时器**；离开页面、断开连接、尚未渲染完成都会 `Stop()`，不再「定时器空转 + 回调里 return」。满负荷时从 1200 次/小时的 adb 进程降到 720 次。
- 设备缓存目录：`deviceKey` 用 `sha256(model+序列号)` 时永远一份；但序列号读不到的机器会退化成 `IP:端口` 当键，DHCP 换地址就多一个孤儿目录。新增 `MonitorIdentity.PruneDeviceFolders()`，在取用设备文件时清掉 90 天没写过的其他目录。
- 会话残留：崩溃留下的 `local/sessions/*.json` 会一直挡住新会话（`Pending()` 非空即拒绝开始）。新增 `SessionStore.Prune(7 天)`，在 `ApplyAsync` 拿到锁后先清掉超过 7 天的记录。

打包为 `LightsOut-0.4.79-win-x64`（组件仍为 `1.22 / versionCode 23`，本次未改电视端）。

## 0.4.80 · 对齐与自动刷新（2026-12-05）

- 「宽高比」行在非「按目标英寸」模式下比上下控件右移一个列间距：`RefreshFields()` 把 `InchesColumn.Width` 归零时没有同时清掉 `ColumnSpacing`，列宽为 0 的列仍然占着间距。现在 `SizeGrid.ColumnSpacing` 随模式一起切换（10 / 0）。
- 移除「应用目标」里的手动「刷新」按钮。`Games` 与 `Displays` 改为**点开列表时自动重新枚举**：`PointerPressed` 用 `AddHandler(handledEventsToo: true)` 订阅（ComboBox 模板会把按下事件标记为已处理，XAML 事件接不到），`DropDownOpened` 作键盘展开的兜底，两条路径用 400ms 时间戳去重。刷新必须发生在弹窗展开之前，否则展开后重建 `ItemsSource` 会让弹窗闪动甚至收起。
- `RefreshChoices()` 拆成 `RefreshDisplays()` + `RefreshGames()`，下拉刷新只重建自己那一份列表；之前选中的窗口若已关闭，补一次 `Preview()` 让状态栏和预览同步。

打包为 `LightsOut-0.4.80-win-x64`（组件仍为 `1.22 / versionCode 23`，本次未改电视端）。

## 0.4.81 · 渲染串行化与电视端清理（2026-12-05）

### 同一页渲染出两份元素

`RenderAsync()` 没有重入保护：开头 `ToolsList.Children.Clear()`，中间要 `await` 十几次（读设置、读 HDR、读屏上菜单）之后才把控件加回去。两次渲染叠在一起就各自清空、各自追加，`InSection` 的「当前分组」字段也被两边来回改写。

触发路径是画面模式的 5 秒轮询 `ModeSync_Tick`：它是 `async void`，而且绕过 `WorkAsync` 直接调 `RenderAsync()`；一次 adb 读最多 18 秒，比 5 秒间隔长，两次 tick 就会重叠。

- 新增渲染闸门 `EnqueueRenderAsync(Func<Task>)` + `TaskCompletionSource` + `queuedBody`：正在渲染时后来的请求只记下要跑什么，当前这轮跑完后补一次，调用方 await 同一个 Task。`finally` 里先放掉 `renderWait` 再 `TrySetResult`，否则续体里再调 `RenderAsync` 会等自己。
- 单次失败不终止队列（记录后继续循环），否则排队的请求永远不跑，而它 await 的是**同一个** `wait.Task`，会连带收到别人的异常。
- `ModeSync_Tick` 另加自身重入保护与 await 后的二次校验；`OpenCompanionAsync` / `RedeployToolAsync` / `ChangeCompanionAsync` 三处整页重建也改走闸门。

### 桌面端审查

- `MonitorCompanion` 上一轮重构漏改，`VersionAsync` 调了不存在的 `CallTextAsync`，整个 App 项目编不过；`CallGuardianAsync` 是 `CallAsync` 的逐行复制，删掉合并。
- `MonitorDiscovery.ReadMdnsAsync` 的异常过滤器优先级：`ex is A or B or C && !token.IsCancellationRequested` 里 `or` 是模式组合子、优先级高于 `&&`，实际是「三者之一**且**未取消」，于是 14 秒扫描 deadline 造成的 OCE 不被吞，一路冒到 `async void` 的 `ConnectionTimer_Tick` 变成未处理异常。补了括号。
- `Setting.Apply` 里 `FreeSyncMemoryAsync()` 连着调两次（第二次只是拿同一个缓存对象），合并。

### 电视端 jar

- **屏幕灯的色温与纯色颜色从来没生效**：`LightTool.number()` 的边界写成 `index >= args.length - 1`，而命令里从不带结果文件（`main` 用 `copyOf` 剥掉了，常驻 daemon 压根没有），于是最后一个参数永远落到默认值 —— 灯带一直停在 4000K / 冰蓝。存储的设置写对了、界面也显示变了，只有真正动灯的那一步把参数丢了。
- `describe()` 在四个 Tool 里各一份、`number` / `clamp` 在两个 Tool 里各一份，收进 `PanelIo`；这类副本正是上面那个 off-by-one 的来源。`PictureTool.vendorLoader()` 是纯转发空壳，删掉。
- `HdrToneTool` 回滚只写了配置、没写属性，与它自己「never leave the configuration and the attribute on different values」的注释不符，补上。

### 电视端 APK

- `MainActivity` 每 2 秒的刷新跑在主线程，`describe()` 连做两次端口探测（各最多 500ms），而 `listening()` 是 `static synchronized`，会和保活线程的 `record()` 抢同一把类锁。读数改走单线程 executor，`describe()` 只读 `status()`（省一次探测），`listening()` 去掉那把没意义的锁 —— 它不碰任何共享状态。
- 删除 `PanelControl`（181 行）：桌面端早已够不到它，画面与 HDR 全走 PanelTool jar，只剩手工 `content call` 能触发，且 `hdrScene` 还是旧的 15–19 / 25–34 / 76 判定。连带去掉 `PanelProvider` 末尾的反射兜底与清单里三条 `uses-library`（其中 `mitvmiddlewareimpl` 是 `required="true"`，删代码后就是个白挡机型的硬性安装门槛）。provider 现在只认 `version` / `guardian*`，其余返回 `error=unknown_method`。

打包为 `LightsOut-0.4.81-win-x64`（组件 `1.23 / versionCode 24`）。

## 0.4.82 · 合并应用按钮（2026-12-07）

### 「应用关灯」与「应用并精简」合成一个

两个按钮的差别只是给会话打没打 `shrink` 标记：打了就退出设置界面、托盘只留恢复并退出，没打就留在主界面、可以暂停。界面上并排两个按钮，实际只会在其中选一个。

- 删除 `ShrinkButton`，只留「应用关灯」。会话一律按精简模式启动（`HostClient.ApplyAsync(..., shrink: true, ...)`），成功后直接 `CloseAfterCleanupAsync()` 退场。
- `Apply_Click` 里靠 `ReferenceEquals(sender, ShrinkButton)` 分辨模式的那段随之去掉；`RenderActions` 里两处 `ShrinkButton` 的连带赋值收成单个按钮。
- 提示文字改为「成功应用后退出设置；恢复原窗口用 Ctrl+F10 或托盘图标」。

Host 与 `LightsOut.Windows` 的 `shrink` 逻辑没有改动：命令行 `apply` 不带 `--shrink` 时仍是可暂停的完整会话，主界面上的「暂停 / 继续」按钮对它依然有效。

打包为 `LightsOut-0.4.82-win-x64`（组件仍为 `1.23 / versionCode 24`，本次未改电视端）。

## 0.4.83 · 全屏保护与会话后回到设置（2026-12-14）

### 不再对全屏游戏动手

实测把《赛博朋克 2077》全屏窗口缩放后，游戏会把系统鼠标锁在一个零尺寸矩形（屏幕正中央）里反复重设，恢复原窗口后依然锁着，只能重启游戏。关灯的整套前提本来就是普通窗口模式，之前只有命令行要求 `--windowed`，界面侧一直是直接放行。

- `DesktopCatalog.IsFullscreen(style, clientArea)`：没有标题栏、且客户区正好盖满某台显示器即判为全屏或无边框全屏。
- `WindowController.Capture` 命中时直接拒绝，提示先在游戏内切回普通窗口模式。
- `WindowInfo` 增加 `IsFullscreen`，窗口下拉里标注「全屏，需先切窗口模式」，选中时禁用「应用关灯」并在状态栏说明原因。

### Ctrl+F10 之后把设置界面叫回来

0.4.82 合并按钮后，应用成功设置界面就退场，会话只活在 Host 里。按 Ctrl+F10 结束会话时 Host 也随之退出，桌面上什么都不剩。

- `SettingsLauncher` 从托盘菜单里抽出来，Host 在精简会话结束后调用它重新打开设置界面。
- 启动前先等恢复组件清掉 `active.json`（最多 5 秒），否则新开的界面会因为「精简会话进行中」立刻退出。

## 0.4.84 · 只拦独占全屏（2026-12-14）

0.4.83 的全屏判定是「无标题栏 + 客户区盖满显示器」，把**无边框窗口**也一起拦了，其实没必要：实测出问题的那扇窗口是 `WS_POPUP + WS_EX_TOPMOST`，也就是独占全屏；无边框窗口不置顶，尺寸完全听系统的，缩放与还原都正常。

- `DesktopCatalog.IsFullscreen(style, extendedStyle, clientArea)` 增加置顶条件，只有独占全屏才算全屏。
- 提示文字改为「请先在游戏内切换为窗口或无边框窗口模式」，下拉标注同步改为「独占全屏，需先切窗口模式」。

打包为 `LightsOut-0.4.84-win-x64`（组件仍为 `1.23 / versionCode 24`，本次未改电视端）。

## 0.4.85 · 不再改游戏窗口样式（2026-12-14）

### 菜单光标点不到窗口底部的真正原因

0.4.84 之后仍有一条「光标下不去」的线。排查发现根因不在对齐，而在**关灯自己去掉了游戏的标题栏样式**：

- 会话记录里窗口原始样式是 `style 0x96c00000`（含 `WS_CAPTION`）、`ex 0x00000100`（无置顶）。
- 应用后实际读到 `style 0x96000000`（caption 被删）、`ex 0x00000008`（`WS_EX_TOPMOST`）。
- `ApplyAsync` 只做 `extended & ~FrameExStyles`，**只清位不设位**，所以那个置顶只能是游戏自己加的。

结论：游戏一旦失去 `WS_CAPTION` 就把自己当成无边框全屏，主动置顶，并改用「屏幕原点 + 缩放前的旧尺寸」限制鼠标。窗口在 (272,306)、高 1854 时，它认为可用范围是屏幕 y 0..1854，于是光标卡在 y≈1850 那一线。循环抢 `ClipCursor` 治不了这个（游戏内部坐标），把窗口贴到屏幕原点能规避但牺牲位置，都不是正解。

### 改动

- `WindowController.ApplyAsync` 不再调用 `SetStyle`，只移动与缩放窗口。边框由黑边窗口盖住，现有的外框补偿循环会自动把客户区修正到请求矩形上。
- `RestoreAsync` 同步去掉样式恢复与 `framesRestored` 校验，避免覆盖游戏自己做的样式调整。
- 删除不再使用的 `SetStyle` 与 `System.ComponentModel` 引用。

打包为 `LightsOut-0.4.85-win-x64`（组件仍为 `1.23 / versionCode 24`，本次未改电视端）。

## 0.4.86 · 在线检查更新与自动更新（2026-12-15）

### 检查

- 仓库 `Akiccat/lights-out` 改为公开，设置界面无需任何凭据即可读 `GET /repos/Akiccat/lights-out/releases/latest`（自动排除草稿与预发布）。
- `UpdateService.FetchNewerAsync` 解析 `tag_name` 与 `vX.Y.Z` 比较当前 `App.ReleaseVersion`；仅当远端更高时返回更新，选择 `LightsOut-*-win-x64.zip` 资产并读取 `size` 与 `digest`（sha256）。
- HTTP 先走系统代理，失败后直连重试一次。

### 更新

- 设置界面顶栏新增「检查更新」按钮与说明文字；启动时静默检查一次，发现新版本按钮变为「更新到 X.Y.Z」。
- 下载到 `local/update/download.zip`（显示百分比），校验大小与 SHA-256，解压到 `local/update/stage` 并核对启动器、App/Host 与版本标记。
- 应用更新时把根目录 `LightsOut.exe` 复制为 `local/update/updater.exe` 并带 `--apply-update` 启动；设置界面随即退出。
- `scripts/PortableLauncher.cs`（csc/.NET Framework，C# 5 语法）新增更新模式：等 App 退出、结束同目录残留的 App/Host 进程，用 `app → app.old → 新 app` 的目录改名替换，覆盖 `LightsOut.exe` 与 `LightsOut.portable`，清理暂存后重新启动。失败时写 `local/update/result.txt`，下次启动在顶栏提示。
- `local/` 不在更新包内，设置与会话记录原地保留；仅便携包支持（无 `LightsOut.portable` 时禁用并说明）。
- 下载设 45 秒无新数据即判停滞（响应头读完后不受 `HttpClient.Timeout` 约束），停滞或连接错误时换直连重试一次。

打包为 `LightsOut-0.4.86-win-x64`（组件仍为 `1.23 / versionCode 24`，本次未改电视端）。

## 0.4.87 · 验证在线更新（2026-12-15）

版本号递增以发布一个高于 0.4.86 的 Release，用于实机验证「检查更新 → 下载校验 → 替换并重启」整条链路；功能与 0.4.86 相同。

打包为 `LightsOut-0.4.87-win-x64`（组件仍为 `1.23 / versionCode 24`，本次未改电视端）。

## 0.4.88 · 限流兜底与更新器加固（2026-12-15）

实测点「检查更新」遇到 403：匿名 `api.github.com` 每出口 IP 每小时只有 60 次，共享代理出口被用尽（响应带 `X-RateLimit-Reset`）。

- `UpdateService`：API 返回 403 且带 `X-RateLimit-Remaining` 时抛 `RateLimitException`（含恢复时间），`FetchNewerAsync` 自动转 `FetchViaWebAsync` —— 读 `https://github.com/Akiccat/lights-out/releases/latest` 的 302 目标拿标签（不占 API 配额），按 `LightsOut-<版本>-win-x64.zip` 拼下载地址并用响应头探测大小；无官方 sha256，由 `Stage` 的包内版本标记与文件清单核验兜底。两条路都失败时报错同时说明限流恢复时间和网页通道原因。
- `scripts/PortableLauncher.cs`：更新器改为结束**所有从 `root\app\` 启动的进程**（不再按固定 exe 名字），并同步暂存根目录下除 `local` 外的全部目录与文件（`LightsOut.portable` 最后写），未来根级新增文件或常驻程序也能随更新落地。
- 边界：0.4.86/0.4.87 里带的仍是旧更新器（固定 app/ + 两个根文件 + 按名字结束进程）；加固从 0.4.88 起生效，自 0.4.88 以后发起的更新才走新规则。

打包为 `LightsOut-0.4.88-win-x64`（组件仍为 `1.23 / versionCode 24`，本次未改电视端）。

## 0.4.89 · 下载断开自动重试与续传（2026-12-15）

实机点更新时在 8,536,064 字节（共 77 MB）处报 `Received an unexpected EOF or 0 bytes from the transport stream.`：传输中途断开是 `IOException`，不在原下载重试分支里（只重试了 `HttpRequestException` / `TimeoutException`），且每次重试都从头下。

- `DownloadAsync`：代理 / 直连轮流最多 4 次（间隔 2/4/6 秒），`IOException`、`AuthenticationException`、`HttpRequestException`、`TimeoutException` 都算可重试；全部失败时保留残包并提示「已下 X MB，再点更新会续传」。
- `DownloadOnceAsync`：已有字节时发 `Range: bytes=<n>-`，206 续写、200（不支持 Range）从头覆盖重下、416 清残包重试；总大小取 `Content-Range` 或 `Content-Length + offset`。
- `local/update/download.src` 记录残包对应的资产地址，换版本自动丢弃；启动 `Cleanup` 保留 `download.zip` / `download.src`，不再整目录删。
- 设置界面：下载失败后按钮变「重试更新 X」，点一下直接重试（不重新检查）；只有检查失败才回到「检查更新」且清空候选版本。
- 本地模拟服务器验证：第一次发送 1/3 后断开 → 第二次自动 `Range` 续传 → 400,863 字节 SHA-256 一致 → Stage 成功。

打包为 `LightsOut-0.4.89-win-x64`（组件仍为 `1.23 / versionCode 24`，本次未改电视端）。

## 0.4.90 · 无边框全屏拦截与点击即关灯（2026-12-16）

实机复核《赛博朋克 2077》原始窗口：`style 0x96000000`（无标题栏）、`ex 0x00000000`、客户区 3840×2160 盖满显示器 —— 即游戏的「无边框窗口」本身就是盖满显示器的全屏式窗口，并非可缩放的普通窗口。0.4.85 不再改样式后仍出现鼠标锁死：缩放后被游戏自己加上 `WS_EX_TOPMOST`，系统鼠标被 ClipCursor 钉在旧分辨率中心 `(2192,1386)`（= 客户区原点 272,306 + 1920,1080）。结论：只有游戏内真正的「窗口化」模式（带标题栏）能被安全缩放。

- `DesktopCatalog.IsFullscreen`：判据收回到「无标题栏且客户区盖满某台显示器」，不再要求置顶（之前的置顶条件是误判）。下拉提示与状态栏改为「全屏或无边框全屏，请先切换为窗口化模式」。
- 应用成功后立刻显示黑边：`MainWindow.Apply_Click` 在设置界面关闭前调用新增的 `WindowController.BringToForeground(game)`，把游戏切回前台；`BlackoutSession` 收到前台事件立即 Reconcile 显示黑边，不必再点一下游戏画面。

打包为 `LightsOut-0.4.90-win-x64`（组件仍为 `1.23 / versionCode 24`，本次未改电视端）。

## 0.5.0 · 缩放方式、按尺寸启动与界面改版（2026-12-19）

攒批发布的大版本，汇总 0.4.90 之后的全部改动（电视端组件仍为 `1.23 / versionCode 24`，本次未改电视端）。

### 缩放方式

- 新增「缩放方式」选择：**只缩放画面**（`--thumbnail-only`）：保持游戏原窗口不动，用 DWM 缩略图把画面等比投到目标区域；`--position-only` 只移动不缩放。画面缩放记录会写入会话报告，设置界面下次可沿用上次选定方式。
- 新增 **按尺寸启动**：记录游戏可执行文件路径，按目标尺寸以窗口化/无边框参数启动（自动适配 Unity `-screen-*`、Unreal `-windowed -ResX/-ResY`、通用 `-windowed/-borderless -width -height`）；游戏已在运行时询问是否重启接管，不强制结束进程；支持「优先使用无边框窗口」。
- 直接调整窗口保留；新增 `Ctrl+F9` **解除菜单鼠标限制**（`--direct-unlock`）：会话内按需释放被游戏重新钉在旧中心的 `ClipCursor`，仅前台菜单解锁期间复查，切出游戏自动停止。适用于直接调整窗口后菜单光标被锁住的情况。
- `--clip` 与 `--position-only` / `--thumbnail-only` 互斥；三个新模式一次只能选一个。置顶全屏窗口仍会被拦截，提示先退出独占全屏或取消置顶。

### 会话与覆盖层

- `BlackoutSurface`：游戏切出/最小化时只保留最底层黑底，不遮挡其他应用；重新回到前台恢复置顶黑边。
- `ThumbnailSurface`：修正 `DwmUpdateThumbnailProperties` 结构按 1 字节对齐（`BYTE` 后接两个 32 位 `BOOL`），避免读写错位。
- `SurfaceMotion`：关灯进场/离场增加四周灯带扫光动画，仅合成四条窄边，不复制游戏帧。
- `CursorLease`：菜单解锁与自有鼠标限制协调，退出/暂停时只恢复自己的限制。

### 界面与工具

- 主窗口与显示器页改版：新增 `PreviewScene`（预览场景、可用鼠标或九宫格拖动画面）、星轨与过渡动画、数字滚动、分节动画、`SpectrumBrush` 加载占位；重绘应用图标与 `LogoStar.png`。
- 显示器工具：无线调试 6 位配对码连接、连接中断自动重连、保活状态显示、组件检测/部署、电视端 4K 界面切换，Wallpaper Engine 运行时提示可先暂停壁纸。
- 新增/完善尺寸预设与显示器预设的保存、编辑、删除与确认弹窗样式。

打包为 `LightsOut-0.5.0-win-x64`。

## 0.5.1 · 显示器工具拆分为独立项目（2026-12-31）

- 显示器工具整体迁出到独立仓库 `Akiccat/monitor-tools`，成为独立应用「Lights Out · 显示器工具」（版本从 1.0.0 起，独立发布、独立更新）：`MonitorPanel`、`MonitorConnection` / `MonitorPresets` / `MonitorDeviceTools` / `MonitorLayout` / `MonitorLoading`、`MonitorTools/*` 设备通信代码、电视端 APK / jar 源码与成品、`assets/adb`、`scripts/build-monitor.ps1`、`scripts/build-paneltool.ps1` 全部移除。
- 主窗口移除左侧导航与侧栏星轨/分节动效（去掉 `NavigationView`、`MonitorHost`、`StarTrail.cs`、`SectionMotion.cs`、`NumberMotion.cs`），窗口缩放内容直接铺满主区域；`SpectrumBrush` 保留给按钮扫光使用。
- `LightsOut.App.csproj`、`scripts/package.ps1`、`.github/workflows/release.yml` 移除电视端组件与 adb 资源条目。
- 本仓库版本 0.5.1，安装包不再包含 APK / jar / adb。

打包为 `LightsOut-0.5.1-win-x64`。

## 0.5.2 · 关灯启动与窗口恢复（2027-01-01）

- 「按尺寸启动」在游戏窗口尺寸匹配并稳定后更快接管，启动阶段主动复查黑边层级。
- 从游戏中按 Ctrl+F10 时，恢复原窗口后将设置页带到前面，切换应用后解除临时置顶。
- 重排窗口缩放页，预览增加纵向位置刻度。拖动画面或选择九宫格时，两个方向的星标同步更新。

## 0.5.3 · 预览位置刻度（2027-01-01）

- 画面两侧的红色指针同步指示上下位置，底部三色弧线和星标继续指示左右位置。
- 预览高度较小时，竖向刻度只保留上、中、下三处，给画面尺寸和边角留出空间。
