# Muse & Antigravity 桌宠 (muse-agy-pet)

为 Windows 桌面版 **Muse** (`Facebook.Muse`) 与 **Antigravity (`agy`)** 制作的双角色透明桌宠，采用原生 C#（WinForms + 分层窗口 `UpdateLayeredWindow` + `CreateDIBSection` 零拷贝渲染），无需安装 Python / Node.js，直接通过 Windows 自带 .NET Framework 内存编译运行（兼容开启了智能应用控制 Smart App Control 的电脑，零额外 DLL 依赖）。

## 主要功能

- **双角色一键切换（Muse ↔ Antigravity / Gemini）**：
  - 右键菜单点击 **「叫 Antigravity 出来」/「叫 Muse 出来」** 即可即时切换角色，保留当前脚底位置与靠边探头状态。
  - **自动双主题联动**：Muse 为暖米色/棕金色，切换到 Antigravity 后右键菜单、气泡、交互光晕、星光粒子、脚底阴影和思考角标自动切换为星空紫色系。
  - **独立状态隔离**：Muse 与 Antigravity 的思考/待机/休眠状态彼此完全独立，不会互相串台。

- **完整 Q 版双角色立绘与过渡动画（共 14 张立绘 + 2 个图标）**：
  - 待机（`muse.png` / `agy.png`）
  - 思考（`muse_think.png` / `agy_think.png`）
  - 小猫后颈拎起悬空（`muse_drag.png` / `agy_drag.png`）
  - 站姿犯困 → 坐下熟睡 3 段缓动过渡（`*_sleep.png` → `*_sleep_sit.png`）
  - 靠边自动半身探头偷看 + 探头打盹（`*_peek.png` / `*_peek_sleep.png`，左右边缘自动镜像）

- **深度适配 Muse**：
  - 左键单击唤起 Muse 快捷对话窗口（自动读取 `LocalState\shortcuts.json` 中的热键，默认 `Ctrl+Alt+Space`，未启动时自动通过 `hatch://` 唤醒主窗口）。
  - 唤起时采用 `alpha=0` 预隐身定位 + 平滑淡入，避免先闪现到屏幕正中。
  - 只读监测 `LocalState\run.json` 的 `agent_activity`，同步切换待机 / 思考 / 休眠状态。

- **原生 `agy acp --stdio` 星空紫浮窗（Antigravity 模式）**：
  - 复刻 Muse 同款深曜石圆角卡片 + 顶部拥有层悬浮圆形 Q 版头像（永远不会被聊天框盖住）+ 2px 高对比闪烁光标。
  - 基于官方 **`agy acp --stdio`** 长驻双向协议：支持**实时流式出字**、工具调用进度条（`⚡` / `✓` / `×`）以及**浮窗内直接点击 `[允许] / [拒绝]` 工具权限审批卡片**。
  - 多段回复自动拆分为堆叠圆角气泡；右键气泡可复制单条或全部对话。
  - 右下角 `⚙` 设置菜单集中了：**新对话**、**历史对话 ▸**（自动合并本地 `agy_history.json` 与 `agy conversations list`）、**在终端继续此对话**（`agy -r`）、**在浏览器打开 (Web)**（`agy --hub`）、**打开桌面端**、**模型**与**思考强度**实时切换。
  - 支持「聊天框弹出在人物旁边」开关：开启时锁定贴身跟随；关闭时按 Muse 原生坐标（水平正中、底边距任务栏 `80px`）弹出，可临时自由拖动且不记忆拖拽位置。

- **全屏自动隐藏 & 高刷丝滑拖拽**：
  - 综合 `SHQueryUserNotificationState` 与前台窗口矩形检测，全屏看视频或打游戏时自动淡出隐藏（普通最大化窗口不会隐藏）。
  - 启用 `timeBeginPeriod(1)` + 常驻 `CreateDIBSection` + 自适应刷新率调度（拖动/下落约 `240Hz`、动画约 `142Hz`、待机 `60Hz`）。

- **独立角色台词库 & 精简二级菜单**：
  - Muse（猫头鹰女仆第一人称）与 Antigravity / Gemini（阳光高情商、夸夸群、“极其”口癖、哈基米、Nano Banana 等）各自拥有完整防重复随机台词。
  - 所有偏好设置收纳于右键 **「设置 ▸」** 二级菜单（左键动作、预览表情、大小、透明度、靠边吸附距离 `0~120px` 滑块、全屏隐藏、聊天框贴身、重力落回、自动气泡、置顶、重置位置、自定义图片、开机自启、Antigravity 模型/思考强度）。

## 使用方法

1. 确保电脑为 Windows 10/11（自带 .NET Framework 4.x）。
2. 如需使用 **Antigravity / Gemini** 对话功能，请先在本机安装并登录 `agy` CLI（默认查找 `%LOCALAPPDATA%\agy\bin\agy.exe` 或 `PATH`）。
3. 双击 `MusePet.vbs`（无黑框静默启动）即可运行。
4. 左键单击唤起/收起对话，左键拖动换位置，右键打开菜单与切换角色。

## 已知问题 (Known Issues)

- **Muse 快捷输入框中按 `Shift+Enter` 换行时可能出现短暂闪烁或底部按钮短暂裁切**：
  Muse 是独立的微软商店签名应用（WinUI 3 + WebView2），每次 `Shift+Enter` 换行导致输入框高度变化时，Muse 内部会主动将窗口重定位回屏幕正中。虽然桌宠已通过 `SetWinEventHook` 和短暂隐身遮罩尽可能将其拉回人物正上方，但在部分高刷屏或 WebView2 异步重排时机下仍可能出现极短暂的闪烁，或换行后底部按钮短暂裁切（继续输入字符触发重排后恢复）。
  - *临时规避方式*：在右键 **设置** 中关闭 **「聊天框弹出在人物旁边」**，使用 Muse 原生的屏幕正中底部位置。
- **`agy` CLI 与 Antigravity 桌面端的对话历史相互独立**：
  桌宠浮窗通过 `agy acp` 发起的对话记录会保存在 CLI 侧以及本地 `agy_history.json`，不会自动出现在 Antigravity 桌面端侧边栏中。可通过浮窗 `⚙` 菜单里的 **「在终端继续此对话」** 或 **「在浏览器打开 (Web)」** 无缝续聊。

## 目录结构

```text
muse-agy-pet/
├── MusePet.vbs            # 无黑框静默启动入口
├── MusePet.ps1            # 内存中编译并启动 src/*.cs
├── assets/
│   ├── muse*.png / .ico   # Muse 7 状态立绘与图标
│   └── agy*.png / .ico    # Antigravity / Gemini 7 状态立绘与图标
└── src/
    ├── Program.cs         # 入口与单实例互斥锁
    ├── PetForm.cs         # 主窗口、物理、双角色状态机、台词库与高刷渲染
    ├── BubbleWindow.cs    # 独立分层气泡窗口与双主题菜单渲染器
    ├── AgyChatWindow.cs   # Muse 同款星空紫浮窗、审批卡片与历史存储
    ├── AcpClient.cs       # 原生 agy acp --stdio JSON-RPC 2.0 流式客户端
    ├── MuseBridge.cs      # Muse 快捷对话唤起、无闪定位与状态监测
    ├── NativeMethods.cs   # Win32 P/Invoke 封装
    └── Config.cs          # 本地配置与开机自启
```
