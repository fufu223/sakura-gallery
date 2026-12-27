# 映集 · V009 关键子系统代码级技术协议

> 版本：**V009 · 雅集流光（Atelier Flow）**
> 配套文档：[DESIGN.md](../DESIGN.md) · [V009-PRD.md](V009-PRD.md) · [V009-ARCHITECTURE.md](V009-ARCHITECTURE.md)
> **状态说明（2026-12-27）**：本文按当前源码记录已落地的协议、常量与边界；标注为 **规划 / 未落地** 的段落仅作为后续协议草案，不代表现有实现。行为入口以[业务索引](../.agent/BUSINESS.md)为准。

---

## Spec A · Win11 原生无框窗口、DPI、窗口位置与单实例协议

> 状态：A.1–A.5 **已落地**（`WindowChromeService`、`app.manifest`、`WindowPlacement`）；A.6 **规划未落地**（单实例 / 托盘）。
> 关联需求：`REQ-PLAT-01`、`REQ-PLAT-02`；代码：[WindowChromeService.cs](../src/Core/Platform/WindowChromeService.cs) · [IWindowChromeService.cs](../src/Core/Platform/IWindowChromeService.cs) · [WindowPlacement.cs](../src/Core/Platform/WindowPlacement.cs) · [app.manifest](../src/app.manifest)

### A.1 `WindowChrome` 无框壳体（已落地）

- `AtelierWindow.xaml` 使用 `WindowStyle="SingleBorderWindow"`，不使用 `AllowsTransparency`；`WindowChromeService.Attach(window)` 在代码中设置：
  - `CaptionHeight = 54`、`ResizeBorderThickness = 6`、`GlassFrameThickness = 1`、`CornerRadius = 0`、`UseAeroCaptionButtons = false`；
  - 订阅 `SourceInitialized` 挂接 `HwndSourceHook`，并监听 `LocationChanged` / `SizeChanged` / `StateChanged` / `Closing`。
- 顶栏内的搜索胶囊、状态胶囊、路由按钮与窗控三钮 `WinMinBtn` / `WinMaxBtn` / `WinCloseBtn` 均设 `WindowChrome.IsHitTestVisibleInChrome="True"`。
- `src/app.manifest` 声明 Windows 10/11 兼容、`PerMonitorV2` 与 `longPathAware`，并通过 `<ApplicationManifest>app.manifest</ApplicationManifest>` 接入工程。

### A.2 Snap Layouts（`WM_NCHITTEST = 0x0084`，已落地）

- 钩子将 `lParam` 按带符号 16 位坐标与 `WinMaxBtn` 屏幕矩形比较；命中返回 `HTMAXBUTTON (9)` 并设置 `handled = true`，同时通过 `maxButton.Tag = "nc-hover"` 触发按钮悬停视觉；离开后清除。
- `WM_NCLBUTTONDOWN (0x00A1)` / `WM_NCLBUTTONUP (0x00A2)` 在 `wParam == HTMAXBUTTON` 时由服务自行维护 `maxButtonPressed` 并在抬起时切换 `Normal ↔ Maximized`，避免与 WPF 默认非客户区处理冲突。
- `WM_NCMOUSELEAVE (0x02A2)` 清理悬停态。坐标与 `DpiAwareness` 由系统物理像素提供，不额外混用 DIP 计算。

### A.3 最大化防遮任务栏（`WM_GETMINMAXINFO = 0x0024`，已落地）

- 通过 `MonitorFromWindow(MONITOR_DEFAULTTONEAREST)` 取当前显示器的 `rcMonitor` / `rcWork`：
  - 最小追踪尺寸按当前 DPI 缩放为 `960 × 640` DIP 对应物理像素；
  - `ptMaxPosition = (rcWork.Left - rcMonitor.Left, rcWork.Top - rcMonitor.Top)`，`ptMaxSize = (rcWork.Width, rcWork.Height)`；
  - 查询 `SHAppBarMessage(ABM_GETSTATE)`，若任务栏自动隐藏则按停靠方向内缩 2px，确保鼠标仍可唤出任务栏。
