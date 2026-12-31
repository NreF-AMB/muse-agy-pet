# Muse 桌宠 (MusePet)

为 Windows 桌面版 **Muse** (`Facebook.Muse`) 制作的轻量透明桌宠，采用原生 C#（WinForms + 分层窗口 `UpdateLayeredWindow` + `CreateDIBSection` 零拷贝渲染），无需安装 Python / Node.js，直接通过 Windows 自带 .NET Framework 运行（兼容开启了智能应用控制 Smart App Control 的电脑）。

## 主要功能

- **多状态立绘与过渡动画**：
  - 待机（`muse.png`）
  - 思考 / Muse 忙碌中（`muse_think.png`）
  - 小猫后颈拎起悬空（`muse_drag.png`）
  - 站姿犯困 → 坐下熟睡 3 段缓动过渡（`muse_sleep.png` → `muse_sleep_sit.png`）
  - 靠边自动半身探头偷看 + 探头打盹（`muse_peek.png` / `muse_peek_sleep.png`，左右边缘自动镜像）
- **深度适配 Muse**：
  - 左键单击直接唤起 Muse 快捷对话窗口（自动读取 `LocalState\shortcuts.json` 中的热键，默认 `Ctrl+Alt+Space`，未启动或未响应时自动通过 `hatch://` 唤醒主窗口）
  - 唤起时采用 `alpha=0` 预隐身定位 + 平滑淡入，避免先闪现到屏幕正中
  - 聊天框默认弹出在人物正上方（留出小气泡空间），靠边探头时自动弹到内侧；拖动人物时聊天框实时异步跟随
  - 只读监测 `LocalState\run.json` 的 `agent_activity`，同步切换待机 / 思考 / 休眠状态
- **全屏自动隐藏**：综合 `SHQueryUserNotificationState` 与前台窗口矩形检测，全屏看视频或打游戏时自动淡出隐藏，退出后柔和跳回（普通最大化窗口不会隐藏）。
- **高刷丝滑拖拽**：启用 `timeBeginPeriod(1)` + 常驻 `CreateDIBSection` + 自适应刷新率调度（拖动/下落约 `240Hz`、动画约 `142Hz`、待机 `60Hz`），在高刷屏上拖动顺滑低延迟。
- **丰富互动与设置**：170+ 句防连续重复随机第一人称台词；右键暖色系菜单支持拍一拍、摸摸头、喂小鱼干、小憩一会儿、预览表情、大小调节、透明度、靠边吸附距离自定义（默认 `15px`，支持 `0~120px` 滑块）、聊天框跟随开关、更换形象图片、开机自启等。

## 使用方法

1. 确保电脑为 Windows 10/11（自带 .NET Framework 4.x）。
2. 双击 `MusePet.vbs`（无黑框静默启动）即可在桌面右下角看到 Muse，也可自行创建桌面快捷方式并指向 `assets\muse.ico`。
3. 左键单击唤起对话，左键拖动换位置，右键打开菜单设置。

## 已知问题 (Known Issues)

- **在快捷输入框中按 `Shift+Enter` 换行时可能出现短暂闪烁或底部按钮短暂裁切**：
  Muse 是独立的微软商店签名应用（WinUI 3 + WebView2），每次 `Shift+Enter` 换行导致输入框高度变化时，Muse 内部会主动将窗口重定位回屏幕正中。虽然桌宠已通过 `SetWinEventHook` 和短暂隐身遮罩尽可能将其拉回人物正上方，但在部分高刷屏或 WebView2 异步重排时机下仍可能出现极短暂的闪烁，或换行后底部按钮短暂裁切（继续输入字符触发重排后恢复）。
  - *临时规避方式*：如果介意此现象，可在右键菜单中关闭 **「聊天框弹出在人物旁边」**，使用 Muse 原生的屏幕正中底部位置。

## 目录结构

```text
muse-pet/
├── MusePet.vbs          # 无黑框静默启动入口
├── MusePet.ps1          # 内存中编译并启动 src/*.cs
├── assets/
│   ├── muse.png         # 待机立绘
│   ├── muse_think.png   # 思考立绘
│   ├── muse_drag.png    # 小猫后颈拎起立绘
│   ├── muse_sleep.png   # 站姿犯困过渡立绘
│   ├── muse_sleep_sit.png # 坐下熟睡立绘
│   ├── muse_peek.png    # 靠边探头立绘
│   ├── muse_peek_sleep.png # 靠边探头打盹立绘
│   └── muse.ico         # 图标
└── src/
    ├── Program.cs       # 入口与单实例互斥锁
    ├── PetForm.cs       # 主窗口、物理、状态机、菜单与高刷渲染
    ├── BubbleWindow.cs  # 独立分层气泡窗口（带缓存）
    ├── MuseBridge.cs    # Muse 快捷对话唤起、无闪定位与状态监测
    ├── NativeMethods.cs # Win32 P/Invoke 封装
    └── Config.cs        # 本地配置与开机自启
```
