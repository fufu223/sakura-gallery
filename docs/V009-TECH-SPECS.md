# 映集 · V009 关键子系统代码级技术协议

> 版本：**V009 · 雅集流光（Atelier Flow）**  
> 配套文档：[DESIGN.md](../DESIGN.md) · [V009-PRD.md](V009-PRD.md) · [V009-ARCHITECTURE.md](V009-ARCHITECTURE.md)  
> 定位：为高复杂度跨系统能力提供可直接照着编码的协议、常量、数据结构与兼容红线，消除 DeepSeek 开发过程中的猜想与返工。  
> **路径约定**：本文档中尚未创建的源码与资源路径统一使用反引号标示（如 `` `src/Core/...` ``），仅对当前仓库已存在文件使用 Markdown 链接。

---

## Spec A · Win11 原生无框窗口、PerMonitorV2 DPI、单实例与托盘协议

> 对应任务：`T1.1`、`T3.1` · 关联需求：`REQ-PLAT-01`、`REQ-PLAT-02`

### A.1 `WindowChrome` 无框壳体改造

- 移除主窗口 `AllowsTransparency="True"` 与 `WindowStyle="None"`（消除 `WS_EX_LAYERED` 对硬件合成、WebView2、DWM 圆角阴影及 Snap Layouts 的阻断）。
- 主窗口配置：
  - `WindowStyle="SingleBorderWindow"`
  - `<WindowChrome CaptionHeight="54" ResizeBorderThickness="6" GlassFrameThickness="1" CornerRadius="0" UseAeroCaptionButtons="False"/>`
  - 所有位于顶部 `54px` 区域的交互控件（路由槽、状态胶囊、搜索框、窗控三钮 `WinMinBtn` / `WinMaxBtn` / `WinCloseBtn`）显式设置 `WindowChrome.IsHitTestVisibleInChrome="True"`。
- 最小化、关闭与拖动仍由 WPF 原生或标题栏空域负责；最大化按钮按 A.2 交给 Win32 `WM_NCHITTEST`。

### A.2 Windows 11 Snap Layouts（`WM_NCHITTEST = 0x0084`）

在 `src/Core/Platform/WindowChromeService.cs` 的 `HwndSourceHook` 中处理：

```csharp
private const int WM_NCHITTEST = 0x0084;
private const int WM_NCLBUTTONDOWN = 0x00A1;
private const int WM_NCLBUTTONUP = 0x00A2;
private const int HTMAXBUTTON = 9;
private const int HTCLIENT = 1;

// 将 lParam（带符号 16 位屏幕物理坐标，避免多屏负坐标溢出）与 WinMaxBtn 屏幕矩形比对
private IntPtr HandleNcHitTest(IntPtr lParam, ref bool handled)
{
    int x = unchecked((short)(lParam.ToInt64() & 0xFFFF));
    int y = unchecked((short)((lParam.ToInt64() >> 16) & 0xFFFF));
    var screenPt = new System.Windows.Point(x, y);

    if (IsPointOverElement(maxButton, screenPt))
    {
        maxButtonHovered = true;
        handled = true;
        return new IntPtr(HTMAXBUTTON); // 触发 Win11 原生 Snap Layouts 浮层
    }

    maxButtonHovered = false;
    return IntPtr.Zero;
}
```

- `WM_NCLBUTTONDOWN`（`wParam == HTMAXBUTTON`）时设置 `handled = true` 并记录按下标记，避免 WPF 与非客户区默认处理竞争导致按钮失效。
- `WM_NCLBUTTONUP`（`wParam == HTMAXBUTTON`）且此前已按下时，切换 `window.WindowState`（`Normal` ↔ `Maximized`）并设 `handled = true`。
- 按 `VisualTree` 悬停触发视觉反馈：因 `HTMAXBUTTON` 下 WPF 不再自动触发 `IsMouseOver`，须在 `WM_NCHITTEST` 与 `WM_NCMOUSELEAVE (0x02A2)` 同步切换 `maxButton.Tag = "nc-hover"` / `null`。