- 不改变系统普通窗口还原尺寸；保存逻辑使用正常态 `RestoreBounds`。

### A.4 DWM 圆角、沉浸暗色标题栏与 Mica 能力（能力已落地，Mica 未启用）

| 属性 | 常量 | 取值 | 系统守卫 |
| --- | --- | --- | --- |
| `DWMWA_USE_IMMERSIVE_DARK_MODE` | `20` | 晴空 `0` / 星夜 `1` | Build `>= 19041` |
| `DWMWA_WINDOW_CORNER_PREFERENCE` | `33` | 圆角 `DWMWCP_ROUND = 2` | Build `>= 22000` |
| `DWMWA_SYSTEMBACKDROP_TYPE` | `38` | `DWMSBT_NONE = 1` / `DWMSBT_MAINWINDOW = 2`（Mica） | Build `>= 22621` |

- 当前 `AtelierWindow.ApplyTheme` 调用 `windowChrome.ApplyBackdrop(light, useMica: false)`，即只启用圆角与深浅标题栏，不启用 Mica；服务已有 `useMica:true` 分支供未来设置中心开关使用。
- `DllNotFoundException` / `EntryPointNotFoundException` 时记录日志并回退纯实色 `CanvasBg`。

### A.5 窗口位置持久化与多屏安全钳制（已落地）

- `atelier.json` 可选节点 `WindowPlacement { Left, Top, Width, Height, IsMaximized }`；仅在正常态记录 `Left/Top/Width/Height`，最大化时只更新 `IsMaximized`。
- 启动恢复时（且未用 `--width` / `--height` 覆盖）枚举显示器工作区与保存矩形求交；最大可见交集面积 `< 240 × 120` DIP 时回退主屏居中并钳制宽高，避免副屏拔出后窗口丢失。
- 窗口关闭时 `SavePlacement` 写回 store，退出前不再依赖 `RestoreBounds` 丢失数据。

### A.6 单实例与系统托盘（规划未落地）

- 规划草案：以规范化 `PRISMSHELF_DATA` 路径 SHA-256 前 12 位为隔离键，使用 `Local\PrismShelf_SingleInstance_<key>` 命名互斥量与同名派生管道；二次启动转发 `--dir` 等参数后退出，首实例从管道唤醒主窗。
- 规划托盘：`H.NotifyIcon.Wpf` 提供显示 / 播停 / 上下曲 / 退出与关闭到托盘。**当前未接入**，关闭主窗即退出进程；不得将单实例或托盘行为写入用户文档冒充现状。

---

## Spec B · 原声 `NAudio` 单混音图与 Windows SMTC 协议

> 状态：**已落地**（`REQ-BGM-01/02/03`）。音频引擎位于 `src/Features/Audio/Engine/`，播控器为 `AudioPlaybackController`。DSP 部分协议细节（桌面歌词、LRCLIB、自定义歌单等）未落地，见 PRD。

### B.1 单音频图拓扑（48kHz / 2ch / IEEE Float）

```mermaid
flowchart LR
  Cur["currentReader（WDL 重采样 / 下混 48k 2ch）"] --> GQ["GaplessQueueSampleProvider"]
  Nxt["nextReader（预加载 48k 2ch）"] --> GQ
  GQ --> RG["ReplayGainSampleProvider"]
  RG --> EQ["Equalizer10BandSampleProvider"]
  EQ --> LV["LogVolumeSampleProvider + 50ms 淡入淡出"]
  LV --> MX["MixingSampleProvider（48kHz IEEE Float）"]
  A["AmbientMixerProvider × 6（12.0s Hann 闭环缓冲）"] --> MX
  MX --> LIM["SoftClipLimiterSampleProvider"]
  LIM --> OUT["WasapiOut（Shared / Exclusive；失败降级虚拟时钟）"]
```

