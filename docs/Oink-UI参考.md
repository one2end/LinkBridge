# Oink 0.3.7 UI 参考（LinkBridge 界面学习稿）

> 来源：`github.com/oinkvm/oink` v0.3.7 源码，本地快照在 `.workbuddy/refs/oink-0.3.7/apps/oink/src/`（不入库）。
> 技术栈：Tauri 2 + React 19 + TypeScript + 私有 UI 套件 `oink-ui@1.0.11`（`OinkProvider`/`Button`/`Icon`/`Tooltip`/`Dialog`/`Group`/`Switch`/`Toaster`/`Accordion`/`Menu` 等）+ 纯 CSS 变量主题。
> 这篇只记「人家怎么组织界面、哪些能搬」，不放代码原文。

## 1. 整体形态：一个桌壳 + 三种视图

- 同一份 `App.tsx` 按 URL `view` 切三种形态：
  - `main`：主窗口（设备列表 + 显示器排列画布 + 设置），带自绘标题栏（mac 画红绿灯按钮，Windows 画最小化/最大化/关闭，标题栏高度 mac 44px / win 48px）。
  - `panel`：托盘/菜单栏弹出的小面板（只渲染侧栏菜单，不画窗口框）。
  - `about` / `quit`：独立小窗（关于 360×500、退出确认）。
- 主窗口三段式布局：**可折叠左侧栏 60px ↔ 272px**（弹性过渡，收起时只剩图标/头像/状态灯）→ **中间内容区**（设备列表 / 画布 / 设置三选一）→ 底部可隐藏 Dock（只作装饰/入口）。
- 侧栏底部固定动作：添加设备、设置、退出（带 `退出前确认` 偏好），底部角落显示版本号 `v0.3.7`；收起来时变成一列图标，按 `--n`/`--i` 计算滑出位置。
- 导航切换是「一个栈」（`navMode: devices | add | settings`），侧栏随模式切换内容：
  - `devices` → `DeviceList`
  - `add` → `AddPanel`（附近设备/配对/手动 IP），`sideExtra` 额外露出一块「本机信息」（名称/地址/是否可被发现）
  - `settings` → `SettingsNav`（设置分区导航 + 搜索）
- 无设备时/首次启动：全屏 `Onboarding` 覆盖窗口（带离开动画，`leaving` 状态），可跳过、可在设置里「重新看一遍」。

## 2. 设备页（DeviceList）——最值得先搬的

- 按组展示：**本机 / 在线 / 离线**（`devs__group`，组标题 + 计数；离线组可折叠，离线显示「上次在线 …」）。
- 每台设备一张卡（`dev`，高 ≥60px，圆角 12px，hover 提亮，当前选中 `data-current` 用 well-hi 背景）：
  - 左：系统图标（mac/win 徽标 24px），右下角可挂「无障碍权限缺失」小指示；
  - 中：设备名 + 状态图标行（鼠标 / 键盘 / 音频输出 / 麦克风）；
  - 右：连接延迟（`12 ms`），离线显示 `—`，悬停 tooltip。
- **状态图标语义**（`dev__ico`，`data-tone` + `data-glyph`）：
  - `good`（共享中，带 wifi 角标）、`bad`（禁用，带 ban 角标）、`muted`（本地）、`warn`（不可用，带 warning 角标）、`accent`（音频出口等）。
  - 每个图标都有 `aria-label` + Tooltip：第一行状态，副行写操作提示「单击：共享 / 停止共享」「双击：禁用（防误触）」。
  - 单击切换共享/本地，双击禁用防误触（键盘 Shift+Enter 等于双击）；图标不可用时点击跳「设置 › 权限」或触发授权。
- 键盘/无障碍到位：`aria-current`、`aria-keyshortcuts="Alt+ArrowUp Alt+ArrowDown"`、拖拽排序（在线组）；右键/长按出 `SideContextMenu`（隐藏屏幕、改地址、暂停等，同一份菜单也渲染到 `panel` 托盘弹窗）。
- **没有主按钮**，操作都落在图标行上；主画布负责「屏幕位置」，设备卡负责「共享开关」，职责非常干净。
- 空状态/权限缺失有专门的小提示行（`permission-hint`），可点击直接授权。

## 3. 显示器排列画布（主界面默认视图）

- 画布：点阵背景（`radial-gradient` 22px 网格）+ 屏幕矩形（`win` 样式：圆角 26px、内描边、高光边、可最大化/最小化动画），支持拖动、吸附、成组移动、紧凑（compact）。
- 画布工具条（左上浮层）：布局预设（切换/新建）、撤销/重做（带快捷键提示）、自动靠拢。
- 键盘可操作：方向键移动、⌘/Ctrl+方向缩放、Shift 微调、按住暂停吸附、Esc 取消选中；屏幕阅读器提示用 `VisuallyHidden`。
- 同步真实系统排列：拖动过程走后端「预览」接口（`previewSystemArrangement` / `previewLayoutProjection`），松手一次性提交（`commitArrangement`），失败整体回滚到 checkpoint；有完整 undo/redo 历史栈。
- 屏幕级操作（隐藏某块屏、整机隐藏屏幕）都是同一条提交/回滚通道上的「可撤销编辑」。
- 设置页打开时画布 `visibility:hidden` + `inert`，保留状态不重排。