### A.3 最大化防遮任务栏（`WM_GETMINMAXINFO = 0x0024`）

```csharp
private const int WM_GETMINMAXINFO = 0x0024;
private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
private const uint ABM_GETSTATE = 0x00000004;
private const int ABS_AUTOHIDE = 0x00000001;

// 根据 MonitorFromWindow 获取当前显示器 rcWork 与 rcMonitor（均为物理像素）
// mmi.ptMaxPosition = (rcWork.Left - rcMonitor.Left, rcWork.Top - rcMonitor.Top)
// mmi.ptMaxSize = (rcWork.Width, rcWork.Height)
// mmi.ptMinTrackSize = ((int)Math.Round(960 * dpiScaleX), (int)Math.Round(640 * dpiScaleY))
// 若 SHAppBarMessage(ABM_GETSTATE) 返回包含 ABS_AUTOHIDE，则按任务栏停靠边将 ptMaxSize/ptMaxPosition 内缩 2px，确保鼠标可唤出自动隐藏任务栏。
```

### A.4 DWM 圆角、沉浸暗黑标题栏与可选 Mica

| 属性名 | 常量值 | 取值说明 | 系统版本守卫 |
| --- | --- | --- | --- |
| `DWMWA_USE_IMMERSIVE_DARK_MODE` | `20` | `0` 晴空 / `1` 星夜 | Windows 10 Build `>= 19041` |
| `DWMWA_WINDOW_CORNER_PREFERENCE` | `33` | `DWMWCP_ROUND = 2`（最大化时由 DWM 自动归零） | Windows 11 Build `>= 22000` |
| `DWMWA_SYSTEMBACKDROP_TYPE` | `38` | `DWMSBT_NONE = 1` / `DWMSBT_MAINWINDOW = 2`（Mica）/ `DWMSBT_TABBEDWINDOW = 4`（Mica Alt） | Windows 11 Build `>= 22621` |

- 仅当 `useMica == true` 且 Build `>= 22621` 时开启 `DWMSBT_MAINWINDOW`；否则回退纯实色 `CanvasBg`，绝不抛异常。
- 开启 Mica 时，窗口背景仅在壳体留白层设为半透明（或 `Transparent`），内容卡片仍维持实色 `CardBg` 以保高可读性。

### A.5 `src/app.manifest` 完整 XML 模板

```xml
<?xml version="1.0" encoding="utf-8"?>
<assembly manifestVersion="1.0" xmlns="urn:schemas-microsoft-com:asm.v1">
  <assemblyIdentity version="5.0.0.0" name="PrismShelf.app"/>
  <compatibility xmlns="urn:schemas-microsoft-com:compatibility.v1">
    <application>
      <!-- Windows 10 / 11 -->
      <supportedOS Id="{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}" />
    </application>
  </compatibility>
  <application xmlns="urn:schemas-microsoft-com:asm.v3">
    <windowsSettings>
      <dpiAware xmlns="http://schemas.microsoft.com/SMI/2005/WindowsSettings">true/pm</dpiAware>
      <dpiAwareness xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">PerMonitorV2</dpiAwareness>
      <longPathAware xmlns="http://schemas.microsoft.com/SMI/2016/WindowsSettings">true</longPathAware>
    </windowsSettings>
  </application>
</assembly>
```

在 `src/PrismShelf.csproj` 的 `<PropertyGroup>` 中追加：

```xml
<ApplicationManifest>app.manifest</ApplicationManifest>
```

### A.6 窗口位置持久化与多屏安全钳制

在 `atelier.json` 追加向后兼容可选节点：

```json
"WindowPlacement": {
  "Left": 120.0,
  "Top": 80.0,
  "Width": 1360.0,
  "Height": 860.0,
  "IsMaximized": false
}
```