- 格式常量：`GaplessQueueSampleProvider.TargetSampleRate = 48000`、`TargetChannels = 2`、`WaveFormat.CreateIeeeFloatWaveFormat`。
- 解码入口：`.ogg` 使用 `NAudio.Vorbis.VorbisWaveReader`，其余（FLAC / WAV / MP3 / M4A / AAC / ALAC / WMA / AIFF）经 `AudioFileReader` / `MediaFoundationReader`；采样率不同用 `WdlResamplingSampleProvider` 重采样，单声道经 `DownmixToStereoProvider` 下混到立体声。
- 预处理：`ReplayGainSampleProvider` → `Equalizer10BandSampleProvider` → `LogVolumeSampleProvider` 接入同一 `MixingSampleProvider`；`AmbientMixerProvider` 作为第二输入并行接入。
- 输出：`NAudioEngine` 维护 `WasapiOut`；枚举播放设备用 `MMDeviceEnumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active)`；独占失败或无声卡时自动回退共享 / 虚拟时钟，不中断界面状态同步。
- 偏好字段（`atelier.json` 的 `Audio`）：`Directory`、`Volume`、`Muted`、`PlayMode`、`FavoritePaths`、`LastTrackPath`、`LastPositionSeconds`、`OutputDeviceId`、`WasapiExclusive`、`CrossfadeSeconds`、`ReplayGainEnabled`、`EqEnabled`、`EqBands`、`AmbientChannels`。

### B.2 Gapless、Crossfade 与 50ms 微淡出

- `GaplessQueueSampleProvider.CrossfadeSeconds` 被限制在 `[0, 8]` 秒；当当前轨剩余帧 ≤ `max(5.0s, crossfade + 3.0s) * 48000` 时在后台线程预加载下一轨。
- `CrossfadeSeconds <= 0.05` 时走无缝衔接：当前轨 EOF 后立即从 `nextReader` 读满请求余量，不引入静默采样；`> 0.05` 时在尾段按等功率曲线 `gainOut = cos(t·π/2)`、`gainIn = sin(t·π/2)` 混合当前轨与下一轨，并在线程安全点交换当前轨与通知。
- 无下一轨、解码异常或读取失败时返回静音并投递结束事件；音频回调内不做磁盘 I/O。
- 播停淡出：`LogVolumeSampleProvider` 的 `RampFrames = 2400`（50ms @ 48kHz），以 `RampStep = 1/2400` 线性斜坡淡入 / 淡出；输出音量映射为 `Pow(volume01, 2.5) * fadeFactor`（静音或未开门时为 0）。
- 软削波：`SoftClipLimiterSampleProvider` 阈值 `0.92`、余量 `0.08`，在限制器内平滑压缩峰值。

### B.3 10 段参量 EQ 与 ReplayGain

- 中心频率固定：`31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 Hz`；`Q = 1.4f`；每段 `BiQuadFilter.PeakingEQ`，左右声道独立滤波器组；单段增益钳制在 `[-12, +12] dB`。
- `ReplayGainSampleProvider.SetTrackGain(gainDb, peak)`：未带标签或非法值时线性增益回退 `1.0f`；带标签时 `gain = 10^(gainDb/20)`，若 `peak > 0` 再取 `min(gain, 1/peak)` 防削波。
- 元数据来自 `AudioMetadataReader`（`ATL.NET` + WAV `LIST/INFO` 补充）：`ReplayGainTrackDb`、`ReplayGainTrackPeak`、多碟 `DiscNumber`、`TrackNumber`、封面、内嵌歌词与同名 `.lrc`。

### B.4 6 路氛围白噪音与定时休眠