## 4. 设置页（SettingsPage / SettingsNav / schema.tsx）

- 左侧 `SettingsNav`：顶部**设置搜索**（按标题、说明、关键词模糊命中），下面是分区列表（`setp__item`，40px 行高，图标 20px，当前项高亮）。
- 右侧 `SettingsPage`：最大宽 680px 居中，`setp__sec` 分节（h2 标题 + 可选 lead 说明 + `Group` 卡片行）。
- 每个设置项结构固定：**label（粗一点的标题） + desc（一句人话解释） + 右侧 node（Switch / Input / Button / Select / 状态值）**；行支持 Accordion 展开子设置（parent/child），不可用项显示「不可用」。
- 设置分区（`schema.tsx`）：通用 / 外观 / 布局 / 键鼠 / 剪贴板 / 音频 / 权限 / 高级（诊断、日志、缓存、更新、关于、卸载…）。每个设置项带 zh/英/日/韩 文案 + keywords（中英混合，如 `解锁 锁屏 密码 登录 自动登录`），搜索直接匹配这些词。
- 两种「引导去处理」的入口：
  - 权限行：状态（已授权/未授权/需重启）+ 按钮（授权 / 打开系统设置）。
  - 依赖项缺失时：行内灰态「不可用」，不隐藏，避免用户找不到。
- 页面切换：设置页整体覆盖在画布之上（`opacity + translateY(6px)` 升起，`@starting-style` 处理首次进入），画布不重排；页面内部是可滚动容器（`overflow:auto` + `overscroll-behavior: contain`）。

## 5. 引导（Onboarding）与配对（Pairing）

- 引导四步：`welcome`（Hero Logo + 版本 + 语言/主题色/外观预览 + 下一步）→ `perms`（逐项权限卡片：授权按钮/打开设置/当前状态，缺什么一目了然）→ `telemetry`（遥测开关 + 隐私政策链接，默认关闭也要明示）→ `connect`（附近设备配对/扫码/手动 IP，可跳过）。
- 每步有进入/离开动画（`EXIT_MS` + `leaving`），侧栏语言切换在引导期间也留在顶部；可整体跳过（写入 `onboarding_done`）并能在设置里重新播放。
- 配对：`PairDialog`（确认码/请求接受拒绝）、`AddPanel`（附近设备列表 + 手动 IP/地址编辑对话框 `AddressDialog`）、`BlockListDialog`（屏蔽名单管理）。
- 权限说明组件（`PermissionRow`/`PermissionHint`）带「为什么需要」的一句话 + 操作按钮 + 状态，没有裸露的权限名。

## 6. 设计语言与工程细节（可直接抄结构）

- **CSS 变量令牌**（`--ok-*`，定义在 `oink-ui` 里、`app.css` 只消费）：
  - 颜色：`--ok-bg / --ok-surface / --ok-well / --ok-well-hi / --ok-text / --ok-text-2 / --ok-text-3 / --ok-line / --ok-line-2 / --ok-hi / --ok-hover / --ok-fill / --ok-fill-hover / --ok-accent(-soft/-fill/-text) / --ok-on-accent / --ok-success-text / --ok-warning-text / --ok-danger(-text) / --ok-info(-text) / --ok-scrollbar(-hover)`。
  - 间距 `--ok-s-1..`、圆角 `--ok-r-*` + `--ok-rk`（缩放系数）、动效 `--ok-dur-1..4`、`--ok-spring / --ok-spring-dur / --ok-spring-soft*`、`--ok-ease-out / --ok-ease-in / --ok-ms`（减少动画时归零）。
  - 字体 `--ok-font / --ok-font-display / --ok-font-mono`；按 `:lang(ja/ko)` 替换字体栈，避免中文字形画日韩文。
  - 用 `corner-shape: var(--ok-corner)` + `--ok-shape` 做「超椭圆/圆角」渐进增强（不支持则退化到 `border-radius`）。
