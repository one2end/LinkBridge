# LinkBridge UI 重构：关系画布与 WebView2

> 日期：2026-12-22　基线：LB6　范围：只重构界面层，不改传输/输入/剪贴板业务协议。

## 1. 为什么"没进化"

LB6 的对等重构换了状态语义，但仍沿用"侧边栏 + 堆叠卡片 + 复选框"的设置面板范式。Oink 的界面是**关系画布**：两台设备 + 一条带光点的控制流，一眼看清谁连谁、谁控制谁。视觉范式没换，是"没进化"的根源。

## 2. 本次改动

### 2.1 Windows 端：WebView2 界面（已实机启用）

- `Windows/web/index.html`：三页（设备 / 文件 / 诊断）完整界面。设备页是关系画布：本机/对端双设备卡、中间弧线连接、控制时流动光点、独立的状态胶囊（如"本机键鼠 → MacBook-Pro"）、大号主操作按钮、能力开关行；支持深浅主题。
- `Windows/WebUI.cs`：WebView2 宿主与双向桥接。HTML 作为嵌入资源编入 exe，运行时 `NavigateToString` 加载。Web → C# 通过 `postMessage` 调用现有 `EnterMac`/`Release`/`Browse`/`Share`/`Files` 等方法；C# → Web 通过 300ms 定时推送状态 JSON。
- 底层 `ProductUI` 控件继续作为**数据模型与逻辑载体**，业务逻辑零改动。
- 窗口布局按实际 CSS 视口（高 DPI 缩放下约 810×576）设计：单屏无滚动条，设备名不截断。

### 2.2 自动降级：WinForms 关系画布

若 WebView2 运行时缺失或渲染进程无法启动，自动恢复原生 WinForms 界面。`Windows/ProductUI.cs` 已同步重绘为关系画布范式（双设备卡 + 弧线 + 流动光点 + 大号控制按钮），作为兜底。

### 2.3 Mac 端

`Mac/Browser.h` 同步为双设备块 + 连接符的关系画布，文案与状态语义与 Windows 一致。**Mac 端仅做代码级改动，需在 macOS 上编译验证。**

## 3. WebView2 渲染进程崩溃的根因与修复

本机 WebView2 Runtime 为 159.0.4402.72。此前的 `NavigationCompleted = ConnectionAborted` 并不是导航代码问题，而是 **WebView2 渲染进程每次启动即崩溃**：

```
WEB process failed kind=RenderProcessExited reason=Crashed
WEB nav ok=False err=ConnectionAborted
```

在 `CoreWebView2EnvironmentOptions` 中加上 `--no-sandbox`（同时保留 `--disable-gpu`）后，渲染进程稳定，导航成功、DOM 探测通过：

```
WEB nav ok=True
WEB loaded confirmed
```

`Windows/WebUI.cs` 现在：
1. 创建环境时传入 `--no-sandbox --disable-gpu --disable-gpu-compositing --disable-features=RendererCodeIntegrity`；
2. 监听 `ProcessFailed` 记录崩溃类型；
3. 导航事件失败时仍用 `ExecuteScriptAsync` 探测 DOM，确认真实渲染结果，避免事件误报导致错误降级；
4. 确认加载后隐藏 WinForms 层，WebView2 成为唯一可见界面。

调试辅助（仅环境变量触发，不影响正常使用）：
- `LB_SHOT=<路径>`：页面加载后由程序调用 `CapturePreviewAsync` 自截图（绕开桌面抓屏依赖）。
- `LB_MOCK=1`：注入一份连接态假数据并再截设备页 / 文件页，用于验证连接态视觉。

## 4. 构建与分发

- `Windows/lib/`：`Microsoft.Web.WebView2.Core.dll`、`Microsoft.Web.WebView2.WinForms.dll`、`WebView2Loader.dll`（来自 NuGet `Microsoft.Web.WebView2 1.0.4402.50`），随发布包分发。
- `Build.cmd` / `Build.command` 已更新：编译引用 WebView2、嵌入 HTML 资源、复制 DLL 与 web 目录。
- 目标机器需安装 WebView2 Evergreen Runtime（Win11 自带）；缺失或渲染进程异常时自动降级到 WinForms 画布。

## 5. 验证结果

- Windows 端 `Build.cmd` 编译通过，27 项核心测试 + 反向输入测试全部通过。
- WebView2 界面实机渲染确认：设备页（未连接 / 连接态）、文件页均单屏完整显示，无滚动条。
- 降级 WinForms 关系画布仍保留可用。
- Mac 端与源码包需在 macOS 上执行 `Build.command` 验证。

---

# 追加：竖长条九宫格版（2026-12-22 晚）

## 1. 剪贴板开关打不开：两个叠加的根因