- **恢复校验**：枚举全部活跃显示器工作区（`Screen.AllScreens` 或 Win32 `EnumDisplayMonitors`），与保存的窗口矩形求交集；若**最大可见交集面积 `< 240 × 120` DIP**（如副屏已拔出），则保留合法宽高（钳制不超过主屏工作区）并回退至主屏居中 `CenterScreen`。
- **保存时机**：在 `WindowState == Normal` 时持续记录 `Left/Top/Width/Height`；`Maximized` 状态下仅置 `IsMaximized = true`，不覆盖还原时的正常尺寸。

### A.7 单实例守护与参数唤醒协议（`T3.1`）

- **隔离键规则**：取 `PRISMSHELF_DATA`（为空则取默认 `%LOCALAPPDATA%\PrismShelf`）的规范化小写路径，计算 SHA-256 前 12 位 hex 作为 `<key>`。**这样自动化隔离回归可多实例并发而不互相拦截**。
  - `Mutex` 名：`Local\PrismShelf_SingleInstance_<key>`
  - `NamedPipe` 名：`PrismShelf_Activate_<key>`
- **二次启动流程**：未取得 Mutex 时连接管道，写入一行 UTF-8 JSON `{ "args": ["--dir", "..."] }`（超时 `1500ms`），随后当前进程以退出码 `0` 结束。
- **首实例流程**：后台循环监听管道，收到载荷后 `Dispatcher.BeginInvoke` 恢复最小化/托盘隐藏的主窗并置顶（`Show()` → `WindowState = Normal` → `Activate()`），若含 `--dir` 则触发图库切换。

---

## Spec B · `NAudio` 单图音频管线与 Windows SMTC 协议

> 对应任务：`T2.4`、`T2.5` · 关联需求：`REQ-BGM-01`、`REQ-BGM-02`、`REQ-BGM-03`

### B.1 统一单音频图拓扑（48kHz / 2ch / IEEE Float）

```mermaid
flowchart LR
  Cur["currentReader (WdlResampling 48k/2ch)"] --> GQ["GaplessQueueSampleProvider"]
  Nxt["nextReader (预加载 48k/2ch)"] --> GQ
  GQ --> RG["ReplayGainSampleProvider"]
  RG --> EQ["Equalizer10BandSampleProvider"]
  EQ --> LV["LogVolumeSampleProvider + 50ms Fade"]
  LV --> MX["MixingSampleProvider (48kHz IEEE Float)"]
  A0["AmbientLoop[0..5] (12s 环形缓冲)"] --> MX
  MX --> LIM["SoftClipLimiterSampleProvider"]
  LIM --> OUT["WasapiOut (共享 / 独占)"]
```

- **依赖**：`NAudio`、`NAudio.Vorbis`（MIT），元数据解析用 `z440.atl.core`（`ATL.NET`，MIT）；若后续需原生 Opus 解码可增补 `Concentus`（BSD）。
- **解码统一入口**：
  - `.ogg` → `VorbisWaveReader`；
  - `.wav` / `.mp3` / `.flac` / `.m4a` / `.aac` / `.alac` → `AudioFileReader` / `MediaFoundationReader`；
  - 统一经 `WdlResamplingSampleProvider`（采样率≠48000 时）与 `MonoToStereoSampleProvider`（声道=1 时）规范为 `48000Hz, 2ch, IEEE Float`。
- **设备切换**：通过 `MMDeviceEnumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)` 列出播放设备；切设备或切换共享/独占（`AudioClientShareMode.Shared` / `Exclusive`）时仅重建 `WasapiOut`，无缝保留 `MixingSampleProvider` 与当前播放位置。

### B.2 Gapless 无缝切换、Crossfade 与 `50ms` 微淡出