- `AmbientMixerProvider` 为每路通道在内存合成 `12.0s`（`576,000` 帧 @ 48kHz 立体声）缓冲：先构造 `12.5s` 原始数据（含 Hann 窗），取尾部 `0.5s` 与头部交叉叠接后截断，得到首尾连续的闭合循环，不写临时 WAV。
- 每帧增益以 `GainSmoothAlpha = 0.002f` 向目标逼近（降低拉链噪声）；通道状态包含 `Enabled`、`Volume`（0–100），实际增益叠加全局 `fadeFactor`。
- `PauseAll()` 将全部通道 `Enabled = false` 并归零目标增益，触发 `StateChanged` 使 UI 开关同步复位；定时休眠到期前以 `fadeFactor` 平滑淡出，结束后暂停原声并触发状态更新。
- `AudioPlaybackController` 支持 `PlayMode`（Loop / Single / Shuffle）、A-B 区间循环（`LoopA` / `LoopB`）、定时休眠（15 / 30 / 60 分钟或本曲结束）与 `LastPositionSeconds` 断点恢复（默认暂停待播，由用户继续播放）。

### B.5 Windows SMTC 与任务栏

- 工程 `TargetFramework = net8.0-windows10.0.19041.0`，以原生 WinRT 类型接入系统媒体控件。
- [SmtcBridge.cs](../src/Features/Audio/Engine/SmtcBridge.cs) 通过 `combase.dll` 的 `RoGetActivationFactory("Windows.Media.SystemMediaTransportControls")` 取得激活工厂，调用 `ISystemMediaTransportControlsInterop::GetForWindow` 取得绑定到主窗 HWND 的 `SystemMediaTransportControls`；启用 `IsEnabled / IsPlayEnabled / IsPauseEnabled / IsNextEnabled / IsPreviousEnabled / IsStopEnabled`。
- 事件转发：`ButtonPressed` 与 `PlaybackPositionChangeRequested` 经 `Dispatcher` 回主线程执行播放 / 暂停 / 上下曲 / 跳转；`SmtcBridge` 同步元数据（歌名 / 歌手 / 专辑 / 封面流）与播放时间线（每秒更新）。初始化失败时记录警告并保持无系统媒体键模式。
- 任务栏：`AtelierWindow.xaml` 的 `<TaskbarItemInfo.ThumbButtonInfos>` 提供上一首、播放 / 暂停、下一首三个 `ThumbButtonInfo`，由 `AtelierWindow.Bgm.cs` 绑定至 `BgmShelfView` 公开命令并用 `thumbPlayIcon` / `thumbPauseIcon` 更新图标。

---

## Spec C · 轻小说内置阅读器（当前原生 WPF 流式实现）

> 状态：**已落地**的是原生 WPF 阅读器（`REQ-NOV-01/02/05` 的部分）。PRD 中的 `foliate-js` / WebView2 宿主、注音 / 双栏 / 竖排、批注 / 书签 / 全文检索、TTS、字体族 / 页宽 / 剩余时间均为 **规划未落地**。

### C.1 解析与流式章节

- `EpubBook.OpenForReader`（`src/Features/Reading/EpubBook.cs`）读取 EPUB 容器、OPF 与 Spine，只解析目录章节标题，不整本解压；缺失或不支持的书脊条目在阅读时跳过。
- `EpubReaderChapter.ReadReaderChapter`（`src/Features/Reading/EpubReaderChapter.cs`）按章读取 XHTML，单章 XHTML 上限 `32 MiB`；文本行截断上限 `768` 字符，段落 / 插画按顺序生成 `EpubReaderRow`。大量正文写入 `%TEMP%\prismshelf-reader-*.tmp` 临时文件，读取行时按偏移读取；阅读器切换书籍或卸载时 `Dispose` 清理。
- 阅读器先显示已解析的首批行，再在后台补齐本章其余行；插画按需读取并复用显示槽位。
- 本地 EPUB 与链接导入：`NativeNovelImport` 以 `requireIllustrated: false` 校验（`requireCompleteSpine` 仅在强校验时启用），允许纯文字 / 无封面但必须有可读章节；下载 / 复制游标在取消或失败时不发布到托管目录；托管文件按内容 SHA-256 命名去重。