1. **Web→C# 消息全部丢失**：`WebUI.WebMessage` 用 `e.TryGetWebMessageAsString()` 读取消息，但页面用 `postMessage({type,value})` 发的是对象，该方法对非字符串返回 null，导致所有开关/按钮（剪贴板同步、文件剪贴板、边缘进入、增益、列表操作等）静默失效。改为读取 `e.WebMessageAsJson` 再 `JavaScriptSerializer` 反序列化，并加异常日志。
2. **点击坐标整体上移了一个标题栏高度**：WinForms 走系统 DPI 感知（系统缩放 125% 时窗口物理像素 ≠ CSS 像素），带标准标题栏时 WebView2 收到的鼠标命中位置比实际低/高了标题栏厚度（实测约 40px），点「文本剪贴板」实际落在上一行。改为**无边框长条窗**（`FormBorderStyle.None` + `CS_DROPSHADOW` 投影）后命中恢复精确；同时页面自绘最小化/关闭按钮，标题区拖动走 `dragwin` → `ReleaseCapture + WM_NCLBUTTONDOWN(HTCAPTION)`。
3. 附带修复：WebView2 初始化时立即隐藏 WinForms 层（否则 Dock=Left 的旧侧栏占掉 224px 宽度，页面视口被压窄）；窗口按当前 DPI 设置物理尺寸，页面加载后上报 `innerWidth/innerHeight/devicePixelRatio` 由宿主校正到 368×768 CSS 视口。

## 2. 界面：竖长条（368×768 CSS，无边框，固定停靠右上）

- 顶部：Logo、名称、状态副标题、连接胶囊、最小化/关闭；整条标题区可拖动窗口。
- 三个分段标签：设备 / 文件 / 诊断。
- 设备页：相对位置九宫格 → 状态流线 → 主控制按钮 → 立即重试/快捷键 → 能力与共享（键鼠、文件互传、文本剪贴板、文件剪贴板、边缘进入、鼠标速度 −/＋）→ 传输进度。整页一屏无滚动。
- 文件页 / 诊断页重排为单列窄卡片。

## 3. 相对位置：九宫格（本机居中，对端可调）

- 画布为 3×3 九宫格，**本机固定在中心格**，对端位于其余 8 格之一：正上/正下/正左/正右，以及四个斜角（左上、右上、左下、右下）。
- 调整方式：拖动对端到目标格；或直接点击空格子；或选中电脑后用方向键；右上角「重置」回到正右侧。
- 标签实时显示「对端在右下方（斜角）」等；悬停有进入边说明（斜角时沿主边的一半区段进入）。
- 数据：`relX/relY ∈ {-1,0,1}²`（中心归本机，不可用），写入 `%LOCALAPPDATA%\LinkBridge\layout.txt`（如 `1,-1`）；旧的 `side.txt` 自动迁移；旧版连续拖拽值按 ±0.3 阈值吸附到九宫格。
- 几何换算（`Windows/Layout.cs`）：主轴定共享边 `side`（0 右 / 1 左 / 2 上 / 3 下），另一轴按 ±0.7 作为沿边错位 `edgeShift`（斜角时两边至少重叠 30%）：
  - 边缘进入命中区仅限重叠段（`EdgeOverlapContains`）；
  - 本机→对端：`'1'/'I'` 帧的 y 坐标用 `EntryCoord` 扣掉错位后取整，落在对端对应位置；
  - 对端→本机（旧 Mac 回传 `'R'` 比例）：`ReturnCoord` 加回错位；
  - 反向控制（Mac→Windows `'i'` 比例）：`ReverseEnterLocked` 把落点加上 `edgeShift`；
  - `side` 变化时 `ReverseTickUI` 立即通过 `'s'` 帧通知 Mac（兼容旧版 Mac 端）。
- 说明：Mac 端界面未改动，仍是旧布局；Windows 端按九宫格发送 `side`，旧 Mac 可正常配合。Mac 端如需九宫格需在 macOS 上另行同步（本机无法编译验证）。

## 4. 验证

- `Build.cmd`：27 项原有测试 + 新增「3×3 九宫格吸附、边几何与进入偏移」测试 + 反向输入测试全部通过。
- 实机：368×768 竖长条无边框渲染正常（深色主题，125% 缩放）；点击两个剪贴板开关 → 追踪日志 `WEB toggle sync=True`、`WEB toggle fileSync=True` 且开关保持开启；拖动对端到左上/右上/右下、点击格子、重置均更新 `layout.txt`；窗口标题区拖动、最小化/恢复经实机验证。
- 已重新打包 `dist/windows-only/LinkBridge-Windows.zip` 与 `dist/LinkBridge-Windows.zip`（exe + 三个 WebView2 DLL + web/index.html）。

## 5. 快捷键映射入口（补充修复）

- 问题：改版后竖条界面上只有一个不太起眼的「快捷键设置」小按钮，用户反馈"快捷键映射功能没了"；同时核对发现旧式模态对话框用 `StartPosition=CenterParent`，长条停在屏幕右缘时对话框会被挤出屏幕右侧（保存/取消按钮落在屏幕外），以及深色主题下列表框仍是白底浅字（看不清）。
- 修复：
  - 设备页「能力与共享」卡片新增一行 **快捷键映射**：实时显示当前方案与自定义条数（`Windows 习惯` / `Windows 习惯 · N 条自定义` / `Mac 原生`），右侧「编辑」按钮；下方小按钮同步改名「快捷键映射」。两处都打开同一个 `ShortcutManager` 编辑器。
  - `ShortcutManager` 对话框改为 `StartPosition=Manual`、`ShowInTaskbar=false`，在 `Load` 时按主窗口中心定位并**夹紧到当前屏幕工作区**；对话框关闭后立刻 `WebPush()` 刷新摘要。
  - 深色主题修复：搜索框与规则列表 `BackColor=UiCard`，浅色文字可读。
  - 追踪日志新增 `WEB shortcut requested`、`SHORTCUT open/placed/shown/closed`。
  - 测试钩子 `LB_SHORTCUT=1`：页面加载后自动打开编辑器，便于无鼠标验证。