- **Gapless 状态机**：
  - 当当前轨剩余时间 `<= 5s`（或用户切歌预备时），在后台线程打开下一轨 `nextReader`（加锁保护引用交换）。
  - 在音频回调 `GaplessQueueSampleProvider.Read(float[] buffer, int offset, int count)` 中：
    - 若 `crossfadeSeconds <= 0`：`currentReader` 读出不足请求采样数（到达 EOF）时，立即把剩余槽位用 `nextReader.Read(...)` 填满，实现**零采样间隔无缝切换**；通过无锁队列 / `SynchronizationContext.Post` 通知 UI 线程更新当前曲目与队列索引。
    - 若 `crossfadeSeconds > 0`：在当前轨尾段进入重叠窗时，按等功率余弦曲线淡出旧轨（$\cos(\frac{\pi}{2} t)$）并淡入新轨（$\sin(\frac{\pi}{2} t)$）。
  - 若 `currentReader` 异常或无下一轨，返回静音并投递结束事件，**严禁在音频回调线程抛未捕获异常或执行磁盘 I/O**。
- **播停微淡出（消除 DC Pop）**：
  - 暂停时将 `fadeTarget = 0f`，在 `2400` 帧（`50ms @ 48kHz`）内线性斜坡降至 `0f` 后才置 `isPaused = true` 并停止输出缓冲；恢复播放时从 `0f` 线性升至 `1f`。
- **对数音量曲线**：对外 `0..100` 滑块值映射为线性增益 `gain = v <= 0 ? 0f : (float)Math.Pow(v / 100.0, 2.5)`。

### B.3 10 段 BiQuad EQ 与 ReplayGain

- **10 段峰值滤波器（`BiQuadFilter.PeakingEQ`）**：中心频率固定为 `[31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000] Hz`，`Q = 1.4f`，单段增益范围 `[-12f, +12f] dB`；双声道各维护独立滤波器状态，防止左右串扰。
- **ReplayGain**：通过 `ATL.NET` 读取 `REPLAYGAIN_TRACK_GAIN` / `REPLAYGAIN_TRACK_PEAK`（可选 Album 模式）；防削波计算 `effectiveGain = Math.Min(Math.Pow(10, gainDb / 20.0), peak > 0 ? 1.0 / peak : 1.0)`；未携带标签时默认为 `1.0f`。

### B.4 6 路氛围白噪音无缝环形缓冲

- 每路白噪音在初始化时后台预合成 `12s`（`576,000` 帧）的 `48kHz` 立体声 `float[]` 缓冲（实际生成 `12.5s`）。
- **Hann 窗交叉叠接**：将尾部 `0.5s`（`24,000` 帧）乘以前半下降窗、头部 `0.5s` 乘以后半上升窗相加覆盖至头部，随后**截断抛弃尾部 `0.5s`**，最终得到精确 `12.0s` 闭合循环数组，保证第 `N-1` 帧与第 `0` 帧连续无爆音。
- **增益平滑与状态一致**：调节滑块时以每帧 `alpha = 0.002f` 指数逼近目标增益消除拉链噪声；定时休眠调用 `PauseAll()` 时**同步将全部通道 `Enabled = false`、目标增益归零并触发 `StateChanged`**，杜绝 UI 开关与实际出声不同步。

### B.5 Windows SMTC 桌面端 WinRT Interop

- 工程 `TargetFramework` 须为 `net8.0-windows10.0.19041.0`。
- 通过 COM Interop 接口获取与主窗口 `HWND` 绑定的 `SystemMediaTransportControls`（勿使用 UWP 专属的 `GetForCurrentView()`）：

```csharp
[ComImport]
[Guid("DDB0472D-C911-4A1F-86D9-DC3D71A95F5A")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
private interface ISystemMediaTransportControlsInterop
{
    int GetForWindow(IntPtr window, [In] ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object mediaTransportControl);
}
```