### C.2 设置、外观与进度持久化

- `NovelReaderSettings(FontSize = 18, LineHeight = 34, FocusMode = false, NightMode = false, PaperTheme = null)`；面板滑块范围：字号 `15–24`，行距 `28–46`；行高计算取 `max(FontSize * 1.55, LineSpacing)`（见 `NovelReaderView.ApplyTypography`）。
- 三套纸色 `paper / sage / night` 由 `ApplyReaderTheme` 写入阅读器级资源，色值见 [DESIGN.md](../DESIGN.md) 2.3；`PaperTheme == null` 时按旧 `NightMode ? "night" : "paper"` 兼容，每次切换调用 `saveSettings` 写回 `atelier.json` 的 `NovelSettings`。
- `NovelReadingPosition(Chapter, ScrollFraction, AnchorRow, RowFraction)` 通过主窗回调写入 `NovelChapters` / `NovelPositions`（键优先 `sha256:<hash>`，兼容旧路径）；单屏可读短章 `fraction = 1.0`，恢复时优先按 `AnchorRow` 定位再叠加 `RowFraction`。
- 键盘与交互：目录 `ListBox`、上一章 / 下一章按钮与左右键切章（由阅读器处理）、专注模式、插画放大灯箱（`AtelierNovelZoom` / `AtelierNovelCloseZoom`）、返回书海。`Esc` 由窗口级关闭栈派发（先关闭放大，再关闭面板 / 返回）。AutomationId 清单见 [DESIGN.md](../DESIGN.md) 0.3。

### C.3 规划接口（未落地，勿引用为现状）

- 计划中曾规划 `src/Assets/Reader/foliate-js/`、`reader-host.html/js`、`INovelReaderBackend`、双向 `postMessage` 协议（`open` / `setTheme` / `setTypography` / `setLayout` / `search` / `setAnnotations`）与 WebView2 阅读器宿主；当前仓库**不存在**这些目录、接口与 `NovelReaderSearchBox` / `NovelReaderAnnotationsTab` / `NovelReaderBookmarksTab` / `NovelReaderTtsBtn` 等 AutomationId。后续若落地，必须另立任务并保留现有 17 项阅读器回归 ID 的映射。

---

## Spec D · 番剧安全代理、弹弹play、源站解析与放映室

> 状态：D.1 安全代理 **已落地**；D.2 弹弹play 两步匹配与 Canvas 弹幕 **已落地**；D.3 逐源竞速与首条匹配直链起播 **已落地**；D.4 放映室壳页与 WebView2 **已落地**；`libmpv` / OAuth2 **规划未落地**。
> 关联需求：`REQ-ANI-01/02/03/07`；代码：[AnimeProxyServer.cs](../src/Features/Anime/AnimeProxyServer.cs) · [DandanPlayClient.cs](../src/Features/Anime/DandanPlayClient.cs) · [AnimeSourceEngine.cs](../src/Features/Anime/AnimeSourceEngine.cs) · [AnimePlayerView.xaml.cs](../src/Features/Anime/AnimePlayerView.xaml.cs) · [player.js](../src/Assets/Player/player.js) · [player.html](../src/Assets/Player/player.html)

### D.1 安全流式代理（已落地）

- 本地播放器源固定为 `PlayerOrigin = https://player.local`，仅拦截 `/hls-proxy?url=` 与 `/media-proxy?url=`，由 `AnimeProxyServer.HandleAsync` 经 `CoreWebView2.WebResourceRequested` 响应。
- **目标校验（每次请求与每跳重定向）**：
  - `ValidatePublicHttpUriAsync` 仅接受 `http` / `https`，解析主机（域名经 DNS，防解析为空），拒绝回环（`127/8`、`::1`）、私网（`10/8`、`172.16/12`、`192.168/16`、`fc00::/7`）、链路本地（`169.254/16`、`fe80::/10`）等地址，返回 `403 Forbidden`；
  - 关闭 `SocketsHttpHandler.AllowAutoRedirect`，最多手工跟随 `5` 跳并逐跳复检；协议不合法 / 私网目标直接拒绝，无法连接返回 `502`。