- 验证：实机点击「编辑」→ 日志 `WEB shortcut requested` → `SHORTCUT open` → 对话框完整落在屏内（826×667，位于主窗中心附近）；用 `PrintWindow` 抓图确认深色对话框列表文字清晰；关闭后主界面正常。`Build.cmd` 全部通过。
- 说明：映射内核（`MapKey`、`keys.txt` 读写、内置 Ctrl→Cmd 规则、自定义优先）未改动；`keys.txt` 路径与格式保持不变。

---

# 追加：深色现代化全面改版（2026-12-22 晚第二轮）

## 1. 界面（Windows / WebView2，368×768 固定竖条）

- 视觉：深色桌面风格（近黑背景、分层卡片、细描边、圆角 14px、强调色靛蓝 #6d8dff、等宽数字速度），统一字号/图标/间距/开关/按钮/焦点态；三分段标签带图标。
- 设备页：拓扑卡片（九宫格 + 点阵背景 + 节点图标/省略名 + 方向流动虚线 + 沿连线移动的光点 + 当前控制节点高亮/光晕）、方向状态条、大号主控制按钮、重试/快捷键；「共享与控制」卡：键鼠状态、文本/文件剪贴板、边缘进入、**允许对端控制本机**、**允许对端访问我的共享**、鼠标速度、**反转跨屏滚轮方向**、快捷键映射入口（显示当前方案与自定义条数）；有传输时底部出现传输进度条（点击跳到文件页）。
- 文件页：我的共享（状态标签/停止共享）、传输任务队列（方向图标、进度条、速度/剩余时间、取消/重试/移除、已校验标记、清除已完成）、对端文件（面包屑、上一级/刷新、文件列表选中/双击、下载所选、发送文件…、拖放区）；整窗拖放叠加层。
- 诊断页：普通用户区（大状态点 + 一句话状态、键鼠/剪贴板/文件通道三格、诊断工具按钮、最近中断、权限与安全提示）；「高级技术信息」默认折叠（会话状态、协议、协调端、USB 链路、本机授权、最近中断、输入统计）。
- 修复：原 `__files(list,path)` 与宿主 `WebPost("__files",{list,path})` 参数不匹配，导致 WebView2 文件页列表始终为空（旧版同样存在）；现在兼容对象参数并缓存签名避免 300ms 重推重置选中项。
- 去掉窗口拖拽缩放（用户要求宽度保持不变），恢复 368×768 默认尺寸。

## 2. 新增/完善功能（协议帧不变）

- **传输任务队列**（`Windows/Transfers.cs`）：所有发送（拖放、选择文件、`--send-file`、剪贴板文件、对端下载请求）进入顺序队列；任务含状态、字节进度、滑动平均速度、剩余时间、取消（发送 `U` 中止对端残片）、重试（失败/取消后重新入队）、移除、已完成/已校验；接收文件同样生成任务并在 SHA-256 校验成功/失败时更新。`busy` 由队列状态计算，避免多任务竞态。
- **授权与共享权限**（`Windows/Settings.cs`）：`allowRemote`（拒绝时 `1` 请求回 `3`、旧 `i` 帧回 `z` 并释放反向控制）、`allowFiles`（拒绝 `L`/`G` 请求并清空授权表/递增 generation 使在途下载失效）、`invertWheel`（跨屏滚轮方向反转，正反向都生效）；持久化到 `settings.txt`。
- 文本剪贴板默认开启；`trace` 记录 `clipboard send/recv` 便于验证；`--send-file` 支持多次传入。
- 接收端 SHA-256 校验失败时任务标记失败并保持原有断连安全行为。

## 3. macOS 端（代码级改动，未在本机编译验证）

- 强制深色外观与透明标题栏；新增应用菜单（关于/隐藏 ⌘H/关闭窗口 ⌘W/退出 ⌘Q），补全托盘与退出路径。
- 新增「允许对端控制本机」开关（持久化 `allowRemoteControl`，关闭时拒绝 v2 `1` 请求、旧 `I` 回 `R`、释放当前控制、心跳 input 能力置 0）；新增「打开输入监控权限」菜单项（`CGRequestListenEventAccess` + 跳转隐私设置）；检查权限时同时检查 AX 与 Input Monitoring。
- Info.plist 补充文档/桌面/可移动磁盘用途说明与最低系统版本；版本号 6.0。
- 构建：`Mac/build.sh` 仍按宿主架构原生编译（Apple Silicon arm64）；`Build.command` 的自动构建仍只支持 arm64，Intel 需另行配置 osx-x64 工具链，未验证。