- 启用控制能力：`IsEnabled = true`、`IsPlayEnabled = true`、`IsPauseEnabled = true`、`IsNextEnabled = true`、`IsPreviousEnabled = true`。
- 事件转发：订阅 `ButtonPressed`（`Play` / `Pause` / `Next` / `Previous`）与 `PlaybackPositionChangeRequested`，一律通过 `dispatcher.BeginInvoke` 回到 WPF 主线程操作播放控制器。
- 元数据与封面同步：切歌时设置 `DisplayUpdater.Type = MediaPlaybackType.Music`，写入 `MusicProperties`（`Title`、`Artist`、`AlbumTitle`、`TrackNumber`）；封面流通过 `InMemoryRandomAccessStream` 写入压缩 JPEG 字节后 `RandomAccessStreamReference.CreateFromStream(memStream)` 赋值给 `DisplayUpdater.Thumbnail`，最后调用 `DisplayUpdater.Update()`。
- 进度同步：播放期间每 `1s` 调用一次 `smtc.UpdateTimelineProperties(timeline)`（含 `StartTime`、`EndTime`、`Position`）。

---

## Spec C · WebView2 + `foliate-js` 阅读器桥接协议与 UIA 回归兼容方案

> 对应任务：`T2.6` · 关联需求：`REQ-NOV-04`、`REQ-NOV-05`、`REQ-NOV-06`

### C.1 静态资源布局与流式 EPUB 供应

- 静态目录：`src/Assets/Reader/foliate-js/`（含 MIT `LICENSE` 与必需 ES 模块，在 `.agent/packages.json` 新登记 `RES-007`）、`src/Assets/Reader/reader-host.html`、`src/Assets/Reader/reader-host.js`。
- 虚拟主机映射：调用 `CoreWebView2.SetVirtualHostNameToFolderMapping("reader.local", localReaderAssetsDir, CoreWebView2HostResourceAccessKind.Allow)`。
- **零拷贝流式供书**：拦截 `https://reader.local/book/<sha256>.epub` 的 `WebResourceRequested` 事件：
  - 解析请求头 `Range: bytes=start-end`；
  - 使用该阅读会话持有的只读 `FileStream` 定位并读取所需分块（默认单块上限 `4MB`）；
  - 返回 `206 Partial Content`、`Accept-Ranges: bytes`、`Content-Range: bytes start-end/total`、`Content-Type: application/epub+zip`，50MB 插画 EPUB 零整文件读入内存。
- 安全边界：禁用 `NewWindowRequested` 与顶层导航离开 `https://reader.local/`；关闭开发者右键默认菜单（或仅 Debug 启用）。

### C.2 双向 `postMessage` JSON 协议契约

**Host（C#）→ Web（JS）**

| `type` | `payload` 字段 | 说明 |
| --- | --- | --- |
| `open` | `{ bookUrl, initialCfi, chapterIndex, chapterFraction }` | 打开流式 EPUB 并定位至断点 |
| `goTo` | `{ target }` | 跳转到 CFI、章节索引或 `href` |
| `nextPage` / `prevPage` | `{}` | 翻页 / 切章 |
| `setTheme` | `{ paperTheme, outer, paper, ink, muted, rule, accent, accentSoft }` | 精确同步 [DESIGN.md](../DESIGN.md) 第 2.3 节 `paper / sage / night` 色值 |
| `setTypography` | `{ fontFamily, fontSizePx, lineHeightRatio, textIndentEm, paragraphSpacingPx, maxWidthPx, textAlign }` | 相对倍率行距 `1.3–2.2`，消除大字号死区 |
| `setLayout` | `{ mode: "scrolled" \| "paginated" \| "spread" \| "vertical-rl" }` | 单栏滚动 / 分页 / 双栏跨页 / 日版竖排 |
| `search` | `{ keyword }` | 书内跨章全文检索并高亮 |
| `setAnnotations` | `{ items: [{ id, cfi, kind, color, note }] }` | 渲染书签与多色高亮 |
| `zoomImage` | `{ src }` | 交由宿主原图灯箱放大或页内展示 |

**Web（JS）→ Host（C#）**

