# Desktop Overlay（WinUI 3 / Fluent 重构版）

本目录是 `desktop-overlay-native`（WPF）前端的 WinUI 3 重构版，功能与原版保持一致，
仅替换 UI 层实现。原 WPF 项目未改动。

## 技术栈

- .NET 10（`net10.0-windows10.0.26100`）
- Windows App SDK / WinUI 3 2.5.1（非打包，`WindowsPackageType=None`，自包含运行时）
- Windows Fluent 设计语言：圆角卡片、层叠表面、主题化字体与强调色按钮

## 关键实现说明（透明覆盖层）

WinUI 3 **没有** WPF 的 `AllowsTransparency`，也没有 `TransparentBackdrop`。
实测结论（本机 Win11 26xxx + WinAppSDK 2.5.1）：

- 悬停卡片、Dock、配置页全部可用 WinUI 3 XAML 实现。
- 全屏透明**可行**：把 XAML 根元素背景设为 `Transparent`，且**不要**给窗口加
  `WS_EX_LAYERED`。WinUI 3 窗口的内容由 DWM 按 DirectComposition 树的 alpha 合成，
  因此能逐像素透出桌面与壁纸。
- 真正让壁纸透出来的落地做法：自定义 `SystemBackdrop` 挂载全透明合成画刷，
  **并叠加 `DwmExtendFrameIntoClientArea(hwnd, {-1,-1,-1,-1})`**。单独走
  `SystemBackdrop` 路径在本机实测会失败——`OnTargetConnected` 回调所在线程没有
  DispatcherQueue，`new Windows.UI.Composition.Compositor()` 抛
  `UnauthorizedAccessException`，透明画刷静默未赋值，窗口退回不透明黑底。
  `DwmExtendFrameIntoClientArea` 不依赖 DispatcherQueue，是可靠兜底。
- 反面验证：若根背景为不透明黑（曾在 `WS_EX_LAYERED` + 颜色键方案中使用），整屏会被
  纯黑盖住；颜色键对 WinUI 内容无效（`SetLayeredWindowAttributes` 不生效）。

窗口仍沿用原版的 Win32 行为：`WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE`（不进任务栏/不抢焦点），
并在“无 Dock”时动态加 `WS_EX_TRANSPARENT` 实现鼠标穿透，打开 Dock 时去掉该位以接收点击。
由于窗口 `WS_EX_NOACTIVATE`，分区悬停/点击仍沿用原版的“轮询 + 命中测试”模式，
不依赖 XAML 输入事件。

显示门控（何时显示覆盖层）——依据**光标所在窗口**，而不是前台窗口：

- 显示条件：`WindowFromPoint` 命中的窗口是“桌面外壳”（`Progman` / `WorkerW` /
  `SHELLDLL_DefView` / `SysListView32` / 任务栏 / `XamlExplorerHostIslandWindow` 等，含祖先判定）、
  或句柄为空、或属于本进程。
- 为什么不用前台窗口：新 Windows 11 桌面由 XAML 岛承载，前台经常是任务栏或其它 shell 窗口，
  用前台判定会出现“回到桌面反而不显示”；反过来，应用在前面时用光标判定也必然命中应用窗口。
- **必须把“本进程的窗口”算作中性**：WinUI 的 XAML 树跑在子窗口（island）里，island 不带
  `WS_EX_TRANSPARENT`，覆盖层可见时 `WindowFromPoint` 会命中它自己。若不排除自身，就会出现
  “命中自己 → 判定非桌面 → 隐藏 → 命中桌面 → 显示”的死循环，表现就是**疯狂频闪**。
- 判定结果做 ~100 ms 去抖（连续 3 次轮询一致才提交）；首次轮询直接同步一次可见性。
- 显示/隐藏用 Win32 `ShowWindow(SW_SHOWNOACTIVATE)` / `ShowWindow(SW_HIDE)`，用
  `IsWindowVisible` 读取真实状态。**不要**用 `AppWindow.Show()`：它会激活窗口并引入抖动。

防频闪要点（血泪教训）：

- 穿透位 `WS_EX_TRANSPARENT` 只在**状态真正变化时**写一次。原实现每帧（30 Hz）都调用
  `SetWindowPos(..., SWP_FRAMECHANGED)`；WPF 版是 layered 窗口所以无感，但 WinUI 的
  DirectComposition 窗口会每秒强制重算 30 次窗口框架，导致桌面狂闪。
- `MoveAndResize` 只在尺寸/位置变化时调用（带 2 px 容差），不要每帧重设。

布局要点（易踩坑）：

