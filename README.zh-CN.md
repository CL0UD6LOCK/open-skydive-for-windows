<div align="center">

<img src="docs/icon.png" alt="" width="68">

# OpenSkydive for Windows

**受 Skydive 启发，为 Windows 11 开发的开源 Computer Use 桌面智能体。**

用文字或语音说出任务，看蓝色第二光标在不同应用间操作。<br>
执行中随时可以补充要求，按 **Esc** 停止。

[**下载 Windows x64 安装包 ↗**](https://github.com/CL0UD6LOCK/open-skydive-for-windows/releases/latest/download/OpenSkydive-Setup-x64.msi) · [English](README.md) · [快速开始](#安装和第一次运行) · [API 配置](#配置模型) · [版本记录](https://github.com/CL0UD6LOCK/open-skydive-for-windows/releases) · [MIT 许可](LICENSE)

<img src="docs/handoff.gif" width="100%" alt="第二光标在 Windows 计算器中计算根号 30，向记事本写入 5.477，并在用户追问时直接回答刚才的结果。">

<sub><b>计算器 → 记事本 → 对话</b>　·　 一条指令跨两个应用，追问时仍记得刚才的结果。</sub>

</div>

## 看它怎么操作

> 用计算器算根号 30，保留三位小数写入记事本。再加上本地日期和时间、一段测试文字，以及 100 到 150 之间最小和最大的质数。

上面的实录里，计算器显示 `5.477225…`，记事本里写入的是 **5.477**，末尾还有 **101 和 149**。接着问“刚才的结果是多少，只回答数字”，它从本轮对话中直接回答，无需重新操作计算器。

### 在《杀戮尖塔 2》里连续出两张牌

> 先用一张打击攻击最右边的敌人，再打一张防御。出完两张牌就停下，不要结束回合。

<img src="docs/spire-turn.gif" width="100%" alt="OpenSkydive 把打击拖向最右边的敌人，重新观察手牌后打出防御，保留结束回合按钮。">

右侧敌人的血量从 **13 降到 7**。第一张牌打出后，剩余手牌的位置变了。OpenSkydive 重新看图，找到「防御」并打出，获得 **5 点格挡**，把回合留给玩家。

<details>
<summary><strong>看拖动特写</strong> · 从三个敌人里挑出血量最低的一个</summary>

> 用一张双重打击消灭血量最低的敌人，出完这一张牌就停下，不要结束回合。

<img src="docs/spire-target.gif" width="756" alt="三个敌人的血量分别为 8、33 和 13。蓝色光标按住双重打击，瞄准 8 血的敌人后松手，两次攻击均命中。">

DeepSeek Flash 从游戏画面里选中了 **8 血**的敌人。OpenSkydive 按住鼠标拖到目标上方再松开，两次攻击都命中。

</details>

两段单人对局实录都使用窗口截图和前台鼠标输入。录制版记录了指针轨迹，方便在动图中放大显示蓝色光标。画面经过裁切和变速，操作没有调用游戏接口，也没有预设卡牌坐标。

想自己试试，可以开启 **… → 设置 → 拖动时借用主鼠标**。拖动时请先别动鼠标。连续操作期间，浮窗与游戏窗口重叠时会自动隐藏，按 **Ctrl + Alt + Space** 可暂停并唤回。

### 同名标签换了位置，还能找到原来那一页吗？

> 关掉 Chrome 的第一个 Orbit 标签页，然后最大化，进入最后一个 Orbit 标签页，问 Orbit 今天星期几。

<img src="docs/browser.gif" width="100%" alt="Chrome 的八个标签中有两个叫 Orbit。关闭第一个后，另一个从第六位移动到第五位，程序选中它并只提交一次问题。">

原来的**第 6 页变成了第 5 页**。程序跟踪的是原来那一页，整段操作只提交了一次问题。录制使用独立 Chrome 配置，Orbit 是本地测试页，只显示收到了问题，没有连接外部聊天服务。

### 从一个按钮到一整张表

| 跟着第二光标看落点 | 把七组数据整理成排名表 |
| :--- | :--- |
| [![3 倍放大镜跟随蓝色光标在计算器上点击 48 × 25。](docs/cursor.gif)](docs/cursor.gif) | [![在新建的 Excel 工作簿中写入七支队伍的成绩，按总分降序排列并核对数据。](docs/spreadsheet.gif)](docs/spreadsheet.gif) |
| **“用计算器算 48 乘 25。”** 3 倍特写跟随蓝色光标，展示实际按键过程。程序从计算器回读结果 **1,200**。 | **“新建 Excel 表格，按总分从高到低排名。”** 程序把给定成绩写入桌面版 Excel，设置表格样式，再回读核对七行数据。工作簿保持未保存状态。 |

<details>
<summary>展开并复制完整的 Excel 测试指令</summary>

```text
在 Excel 新建表格，按总分从高到低排名。
列为排名、Team、Design、Code、Total。不要保存。
以下各行分别是团队名、设计分、代码分、总分。
Atlas 42 38 80
Nimbus 48 46 94
Orbit 38 39 77
Delta 45 43 88
Lumen 46 45 91
Vega 40 42 82
Pixel 38 35 73
```

</details>

### 画面一直在动，怎么决定下一次按键？

| 实时转向，绕开障碍 | 根据画面校准三维视角 |
| :--- | :--- |
| [![蓝色方块在方向键控制下从灰色障碍下方绕过，最终到达橙色目标。](docs/tracking.gif)](docs/tracking.gif) | [![三次按下右方向键，逐步将橙色立方体移至三维视口中央。](docs/viewport.gif)](docs/viewport.gif) |
| **“控制蓝色方块绕过灰墙，到达橙色标记。”** 程序根据方块位置连续调整方向键。虚线标出了这次实际走过的路径。 | **“用左右方向键，把橙色方块对准画面中央。”** 先短按一次观察镜头反应，再调整两次。这次录制结束时，方块中心与画面中线相差视口宽度的 **1.6%**。 |

这两段使用开发版测试窗口。控制器只看画面、发键盘事件。模型负责识别目标，快速调整由本机视觉跟踪完成。换到其他软件时，效果取决于画面、输入方式和模型能力。

<sub>以上为 Windows 实录。示例指令做了精简，动图经过裁切和变速，额外标出了操作步骤、按键和轨迹。点击小图可以放大查看。</sub>

## 它如何执行任务

- **找到目标。** 直接用中文或英文描述需求，程序结合当前指令和近期对话选择窗口、寻找对应控件。
- **操作并核对。** 通过 Windows 辅助功能控件、键盘和第二光标操作前台窗口。控件信息不足时，自动视觉可以查看窗口截图。部分任务也会使用应用原生能力，例如 Excel 自动化。
- **随时补充要求。** 执行中按 **Ctrl + Alt + Space** 暂停并追加指令。经常使用的偏好和别称可以存入 **管理记忆**。

Word 和 Excel 相关任务需要相应的桌面版应用。还可以试试“截取当前桌面，把截图放进一个新建的 Word 文档”。

## 安装和第一次运行

1. 在 **Windows 11 x64** 上，从 [Releases](https://github.com/CL0UD6LOCK/open-skydive-for-windows/releases/latest) 下载 `OpenSkydive-Setup-x64.msi`。安装包自带运行时，当前未做代码签名。建议先与发布说明里的 SHA-256 核对。
2. 退出运行中的旧版，双击安装包，按向导为当前账户安装。从开始菜单打开 **OpenSkydive for Windows**。
3. 点浮窗 **… → ⚙**，按下方说明配置模型，点 **测试连接**。测试会发送一条可能计费的 JSON 请求，图片能力需要另行验证。
4. 打开一个空白测试窗口，按 **Ctrl + Alt + Space** 唤出浮窗，输入任务并发送。

| 快捷键 | 功能 |
| --- | --- |
| Ctrl + Alt + Space | 唤出或收起浮窗，执行中可暂停并补充要求 |
| Enter / Shift + Enter | 发送 / 换行 |
| Ctrl + M / Ctrl + H | 切换本机听写 / 对话记录 |
| Esc | 停止后续操作，已发生的点击和修改不会自动撤销 |

浮窗挡住目标时会暂时隐藏。也可以开启 **操作期间隐藏浮窗**，听写期间浮窗会保留。第一次听写后按 Enter 发送，保持监听时可以口头补充要求，或用当前语言说“停止”或“stop”。

## 中英文切换

进入 **… → ⚙ → 语言 / Language**，选择 **简体中文** 或 **English**。首次启动在中文 Windows 上默认中文，其他系统默认英文。设置会在重启后保留。切换会改变界面、模型默认回复语言、听写和朗读。两种模式都可以用中英文打字，也能跨语言匹配控件。已有对话、名称和指定输入的原文会保留。

语音依赖对应的 Windows 桌面语音识别包、朗读音色和麦克风权限。切换语言会结束正在进行的听写。部分底层诊断详情保留原文。

## 配置模型

### 已有 API Key

启动时依次检查本机保存的配置、`OPENSKYDIVE_BASE_URL`、`DEEPSEEK_API_KEY`、`OPENAI_API_KEY`。如果已经配置过 Windows 环境变量，重启软件即可。新增时，在开始菜单搜索“编辑账户的环境变量”，在“用户变量”里新建对应变量，再重启启动程序所用的终端或应用。

| 服务 | 密钥环境变量 | 默认模型及可选覆盖 |
| --- | --- | --- |
| [DeepSeek](https://platform.deepseek.com/api_keys) | `DEEPSEEK_API_KEY` | `deepseek-flash` · `DEEPSEEK_MODEL` |
| [OpenAI](https://platform.openai.com/api-keys) | `OPENAI_API_KEY` | `gpt-4.1-mini` · `OPENAI_MODEL` |
| OpenAI 兼容服务 | `OPENSKYDIVE_API_KEY` | 同时指定 `OPENSKYDIVE_MODEL` 和 `OPENSKYDIVE_BASE_URL` |

也可以直接在设置里选服务、填模型 ID 和密钥。点 **保存到本机** 后，程序用 Windows DPAPI 为当前用户加密保存一份配置，包含密钥。手动修改但未保存的内容仅本次生效。**清除保存** 会删除保存的配置并重新读取环境变量。同一账户下的其他进程可能读取环境变量，请勿将密钥放进代码仓库、提示词或 Issue。

### 使用本机模型

1. 启动已经安装模型的 [Ollama](https://ollama.com/)，或在 [LM Studio](https://lmstudio.ai/) 加载模型并启动本地服务。
2. 点 **查找本机模型**。程序不带密钥查询 `127.0.0.1:11434` 和 `127.0.0.1:1234` 的 `/v1/models`。再次点击可在可用服务间切换。
3. 选择能按要求返回 JSON 的聊天模型。本机回环服务允许匿名访问时可留空密钥。测试成功后保存。

### 接入其他兼容服务

选择 **OpenAI 兼容服务 / 本机**，填服务根地址，例如 `https://your-host.example/v1`。客户端会追加 `/chat/completions`，并从 `choices[0].message.content` 读取 JSON 对象。远程服务必须使用 HTTPS 和专用密钥。编辑地址会清空旧密钥。程序不会扫描其他应用的凭据。

纯文本模型请关闭 **控件不足时自动看图**。看图任务需要模型和接口支持通过 `image_url` 接收 JPEG 数据 URL。遇到 HTTP 404 时检查根地址和模型 ID，遇到 401 时检查服务和密钥是否对应。

## 隐私与控制

- 网页编辑时，多行文字可能通过 Windows 剪贴板一次粘贴。程序随后尝试还原剪贴板，期间有新的复制操作时会保留新内容。提交结果未能核实时，请先检查页面再重试。

- **程序直接操作前台桌面。** 它可能按指令发送消息或修改文件，无需再次确认。请避开敏感窗口。游戏或画布拖不动时，可开启 **… → 设置 → 拖动时借用主鼠标**。此选项会记住选择。其他手势仍使用 2 号光标，除非另外开启本次启动的系统鼠标兼容模式。
- 当前服务可能收到指令、近期对话、已启用的记忆、窗口和控件名称、标签页标题、操作历史。**自动视觉默认开启**，首次规划就可能发送目标窗口截图。关闭后仍会发送控件信息。按指令截取桌面并插入文档是独立的本机操作。
- 在 **… → ⚙ → 管理记忆** 中查看、编辑或停用偏好和别称。记忆按 Windows 用户加密，开启新对话不会清空。长任务和重试可能多次调用模型并产生费用。

## 更新与开发

安装版启动后会检查 GitHub，此后每六小时检查一次。发现更新的正式版会在后台下载安装包，按 GitHub 提供的 SHA-256 校验，退出程序时安装。可在设置里手动 **检查更新** 或关闭 **自动更新**。卸载入口在 Windows **设置 → 应用 → 安装的应用**。若要移除密钥和记忆，请在卸载前先在应用中清除。

在 Windows 上安装 .NET 10 SDK 和 PowerShell 7，然后运行以下命令。

```powershell
dotnet build src/OpenSkydive -c Debug -o artifacts/dev
Start-Process ./artifacts/dev/OpenSkydive.Win.exe -ArgumentList --delivery-test -Wait -WindowStyle Hidden -WorkingDirectory ./artifacts
Get-Content ./artifacts/delivery-test.txt
./packaging/build-msi.ps1
```

打包脚本在 `artifacts` 目录安装 WiX。安装包仅含自带运行时的客户端和许可说明，开发测试入口和示例游戏均已排除。参见[发布指南](packaging/README.md)和[操作与测试详解](docs/guide.zh-CN.md)。

独立社区项目，与 Skydive 官方无关联。采用 [MIT 许可](LICENSE)。
