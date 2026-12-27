# 更新日志

本文件记录面向用户的改动。版本号遵循 [语义化版本](https://semver.org/lang/zh-CN/)，发布前先更新本文件。

## [2.1.1] - 2026-12-27（用一会光标不显示：实际可见性兜底 / Oink 并发冲突提示）

### 诊断
- 2.1.0 后仍偶发“屏幕过去后另一端没有鼠标”，且两个方向都出现过。17:49–18:11 的 `pmset` 日志没有 `Entering Sleep` / `DarkWake`，排除维护睡眠复发。
- 18:11:04 的 trace 显示 Windows→Mac 控制成功，Mac 收到 `LB_FWD_M` 三帧，但 `LB_CURSOR_ENSURE show=0`；我们内部以为没有隐藏，实际指针仍可能不可见。
- 检查发现 Mac 上 `Oink.app` 的 `oink-backend` 从 01:35 起运行并持有 “Oink mirroring group devices” 断言，Windows 上也有 `oink.exe`/`oink-service`。退出 Oink 主程序/backend 后，只读监视在之后一次 Windows→Mac 控制中记录到 `CGCursorIsVisible=1`；仍需继续长时复测。两套 KVM/镜像软件同时控制键鼠会争用系统光标隐藏状态，这是目前最可能的并发冲突来源。

### 防御
- **Mac 实际可见性兜底**：启动、Windows→Mac 控制入口、屏幕唤醒/空闲恢复、退出时读取 `CGCursorIsVisible`；若实际不可见，尝试 `CGDisplayShowCursor` 直至恢复（最多 64 次），并写 `LB_CURSOR_VIS` 日志（`owed/before/added/after`）。仅作为可见性兜底，不改变正常 reverse 控制的隐藏/显示配平。
- **Windows 目标可见性检查**：Mac→Windows 反控入口用 `GetCursorInfo` 检查 `CURSOR_SHOWING`；若缺失则最多 4 次 `ShowCursor(TRUE)`，成功或仍失败都写 `rev cursor ensure` trace。
- **并发提示**：README、发布说明和迭代记录明确注明，连接期间不要同时运行 Oink 或其他 KVM/镜像控制；如果另一套软件持续隐藏光标，LinkBridge 的兜底不能保证覆盖。

### 验证
- Windows：`Build.cmd` 56 OK + `REVERSE INPUT TESTS PASSED`；Windows 2.1.1 已在本机启动。
- macOS：`shortcuts` + `PASS reverse input: 723 checks, 0 failures`；真实构建成功。
- 监视：Oink 退出后，Mac `CGCursorIsVisible` 在 reverse 控制时按预期为 0、退出后恢复 1；在之后一次 Windows→Mac 控制中为 1。仍待用户按原路径长时间实体复测。
- 版本 2.1.1；两端都更新。

## [2.1.0] - 2026-12-27（使用中光标卡边缘修复 / 按键映射与录制重做）

### 修复
- **使用中卡在对端边缘/光标不出现**：`pmset` 日志表明，连接期间仅持有 `PreventUserIdleSystemSleep` 时 Mac 仍会进入 Dark Wake / Maintenance Sleep；每次睡眠导致 USB 对端口重置，Windows 生成新的 `active` 但键盘/鼠标/光标状态残留，于是“键盘能过、鼠标卡边”，反向控制一次后又恢复。现在 Mac 连接期间同时持有系统与显示器空闲睡眠断言（`PreventUserIdleDisplaySleep`），阻止 Dark Wake 和维护睡眠；2026-12-27 16:32–17:18 连续 46 分钟 `pmset` 无 `Entering Sleep` / `DarkWake` / `Wake from`，仅 Windows 重启造成断言重建。屏幕会保持常亮，合盖/手动睡眠仍会断开。
- **按键脚本消息丢失**：按键页脚本独立于主脚本，原先调用不存在的全局 `send()`，导致录制、方案切换、添加/删除规则、导入/导出和打开编辑器都没有反应；现在该脚本自带 WebView postMessage 发送函数。
- **源键录制无反馈**：录制源键的捕获消息同时包含 `code` 和 `mods`，旧处理先检查 `mods`，把最终的 keydown 误当成实时修饰键更新，源键一直停在“正在录制”；改为优先处理 `code`。录制现在接受注入输入（屏幕键盘/辅助功能/自动化），并在释放按键后结束；F9 仍拒绝。

### 重做
- **Windows 按键页**：按键板可视化显示 Windows 修饰键 → Mac 收到的键，Windows 习惯 / Mac 原生两种方案高亮；保留 Finder 前台 Delete → 废纸篓开关。自定义规则列表改为键帽形式，可单击载入修改、删除、导入/导出和恢复默认；删除网络面板的旧「编辑快捷键…」WinForms 入口（旧对话框仅保留给内部测试/旧面板）。
- **录制交互**：Windows 原按键录制完整组合键；Mac 目标用 Command/Option/Shift/Control 按钮选择修饰键，再录制目标主键；预览实时显示 `Windows 键帽 → Mac 键帽`。录制开始时自动收回跨屏控制。F9 保留，不可映射。
- **Mac 按键页**：仍为只读说明，更新文案提示自定义规则和录制在 Windows 面板；保留 Control→Win 开关与默认映射列表。Mac→Windows 的自定义录制不在本版范围。

### 验证
- Windows：`Build.cmd` 56 OK + `REVERSE INPUT TESTS PASSED`（新增「按键页可视化按键板和录制器」嵌入检查）；`KEYREC` trace 验证源键捕获、目标键捕获、规则添加 852→848、方案切换 nativeMode=True/False，测试规则随后删除并把 `keys.txt` 恢复为 `0/1`。
- macOS：`shortcuts` 通过 + `PASS reverse input: 723 checks, 0 failures`（加入系统/屏幕断言获取与释放检查）；连接期间 46 分钟无睡眠/DarkWake；Mac 2.1.0 已部署 `/Applications`（固定证书，系统/屏幕断言均在线），实体键盘录制与长时间实体鼠标复测待用户确认。
- 版本 2.1.0；两端都更新。

## [2.0.2] - 2026-12-27（空闲后首次控制鼠标不过去 / 设备页去重）

### 修复
- **空闲后首次控制失效**：Windows 每次进入前向控制前刷新低级键鼠钩子，并延迟到回调外安装，避免“键盘钩子还在、鼠标钩子已失效”导致键盘能过、鼠标不过；Mac 在 Windows→Mac 前向控制入口、屏幕唤醒和长时间无输入后的首个 HID 事件时，异步恢复鼠标关联并配平自己的光标隐藏计数。新增日志 `LB_CURSOR_ENSURE`、`LB_CURSOR_IDLE_RECOVER`、`LB_FWD_M`、`input hooks refreshed`、`fwd M tx`。
- **UI 去重**：两端设备页保留高亮状态图标按钮，移除重复的文本剪贴板、文件剪贴板、边缘进入、允许对端控制、允许共享、反转滚轮与快捷键映射行；Windows 设备页只保留「键鼠控制」状态与「鼠标速度」两行。Mac「操作提示」移到「更多」菜单；Mac「更多」中移除重复的 Control→Win 项，「按键」页保留；Windows 快捷键入口统一保留在「按键」页。
- 说明：Mac 设备页不再显示独立开关行，功能仍由图标按钮/「更多」菜单/「文件」页管理；偏好持久化键名不变。

### 验证
- Windows：`Build.cmd` 55 OK + `REVERSE INPUT TESTS PASSED`（新增「设备页重复项与快捷键行已移除」检查）；F9 进入前向控制时 trace 出现 `input hooks refreshed`。
- macOS：`shortcuts` 通过 + `PASS reverse input: 723 checks, 0 failures`；前向入口日志 `LB_CURSOR_ENSURE` + `LB_FWD_ENTER`；离屏截图确认设备页只保留图标行与菜单入口。
- 版本 2.0.2；两端都更新。

## [2.0.1] - 2026-12-27（Windows → Mac 小键盘 / Insert / Print Screen / Num Lock）

### 修复
- `Mac/main.m` 的 `keycode()` 新增 PC 键盘映射：`VK_NUMPAD0..9` → Mac 小键盘 0..9；`VK_MULTIPLY/ADD/SEPARATOR/SUBTRACT/DECIMAL/DIVIDE` → 对应 Mac 小键盘符号；`Insert` → Help、`Print Screen` → F13、`Num Lock`/`Clear` → Keypad Clear。此前这些键返回 -1 被静默丢弃。
- 小键盘 Enter 与主 Enter 仍共享 `Return`（VK 相同，协议未携带扩展键标志），需后续协议版本才能区分。

### 验证
- macOS：`shortcuts` 新增数字小键盘、运算符、Insert、Print Screen、Num Lock/Clear 映射断言；`PASS reverse input: 723 checks, 0 failures`。
- Windows：`Build.cmd` 54 OK + `REVERSE INPUT TESTS PASSED`（仅版本号与 Mac 映射变更，回归确认）。
- 版本 2.0.1；两端都更新。

## [2.0.0] - 2026-12-27（2.0 稳定版：连接期间两端防睡眠 + 页签快捷键）

### 新增 / 改动
- **Windows 连接期间阻止空闲系统睡眠**：USB 会话打开期间调用 `SetThreadExecutionState(ES_CONTINUOUS|ES_SYSTEM_REQUIRED)`，连接关闭/退出时释放；与 Mac 的 `PreventUserIdleSystemSleep` 对齐，显示器仍可休眠，手动睡眠仍会断开。
- **页签快捷键**：Windows 用 `Ctrl+1/2/3/4`、Mac 用 `⌘1/2/3/4` 切换到设备 / 文件 / 按键 / 诊断；按钮悬停给出提示。键鼠控制对方或被控制期间自动停用，避免把数字键从远端桌面抢走。
- 包含 1.8.0 的 Mac 空闲睡眠根因修复、心跳移出主线程、App Nap 退出、USB 瞬断容忍、`allowRemoteControl` 启动加载、Windows「对端待授权」引导，以及项目清理（旧构建包/临时目录/本地画布文件；保留所有构建、测试与设计文档）。

### 验证
- Windows：`Build.cmd` 54 OK + `REVERSE INPUT TESTS PASSED`；连接期间 trace 出现 `system sleep assertion on`（线程级请求，断线时由 finally 释放、进程退出由系统回收）。
- macOS：`shortcuts` 通过（含空闲睡眠断言检查）+ `PASS reverse input: 723 checks, 0 failures`；`LB_WINDOW_TEST` 四页截图核对。
- 真机：Mac 1.8.0/2.0.0 部署后 `pmset -g assertions` 显示 `PreventUserIdleSystemSleep`；Windows 1.8.0/2.0.0 trace `online=True ready=True permitted=True`；`allowRemoteControl=false` 重启后 `permitted=False`，恢复后 `permitted=True`。
- 版本 2.0.0；两端都更新。

## [1.8.0] - 2026-12-27（Mac 频繁断连：空闲睡眠与 USB 瞬断修复）

### 修复
- **根因：Mac 系统空闲睡眠。** `pmset` 日志显示 Mac 每约 50 秒进入一次 Idle Sleep / Maintenance Sleep，随后 DarkWake；每次睡眠都会让 USB 对端口掉电、重新枚举，Windows 端键鼠通道写入超时，Mac 端心跳/读取出现 IO/OTHER，连接于是反复重建。该现象会在面板隐藏或显示器关闭后触发。
- **Mac 连接期间阻止空闲睡眠**：USB 接口打开时申请 `PreventUserIdleSystemSleep`（`LinkBridge USB session`），释放时撤销；显示器和正常空闲睡眠仍可进行，合盖或手动睡眠仍会断开，退出 LinkBridge 后恢复正常睡眠。
- **心跳不再依赖主线程**：Mac 心跳从主线程 `NSTimer` 移到独立 GCD 定时队列（300 ms），并退出 App Nap（`NSProcessInfo` 活动 + `NSAppSleepDisabled`）。菜单、文件选择面板、窗口隐藏或显示器睡眠不再拖延或暂停心跳。
- **USB 瞬断容忍**：Mac 心跳写入遇到 TIMEOUT/IO/OTHER 不立即断开（NO_DEVICE 仍立即失败），读线程对瞬时 IO/OTHER 最多尝试 3 次；Windows 键鼠通道写入遇到 `ERROR_SEM_TIMEOUT(121)` 重试同一帧，最多 4 次尝试（约 2.6 秒）后再判定失败，文件通道原有重试保持不变。
- **偏好加载修复**：重启后「允许对端控制本机键鼠」会重新从 `allowRemoteControl` 读取，不再总是回到默认允许状态。
- **对端待授权引导**：Windows 在文件通道已就绪但 Mac 尚未授予辅助功能/输入监控时，直接显示「对端待授权」三步引导（文件已连接，Mac 上还差键鼠授权），不再只在小字里提示。
- **诊断补充**：Mac 诊断页显示空闲睡眠是否已阻止、共享边侧（Mac 在 Windows 右侧/左侧/上方/下方或未同步）。

### 验证
- 以 `pmset -g log` + 两端日志确认根因（空闲睡眠/DarkWake 周期与断连时间一一对应）；部署后 `pmset -g assertions` 显示 LinkBridge 的 `PreventUserIdleSystemSleep`，连接保持 5 分钟以上无新 Fail。
- 冻结 Mac 进程 1.2 秒再恢复：Windows 侧无 Fail，会话保持在线；Windows 未启动期间 Mac 日志出现 `LB_HEARTBEAT_RETRY` 且未断开，Windows 启动后恢复连接。
- macOS：`shortcuts` 通过（新增空闲睡眠断言获取/释放测试）；`PASS reverse input: 723 checks, 0 failures`。
- Windows：`Build.cmd` 53 OK + `REVERSE INPUT TESTS PASSED`；新增 `peer-auth` 引导文案的构建内检查。
- 版本 1.8.0；两端都更新。

## [1.7.0] - 2026-12-27（Mac 面板对齐 Windows + 边缘进入开关）

### 新增
- **Mac 面板重构为四段式**：与 Windows 相同的「设备 / 文件 / 按键 / 诊断」下划线页签，顶部为品牌区、连接状态胶囊与「更多」菜单；整体换成中性近黑卡片（圆角 14、细分隔线、克制的强调色），与 Windows 1.6.x 的扁平视觉层一致。
- **设备页**：新增状态图标行（剪贴板 / 文件 / 跨屏 / 对端控 / 共享 / 滚轮），开启为绿色、关闭为灰色；点击图标直接切换对应开关，共享图标跳到文件页，滚轮图标提示设置入口。下方为「共享与控制」设置行（文本剪贴板、文件剪贴板、边缘进入、允许对端控制、操作提示）。新增持久化「边缘进入自动跨屏」开关（`edgeEntry`）：关闭后鼠标移到共享边缘不会进入对端，但 F9 请求/切换控制仍然可用。
- **文件页**：整合「我的共享」（共享中/未共享标签与目录按钮）、「发送到对端」（收件箱、选择文件、取消与进度）、「对端文件」（上一级/刷新/下载与列表）；拖动文件或点选文件后自动切到文件页显示传输进度，拖放悬停仍高亮发送卡片。
- **按键页**：新增 Mac 键盘映射说明与「Control 键作为 Windows 键（Win）」开关（与「更多」菜单双向同步），列出 Mac↔Windows 修饰键、导航键与 Caps Lock 的转换；说明 Windows→Mac 规则由 Windows 的「按键」页配置。
- **诊断页**：新增连接状态与三块通道摘要（键鼠控制 / 剪贴板 / 文件通道）、辅助功能与输入监控权限状态（一键打开设置）、诊断工具（键鼠诊断、复制摘要、重新检测权限、在 Finder 中显示应用）、本次运行计数与最近事件时间线。复制摘要与页面内容同源。
- **状态句式统一**：正在请求控制 X · 等待确认 / 正在控制 X · F9 返回 Mac / X 正在控制本机 · F9 收回 / 键鼠已返回本机 / 已退出对端控制；控制按钮为「请求控制对端 / 取消请求 / 收回控制」。

### 测试与验证
- macOS 离线测试：`PASS reverse input: 723 checks, 0 failures`（新增边缘进入开关关闭时不进入、F9 保留路径的回归）；`shortcuts` 全部通过。
- 通过 `LB_WINDOW_TEST` 离屏渲染核对设备、文件、按键、诊断四页（中性深色、卡片、页签下划线、状态图标行、开关与权限行）；测试 harness 的窗口高度修正为 674×780 并强制 DarkAqua，避免旧 harness 截掉顶部。
- 诊断计数/事件与权限状态来自本机实时数据；Mac 实机首次启动后仍需按系统提示授予辅助功能与输入监控（证书未变时授权保留）。已在真机部署 1.7.0：`LB_REVERSE_TAP_READY ax=1 listen=1`，Windows trace `online=True ready=True permitted=True`。
- 本版 Mac 代码改动集中在 `Mac/Browser.h`（面板 UI）、`Mac/main.m`（页面事件与设置）、`Mac/ReverseInput.h`（边缘进入开关与状态文案）、`Mac/shortcuts.m`/`Mac/build.sh`（测试与截图）；Windows 仅更新版本标识与安装说明。

## [1.6.7] - 2026-12-27（刚启动时 Windows→Mac 鼠标过不去的修复）

### 修复
- **症状**：刚启动时 Windows 面板显示「正在控制 Mac」、键盘输入会出现在 Mac，但鼠标不能过去；需要先在 Mac 端反控一次 Windows，之后 Windows 鼠标才能正常穿过边缘控制 Mac。
- **根因**：Mac 端反控（Mac 控 Windows）期间会 `CGAssociateMouseAndMouseCursorPosition(false)` 断开鼠标与光标的关联；进程若在该状态被结束（部署 `pkill`、崩溃、强退），关联状态残留在 WindowServer，之后 Windows→Mac 前向控制里 Mac 端把光标 warp 到入口后，合成鼠标移动/硬件关联不可靠（指针像卡在入口）。Mac 端 `enterForwardControl` 之前只 warp 不重关联，所以一直到某次 Mac→Windows 反控退出执行 `CGAssociate(true)` 才恢复。带诊断复现确认：恢复关联后同样的 `I/M` 帧使 Mac 光标从 (24,663) 正常移动到 (196,663)。
- **Mac 修复**（`ReverseInput.h` / `main.m`）：
  - 启动时 `reverseCursorRecoverNow()`：允许后台光标控制、`CGAssociateMouseAndMouseCursorPosition(true)` 复位关联与事件抑制，输出 `LB_CURSOR_RECOVER`；不再对 hide 计数做多余 Show（隐藏计数按连接生命周期，仅配平自己的 hide）。
  - 注册 `SIGTERM/SIGINT/SIGHUP` 处理器，退出前同步恢复关联再按原信号退出；`reverseApplyCursorFreeze` 仅在 `CGDisplayHideCursor` 成功时才记录并配平 `CGDisplayShowCursor`。
  - `enterForwardControl` 在 warp 前先 `CGSetLocalEventsSuppressionInterval(0.0001)` + `CGAssociate(true)`，避免 warp 后 0.25s 本地事件抑制和残留解耦；保持 `LB_FWD_ENTER` 诊断行。
- **Windows 修复**（`Bridge.cs` / `ReverseInput.cs`）：启动时对 `VK_LWIN/VK_RWIN/Ctrl/Alt/Shift` 等补发一次 key-up，避免上一个 Windows 进程在反控中被杀后残留「按住 Win」状态。

### 测试
- macOS 离线 harness：`PASS reverse input: 719 checks, 0 failures`；Windows `Build.cmd` 通过（53 OK，`REVERSE INPUT TESTS PASSED`）。
- 实机（Mac `GeorgeMBA13`）：带 `LB_ACCEPT_INJECTED` 诊断版脚本化触发右侧边缘进入 → `LB_FWD_ENTER side=0 pos=(24.0,663.9) warp=0`，注入相对移动后 Mac 光标 `24.0,663.0 → 196.6,663.9`，`fwd M tx`/`LB_FWD M` 序列一致；新版本启动日志首行 `LB_CURSOR_RECOVER`。诊断临时开关/日志已在发布版移除。
- 版本 1.6.7；两端都更新。

## [1.6.6] - 2026-12-27（按键页内置规则录制与添加）

### 新增
- 「按键」页新增「添加 / 覆盖规则」卡片：分别录制源（Windows 按键）与目标（Mac 发送）主键（Esc 取消、纯修饰键由勾选框提供），勾选源 Ctrl/Alt/Shift/Win 与目标 Cmd/Option/Shift/Control，点击「添加 / 覆盖」即写入规则并刷新列表。
- 后端 `keymapAdd`：校验主键非空、拒绝占用 F9（保留给跨屏切换），写入 `bindings` → `SaveKeymapFile()` → `WebPush()` 刷新；面板文案标明 F9 保留。
- 至此自定义规则的「查看 / 添加覆盖 / 删除 / 恢复默认 / 原生模式 / Delete 废纸篓」全部可在 Web 面板完成（导入导出与整表编辑仍可用「编辑快捷键…」）。

## [1.6.5] - 2026-12-27（按键页支持内置开关、删除与恢复默认）

### 新增
- 「按键」页：Mac 原生模式、Finder 前台 Delete 移到废纸篓改为开关（`toggle` nativeMode/trashDefault，`Release()` 后生效并保存 keys.txt）；自定义规则每行支持 ✕ 删除（`keymapDel`，带规则 code 推送）；「恢复全部默认」一键清空自定义规则（`keymapReset`）。全部在 Web 面板内完成并自动刷新，新增 `SaveKeymapFile` 统一写 keys.txt。

## [1.6.4] - 2026-12-27（快捷键映射并入面板「按键」选项卡）

### 新增
- Windows 面板新增第 4 个选项卡「按键」：卡片展示 当前方案 / 自定义规则条数 / Mac 原生模式 / Delete 进废纸篓，列出全部自定义规则（源 → 目标），并说明内置转换（Ctrl+C/V/X/A/S/Z/F→⌘、Ctrl+Y→⌘⇧Z、Ctrl+←/→→⌥←/→、Ctrl+退格→⌥+退格）。
- 「共享与控制 → 快捷键映射 · 编辑」不再直接弹独立 WinForms 对话框，而是切到「按键」页；页内「编辑快捷键…」才打开完整规则编辑器（录制/增删/导入导出），关闭后状态自动回推刷新。
- 后端 `WebPush` 状态新增 `keymapRules`（复用 `Chord()` 格式化），`keymapCount/nativeMode/trashDefault` 实时同步到按键页。

## [1.6.3] - 2026-12-27（去掉重复快捷键入口 + 视觉扁平化）

### 改动
- **快捷键映射只保留一处入口**：移除连接拓扑卡下方的「快捷键映射」按钮（原与「共享与控制 → 快捷键映射 · 编辑」重复），按钮绑定同步清理，`.mini` 改为单列「立即重试」。
- **视觉层二次打磨（更克制、扁平）**：去掉渐变/内发光/阴影与背景放射光；近黑中性底色 + 细分隔线；顶部标签改为下划线式页签；主按钮改纯色强调、禁用态为灰底；卡片圆角 14、内边距加大；状态图标行/开关/诊断按钮统一为扁平样式；事件时间线时间戳降为弱色。
- 版本 1.6.3；两端同步。

## [1.6.2] - 2026-12-27（诊断页事件时间线）

### 新增
- Windows 面板诊断页新增「事件时间线」：在面板内记录并可读展示 对拷线连接/断开、自动重连、双通道就绪/断开、本机接管/释放键鼠、对端控制/释放、最近中断变化，带时间戳、按色调区分、保留最近 12 条；不改变任何通信或状态逻辑（仅包裹 `window.__state` 观察）。
- 版本 1.6.2；两端同步。

## [1.6.1] - 2026-12-27（Mac「复制诊断摘要」与界面统一起步）

### 新增

- Mac「更多 → 键鼠诊断」下新增「复制诊断摘要」：一键把版本号 + 本次运行诊断（控制方向、权限、监听、反控进出/超时、滚轮收到/投递/直送/回环、最近中断）写入剪贴板，与 Windows 诊断页同名按钮一致。
- 诊断文案提取为 `diagnosticsText` 复用，弹窗与复制内容一致。

### 测试
- macOS `build.sh test` 通过（`PASS reverse input: 719 checks`）；Windows `Build.cmd` 通过。

## [1.6.0] - 2026-12-27（UI 第一轮、交互统一与稳定签名）

### 新增 / 改进

- **Windows 面板 Oink 风格第一轮**：中性深灰表面/柔和描边与阴影/统一圆角/克制强调色；`共享与控制` 顶部新增 6 个状态图标（剪贴板/文件/跨屏/对端控/共享/滚轮），tone `good/off`，点击驱动原开关并监听同步；诊断页「复制摘要」更名「复制诊断摘要」。
- **Mac 菜单重排**：「更多」按 `允许对端控制本机 → 辅助功能/输入监控权限/重新检测 → Control 键作为 Windows 键（Win）→ Windows 鼠标滚轮 ▸ → 键鼠诊断… → 在 Finder 中显示应用 → 隐藏到菜单栏` 分组。
- **交互文案统一**：控制态句式 `正在请求控制 X · 等待确认` / `正在控制 X · F9 返回 <本机>` / `键鼠已返回 <本机>`，Mac 与 Windows 一致。
- **按键映射**：左 Control→`VK_LWIN`、右 Control→`VK_RWIN`；任一/两侧 Control 抬起都释放已跟踪 Win 键；退出反控先逐键发 `j` 释放帧再 `z`；Windows 清理兜底释放 `VK_LWIN/VK_RWIN`；Mac 拒绝控制请求时输出 `LB_CONTROL_REJECT` 诊断。
- **Mac 稳定签名**：`build.sh` 使用本机钥匙串证书 `LinkBridge Local Code Signing`（无证书回退 ad-hoc），重编/覆盖安装不再丢辅助功能/输入监控授权。
- **文档**：`docs/Oink-UI参考.md`、`docs/功能与菜单梳理.md`、`docs/2.0路线图.md`、`docs/竞品与需求增强.md`。

### 测试
- Windows `Build.cmd`：53 个 OK，`REVERSE INPUT TESTS PASSED`。
- macOS `build.sh test`：`PASS reverse input: 719 checks, 0 failures`。

## [1.5.14] - 2026-12-27（键盘粘键防护、反控诊断与 Mac 稳定签名）

### 修复

- **切换几次控制后 Windows 键像被按住（按 D 变成 Win+D）**：反控中 Mac 的 Control 映射为 `VK_LWIN`；此前退出反控只依赖 `z` 帧清理 Windows 端状态，一旦 `z` 落后/丢失或状态错位，`VK_LWIN` 可能保持按下。现在 Mac `reverseExitLocked` 在发送 `z` 之前先把 `reverseKeysDown` 中仍按下的每个键发一条 `j` 释放帧（含 `0x5B`）；Windows `ReverseReleaseLocked` 在释放已跟踪键和修饰键之后，额外兜底释放 `VK_LWIN/VK_RWIN`。
- **诊断**：Mac 拒绝 Windows 的控制请求时向 stderr 输出 `LB_CONTROL_REJECT peer2=… ready=… auth=… allow=… control=… reverse=…`，用于定位「刚连上鼠标过不去，反向控制一次后才好」。

### 测试

- Windows `Build.cmd` 全部通过（`REVERSE INPUT TESTS PASSED`，40 + 13 项）；macOS 离线 harness 通过（见验收记录 AC）。
- **Mac 反复授权修复**：ad-hoc 签名每次重编 cdhash 变，辅助功能/输入监控授权失效。`Mac/build.sh` 现在在存在 `~/Library/Keychains/lbcodesign.keychain-db`（自签名代码签名证书「LinkBridge Local Code Signing」，口令文件 `lbcodesign.pass`）时用它签名，designated requirement 固定为 `identifier "local.linkbridge.desktop" and certificate root = H"6b38…"`，重编不变 → TCC 授权得以保留；没有证书的环境（CI/新机器）回退 ad-hoc。
- 版本 1.5.14；两端都更新。UI 重做自 1.6.0 开始，路线见 `docs/2.0路线图.md`。

## [1.5.13] - 2026-12-27（Mac 控 Win 指针按 Oink 方案隐藏冻结；Win 控 Mac 滚轮改用 HID 事件源注入）

### 修复

- **Mac 控制 Windows 时本机指针仍在动**：1.5.12 的 `CGAssociateMouseAndMouseCursorPosition(false)` + warp 到中心实测无效——后台应用（非前台）调用不生效，且 warp 位移会被折进下一个移动事件的 delta（1.5.11 已为此丢样本）。现按 Oink `cursor.rs`：反控期间**完全不 warp**，指针停在进入时的共享边缘；进入时在主队列异步执行 `SetsCursorInBackground`（私有 `CGSSetConnectionProperty`，允许后台隐藏光标）→ `CGDisplayHideCursor` → `CGAssociateMouseAndMouseCursorPosition(false)` → 提交一次空 SLS 事务刷新（安静桌面才会把隐藏状态画出来）；退出时 `CGAssociate(true)` → `CGDisplayShowCursor` → 再 associate 刷新 → `CGSetLocalEventsSuppressionInterval(0.0001)`；应用退出（`applicationWillTerminate`）时同步复原。所有 WindowServer 调用都通过 `dispatch_async(main)` 在事件 tap 回调返回之后执行。
- **Windows 控制 Mac 时滚轮无效**：Mac 端注入由 `CGEventCreateScrollWheelEvent(NULL, 单轴)` 改为 Oink `inject.rs` 同款：共享 `CGEventSourceCreate(kCGEventSourceStateHIDSystemState)` 事件源（userData 打 `LB_SYNTHETIC_TAG`、本地事件抑制间隔 0）+ `CGEventCreateScrollWheelEvent2(src, unit, 2, amount, 0, 0)` 双轴 + 显式写 `location`、`flags=0`、userData；像素模式仍设 `IsContinuous=1` 与 `PointDeltaAxis1`。
- **诊断**：新增 `LB_WHEEL post=N delta=… amount=… legacy=… direct=… src=…`（每次运行前 4 次滚轮）与「回环」计数（本机反向事件 tap 再次看到带标记滚轮事件的次数，写入 Mac「键鼠诊断」面板），用于判断事件是否真正进入系统管线。

### 测试

- macOS 离线 harness：`PASS reverse input: 712 checks, 0 failures`（更新为「进入只冻结不 warp；移动样本直接转发 delta；退出解冻」断言，含 F9 退出/抢占/断线路径的冻结→解冻校验）；`shortcuts` 测试通过。
- 版本 1.5.13；**两端都更新**。真机复验清单见验收记录 AB。

## [1.5.12] - 2026-12-27（反控指针冻结、滚轮投递与反控高频输入中断修复；Mac 端支持 Win 键）

### 修复

- **Mac 控制 Windows 时 Mac 指针跟着动**：事件 tap 对 `mouseMoved`/拖拽返回 NULL 只能让应用收不到移动事件，并不能阻止系统指针本身移动。进入反控时改为 `CGAssociateMouseAndMouseCursorPosition(false)` 并把指针停在屏幕中心，退出时先还原到进入前位置再 `CGAssociateMouseAndMouseCursorPosition(true)`；崩溃/退出/断线路径都会经过 `reverseExitLocked` 复原。
- **Windows 控制 Mac 滚轮不动**：`--trace` 确认 Windows 侧正常发送滚轮（00:08:13 连续 13 次 `wheel tx raw=±120`）。Mac 端在检测到 Mos 时默认走“直送指针下的窗口”（`CGEventPostToPid`），很多应用会忽略这种投递的合成滚轮事件。现默认改为系统投递 `CGEventPost(kCGHIDEventTap)`（按行模式 + Mos 自动反向补偿保持原逻辑），「更多 → Windows 鼠标滚轮 → Mos 运行时直接发送到指针下的窗口」改为默认不勾选的可选项；偏好键 `windowsWheelSystem` 缺省视为系统投递。
- **Mac 控制 Windows 时滚轮/高频输入把反控打断**：22:57–00:08 trace 多次出现成串 `reverse stale drop op=v` 紧跟 `已退出对端控制`（Mac 发来的滚轮 `v` 帧被 `BeginInvoke` 排到 UI 线程，超过 333 ms 就 `ReverseAbort`）。`DispatchReverse` 对所有路径改为在帧接收线程按序直接 `ReverseFrame`（与 1.5.9 的 OTi 路径一致），去掉 UI 队列与 333 ms 过期中止；不再需要 UI 线程（`Note`/`LinkNotice` 已做 UI 派发）。诊断摘要去掉“过期输入”计数。
- **后台线程访问 WebView2**：文件发送完成时发送 worker 调用 `WebPush()` 抛 `CoreWebView2 can only be accessed from the UI thread`；`WebPush` 现在在非 UI 线程自动 `BeginInvoke` 回 UI 线程，外层已有 try/catch 兜底。
- **Win 键（Super）支持（Mac → Windows）**：Mac「更多」新增「Control 键作为 Windows 键（Win）」，默认开启并持久化 `ctrlAsWinKey`：按 Control 发送显式 `VK_LWIN`（`j(0x5B)` down/up），且 Control 不再置 Ctrl 位；Command 仍发送 Ctrl（⌘C/⌘V 等复制粘贴不变），Option=Alt、Shift=Shift。Windows 端沿用既有显式 VK 注入路径，无需协议变更。
- 诊断：`--trace` 新增反控按键帧（`rev key vk/y`）、鼠标按键帧（`rev button`）、滚轮发送（`wheel tx`）日志，便于后续实机排查。

### 测试

- Windows `Build.cmd` 全部通过（`Test.exe` 40 项、`ReverseInputTest.exe` 13 项）。
- `tests/ReverseCore.cs`（跨平台核心测试）同步更新：`DispatchReverse` 改为即时按序注入并验证离线忽略；运动突发断言按 24px 落点内缩更新。
- macOS 离线 harness（`Mac/build.sh` 内嵌 reversetest）新增「⌃ 作为 Windows 键 → `j(0x5B)` 与 Ctrl 位不置位」用例；既有修饰键/按键/滚轮/进入退出用例保持。由 GitHub Actions macOS job 执行。

### 状态

- 版本 1.5.12；**两端都要更新**（Mac：指针解耦、滚轮默认投递、⌃→Win；Windows：反控帧直接注入、WebPush 线程修复）。真机复验见验收记录 AA。

## [1.5.11] - 2026-12-26（Mac→Windows 反向控制进入即退出修复：跳转位移被当作移动 + 落点内缩）

### 修复

- 真机 `--trace` 实测（Windows 1.5.10 ↔ macOS `GeorgeMBA13`，OTi 7301 线，22:02–22:12）：每次 Mac 端尝试控制 Windows，Windows 都记录 `reverse enter side=2 …` 后 **14 ms / 7 ms** 即 `reverse edge exit side=2 x=946/969 y=0`；把 Windows 落点内缩 24px 复测后改为 `reverse enter side=0 …` 后 6–13 ms `reverse edge exit side=0 x=1919 y=523..540`（退出点 y≈539–540 正好等于 Mac 屏幕中心 478×1.1297）。表现为“鼠标刚穿过去就被弹回，穿梭要试好几次”。
- 根因 A（Mac 端）：macOS 的鼠标移动事件 `kCGMouseEventDeltaX/Y` 是相对“上一次事件位置”的位置差。`reverseEnterLocked` 进入后把本机光标从共享边缘 `CGWarpMouseCursorPosition` 到屏幕中心，紧随其后的**第一个真实移动事件**把整段边缘→中心位移（如从 Mac 左边缘进入时 dx≈+735px）算进了 delta；此时事件 tap 已处于激活态，把它当作普通 `n` 帧发给 Windows，Windows 光标瞬间从落点跳过整屏直达对侧边缘 → 立即越边退出。
- 根因 B（Windows 端）：`ReverseEnterLocked` 仅对 OTi 2213 路径做落点内缩，Mac 路径仍把光标放在共享边缘像素（`inset=0`）且立即 `reverseExitArmed=true`，因此进入后第一个带反方向分量的样本（22:02/22:03 的 `side=2` 记录即 dx=0、dy<0 的小回弹）也会立刻退出；而反方向 Windows→Mac 的 Mac 目标端一直是“落点内缩 24px、需再移回边缘才返回”，两侧不对称。
- 修复 A（Mac，`Mac/ReverseInput.h`）：进入时置 `reverseSkipWarpMove=YES`，激活态丢弃中心跳转后的**第一个** MouseMoved/Dragged 样本（随后样本的 delta 已干净），退出时复位。不改变 i/n 协议。
- 修复 B（Windows，`Windows/ReverseInput.cs`）：新增 `RevMacPathInset=24`，非 OTi（Mac↔Windows 7301）路径落点同样内缩 24px；退出条件仍为到达共享边缘，即需约 24px 回程才返回。OTi 2213 的 30px 落点与 armed 越边判断未改动。
- 测试：Windows `Build.cmd` 全部通过（`Test.exe` 40 项、`ReverseInputTest.exe` 13 项；反向单测更新为“进入内缩 24px、进入后首个向外样本留在控制内且不发 z、累计回到边缘才退出”，OTi 30px armed 保留）。macOS 离线测试 `bash Mac/build.sh test` 的合成事件用例同步更新为“进入后第一个移动样本被丢弃、下一个正常转发”，由 GitHub Actions macOS job 执行。
- 版本 1.5.11，两端需同时更新（Mac 修采集跳转、Windows 修落点内缩）；真机复验见验收记录 Z。

## [1.5.10] - 2026-12-26（修复边缘接受控制时停靠失败与残余跨线程提示）

### 修复

- 官方 v1.5.9 最终审计真机 trace：快速移向屏幕边缘时多次出现 `forward capture lost why=accept cursor=… center=…` 紧接着 `OTi Connect error: CoreWebView2 can only be accessed from the UI thread.` → `Fail: OTi 2213 连接失败 …`，随后自动重连；用户表现为“穿梭要试好几次”。
- 根因 A：`PeerAcceptedControl` 在 `ParkForwardCursor()` 20 次仍等不到光标稳定时直接 `LoseForwardCapture("accept") → role.ClearControl(); Send('3')`，因为鼠标还在物理移动，再次点击才能成功。现接受控制即使暂未停稳也立即 `active=true`（先设置 Cursor.Position=center），由已激活的低层鼠标钩子在后续 MouseEvent 中重新停靠并吞掉过渡事件，不再因停靠竞态拒绝/重连。
- 根因 B：`LoseForwardCapture` 本身仍直接调用 `LinkNotice`（WebView2）；已改为 `UI(delegate{LinkNotice(...);})`，与 1.5.7 的 ReverseButtonLocked 修复同类。现在即便发生真实的光标抢回，也只在 UI 线程提示，不中断 OTi 会话。
- 1.5.9 已验证的功能全部保留（全屏目标端 armed 退出、右键/中键映射、点击重同步、反向帧 OTi 线程直接处理、1:1 像素和 S 速度帧）。核心 40 + Reverse 13 测试通过。
- 真机确认（2026-12-26）：两端 v1.5.10 在边缘快速来回穿梭多次正常；用户最终确认“可以，快速穿梭也正常”。速度、键鼠、剪贴板与反控均保持正常。两端必须同步更新到 1.5.10。

## [1.5.9] - 2026-12-26（OTi 目标端 armed 边缘返回）

### 修复

- 1.5.8 已消除控制自行频繁退出，但为了稳定关闭了 OTi 目标端越边退出，用户只能按 F9 返回；随后尝试“目标端固定 30px 越边”和“源端虚拟光标+130px 阈值”均不理想：前者一进入就易退出，后者在本机 2560×1440 → 对端 1920×1080（scale 0.75）时只能走到远端约 1/5 屏，且虚拟光标被 clamp 在 1439 永远达不到 1539 的退出阈值。以上调试版本均未发布。
- 最终方案：**目标端按自己的屏幕范围判断，进入后先 disarm，走深了才 arm 越边退出**。`ReverseEnterLocked` 对 OTi Windows 仍将落点内缩 30px，并设 `reverseExitArmed=false`（Mac/7301 为 true）；`ReverseMoveLocked` 中 OTi 光标向屏幕内深入 `max(120px, 20% 垂直尺寸)`（1080 高即 216px）后 `reverseExitArmed=true`，此后光标回到共享边缘并继续向外才 `ReverseExitLocked(true,true)` 回 3。退出/重新进入会复位。最终 arm 阈值调为 `max(120px, 8% 垂直尺寸)`（1080/1440 高约 120px），避免 1:1 速度下反向穿越要移动很远才触发。
- 效果：进入后的小幅移动/点击不会退出；arm 后可覆盖整个远端屏幕；再回到共享边缘即可自然穿回。源端仍只发送相对 M，`ParkForwardCursor` 停靠重试/过渡事件吞掉保留；F9/本地键鼠抢回保留。
- **右键/中键映射错误导致鼠标卡死**：`ForwardToReverse` 的 `B` 消息此前把 515/516 当右键、517/518 当中键，但 Windows 的 `WM_RBUTTONDOWN/UP` 是 516/517、`WM_MBUTTONDOWN/UP` 是 519/520。于是右键只会产生“右键弹起”和中键按下，中键永远不弹起，鼠标像卡死。现按 Windows 实际消息映射；515/518（双击）忽略。新增 left/right/middle 各 down/up 断言。
- **OTi 点击位置校验**：真机诊断出现目标 `planned=1027,121 actual=1138,207`（相对移动与异步绝对光标不一致/目标桌面输入受限），点击触发 `ReversePositionMatches` 失败后退出控制。现在 OTi Windows 路径在点击时接受实际可见光标位置并把 `reversePos` 重同步到实际坐标；Mac/7301 的严格错位拦截不变。诊断构建实测左/右/中键均收到对应的 down/up，右键/中键不再残留。
- **自然返回后立即重入**：目标边缘退出后约 0.27s 源端又自动 EnterMac，用户感觉没回来。`PeerReleasedControl` 在 OTi 路径 Release 后把本机光标额外向屏内移 120px，并把边缘进入冷却延长；最终调为 350ms（避免 1.5s 导致再次穿梭“要试好几次”），仍保持 120px 额外内移防止惯性重入。
- **对端控制本机时高频键入/双击导致鼠标退回**：反向帧原逐条 `BeginInvoke` 到 UI 线程，并设 333ms 过期保护；高频 K/M/B 帧积压时旧帧过期就 `ReverseAbort(true)`（日志只有“已退出对端控制”，无 `reverse edge exit`/`reverse timeout`），同时 UI 排队导致反方向小卡顿。`DispatchReverse` 在 `cableLink=="OTi 2213"` 时改为在 OTi 接收线程按序直接 `ReverseFrame`（加 `reverseLock`），不再经 UI 队列/过期保护；Mac 路径保留原行为。
- **反控鼠标太快/速度不对称**：原 `reverseScale=h目标/macHeight源` 保持归一化位置，但本机 1440p 被 1080p 对端控制时放大了 1.333 倍（对端 100px→本机 133px），而相反方向为 0.75 倍。OTi Windows↔Windows 改为基础 **像素 1:1**（`reverseScale=1.0`，两方向同速）；同时实现 S 速度帧：接收 `x=25..300` 更新 `reverseGainPercent`，`ReverseMoveLocked` 实际按 `reverseScale*gain/100` 缩放，界面「鼠标速度」终于对 OTi 反向输入生效，默认 100、可在两端界面调整。Mac/7301 的 `h/macHeight` 保持原逻辑。测试覆盖 OTi `reverseScale==1.0`、S=50 使 20px 移动变 10px、恢复 100 后 arm/退出。
- 单测：OTi `RevEnter(side=0,720,500000)` 落点 `reversePosX==1889`、`reversePosY==540`；`M(20,0)` 到达边缘但未 arm 时不退出；`M(-300,0)`（内移 450px ≥ 384px arm）后 `reverseExitArmed` 为真；再回到共享边缘才退出反控；右键/中键映射断言覆盖。核心 40 + Reverse 13。
- 版本 1.5.9，已由用户最终真机确认：穿梭与反控正常、全屏可达、速度 1:1、左右中键和高频键入/双击不再导致鼠标退回、键盘剪贴板正常。两端必须同步 1.5.9。

## [1.5.8] - 2026-12-26（OTi 反控频繁退出修复）

### 修复

- **光标停靠竞态**：真机加入 `forward capture lost` 诊断后看到 `why=accept cursor=970,1439 center=1050,1409` 与 `why=mouse cursor=1222,1439 center=1228,1409`（y 差正好 30px 停靠内缩）。`Cursor.Position=center` 是异步的，立即 `GetCursorPos` 可能仍读到旧边缘位置，误判为“鼠标位置已改变”并释放控制。新增 `ParkForwardCursor()`：最多 20 次（受 1ms 计时器约束）重新停放并确认位置；进入控制先停稳；active 期间偶发未安全时先重停靠并吞掉过渡事件，仍失败才退出。`LoseForwardCapture` 仅在 `--trace` 时记录原因/坐标，便于后续排查。
- **反向端错误越边退出（主因）**：`ReverseMoveLocked` 是 Mac→Windows 的规则：目标端进入反控时光标停在屏幕边缘，运动越过该边缘就自动退出；Windows OTi 源端发送的是从停靠中心计算的普通相对移动，向下/向边一步就被对端判越界，导致控制频繁中断。现在仅在 `cableLink=="OTi 2213"` 时关闭自动越边退出；仍可由 F9 或目标端本地键鼠抢回。原 7301 Windows↔Mac 语义不变。
- 单测：`RevTestWindowsForwardInput` 增加 OTi Windows 目标端向外 M 运动后仍保持 reverseControl 的断言；原前向 M/B/W/K、非 OTi 边缘退出等断言继续通过。核心 40 + Reverse 13。
- 版本 1.5.8，预发布测试版；需两端更新后做真实控制稳定性/手感验收。1.5.6 的 `forward capture lost` 旧日志来自 1.5.7 诊断构建；1.5.7 的跨线程/重连修复仍有效。

## [1.5.7] - 2026-12-26（重连不对称与跨线程断线修复）

### 修复

- **输入期连接被重置（跨线程 WebView2）**：1.5.6 真机控制中，18:31:20 本机日志 `OTi Connect error: CoreWebView2 can only be accessed from the UI thread.` → `Fail: OTi 2213 连接失败 …`。根因是 Windows Oti 接收线程执行 `ForwardToReverse → ReverseButtonLocked` 时，点击位置不一致分支直接调用 `LinkNotice`（内部访问 WebView2）而没有切回 UI 线程。现改为 `UI(delegate{LinkNotice(...);})`；点击仍会被拦截并归还控制，不再断线。
- **重连后单边永远 ready=false**：上述本地 Fail 后，对端没有断（仍显示已连接）；本地新会话发送 T，对端已 ready 但旧逻辑只在 `first=!ready` 时回发 T，导致本地持续 `online=True ready=False`（18:31–18:32 日志），对端则显示已连接——与用户反馈完全一致。Windows OTi 路径现在对每个 T 请求（`len=0`）都回发 echo，不管自己是否已 ready；echo 帧携带 1 字节 body（`len=1`），收到 echo 只置 ready 不再回显，避免循环。旧 1.5.x echo 为 len=0，也能在新逻辑下收敛。
- 单测更新：OTi 首次请求 echo 带 `len=1`；已 ready 时收到第二个新请求仍会 echo；收到 `len=1` 的 echo 不产生新 echo（防循环）；原有方向/非 OTi 不回显断言保留。`Test.exe` 40 项 OK、`ReverseInputTest.exe` 13 项 OK。
- 版本 1.5.7，预发布测试版；需两端更新到 1.5.7 后复验 1.5.6 手感与重连对称性。1.5.5/1.5.6 标签不再移动。

## [1.5.6] - 2026-12-26（OTi 键鼠输入延迟优化）

### 修复

- **Windows 默认 `Sleep` 粒度拖慢输入轮询**：OTi 2213 的 `OtiConnect` 循环原先每轮 `Thread.Sleep(5)`。本机实测 Windows 默认 15.6 ms 计时器粒度下，`Sleep(5)` 平均 **15.54 ms**，连 `Sleep(1)` 也平均 **15.59 ms**；控制端与目标端各叠一层，再叠加 SCSI 轮询/块写入，鼠标/键盘就会呈批次到达、明显卡顿。
- 在 OTi 会话期间调用 `winmm.timeBeginPeriod(1)`（退出/异常时 `timeEndPeriod(1)` 恢复）；实测 `Sleep(1)`≈**1.79 ms**、`Sleep(2)`≈**2.65 ms**。
- 输入热态（本机控制 active / 对端反控 reverseControl）轮询间隔降为 **1 ms**；空闲保持 3 ms，降低 CPU 占用。控制模式下两端都需 1.5.6，否则旧端仍 15.6 ms 轮询。
- 新增 `OtiPollDelayMs(hot)` 断言并入 OTi 隧道测试；`Test.exe` 仍 40 项 OK、`ReverseInputTest.exe` 13 项 OK。

### 状态

- 版本 1.5.6，预发布测试版；需要在真实两端更新后复验控制延迟/手感。功能验收（连接、双向键鼠、剪贴板、文件、重连）仍以 1.5.5 真机记录为基础，本版仅改 OTi 输入轮询等待。

## [1.5.5] - 2026-12-26（Windows 控制请求解码与边缘重复请求）

### 修复

- **Windows 对端 `1` 控制请求解码错误**：Windows 发送控制请求的 `1` 帧为 `x=(side<<16)|height`、`y=沿边像素(0..height-1)`；Windows 目标端 `PeerWantsControl` 却把它直接当成 Mac 请求的 `(height, 0..1e6 比例)` 传给 `ReverseFrame('i')`。当 `side` 非 0 时 `x` 超过 `RevMacHeightMax`，真实对端日志出现 `Invalid reverse enter` 并使 OTi 会话断开；`side=0` 也会导致落点错位。
- 现在 **OTi 2213 Windows 路径**先解析 `side=(x>>16)&3`、`height=x&65535`，验证 `0<=y<height` 后按 `(y*1e6)/(height-1)` 换算比例再调用既有 `ReverseFrame('i')`；普通 7301 路径（Mac 的 `i`/`1` 单位）保持原逻辑。
- **等待确认时边缘轮询刷屏**：`EnterMac` 在 `role.Phase==Requesting` 时直接返回，避免光标停在边缘时每个 80ms tick 重复 `Note("正在等待对端确认控制请求")` 或重复发请求。F9/按钮仍可发起第一次请求。
- 真实调试确认 1.5.4 的 `T echo` 已正确入队并进入 OTi 发送批；随后收到的 Windows 控制请求触发 `Invalid reverse enter`，直接证实了上述解析缺陷。
- 单测新增 OTi Windows 控制请求 `1((side<<16)|1080, 540)` 应被接受、进入反控并排队 `2` 确认；核心 `Test.exe` 扩到 **40 项 OK**、`ReverseInputTest.exe` **13 项 OK**。

### 真机验收（2026-12-26，两端 1.5.5）

- 两台 Windows（`GEORGEAMD-PC` ↔ `LINK_VEST`）经真实 OTi 2213 线连接；两端均显示“已连接”，本机日志 `online=True ready=True permitted=True peer=-22133754`。
- 键鼠控制双向通过：本机请求 → 对端接受 → `active=True` 持续多秒，用户确认对端光标/输入有响应，F9 返回后 `active=False`；反向由对端进入时本机日志 `reverse enter side=3 macH=1080 scale=1.3333`、`reverse edge exit side=3`，两端均正常退出。窗口画面显示 v1.5.5、“已连接”、对端已连接/权限正常，且「允许对端控制本机键鼠」开关为开启状态。
- 文本剪贴板：1.5.3 真机记录 `clipboard send text bytes=32` → `clipboard recv text len=32` → “已同步对端文本”；1.5.5 最终构建再次发送 `LINKBRIDGE-OTI-155-FINAL-20261226`（`clipboard send text bytes=33`）。
- 文件：1.5.3 真机发送 262,144 字节，1.5.5 关闭重开后自动重连并发送 131,072 字节测试文件；均收到对端 `A` 与“对端已校验并保存文件”。
- 限制：远端主动发文件到本机（下载/文件浏览）、文件剪贴板、多显示器/高 DPI 键鼠、真实 Explorer 拖放/资源管理器弹窗、部署包对端加载未逐项人工验证；Mos、断点续传、认证/加密、macOS 公证仍未解决。1.5.5 已提升为 latest。

## [1.5.4] - 2026-12-26（显式远程控制授权）

### 新增 / 修复

- **Windows 设备页新增「允许对端控制本机键鼠」开关**：`allowRemote` 之前固定为 `false`、没有 UI 开关也不持久化，导致任何 Windows 目标端的 `PeerWantsControl` 都按设计自动拒绝控制请求（也影响 Mac → Windows 的反向控制入口）。现在在被控端可显式开启，默认仍为关闭；写入 `settings.txt` 的 `allowRemote=1/0`，旧设置文件缺少该字段时保持关闭。
- WebUI `toggle`、`WebPush` 状态、`SWITCH_KEYS` 同步新开关；HTML 静态断言加入 `data-set="allowRemote"`；单测校验 `SaveSettings/LoadSettings` 往返。
- 版本 1.5.4，预发布测试版；两端必须同为 1.5.4（1.5.3 已实测双方 ready、剪贴板与文件上传，但无法授权键鼠控制）。
- 真实验证待进行：被控端打开该开关后，F9 请求 → 对端接受 → 鼠标/键盘注入 → 本地键鼠/F9 抢回 → 释放；以及断线重连。

## [1.5.3] - 2026-12-26（Windows↔Windows T 确认回发）

### 修复

- **单边 ready（T 无确认）**：两端都更新到 1.5.2 后，真实联调出现本机 `online=True ready=False permitted=True` 持续 8 秒；对方先接受本机 T 后停止发送（`ShouldSendHandshake` 只在 `!ready` 时发），本机错过对方早先的 T 就永远卡住。
- Windows 端的 OTi 窗口（`otiCable && cableLink=="OTi 2213"`）现在在**首次**接受合法 T 时通过既有输入/urgent 队列回发一次 `T(nonce,peer)`，之后不再回发，避免双方回声循环。普通 7301 Windows↔Mac 路径不额外回发（Mac 原有的 T 回显逻辑不变）。
- 单测扩展：OTi 场景首次收到 Windows 方向 T 会排队一个 T echo；再次收到 T 不再产生 echo；非 OTi 路径不 echo。`Test.exe` 仍 **39 项 OK**、`ReverseInputTest.exe` **13 项 OK**。
- 版本 1.5.3，预发布测试版；两端必须同时更新。真实两端 1.5.3 的完整剪贴板/键鼠/双向文件/重连验收仍待完成。

## [1.5.2] - 2026-12-26（Windows↔Windows T 握手修复）

### 修复

- **Windows 对端数据通道 `T` 握手方向**：Windows 发送的 `T` 是 `(自己的 nonce, 对端 id)`；另一台 Windows 收到时原先只接受 `(本机 nonce, 对端 id)`（即 Mac 的回显方向），所以一直 `ready=false`。`BrowserFrame('T')` 现在同时接受 `(本机 nonce, peer)` 与 `(peer, 本机 nonce)` 两种方向；两端需同为 1.5.2。
- 新增回归断言：Windows 对端方向 `T(peer, local)` 在已收心跳后应把 `ready` 置真（保留原方向断言）；`Test.exe` **39 项 OK**，`ReverseInputTest.exe` **13 项 OK**。

### 真实联调进展（1.5.1 两端）

- 两台 Windows 均为 1.5.1 后，OTi 双向心跳成功：本机日志从 `online=False` 变为 `online=True, permitted=True, peer=<id>`。
- 本机应用本次 `T` 修复后，收到对端 Windows 的 T 帧方向并记录 `T ready`，达到 `ready=True`、显示“双通道已就绪”。
- 在真实 2213 线上从本机发送 262,144 字节测试文件，Sha-256 为 `24d4feff…6269fb`；日志记录 `已发送 …`，并收到对端 `对端已校验并保存文件`，证明 OTi 文件帧传输与接收端校验保存成功。
- 对端仍是 1.5.1 时它自身不会接受 Windows 方向的 T，因此停在未就绪；本轮修复后需要两端都更新到 **1.5.2** 才能继续完整双向剪贴板/键鼠/下载/重连验证。
- 版本号 1.5.2；发布为预发布测试版，待真实双机全链路验收后再提升为最新稳定版。资产与 1.5.1 标签保持不动。

## [1.5.1] - 2026-12-26（OTi 数据写入修复）

### 修复

- **OTi SCSI 数据写入发送全零块**：`OtiBridge.Scsi` 在处理 `D9 2A FF` 数据写入时分配了零填充的直通缓冲区，却没有把 `WriteRawBlock(block)` 的 64 KiB 块字节复制进去，导致本机以为写入成功、对端读到的却是全零块；双方一直显示“桥接在线/等待对端心跳”，收不到任何 LinkBridge 帧。现已为 `Scsi` 增加数据输出拷贝（并把 64 KiB 直通缓冲区页对齐），`WriteRawBlock` 会把真实块传入。
- **OTi 接收/发送时序加固**：`TrySend` 等待写入时读到的对端载荷现在立即回调分发（不再只在发送成功后才处理，也不因后续写入重试而丢弃）；发送重试从固定 200ms 改为 120–480ms 随机退避、最多 6 次。只有成功写入过一个块后才发送业务/心跳队列，避免未就绪时丢失输入/文件帧。`LogSink` 仅在 `--trace` 下记录写入失败与重试。

### 诊断证据（为什么需要 1.5.1）

- 真实双机场景：对端运行 1.5.0（Windows 版）后，本机 OTi 会话能持续成功写入并看到硬件“在线”，但读取到的每个待接收 64 KiB 块（count=2）都是全零且 `type=0x00,len=0`；普通校验必败，心跳从未被识别。修复数据输出拷贝后，本机不会再发送零块；**对端也必须更新到 1.5.1**，否则它仍会向本机发送全零块。
- 自动化：本机 `Build.cmd` 通过，`Test.exe` **38 项 OK**、`ReverseInputTest.exe` **13 项 OK**；新增行为的既有 OTi 编解码与 Windows 前向输入断言保持通过。
- 1.5.1 仍为**预发布版**：真实双机端到端需两端都为 1.5.1 后再验证（握手、剪贴板、文件、键鼠、重连）。1.5.0 标签与资产保持不动，仅作为可复现该缺陷的测试版本。

## [1.5.0] - 2026-12-26（Windows↔Windows 测试版）

本轮针对新插入的 OTi `0EA0:2213` 对拷线，实现 **LinkBridge Windows 客户端之间的私有 OTi 桥接**。按用户要求，不需要支持或兼容官方 GO! Bridge 软件。

### 新增

- **OTi 2213 SCSI 隧道**：`Windows/OtiBridge.cs` 增加可读写会话，沿用已验证的 `D8 00 03` 轮询、`D9 28 64` 读取、`D9 2A FF` 写入与 64 KiB 零终止块；打开会话时完成 OTi 总线/版本/能力握手。不发送或解析厂商登录/XML/UPipe 命令。
- **LinkBridge over OTi**：`Windows/OtiLink.cs` 把最多 60 个现有 1024 字节 LB5 帧打包成一个私有 `0x7B` 载荷块（头部 20 字节 + 尾部镜像），轮询/回读后分帧交给既有 `Receive`/反控输入分发；心跳、剪贴板、文件/共享浏览因此复用原有协议。
- **Windows↔Windows 前向键鼠**：接受端已进入反控后，把源端发来的 `M`（相对移动）、`W`（滚轮）、`B`（鼠标键）、`K`（虚拟键）映射到既有 `ReverseInput` 注入原语；本地键鼠/F9 仍可抢回，退出释放按键和鼠标按钮。
- **界面与状态**：2213 线从“仅识别”推进到“正在打开/已打开 OTi 桥接 · 等待对端”；两端同版本并同时轮询后由现有 v2 心跳完成就绪。更新了 OTi 向导、软件与驱动提示以及把仅适用于 Mac 的提示改为通用“对端”提示。
- 软件与驱动部署包的 README 更新：2213 只需两端同为 1.5.0+ 的 LinkBridge，不需要原厂 GO! Bridge 或额外驱动。

### 验证

- 本机 Windows `Build.cmd`：`Test.exe` **38 项 OK**、`ReverseInputTest.exe` **13 项 OK**。新增断言：
  - OTi 私有 64 KiB 载荷块（60 帧）编码/解码逐字节回环、头部/尾镜像、空/损坏/异类块拒绝；
  - Windows 源端 `M/B/W/K` 前向帧在已反控的 Windows 目标端注入鼠标移动、左键、滚轮、键盘按下/抬起，重复抬起忽略，退出清理；
  - 真实 2213 只读探测仍返回 `E:\ / FunctionType=0x88 / 对端未运行桥接`。
- 真实 LinkBridge 进程在本机 OTi 2213 线上：`OTi Connect: opened drive=E:\ function=0x88 state=对端未运行桥接`，界面进入“OTi 2213 桥接已打开 · 等待对端”；当前对端只装有旧版 LinkBridge，因此状态是正常的“对端未运行桥接”。
- **未验证**：两台 Windows 同时运行 1.5.0 后的真实握手、剪贴板、文件校验传输、键鼠往返与拔线重连。由于第二台机器尚未更新，本轮只能验证单端真实硬件打开和离线协议/注入测试；1.5.0 先作为预发布版。

### 边界

- OTi 2213 通道仅 Windows↔Windows；macOS 客户端尚未实现 OTi 隧道，也不与官方 GO! Bridge/MacKMLink 互通。
- 2213 走 USB HID/大容量存储系统驱动，不需要额外驱动；请退出可能占用虚拟光驱/硬件的原厂软件。当前仍没有设备认证或传输加密。
- Mos 滚轮兼容、macOS 公证、已开始文件的断点续传等既有事项仍未完成。

## [1.4.0] - 2026-12-26

本轮围绕「第二台 Windows 上缺少软件/驱动」和「另一种 OTi 对拷线」增加部署入口与硬件识别。不改变原有 LB5/LB6 线上协议。

### 新增

- **「诊断 → 软件与驱动」面板**：
  - 「准备对端安装包」把当前 LinkBridge.exe、3 个 WebView2 运行库、界面资源与 `README-对端安装.txt` 组装到 `%LOCALAPPDATA%\LinkBridge\deploy\LinkBridge-Peer-Setup`；
  - 「复制到文件夹…」将整个安装包复制到用户选择的 U 盘/共享目录/其他目录，拒绝复制到部署目录自身或子目录；
  - 「打开部署文件夹」和「打开随线光盘」定位生成的安装包与 OTi 2213 虚拟光盘；
  - 面板实时显示当前线缆、驱动/桥接状态与对端安装包是否已准备。安装包只含 LinkBridge 自身运行所需文件和说明，不捆绑第三方驱动或原厂软件。
- **OTi `0EA0:2213` 识别与只读探测**：通过 Windows 虚拟光驱（USB Mass Storage LUN 1）的厂商 SCSI 命令读取 IC 信息/功能类型，并轮询对端在线状态（离线/在线/有待接收数据）。界面把这种线与 7301 WinUSB 线明确区分，在设备页直连向导与诊断页展示状态；不会安装/修改驱动或运行第三方程序。

### 界面与文案

- 新增诊断页「软件与驱动」卡片与两个受 `deployReady`/`otiDrive` 状态控制的操作按钮。
- 设备页直连向导新增 `oti-2213` 状态：说明其使用 USB HID/大容量存储桥接、不是 7301 WinUSB 协议，指出完整 OTi 桥接尚未启用，并引导到「软件与驱动」。
- 标题栏/状态胶囊、节点状态与诊断摘要能显示 OTi 2213 及其远程状态。

### 验证

- 本机 Windows：`Build.cmd` 通过，`Test.exe` **37 项 OK**、`ReverseInputTest.exe` **12 项 OK**。新增断言：
  - `OtiBridge.Probe` 在当前真实 OTi 2213 硬件上无异常，返回 `Found=true`、`Drive=E:\`、`FunctionType=0x88`、`RemoteState=对端离线`；
  - 用假源目录生成对端安装包，确认 LinkBridge.exe/WebView2 DLL/界面资源/对端说明齐全，复制成功且递归复制被拒绝；
  - 原队列、任务定位与 35 项既有断言保持通过。
- 真实进程核对：LinkBridge 当前编译版启动后日志为 `link scan: 已识别 OTi 2213 对拷线 ... oti=True remote=对端离线 drive=E:\`；设备页显示 OTi 2213 向导。
- WebView2 预览截图：诊断页「软件与驱动」显示状态、四个按钮和实际驱动/线缆提示，无溢出。
- 发布测试包通过 `verify-tests` 独立运行，保持自包含。

### 已知限制（本版本明确未完成）

- **完整 OTi 2213 桥接传输尚未实现**：目前只有识别/只读探测与界面引导，不能用 LinkBridge 通过 2213 传输键鼠/剪贴板/文件；也不能与官方 GO! Bridge 对端完成 LinkBridge 会话。需要后续移植 OTi SCSI 帧通道、登录握手、HID/文件/剪贴板协议并实机双机验证。
- 对端安装包不会自动安装：用户仍需把它在第二台 Windows 上运行，并按说明安装匹配的 7301 WinUSB 驱动（本包不包含该驱动）；2213 的原厂软件/驱动需使用随线虚拟光盘或可信来源。
- 资源管理器定位/复制弹窗、真实 line-copy 到对端/重启恢复仍待实机人工验证。
- Mos 滚轮兼容、设备认证/传输加密、macOS 公证等既有事项仍未解决。

## [1.3.0] - 2026-12-25

本轮从「断线后重启也要能继续摆渡」和「传输完成后快速找到文件」两个场景优化应用与交互。不改变 LB5/LB6 线上协议，与 1.0–1.2 两端兼容。

### 新增

- **持久化待发送队列**：尚未开始的本机发送任务（状态 queued、无远端作用域、非剪贴板批次）会写入 `%LOCALAPPDATA%\LinkBridge\queue.txt`。退出或重启后，应用在窗口显示时恢复这些任务为 queued，详情提示「上次未发送 · 等待连接」，链路就绪后自动按顺序发送。
- **恢复清理**：恢复时忽略注释/空行，跳过已不存在的文件或目录、驱动器根目录和重复路径，并回写清理后的队列；不存在的任务不会阻塞其他有效文件。
- **不重放已开始/已完成任务**：worker 认领任务（置为 active）前就把它从磁盘队列移除；已开始、失败、取消、完成或剪贴板/远端作用域任务都不会在重启后自动重发。
- **已完成任务「打开位置」**：发送（本机/共享来源）或接收成功且文件位置仍存在时，任务行出现「打开位置」按钮；点击后调用资源管理器 `/select` 定位文件/文件夹。界面只接收任务 id 与 `canOpen` 布尔值，不向页面暴露路径。

### 变更

- 退出确认文案：退出会中断正在进行的传输；尚未开始的本机排队文件将在下次启动后恢复，其余未完成项目需要重试。
- 本地文件列表新增 `queue.txt` 说明；README、场景文档与迭代计划同步。

### 验证

- 本机 Windows：`Build.cmd` 通过，`Test.exe` **35 项 OK**、`ReverseInputTest.exe` **12 项 OK**。新增断言覆盖：
  - 离线入队后写出 `queue.txt`；
  - 清空内存任务并调用恢复流程（模拟重启）后只还原一个有效任务、跳过不存在的路径、持久化文件被清理；
  - 任务开始后从持久化队列移除，完成后 `canOpen=true`；完成接收任务同样可 `canOpen`；
  - 显式清理测试队列文件，测试运行时使用独立临时 `prefs`，不读写真实用户队列。
- UI 预览截图核对：已完成任务显示「打开位置」「移除」，排队任务显示「取消」与恢复提示，按钮不溢出。
- 测试包继续由 `verify-tests` 在独立临时目录运行，确保新增测试在发布包中同样通过。
- **未实机验证**：真实 Explorer 定位窗口的实际弹出、真实对拷线下跨进程重启后的自动继续；已在验收记录明确标注。

### 已知限制

- 只持久化尚未开始的本机文件/文件夹发送；失败/已完成记录、剪贴板批次、远端下载以及活动任务不持久化。
- `queue.txt` 保存绝对本地路径，不含文件内容；请把它当作本机个人元数据。文件在应用关闭期间被移动/删除时会在恢复时静默跳过。
- 仍不支持已开始文件的断点续传；仍需真实双机验证、认证与加密、macOS 公证，以及 Mos 滚轮兼容仍未解决。

## [1.2.1] - 2026-12-25

发布后复验修复版。主程序与 macOS 包不受 1.2.0 问题影响；`v1.2.0` 标签保持不可变，`LinkBridge-Windows-Tests.zip` 请使用本版本。

### 修复

- **Windows 测试包无法独立运行**：`v1.2.0` 的 `LinkBridge-Windows-Tests.zip` 只含两个 exe，没有 WebView2 运行库。新增离线队列测试首次在无 DLL 的独立目录调用 `Files() → WebPush()` 时，JIT 解析 `Microsoft.Web.WebView2.WinForms` 失败，`Test.exe` 在第 25 项后以 `FileNotFoundException` 退出；在 `dist/windows-only` 内运行因旁边有 DLL 而不会暴露。
- `LinkBridge-Windows-Tests.zip` 现包含 `Test.exe`、`ReverseInputTest.exe` 与 `Microsoft.Web.WebView2.Core.dll`、`Microsoft.Web.WebView2.WinForms.dll`、`WebView2Loader.dll`。

### 验证与发布流程

- `package_release.py` 校验测试包必须包含 3 个运行库；新增 `verify-tests` 子命令，把测试包解压到全新临时目录后实际运行两个 exe 并要求全部通过。
- Windows CI 与 Release 工作流在打包后执行 `verify-tests`，不再只检查压缩包完整性。
- 本机复验：`verify-tests` 报告 `Test.exe exit=0, checks=34`、`ReverseInputTest.exe exit=0, checks=12`；修复前同一命令对 1.2.0 测试包失败。
- 发布产物重新由标签流水线构建；发布后重新下载 zip、核对 `SHA256SUMS`，并从新测试包独立运行全部测试。

## [1.2.0] - 2026-12-25

本轮聚焦「断线/未连接时的文件摆渡」和协议回归测试。不改变 LB5/LB6 线上协议；与 1.1.0、1.0.0 两端兼容。

### 新增

- **离线发送队列**：对拷线未插好、对端未启动或正在重连时，仍可通过「发送文件…」、拖放或整窗拖放把本机文件/文件夹加入队列；任务显示「等待连接后发送」，连接就绪后在文件页自动按顺序开始。
- **断线后的队列语义**：连接中断时，已经开始的本机发送任务标记失败并可重试；**尚未开始的本机发送/排队任务保留**，重连就绪后自动继续。远端共享目录下载（授权随会话失效）和剪贴板文件批次会明确失败，旧剪贴板不会在重连后重放。
- **离线重试**：失败的发送任务在未连接时点击「重试」会重新加入排队，而不是被直接拒绝。
- **协议回归扩展**：新增 250 组确定性随机心跳往返测试、畸形头部/版本/超长设备名拒绝测试，以及 macOS 侧数据通道操作码白名单断言。

### 变更

- 文件页的发送按钮与拖放区不再在未连接时禁用；拖放遮罩与拖放区文案改为「加入发送队列」「未连接时先排队，就绪后自动发送」。
- 退出确认文案覆盖排队中的任务：「退出会取消正在传输和排队等待的任务，尚未发送的项目需要重新添加」。
- 发送工作线程的忙碌状态改为按真实 worker 标志同步，避免旧线程收尾覆盖新任务状态。

### 修复

- **macOS 与 Windows 数据通道白名单不一致**：macOS 的 `DATAOPS` 仍残留未被使用的旧挂载操作码 `mpduc`，而 Windows 端通道白名单不包含它们；一旦未来/旧端在数据端点发送这些帧会被 Windows 判为 `Unexpected endpoint` 并拆线。现已统一为 `CFDEALJNGVUTOZ[]`，两端测试均断言一致。当前源码并未发送这些遗留操作码，因此对既有正常传输无行为影响。

### 验证

- 本机 Windows：`Build.cmd` 通过，`Test.exe` **34 项 OK**、`ReverseInputTest.exe` **12 项 OK**（以合并前最终本地复跑及 CI 日志为准）。
- 新增离线队列断言：未连接时任务保持 queued、不向 USB 队列写帧、`busy` 为 false；模拟就绪后自动产出 `F/D/E` 三帧并置 done/已验证；断线后未开始本地任务保留、活动任务/剪贴板/远端作用域任务失败；离线重试进入 queued。
- 无硬件预览截图核对：离线状态下文件页可显示排队任务、取消按钮、队列数量与「等待连接后发送」文案。
- 真实对拷线下的离线入队→插线自动发送端到端、macOS 实机行为仍需双机验证。

### 已知限制

- 离线发送队列只存在于当前运行进程内；退出 LinkBridge 后未发送的队列不会持久化，退出前会提示数量。
- 已开始但被断线打断的单个文件仍不支持断点续传，需要重试整项；只有尚未开始的任务会自动继续。
- Mos 开启时 Windows → macOS 的滚轮兼容问题、设备认证/传输加密与 macOS 公证仍未解决。

## [1.1.0] - 2026-12-25

本轮聚焦「有线直连的可靠性、首次连接门槛和真实桌面适配」。不改变 LB5/LB6 线上协议；与 1.0.0 两端兼容。

### 新增

- **USB 直连向导**：设备未就绪时在设备页优先显示三步引导，并明确区分未检测到对拷线、驱动接口未就绪、接口被原厂程序占用、检测到多根对拷线、等待对端、正在握手和自动重连。每个状态给出下一步操作。
- **直连价值说明**：界面明确说明 LinkBridge 只通过 USB 对拷线收发数据、不要求同一 Wi‑Fi/路由器、不上传云端；同时保留「未加密，仅连可信设备」的安全提示。
- **直连硬件/驱动诊断**：Windows 端结合 WinUSB 接口与复合 USB 设备枚举，区分「线没插好」与「线已识别但共享接口未就绪」。
- **小屏适配与可缩放窗口**：首次打开按屏幕工作区限制窗口大小；无边框窗口四周提供 8 个方向的缩放命中区。宽屏 / 高分辨率窗口下设备页和文件页自动使用双栏布局。
- **手动原生界面排障入口**：`LinkBridge.exe --native-ui` 可在不加载 WebView2 的情况下启动 WinForms 原生界面。

### 变更

- 传输任务区的「清除已完成」改名为「清除已结束」，并说明会移除已完成、失败和已取消的记录。
- 最小化按钮提示改为「最小化到托盘」；关闭按钮提示改为「退出 LinkBridge」。
- 退出确认会提示仍在进行或排队的传输任务数量；选择「否」会留在应用内。
- 复制诊断摘要时不再把摘要同步到对端剪贴板。

### 修复

- **WebView2 整窗拖放文件无效**：停止依赖仅 Electron 提供的 `File.path`，改用 WebView2 官方的 `postMessageWithAdditionalObjects` / `CoreWebView2File.Path` 传递拖入的文件和文件夹。
- **WebView2 不可用时会留下空白窗口**：初始化失败、运行时加载失败或渲染进程异常时真正回退到可用的原生界面，而不是只记录日志。
- **原生回退界面状态不一致**：未连接时不再误显示「USB 已连接 / F9 切换」。
- **F9 被占用导致整个应用无法使用**：全局 F9 注册失败时不再阻断启动；仍可用界面按钮或屏幕边缘进入控制，接管后由底层键盘钩子处理 F9 返回。
- 修正窗口边界缩放命中、宽屏列宽导致「快捷键映射」被截断的问题。

### 验证

- 本机 Windows：`Test.exe` 27 项 OK，`ReverseInputTest.exe` 12 项 OK，`Build.cmd` 通过。
- 实际进程窗口探测（DPI aware）：125% 缩放下 2560×1380 工作区首帧 614×1264；`WM_NCHITTEST` 四边/四角 8 个缩放命中与客户区全部正确；扩展到 1200×900 后页面切换为宽屏双栏。
- 无硬件预览与真实进程截图：验证未检测到线、驱动未就绪、接口被占用、等待对端、已连接窄屏/宽屏状态；原生回退窗口完整可见。
- F9 占用测试：由测试进程先注册 F9，确认 LinkBridge 仍启动并加载界面，日志记录 `hotkey F9 unavailable`。
- 验证边界：真实 USB 对拷线、真实 macOS 对端、真实 Explorer 拖放与 Mos 滚轮问题仍需在物理双机上走查。

### 已知限制

- macOS 包仍为 ad-hoc 签名、未公证；1.1.0 的 macOS 构建与离线测试由 CI 执行，未完成本轮实机走查。
- 当前直连无设备认证或传输加密，只连接可信设备；诊断中的设备/驱动分类仍需真实故障线缆验证。
- Mos 开启时 Windows → macOS 的滚轮兼容问题仍未解决，临时办法是退出 Mos。

## [1.0.0] - 2026-12-25

首次 GitHub 发布。产品功能在 2026-12-23 定版为 1.0，本次发布补齐版本号、自动化构建测试与可追溯的发布流程。

### 新增

- Windows 与 macOS 对等连接：双方都可发起控制，协调端按会话选举，旧端通过兼容路径回退。
- Windows 三标签桌面界面（设备、文件、诊断）、九宫格屏幕拓扑、方向指示、共享目录与传输任务队列。
- 剪贴板文本/文件共享、整窗拖放发送、面向普通用户的诊断页和最近中断记录。
- 断线后的自动重连：退避等待、双通道就绪后才报告恢复，不重放旧输入或未完成文件。
- GitHub Actions 持续集成：Windows 与 macOS 原生构建并运行离线测试。
- 标签驱动的发布流水线：两端构建、包内容与版本一致性校验、源码包和 `SHA256SUMS` 自动生成。

### 变更

- 接管控制时，光标停在本机进入的那条屏幕边缘，跨屏方向指示与拓扑一致。
- 移除未实现的「允许对端控制本机」开关；macOS 侧的对端控制授权保留。
- 统一版本来源为根目录 `VERSION`，README、界面版本标识和 macOS `Info.plist` 均由发布脚本检查。

### 修复

- 修复 v2 心跳授权位被短设备名截断、接管接受帧覆盖共享边缘和返回位置的问题。
- 修复数据通道握手超时导致整条会话反复断开的问题；写超时改为有限重试，旧坏帧不再终止数据读取。
- 修复跨屏接管时光标跳到屏幕中心的问题。

### 已知限制

- 仅适用于可信设备；当前 USB 直连没有设备认证或传输加密。
- macOS 包使用 ad-hoc 签名，尚未公证；新版本仍需在真实 Windows ↔ macOS 设备上完成人工回归。
- Mos 开启时 Windows → macOS 的滚轮兼容问题仍未解决，临时办法是退出 Mos，详见 [输入排查记录](docs/Input-Audit.md)。