- **流式与 Range**：
  - `HttpCompletionOption.ResponseHeadersRead` 发起上游请求，响应体以流式（`ResponseOwningStream`）交给 WebView2，不用整文件字节数组；单块上限 `MaxChunkBytes = 4 MiB`；
  - `/media-proxy` 的 `Range` 请求被规范化为 `bytes=start-end` 且区间不超过 `4 MiB`，缺省 `Range` 时也按 `bytes=0-4194303` 请求；透传上游 `Content-Type`、`Content-Length`、`Content-Range` 与 `Accept-Ranges: bytes`，保留上游状态码（如 `206`）；
  - `/hls-proxy` 对 `.m3u8` 或 `mpegurl` 响应限量读取（≤ `2 MiB`）并把清单内 URI / `URI="..."` 改写为经 `/hls-proxy?url=` 访问。
- **CORS 与头**：响应统一 `Access-Control-Allow-Origin: https://player.local`、`Access-Control-Expose-Headers: Content-Range, Content-Length, Accept-Ranges`、`Accept-Ranges: bytes`；仅按白名单透传规则源的 `Referer`、`Origin`、`User-Agent`（`AllowedForwardHeaders`）。
- **WebView2 沙箱**：`AnimePlayerView` 创建环境时添加 `--autoplay-policy=no-user-gesture-required`，订阅 `NewWindowRequested` 直接 `Handled = true`，`NavigationStarting` 拒绝离开 `https://player.local` 的顶层导航；`player.local` 通过 `SetVirtualHostNameToFolderMapping(..., Allow)` 指向播放器静态目录；`player.html` 中 `<iframe id="web">` 声明 `sandbox="allow-scripts allow-same-origin allow-forms"`。
- **DOM 渲染安全**：`player.js` 的 `renderQualityMenu()` 等全部使用 `document.createElement` / `textContent`，不把远程返回的清晰度 `label` 等字符串拼入 `innerHTML`。

### D.2 弹弹play 两步匹配与弹幕渲染（已落地）

- `DandanPlayClient.FetchDanmakuAsync`：先 `GET {baseUrl}/api/v2/search/episodes?anime={title}&episode={ep}`，按标题相似度与集号选择 `episodeId`；无匹配返回空列表；再 `GET {baseUrl}/api/v2/comment/{episodeId}?withRelated=true`，最多取 `1200` 条。离线 / 模拟环境保留旧 `comment/search` 端点回退（`FetchLegacyMockAsync`）。
- 凭据来自 `atelier.json` 的 `Anime.DanmakuApiBase` / `DanmakuAppId` / `DanmakuAppSecret`（可留空使用默认 / 免密通道）；填写 `AppId + AppSecret` 时请求附加 `X-AppId`、`X-Timestamp`（Unix 秒）与 `X-Signature = Base64(SHA256(appId + timestamp + requestPath + appSecret))`。
- 每条弹幕解析 `p` 字段 `time,mode,colorDecimal,...`：`mode` 1 滚动 / 4 底部固定 / 5 顶部固定；`colorDecimal` 按 `& 0xFFFFFF` 转 `#RRGGBB`；显式 `color` 字符串优先。
- 渲染：`player.js` 使用全屏 `dmCanvas`，按 `dmFontSize` 与 `dmAreaPct` 动态计算轨道，固定弹幕上下各最多 6 轨；每条弹幕携带 `trackFreeAtMs`，仅选择已空闲轨道，滚动弹幕额外按文本宽度与速度计算安全间隔；`seeked` 时清空在屏条目并二分重置游标后重建当前时间窗队列。弹幕开关 / 字号 / 不透明度（`dmAlpha`）/ 区域可调，`Anime.DanmakuEnabled` 持久化。