- **深浅主题**：`:root[data-theme="dark"]` 切变量；`AppearanceSync` 跟系统同步、可在设置里强制浅/深；强调色可选（`DEFAULT_ACCENT` / `ThemeCards`）。
- **无障碍**：几乎所有交互元素都有 `aria-label` / `aria-pressed` / `aria-expanded` / `aria-current`，`focus-visible` 统一 2px accent 描边；`VisuallyHidden` 提示；`inert` 隐藏非活动层；`prefers-reduced-motion` 通过 `--ok-ms` 整体降级。
- **反馈**：全局 `<Toaster container={winEl} position="bottom-right" max={3}/>`（`toast.info/warning/danger` 带 title/description/action 按钮），确认对话用 `QuitDialog` / `Confirmer`，错误信息用 `problemText(code)` 映射成人话，不直接甩错误码。
- **平台差异**：`data-platform="mac|win"` 控制标题栏高度、控制按钮位置与配色、托盘图标尺寸（mac 30×20 / win 32×40）、菜单栏菜单（`menubar`）与托盘弹窗（`panel`）；Windows 上为 WebView2 额外隐藏原生 `::-ms-reveal`。
- **事件/状态**：后端推送事件驱动（`agent.onEvent`），长操作有 `outcome_unknown`→ 提示「正在确认…」；单一 `api` 客户端 + `ApiFailure(problem.code)`。
- **多语言**：`tr(key, ...args)` + `i18n/catalog.ts` + `messages/`；App 自己负责语言，`oink-ui` 内建文案只支持 zh-CN/en-US。

## 7. 给 LinkBridge 的对照与借鉴顺序

现有界面：Windows 是 WebView2 面板（`Windows/web/index.html`，单页设置+连接状态），Mac 是菜单栏菜单（`Mac/Browser.h` 的状态/文件/更多）。Oink 可以学的部分按优先级：

1. **设备卡 + 状态图标行**（对应我们「对端 / 本机」两卡）：
   - 卡上直接摆：连接延迟 ms、鼠标/键盘/剪贴板/文件/滚轮 状态图标，用 tone（good/bad/muted/warn/accent）+ 角标表达共享中/禁用/不可用；
   - 单击/双击语义 + tooltip 写清「单击：…」「双击：…」；
   - 我们现成的开关（允许对端控制、允许访问共享、反转滚轮、鼠标速度、边缘进入）都可以收进对应图标的单击/展开，不必全摊在页面上。
2. **设置页 schema 化**：`label + desc + 控件` 三件套 + 分区（通用/连接/键鼠/剪贴板与文件/显示器布局/权限/高级·诊断）+ 设置搜索（把「滚轮、延迟、Mos、授权、部署包」等关键词配齐）；「不可用」按行内说明，不藏功能。
3. **权限卡**：辅助功能、输入监控、本地网络、文件访问逐项状态 + 一键打开系统设置（Mac 现有「请在系统设置中允许 LinkBridge 使用辅助功能」只在菜单栏一句，可照 `PermissionRow` 升级成独立一页）。
4. **画布化连接拓扑**：我们已经是「九宫格拓扑」，可照 `Arrangement` 的交互补齐——点阵画布、拖动对端、方向键移动、吸附/自动靠拢、撤销/重做、实时预览无效位置。
5. **引导**：首次启动欢迎 → 权限逐项授权 → 连接（等对端/选线）三步，可跳过、可重放；比现在直接在菜单栏提示友好。
6. **视觉令牌**：Win 页和 Mac 菜单都换成同一套 `--lb-*` 变量（bg/surface/well/text/line/accent/success/warning/danger），mac 原生菜单无法改样式，但 Win WebView 面板可以完全按 Oink 的视觉规范来；`data-platform`/`data-theme` 切换。
7. **细节**：延迟 ms 数字用等宽等宽数字（`font-variant-numeric: tabular-nums`）、版本号固定显示、toast 右上/右下角、退出确认（传输中）、「上次在线」时间、`aria-*` 与 `focus-visible`。

## 8. 关键文件索引（Oink 0.3.7）

| 文件 | 内容 |
| --- | --- |
| `apps/oink/src/App.tsx` | 主窗口装配、navMode 栈、画布/设置/引导覆盖、对话框/Toaster |
| `apps/oink/src/app.css` | 全局令牌消费、窗口（win/mac/win 标题栏）、侧栏、Dock、托盘、菜单栏 |
| `apps/oink/src/devices/DeviceList.tsx` / `devices.css` | 设备卡、状态图标、延迟、分组、排序 |
| `apps/oink/src/devices/DeviceMenu.tsx` | 设备右键/SideContextMenu（也用于 tray panel） |
| `apps/oink/src/arrange/Arrangement.tsx` 等 | 点阵画布、拖动/吸附/紧凑、预览提交、历史 |
| `apps/oink/src/settings/schema.tsx` | 全部分区/设置项的 label/desc/keywords |
| `apps/oink/src/settings/SettingsPage.tsx` / `settings.css` / `SettingsNav.tsx` | 设置页渲染、搜索/高亮、分组、折叠子项 |
| `apps/oink/src/onboarding/Onboarding.tsx` / `onboarding.css` | 四步引导 |
| `apps/oink/src/pairing/AddPanel.tsx` / `PairDialog.tsx` / `pairing.css` | 附近设备/配对/手动 IP |
| `apps/oink/src/permissions/*` | 权限行/权限提示/文件提供者对话框 |
| `apps/oink/src/window/DesktopWindow.tsx` | 窗口壳（标题栏、侧栏、内容、drag/resize） |
| `apps/oink/src/i18n/*` | tr() 与多语言目录 |
