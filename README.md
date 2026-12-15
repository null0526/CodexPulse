# Codex Pulse

**Codex 已经回了第一句话，为什么这一轮还要等好几分钟？**

Codex Pulse 是给 Windows 版 Codex Desktop 用的中文监测小窗。它从本机日志里找线索，帮你分清当前会话是在等模型响应、等工具返回，还是正在重试。可以跟着你切换会话，也可以固定盯住一个长任务。

<p align="center">
  <img src="docs/compact-work.png" width="348" alt="跟随模式下的小窗，显示本轮首条回复、历史 TTFT、速度和缓存命中率">
</p>

### 第一次打开

在 64 位 Windows 上准备好 **Codex Desktop、Python 3.13、PowerShell 7** 和系统的 **.NET Framework 4.x**。需要能从命令行运行 `python` 和 `pwsh`。使用 Windows 版 Python，包含 `pythonw.exe` 和 SQLite。无需 pip 包、API Key 或额外模型调用。

1. [下载源码 ZIP](https://github.com/null0526/CodexPulse/archive/refs/heads/main.zip) 并解压到自己有写入权限的本地文件夹，或用 Git 克隆仓库。
2. 在能看到 `build.ps1` 的文件夹打开 PowerShell，执行下面两行。第一行编译界面并组装程序，第二行打开小窗。

```powershell
pwsh -NoProfile -File ./build.ps1
pythonw -E -s -B ./build/CodexPulse.pyw
```

3. 在 Codex 里打开一个本机会话。点小窗顶部的会话栏或按 **F4**，选择「自动跟随 Codex」。点状态条查看卡顿诊断。下次直接用 Python 打开 `build/CodexPulse.pyw` 即可。

如果找不到 `pythonw`，用 `python -E -s -B ./build/CodexPulse.pyw` 启动，并保持终端打开。请通过 Python 入口启动，单独打开 `PulseUI.exe` 收不到数据。

### 先看哪个数字

| 想知道什么 | 去哪里看 | 如何理解 |
| --- | --- | --- |
| 刚发出去，多久看到第一条回复？ | 小窗的本轮首条回复 | 来自助手消息记录，写入日志后才能看到。正式 TTFT 要等本轮结束才可能有 |
| 为什么回复之后还在等？ | 卡顿诊断 | 看最近活动、工具等待、重试和协议切换。有效 TPS 把整轮的等待也算进去 |
| 图片很多，压缩上下文有没有帮助？ | HTTP 请求 | 比较最近一次压缩前后各最多五个成功请求的大小和耗时。到状态码的耗时包含网络和服务端等待 |
| 好几个任务里哪个需要管？ | 全部会话 → 卡顿诊断 | 优先显示提醒。点击一行可固定会话，按 Ctrl+D 可切换日夜主题 |

<p align="center">
  <img src="docs/dark-overview.png" width="47%" alt="夜间模式下八个会话的状态总览">
  <img src="docs/incremental.png" width="47%" alt="单会话诊断，含 WebSocket 发送方式、上下文增长与工具耗时">
</p>

图片来自合成测试。WebSocket 的发送方式依赖日志证据，日志缺项时会显示「待确认」。正向增量识别目前只在模拟数据上验证过。HTTP 请求大小无法代表 WebSocket 实际传输量。更多细节见[完整使用说明](src/说明.txt)。

### 可选的启动联动

默认手动启动。下面两条命令按需选一条，在仓库根目录运行。

```powershell
# 开启当前 Windows 用户的登录启动项 CodexPulse，同时启动看护
python -B ./build/lifecycle.py --enable

# 移除该启动项并让看护退出
python -B ./build/lifecycle.py --disable
```

联动依赖 WindowsApps 下的 Codex 桌面应用。主动关窗后，本次 Codex 运行期间保持关闭。创建空文件 `build/STOP` 可停下小窗和看护，移走文件后可手动重开。移动目录或卸载前先移除联动，再关闭小窗。删除项目目录也会删除本地偏好和统计摘要。

### 数据边界与兼容性

- 个人开发的非官方工具。读取当前用户 `~/.codex` 下的 SQLite 索引、日志与会话 JSONL，覆盖近期未归档的本机 Desktop 主会话。首次启动会在后台读取历史，大会话可能需要一些时间。
- 会话标题会出现在窗口里。跟随模式读取客户端记录的最近页面，多窗口下可能延迟。Codex 更新内部文件名或事件格式后，部分读数可能缺失。先检查 `state_5.sqlite` 和 `logs_2.sqlite` 是否存在。
- 如本机有可用的 Clash Verge / Mihomo 命名管道，会读取连接列表来估计 Codex 进程的线路。没有该组件也能使用其余功能。线路无法精确归属到单次请求。
- Pulse 不上传数据，不另存对话正文，不改 Codex 或代理设置，也不会自动重发或压缩。窗口偏好、会话标识、线路、诊断摘要和运行日志保存在 `work/`。反馈问题时请勿上传此目录、原始日志或未经遮挡的截图。

### 构建与测试

```powershell
pwsh -NoProfile -File ./build.ps1 -Test
```

在 Windows 桌面会话中运行。测试使用合成记录，涵盖请求配对、日志缺失、冷启动、预警、窗口交互和看护恢复。看到 `Pulse checks passed` 即为通过。将 `-Test` 换成 `-Capture` 还会在 `build/ui-check/` 生成演示截图。

从 [CodexPulse.pyw](src/CodexPulse.pyw) 进入程序。[pulse.py](src/pulse.py) 读取轮次和用量，[tracepulse.py](src/tracepulse.py) 匹配请求与协议事件，[PulseUI.cs](src/PulseUI.cs) 绘制 WPF 窗口，[lifecycle.py](src/lifecycle.py) 负责可选的登录联动。修改后先关窗再重新构建。

### 开源许可

本项目采用 [MIT 许可证](LICENSE)。