### D.3 源站解析、默认源与测速（已落地）

- `AnimeSourceEngine.CreateDefaultOpenSources()` 返回 8 个预置开源规则源（`kazumi-giri`、`kazumi-cyfz`、`maccms-modu`、`maccms-ffzy`、`maccms-hongniu`、`maccms-jinying`、`maccms-taopian`、`maccms-1080zy`）。`AnimeShelfView.Initialize` 在 `DefaultSourcesVersion < 2` 且未覆盖测试 API 基址时增量补齐。V3 迁移另对旧存档去重、停用已知失效默认源，不补回 V2 用户删除的源，写回 `Anime.Sources` / `DefaultSourcesVersion`。
- 订阅：`AnimeSourceEngine.SubscribeFromUrlAsync` 支持粘贴 MacCMS JSON API、单条 Kazumi 规则 JSON，或 Predidit/KazumiRules 的 `index.json` 索引（批量拉取有效规则）；`AnimeSourceEngine.PingAllAsync` 复测该源命中过的集数或目录样本，未收录不记失败。只有旧版 `searchURL` 的规则可订阅，但不把搜索页当作具体集数。
- 解析：MacCMS 按 `?ac=detail&wd={keyword}` 搜索并解析播放地址；Kazumi 按规则 JSON 中的 `searchApiConfig` / `chapterApiConfig`（API v9/v10 模式）解析搜索、详情与播放线路；`ResolveEpisodeLinesStreamAsync` 通过 Channel 按完成顺序交付，单源全流程 6 秒，整批含排队 12 秒。匹配完整标题与目标集数，首条合格直链随壳页就绪派发，网页最后兜底；源站失败暂时降级，用户取消不记失败。
- `AnimePlayerView.Session.cs` 分离播放会话与线路代次，切源取消旧代理请求及已交付的流；等候首帧每次至多 8 秒，自动切换最多 3 次，首次加载起共 20 秒。仅实际起播的原生线路可在内存中复用 3 分钟。
- `AnimeJsonCache` 读取过期快照时后台合并刷新；连接 3 秒，日历及分集总预算 8 秒。检索分页共用 15 秒预算，首轮 20 条请求超过 6 秒后分两段各取至多 10 条，合并后再替换缓存。缺失标题或编号的记录跳过，按原始行数推进偏移。后台刷新失败不阻断翻页，重试只更新受影响的页。短时 429/503 按 `Retry-After` 等待后重试一次，要求等待超过 5 秒则不自动重试。`Anime.Network` 在规则源抽屉切换系统、直连、HTTP 或 SOCKS5；显式代理默认用于目录、图片、弹幕和规则下载，源站与媒体分别选择。网页 iframe 不走该连接池。

### D.4 WebView2 放映室、消息桥与生命周期（已落地）

