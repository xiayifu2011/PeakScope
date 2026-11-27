# PeakScope · 轻量级实时资源排行

一眼看清「现在最吃资源的 3~5 个进程」，覆盖 **CPU / GPU / 内存 / 磁盘 / 网络 / 电源（估算）** 六项指标，并允许你自由选择显示哪些指标、每个指标看前几个进程。

同类工具通常是 Electron / 浏览器内核，动辄 100+ MB 内存、持续 1~3% CPU。PeakScope 用 .NET Framework 4.8 + GDI 自绘，**单文件 100 KB，实测常驻 0.2~2% CPU（与刷新间隔有关）/ 15~40 MB 内存**，空闲时接近 0。

---

## 快速开始

1. 运行 `PeakScope.exe`（免安装、无需 .NET SDK；Win10 自带 .NET Framework 4.8）。
2. 看数据，按需调整：
   - 顶部 **CPU / GPU / 内存 / 磁盘 / 网络 / 电源** 胶囊：点亮 = 显示该指标，点击关闭 = 隐藏；`+ 指标` 按钮可重新加回。
   - **3 / 4 / 5**：每个指标显示前几名进程。
   - **0.5s / 1s / 2s**：刷新间隔（越慢越省电）。
   - **暂停**：冻结数据（快捷键 `Ctrl+P`）。
3. 右上角按钮：置顶 / 迷你模式 / 最小化 / 关闭。
4. 每张卡片右侧 `?`：解释该指标的统计口径。

## 界面说明

- **顶部概览卡**：六项指标的整机数值 + 最近 60 个采样点的迷你曲线；点击卡片可直接把该指标加入下方排行。
- **排行卡**：每张卡是一个指标，列出占用最高的 3~5 个进程（同名进程自动合并，标注 `×N`），右侧显示精确数值，下方细条快速表达相对大小。
- **智能样式**：依赖 CPU/GPU 的卡片按各自颜色区分；未选中的指标会以「已隐藏 · 点击显示」淡显。

## 快捷键

| 按键 | 作用 |
| --- | --- |
| `Ctrl+P` | 暂停 / 继续采样 |
| `Ctrl+M` | 迷你模式（只保留一个指标卡片） |
| `3` / `4` / `5` | 切换显示前几名 |
| `Esc` | 关闭说明气泡 / 退出迷你模式 |
| 拖拽标题行 | 移动窗口 |

## 指标口径

| 指标 | 口径 |
| --- | --- |
| **CPU** | 进程 CPU 时间增量 ÷ 采样间隔 ÷ 逻辑核心数。100% = 占满全部核心（与任务管理器一致，单线程满负荷约 25%）。 |
| **GPU** | 通过 WMI 性能计数器 `Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine` 读取（每 5 秒在独立低优先级线程刷新一次，避免拖慢主采样），取进程最繁忙引擎的利用率；整机值按引擎类型归一。 |
| **内存** | 进程工作集（Working Set），同名实例合并；整机为物理内存占用。 |
| **磁盘** | 进程读写字节增量（缓存命中也会计入），量级与真实磁盘负载一致。 |
| **网络** | 整机流量来自 `\Network Interface(*)\Bytes Received/Sent/sec`。**以管理员身份运行**时，按 TCP 连接精确统计每个进程的收发字节；标准权限下进程列显示 TCP 连接数表示活跃度。UDP 与极短连接不计入。 |
| **电源** | Windows 不公开每进程实时功耗，此处按 CPU 62%、GPU 28%、内存与磁盘约 10% 加权**估算**，用于发现最耗电的进程，属于相对值。 |

## 轻量是怎么做到的

- 采样只用一次 `NtQuerySystemInformation(SystemProcessInformation)` 取全部进程和 I/O 计数；GPU 由独立的 WMI 线程每 5 秒刷新；网络用 PDH 接口计数。热路径上没有每进程 `PerformanceCounter`。
- 界面为单窗体 GDI+ 自绘 + 双缓冲，**只在有新采样时重绘**；chrome 控件全部不透明，避免透明控件触发的重绘风暴（这是本项目里最大的一次性能优化，把 7% CPU 降到 0.3%）。
- 采样线程 `BelowNormal` 优先级，空闲时休眠；20 秒后主动修剪一次工作集。
- 网络、GPU 等能力按需探测，失败自动降级，不会影响其他指标。

## 系统要求

- Windows 10 / 11 x64
- .NET Framework 4.8（Windows 10 1903+ 自带）
- **建议以管理员身份运行**以启用按进程的精确网络统计；标准权限下所有其他功能正常。

## 从源码构建

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File .\build.ps1
# 产物：bin\PeakScope.exe（约 100 KB）
```

只用系统自带 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe` 编译，无需 Visual Studio 或 .NET SDK。源码结构：

```
src/
  Program.cs            入口、异常兜底
  MainForm.cs           窗口、布局、自绘、交互
  Controls.cs           胶囊 / 分段 / 图标按钮等自绘控件
  Theme.cs              深色/浅色调色板、字体、绘制与格式化助手
  Metrics.cs            六项指标定义与迷你曲线
  SystemSampler.cs      后台采样与进程聚合
  Interop.cs            NtQuerySystemInformation / PDH / 内存等原生封装
  TcpConnectionStats.cs 按进程 TCP 字节统计（管理员）与连接数回退
  AppSettings.cs        设置持久化（%APPDATA%\PeakScope\settings.json）
  Diag.cs              `--diag` 诊断日志（%TEMP%\peakscope-diag.log）
```

## 诊断

```powershell
.\bin\PeakScope.exe --diag
# 日志：%TEMP%\peakscope-diag.log
```

## 已知限制

- **电源**为估算值，不是真实功耗。
- 进程网络字节依赖管理员权限（IP Helper 的 TCP ESTATS），标准权限下退化为 TCP 连接数。\n- GPU 数据每 5 秒刷新一次（WMI 性能计数器本身的成本决定了这个节奏），其余指标按你选的间隔刷新。
- 同名进程（如多个 `chrome.exe` 实例）合并展示，与任务管理器的分组口径一致。
- 极短生命周期的连接可能不被 TCP 统计捕获。

## 许可

MIT