- 区域网格必须是**会拉伸的 Grid 子元素**（`RootGrid > ZoneGrid`），Dock 用同样拉伸的
  `Canvas`（`DockLayer`）承载以便用 `Canvas.Left/Top` 定位。若把区域网格放进 `Canvas`，
  Canvas 不会拉伸子元素，网格会塌缩到左上角，导致“悬停任何区域、卡片都出现在同一处”。
- 卡片几何 = 所在格内缩 14 px（`Margin=14`），内容（92px 图标 + 名称胶囊）居中。
- `OverlappedPresenter.IsAlwaysOnTop` 在窗口 `Activate()` 之后可能失效，需在窗口可见时
  重新 `SetWindowPos(HWND_TOPMOST)` 兜底（`EnsureTopmost()`）。

## 结构

| 文件 | 说明 |
| --- | --- |
| `MainWindow.xaml(.cs)` | 桌面覆盖层：4×6 分区、悬停揭示卡片、Dock 面板 |
| `ConfigWindow.xaml(.cs)` | 配置窗口（Fluent 版）：大类列表、图标选择、快捷方式小字编辑 |
| `OverlayDataLoader.cs` / `OverlayModels.cs` / `OverlayConfigurationStore.cs` | 与原版一致的数据与配置逻辑 |
| `DesktopEnvironmentMonitor.cs` / `RemoteSessionMonitor.cs` | 桌面判定与远程会话挂起（去掉 WPF 依赖） |
| `StartupRegistration.cs` | 开机自启注册（沿用原版实现） |

## 构建 / 运行

```powershell
dotnet build winui3-overlay.csproj -c Release -p:Platform=x64
.\bin\x64\Release\net10.0-windows10.0.26100\win-x64\winui3-overlay.exe          # 覆盖层
.\bin\x64\Release\net10.0-windows10.0.26100\win-x64\winui3-overlay.exe --config # 配置窗口
```

注意：与原版共用同一全局互斥锁名（`Global\DesktopOverlayNative_21894`），
因此新旧两版不会同时运行。

## 验证状态

- 已构建通过（`dotnet build`，0 error）。
- 已验证：分区悬停命中判定（物理坐标→逻辑坐标→格索引）与卡片几何；应用内 `RenderTargetBitmap`
  自渲染证明卡片出现在**所悬停格**内（例：`GalGame` 第 1 行第 3 列、`通讯` 第 3 行第 4 列），
  元素位置 `TransformToVisual` 与 `列×341.33+14 / 行×320+14` 一致。
- 已验证：窗口矩形恰为整屏（2560×1600），`WS_EX_TOPMOST` 生效，点击穿透位按 Dock 状态切换
  （空闲 `0x080000A0` → Dock 打开 `0x08000080`），Dock 内 5 个快捷方式卡片与图标渲染。
- 已验证显示门控（真实场景，`IsWindowVisible` 探针）：光标在应用上 → 隐藏；
  `MinimizeAll` 露出桌面、光标在桌面 → **显示**；恢复窗口、光标回到应用 → 隐藏。
- 已验证防频闪：显示状态下 12 秒采样 6/6 全为 `True`、**翻转 0 次**；隐藏状态下 10 秒 5/5
  全为 `False`；`MoveAndResize` 仅初始 1 次。
- 已验证：配置窗口完整渲染（大类列表、大类图标卡、快捷方式卡片与小字编辑、底部操作栏）。
- 已验证真实桌面条件（Win+D 后前台 = `Progman`）：窗口 `vis=True`，壁纸/桌面图标透过
  覆盖层可见，悬停分区出现半透明卡片，点击分区唤起对应快捷方式，前台切走后
  `vis=False` 自动隐藏，回到桌面自动恢复显示。
- 配置窗口的选图/保存/自启切换未做端到端点击验证。

> 配置与图标（`overlay-config.json`、`assets/shortcut-icons/`、`pinyin-table.json`、
> `shortcuts-search-data.json`）属于本机个人数据，**不在本仓库中**；参考
> `desktop-overlay-native` 的同名文件结构自行放置到 exe 同级目录即可。

> 注意：GDI 截屏（`Graphics.CopyFromScreen` / `BitBlt`）与 `PrintWindow` 对本应用窗口**不可信**，
> 置顶时该窗口走 MPO 合成、抓不到内容（实测把根背景改成不透明黑，GDI 抓图仍是 0% 黑）。
> 判断渲染请用应用内 `RenderTargetBitmap` 或直接肉眼看屏幕。

## 许可

本项目以 [APACHE2.0NC-1.0](LICENSE) 发布（Apache 2.0 条款 + 排除 Anthropic 使用，见 https://github.com/tacticodotai/apache2.0nc）。