- `AnimePlayerView` 首次打开放映室时创建 `CoreWebView2Environment`（`webview2-data/` 位于数据根目录），加载 `https://player.local/player.html`；顶部 HUD 与右侧选集 / 切换资源面板位于 WPF 层，不依赖 WebView2 DOM。
- 播放器消息（JS ↔ C# 以 JSON `postMessage`）：JS 上报 `ready`、`loading`、`playing`、`webReady`（仅网页载入）、`meta`、`progress`、`ended`、`error`、`snapshot` / `snapshotFailed`，以及用户操作事件 `toggleFullscreen`、`exitFullscreen`、`nextEpisode`、`switchLine`、`speedChanged`、`upscaleChanged`、`aspectChanged`、`danmakuChanged`；C# 下发 `load`（`loadId` / `forceMediaProxy` / `url` / `isWebPage` / `resumeAt` / `speed` / `danmaku` / `upscale` / `aspect`）、`stop`、`pause`、`toggle`、`seek`、`skip`、`lines`、`danmaku`、`danmakuToggle`、`speed`、`upscale`、`aspect`、`snapshot`、`toast` 等命令，各字段见 `player.js` 消息处理。
- `player.js` 对 MP4 优先使用原生 `<video>`，失败时回退 `/media-proxy`，指定媒体代理或强制直连时直接经宿主转发；HLS 经 `hls.js`（离线 `hls.min.js`）加载，清晰度菜单由 `hls.levels` 动态生成并用 `createElement` 渲染；WebGL2 超分档位 `off / cas / anime_balanced / anime_ultra`，画布尺寸限制在舞台像素与 `devicePixelRatio` 计算范围内（最高 3840 宽）；画面比例 `contain / cover / 16:9 / 4:3`；长按 `→` 320ms 触发临时 2× 快进并在松开后恢复 `userSpeed`。
- 页面快捷键：`Space` 播停、`←/→` 后退 / 前进 5s、`Shift+←/→` 15s、`↑/↓` 音量、长按 `→` 2×、`S` 截图、`F` 切换影院全屏、`D` 弹幕开关、`N` 下一集、`Esc` 退出全屏。
- 生命周期：打开源站抽屉或主窗收藏抽屉时 `SetOverlaySuspended(true)` 隐藏 WebView2 宿主并显示提示，保留播放实例；`PauseAndSaveForRouteSwitch` 在切离番剧路由时暂停并保存断点；`AnimeShelfView` 的 `idleReclaimTimer`（5 分钟）触发 `ReclaimWebViewIfIdle` 释放进程。
- 偏好与截图：`Anime` 节点保存规则源、追番、`WatchHistory`、弹幕 / 倍速 / 超分 / 画面比例 / 跳过 OP / 播放源偏好与弹幕 API 配置；截图 `SaveSnapshotFromMessage` 将 PNG 写入 `GetAnimeSnapshotsDirectory()`（隔离模式在 `PRISMSHELF_DATA\anime-snapshots`，日常在 `图片\映集截图`）。

### D.5 规划：`libmpv` 双后端与 Bangumi OAuth2（未落地）

- 规划中的 `IAnimePlaybackBackend` / `LibMpvBackend`（原生硬解 10-bit HEVC、ASS/SSA 字幕、Anime4K 着色器、无 WebView2 Airspace 遮挡）当前**不存在**；`libmpv` 相关 NuGet 未引入，当前所有直链与网页源均经 WebView2 播放。
- 规划中的 Bangumi OAuth2（本地回环回调、DPAPI 加密 Token 存入 `prism.db`、追番 / 进度双向同步与启动 `+N` 角标）当前**不存在**；`AnimeShelfView` 不发起 OAuth 流程，也没有 `AnimeDetailView` / `AnimePipBtn` 等对应 UI。

---

## Spec E · V009 设计图档迁档协议（已完成）

> 关联任务：`T1.7`；校验脚本：[packages.ps1](../.agent/tools/packages.ps1)。当前仓库已处于迁档完成态：`design/versions/` 下仅有 `V009-atelier-flow/`，`verify/evidence/` 子目录同名，旧 `V008-atelier-cel` 已从本分支移除。

`packages.ps1` 校验的仓库级不变量：
1. `design/versions/` 下有且仅有 1 个版本目录；
2. `verify/evidence/` 下所有子目录名与该版本目录名完全一致；
3. 版本目录下 `manifest.tsv` 表头严格为 `path\tsha256\tbytes\twidth\theight`（UTF-8 无 BOM），逐图校验 SHA-256、字节数与像素尺寸；版本 `README.md` 必须包含指向每张主图的相对链接。

后续版本迁档步骤（供下一版沿用）：收集新版实机截图 → 新建版本目录并按 `PNN-slug/rNN/screen.png` 落位唯一主图 → 生成 `manifest.tsv` 与版本 `README.md` → 更新 `design/README.md`、根 `README.md`、`DESIGN.md` 头部链接 → 删除旧版本目录与旧证据 → 运行 `packages.ps1 -RequireOutputs` 与 `test-packages.ps1` 校验退出码均为 `0`。