| `type` | `payload` 字段 | 说明 |
| --- | --- | --- |
| `ready` | `{}` | 宿主页面初始化就绪，可以发送 `open` |
| `bookLoaded` | `{ title, author, totalChars, toc: [{ label, href, chapterIndex }] }` | 驱动 WPF 原生左侧目录树与章数显示 |
| `relocate` | `{ cfi, chapterIndex, chapterFraction, bookFraction, remainingMinutes, visibleSnippet }` | 更新底栏进度、估算剩余时间、触发防抖存盘与 UIA 文本同步 |
| `selectionChanged` | `{ cfi, text, rect: { x, y, w, h } }` | 弹出 WPF 或页内划词气泡（复制/高亮/笔记/查词） |
| `annotationClick` | `{ id, rect }` | 展开对应高亮的编辑/删除面板 |
| `imageClick` | `{ src, alt }` | 触发 WPF 原生插画放大灯箱 |
| `keyEvent` | `{ key, ctrl, shift }` | 将 `Esc` / `F11` / `Ctrl+F` / `Space` / `←/→` 等统一交回 WPF 快捷键与 7 层 `Esc` 栈 |
| `error` | `{ code, message }` | 记录日志并回退错误态或 `NativeWpfReaderBackend` |

### C.3 UIA 自动化与 `verify-atelier.ps1` 零破坏兼容策略

实测 [verify-atelier.ps1](../verify/verify-atelier.ps1) 依赖以下 **17 个**阅读器 `AutomationId`：

- **继续由 WPF 原生外壳 100% 承载（零变化，14 个）**：  
  `AtelierNovelBack`、`AtelierNovelFocusMode`、`AtelierNovelSettings`、`AtelierNovelFontSize`、`AtelierNovelChapters`、`AtelierNovelChapterCount`、`AtelierNovelIndex`、`AtelierNovelPrevious`、`AtelierNovelNext`、`AtelierNovelSavedProgress`、`AtelierNovelThemeNight`、`AtelierNovelThemePaper`、`AtelierNovelZoom`、`AtelierNovelCloseZoom`。
- **内容区桥接容器（3 个）**：  
  `AtelierNovelReadingScroll`、`AtelierNovelReadingBody`、`AtelierNovelReaderText`。  
  在 `FoliateReaderHost` 上保留轻量级 WPF 无障碍代理（自定义 `AutomationPeer`），将最近一次 `relocate.visibleSnippet` 实时写入 `AtelierNovelReaderText` 的 `Name`，并将 `chapterFraction` 映射到 `AtelierNovelReadingScroll` 的 `ScrollPattern.VerticalScrollPercent`；同时在 `T2.6` 同步为 `verify-atelier.ps1 -NovelOnly` 增补 `<ruby>` 注音渲染、双栏跨页与竖排切换的断言截图。
- **降级兜底**：`INovelReaderBackend` 下保留原有 `NativeWpfReaderBackend`，若检测目标机器未安装 WebView2 Runtime 或 `foliate-js` 初始化失败，自动无缝回退并弹出非阻塞提示。

---

## Spec D · 番剧安全代理、真弹弹play、流式竞速、`libmpv` 双后端与 Bangumi OAuth2

> 对应任务：`T1.4`、`T2.7`、`T3.5` · 关联需求：`REQ-ANI-01`、`REQ-ANI-02`、`REQ-ANI-03`、`REQ-ANI-06`、`REQ-ANI-08`

### D.1 安全流式代理协议（`AnimeProxyServer`）

1. **防 SSRF 校验（每次请求前及重定向后均执行）**：
   - 仅允许 `http` 与 `https` 协议（拒绝 `file://`、`gopher://`、`ftp://` 等）。
   - 解析目标域名 `Dns.GetHostAddressesAsync(uri.Host)`，若任一 IP 命中以下任意范围，立即返回 **`403 Forbidden`**：
     - `IPAddress.IsLoopback(ip)`（`127.0.0.0/8`、`::1`）
     - IPv4 私网与链路本地：`10.0.0.0/8`、`172.16.0.0/12`、`192.168.0.0/16`、`169.254.0.0/16`、`0.0.0.0/8`
     - IPv6 唯一本地与链路本地：`fc00::/7`、`fe80::/10`
   - 禁用 `HttpClientHandler.AllowAutoRedirect`，手工处理 `301/302/307/308`（最多 5 跳）并在每一跳复检目标 IP。
2. **流式 `206 Partial Content` 分块转发（根治大 MP4 内存 OOM）**：
   - 严格使用 `HttpClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct)`，**禁止调用 `ReadAsByteArrayAsync()`**。
   - 若播放器发送开放区间 `Range: bytes=start-`，代理规范化为 `bytes=start-end`，其中 `end = start + 4 * 1024 * 1024 - 1`（单次上限 `4MB`），透传上游 `Content-Range`、`Content-Type` 与 `Accept-Ranges: bytes`。
   - 对非 `Range` 且响应大于 `4MB` 的媒体流使用分块流式 `CopyToAsync`（`64KB` 缓冲）。
3. **Header 透传与 CORS 收敛**：
   - 按白名单透传 `AnimeStreamLine.Headers` 中的 `Referer`、`Origin`、`User-Agent`；
   - 响应头 `Access-Control-Allow-Origin` 严格收敛为 **`https://player.local`**（移除 `*`）；
   - WebView2 拦截 `NewWindowRequested`（`e.Handled = true`）与顶层离开 `https://player.local/` 的导航；`<iframe id="web">` 添加 `sandbox="allow-scripts allow-same-origin allow-forms"`。
4. **防 DOM XSS**：`renderQualityMenu()` 等所有动态 DOM 渲染禁止 `innerHTML` 拼接远程字符串，一律采用 `document.createElement` + `textContent`。

### D.2 真实弹弹play 两步匹配协议（`DandanPlayClient`）

1. **端点流程（废除不存在的 `/api/v2/comment/search`）**：
   - Step 1：`GET {baseUrl}/api/v2/search/episodes?anime={Uri.EscapeDataString(title)}&episode={ep}`
   - 按番剧标题相似度与集号取最高分 `episodeId`（若无匹配返回空列表，不报错打断播放）。
   - Step 2：`GET {baseUrl}/api/v2/comment/{episodeId}?withRelated=true`
2. **鉴权头（可配置）**：
   - 设置中心允许用户选择：使用社区兼容中转基址（免密）或自填弹弹play 官方 `AppId` / `AppSecret`。
   - 配置官方凭据时附加：
     - `X-AppId: <appId>`
     - `X-Timestamp: <unixSeconds>`
     - `X-Signature: Base64(SHA256(appId + timestamp + requestPath + appSecret))`
3. **解析与防重叠轨道**：
   - 每条评论读取 `p` 字符串，按 `,` 分割为 `[timeSec, mode, colorDecimal, userId]`：
     - `mode`：`1` 滚动、`4` 底部固定、`5` 顶部固定；
     - `colorDecimal`：转 `#RRGGBB`（`$"#{intVal & 0xFFFFFF:X6}"`）。
   - 播放器前端改用 **Canvas 固定 12 轨道**（按字体高度与区域比例动态计算轨道数），维护 `trackFreeAtMs[]` 分配无碰撞轨道；监听 `video.onseeked` 清空在屏弹幕并用二分查找重置游标至当前 `currentTime`。

### D.3 源站流式竞速协议

- 并发启动所有已启用规则源（写入 `Channel<AnimeResolvedBatch>`），设置单源单关键词超时 `6s`、整批竞速上限 `12s`。
- 任一源站完成解析且产出有效线路时立即 `channel.Writer.TryWrite(...)`；UI 消费者在**收到第一条有效可播线路时即刻起播**（不再 `Task.WhenAll` 等齐最慢源）。
- 其余源站在后台继续写入并静默追加至右侧「切换资源」面板，同时使用 `Interlocked` 或不可变快照传递延迟测速结果，消除并发数据竞争。

### D.4 `libmpv` 双后端架构（`T3.5`）

- 在 `src/Features/Anime/` 中定义 `IAnimePlaybackBackend` 统一调度：
  - **直链（`HLS` / `MP4` / `MKV`）→ `LibMpvBackend`**（推荐 `Flyleaf` 或 `Mpv.NET`，以 Direct3D SwapChain / `D3DImage` 渲染至 WPF 视觉树）：
    - 彻底消除 WebView2 HWND Airspace 遮挡与 `AnimeProxyServer` CORS 中转；
    - `hwdec=auto-safe`，支持 10-bit HEVC、HDR 色调映射、内封/外挂 ASS/SSA 特效字幕；
    - 内置正版 **Anime4K** GLSL 着色器预设（`glsl-shaders` 按档位切换：`关` / `Anime4K Fast` / `Anime4K HQ`）。
  - **网页内嵌源（`iframe` / 嗅探页）→ `WebView2Backend`**（复用现有 WebView2 安全沙箱）。
- 失败降级：若本机缺少原生 `libmpv` 二进制或初始化失败，自动无感回退 `WebView2Backend` 并在状态栏提示。

### D.5 Bangumi OAuth2 双向同步协议（`T3.5`）

- **授权流**：
  1. 启动本地回环 `HttpListener` 监听 `http://127.0.0.1:<freePort>/bgm-callback`；
  2. 打开系统默认浏览器前往 `https://bgm.tv/oauth/authorize?client_id=<id>&response_type=code&redirect_uri=<callback>&state=<nonce>`；
  3. 校验 `state` 一致后用 `code` 向 `https://bgm.tv/oauth/access_token` 换取 `access_token` 与 `refresh_token`。
- **凭据加密**：Token 通过 Windows DPAPI `ProtectedData.Protect(bytes, entropy, DataProtectionScope.CurrentUser)` 加密后存储至 `prism.db` 的 `kv_meta` 表，严禁明文落盘 `atelier.json`。
- **同步接口**：
  - 追番/改状态：`POST https://api.bgm.tv/v0/users/-/collections/{subject_id}`（`type`: 1=想看, 2=看过, 3=在看）
  - 进度点格子：`PATCH https://api.bgm.tv/v0/users/-/collections/{subject_id}/episodes`
  - 启动拉取追番列表并与本地时间戳合并（本地最新操作优先，支持冲突后手动触发全量同步）。

---

## Spec E · V009 实机设计图档迁档协议

> 对应任务：`T1.7` · 校验脚本：[packages.ps1](../.agent/tools/packages.ps1)

`packages.ps1` 强制校验两项仓库级不变量：
1. `design/versions/` 下必须**有且仅有 1 个**版本目录；
2. `verify/evidence/` 下所有子目录名必须与该版本目录名完全一致；
3. 版本目录下 `manifest.tsv` 表头严格为 `path\tsha256\tbytes\twidth\theight`（UTF-8 无 BOM），逐图校验 SHA-256、字节数与像素尺寸，且版本 `README.md` 必须包含指向每张主图的相对链接。

**迁档标准步骤（在 Sprint 1 `T1.6` 全部验收通过后执行）**：
1. 在桌面环境运行全部 `verify-atelier.ps1` 回归收集最新 V009 实机截图；
2. 创建 `design/versions/V009-atelier-flow/`，按 `P01-exhibition/r01/screen.png` … `P14-anime-player/r01/screen.png`（视需要新增 `P15-settings` 等）落位唯一主图；
3. 自动脚本计算每张图的大写 `SHA256`、`bytes`、`width`、`height` 写入 `manifest.tsv` 并生成 `README.md` 完整图片链接索引；
4. 创建 `verify/evidence/V009-atelier-flow/R001/` 归档回归证据与摘要；
5. 更新 `design/README.md`、`README.md`、[DESIGN.md](../DESIGN.md) 头部链接并删除旧 `design/versions/V008-atelier-cel/` 与 `verify/evidence/V008-atelier-cel/`；
6. 运行 `packages.ps1 -RequireOutputs` 与 `test-packages.ps1`，确认退出码均为 `0`。
