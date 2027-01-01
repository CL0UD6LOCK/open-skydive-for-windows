<div align="center">

<img src="docs/icon.png" alt="" width="64">

# OpenSkydive for Windows

**打字或开口交代任务，看蓝色第二光标在 Windows 应用间切换和操作。**<br>
中途可以暂停补充要求，也可以按 **Esc** 接管。<br>
<sub>受 Skydive 启发的独立开源 Computer Use 项目。</sub>

### [↓ 下载 Windows 11 x64 安装包 · MSI](https://github.com/CL0UD6LOCK/openskydive-for-windows/releases/latest/download/OpenSkydive-Setup-x64.msi)

[English](README.md) · [快速开始](#安装和第一次运行) · [API 配置](#配置模型) · [版本记录](https://github.com/CL0UD6LOCK/openskydive-for-windows/releases) · [MIT 许可](LICENSE)

<img src="docs/aim-trainer.gif" width="100%" alt="第二光标在 Aim Trainer 中依次点击新出现的目标，最后停在成绩页。">

**“完成当前页面的 Aim Trainer。”**<br>
**30 个靶，平均每个 223 毫秒**<br>
模型先认出目标，接下来由本机跟踪和点击，省去每次点击前的模型请求。

</div>

## 看它怎么操作

| 等信号出现再点 | 开出路面后怎么回来 |
| --- | --- |
| [![等待绿灯，点击后自动进入下一轮](docs/reaction-time.gif)](docs/reaction-time.gif) | [![Slow Roads 驾驶实测，按键随操作高亮](docs/road-recovery.gif)](docs/road-recovery.gif) |
| **反应速度测试** · **5 轮平均 148 毫秒**。变绿时点击，单轮结束后继续，到了总成绩页就停下。 | **Slow Roads** · 车子驶入草地后，先刹车，按 R 回到公路，再加速起步。 |

<sub>瞄准与反应速度两项测试均在 Edge 中实测，成绩取自 Human Benchmark。动图经裁剪和调速，光标已放大，点击之间的移动轨迹由实际落点插值生成。</sub>

| 连出两张牌，回合交还给你 | 把计算结果带到另一个应用 |
| --- | --- |
| [![把打击拖向最右边的敌人，再打出防御](docs/spire-turn.gif)](docs/spire-turn.gif) | [![使用计算器，写入记事本，在对话里追问结果](docs/handoff.gif)](docs/handoff.gif) |
| **杀戮尖塔 2** · 打出「打击」后手牌重新排列。它再次找到「防御」，获得 5 点格挡。 | **计算器 → 记事本** · 算出 √30，保留三位小数写入 **5.477**。回到对话还能追问“刚才的数字是多少？” |

<details>
<summary><b>再看 6 个演示</b> · 浏览器、表格、指针特写和键盘控制</summary>

| Chrome 标签移动后重新定位 | Excel 按总分给七支队伍排名 |
| --- | --- |
| [![关闭同名标签页后，从第六位追踪到第五位](docs/browser.gif)](docs/browser.gif) | [![新建工作簿，排序后回读核对](docs/spreadsheet.gif)](docs/spreadsheet.gif) |
| **计算器 · 放大看 48 × 25 的按键过程** | **杀戮尖塔 2 · 瞄准生命值最低的敌人** |
| [![放大镜跟随第二光标按下计算器按钮](docs/cursor.gif)](docs/cursor.gif) | [![把双重打击拖向只剩 8 点生命值的敌人](docs/spire-target.gif)](docs/spire-target.gif) |
| **测试窗口 · 绕过障碍物** | **测试窗口 · 把三维物体移到正中** |
| [![用方向键绕开墙壁](docs/tracking.gif)](docs/tracking.gif) | [![短按方向键调整三维视角](docs/viewport.gif)](docs/viewport.gif) |

Chrome 标签演示使用本机测试页，Excel 演示使用桌面版的自动化功能。

</details>

<sub>动图由实录或测试截图剪辑而成，调整过播放速度，并标注了操作。点小图可放大。</sub>

## 安装和第一次运行

仓库改名后，如果旧版无法检查更新，请从[新版发布页](https://github.com/CL0UD6LOCK/openskydive-for-windows/releases/latest)手动安装一次。0.12.0 已改用新地址。

1. MSI 尚未签名，安装前请对照[发布说明](https://github.com/CL0UD6LOCK/openskydive-for-windows/releases/latest)核对 SHA-256。安装后从开始菜单启动。
2. 打开浮窗的 **… → ⚙**，[配置模型](#配置模型)。在 **语言 / Language** 中选择中文或英文，可同时切换界面、回复和语音。
3. 试着输入“新建一份纯文本草稿，列三件旅行要带的东西”，接着说“再加一项”。可以指定应用、直接操作眼前的页面，也可以让 OpenSkydive 按任务选择本机工具。

在设置面板里可以试试“把缩放设为 125%，打开标尺和网格线”。应用提供标准控件时，程序可以调节滑块后回读数值，跳过已勾选项，在本机等待关联选项出现。[了解状态核对机制](docs/execution.md#working-with-control-state)

| 快捷键 | 功能 |
| --- | --- |
| Ctrl + Alt + Space | 唤出浮窗，执行中可暂停并追加指令 |
| Enter / Shift + Enter | 发送 / 换行 |
| Ctrl + M / Ctrl + H | 本机听写 / 对话记录 |
| Esc | 停止后续操作，已执行的动作不会撤销 |

听写需要安装对应的 Windows 语音识别包，并允许麦克风访问。

## 配置模型

**已有环境变量？** 重启应用即可。程序优先读取已保存的设置，再依次检查 `OPENSKYDIVE_BASE_URL`、`DEEPSEEK_API_KEY`、`OPENAI_API_KEY`，之后按下表顺序查找其他服务密钥。

| 服务 | Windows 环境变量 | 默认模型 · 自定义变量 |
| --- | --- | --- |
| [DeepSeek](https://platform.deepseek.com/api_keys) | `DEEPSEEK_API_KEY` | `deepseek-flash` · `DEEPSEEK_MODEL` |
| [OpenAI](https://platform.openai.com/api-keys) | `OPENAI_API_KEY` | `gpt-4.1-mini` · `OPENAI_MODEL` |
| Claude · Anthropic | `ANTHROPIC_API_KEY` | `claude-sonnet-4-6` · `ANTHROPIC_MODEL` |
| Gemini · Google | `GEMINI_API_KEY` | `gemini-3.8-flash` · `GEMINI_MODEL` |
| Qwen · CN | `DASHSCOPE_API_KEY` | `qwen3-vl-plus` · `DASHSCOPE_MODEL` |
| Qwen · Singapore | `DASHSCOPE_INTL_API_KEY` | `qwen3-vl-plus` · `DASHSCOPE_INTL_MODEL` |
| Kimi · CN | `MOONSHOT_API_KEY` | `kimi-k3.1-pro` · `MOONSHOT_MODEL` |
| Kimi · Global | `MOONSHOT_INTL_API_KEY` | `kimi-k3.1-pro` · `MOONSHOT_INTL_MODEL` |
| GLM · BigModel CN | `ZHIPUAI_API_KEY` | `glm-5v-turbo` · `ZHIPUAI_MODEL` |
| GLM · Z.AI | `ZAI_API_KEY` | `glm-4.6v` · `ZAI_MODEL` |
| Doubao · Volcengine | `ARK_API_KEY` | 填写模型或接入点 ID · `ARK_MODEL` |
| Grok · xAI | `XAI_API_KEY` | `grok-4.3` · `XAI_MODEL` |
| Mistral | `MISTRAL_API_KEY` | `mistral-small-latest` · `MISTRAL_MODEL` |
| Groq | `GROQ_API_KEY` | `qwen/qwen3.8-27b` · `GROQ_MODEL` |
| SiliconFlow · CN | `SILICONFLOW_API_KEY` | `Qwen/Qwen3-VL-32B-Instruct` · `SILICONFLOW_MODEL` |
| OpenRouter | `OPENROUTER_API_KEY` | `openai/gpt-4.1-mini` · `OPENROUTER_MODEL` |
| OpenAI 兼容服务 | `OPENSKYDIVE_BASE_URL` + `OPENSKYDIVE_API_KEY` | `OPENSKYDIVE_MODEL` |

- **DeepSeek** 默认按步骤调整思考强度。简单操作走快速模式，复杂规划、陌生界面和重试时会增加思考，可能多花时间和令牌。全程使用你选定的模型。
- 也可以在设置里**手动配置**，选择服务，填入模型 ID 和密钥。远程兼容服务还需填 HTTPS 根地址，去掉末尾的 `/chat/completions`。
- 使用**本机模型**时，先启动 [Ollama](https://ollama.com/) 或 [LM Studio](https://lmstudio.ai/) 的本地服务，点 **查找本机模型**，选择能返回 JSON 的聊天模型。
- **接入视觉模型（VLM）**。选择服务和账号可用的多模态模型，点击 **测试连接** 核对 JSON，再点 **测试视觉** 识别随机色块。两项测试都可能计费。视觉测试只发送程序生成的小图，不截屏。通过后开启 **自动视觉**。模型必须能接收图片、理解文字并按要求输出 JSON。测试通过不代表点击坐标一定准确。
- Claude 使用原生 Messages 协议。其他预设使用 Chat Completions。自建 VLM 服务请选择兼容服务，填服务根地址（一般含 `/v1`）和真实模型 ID。不要填完整的 `/chat/completions` 路径。
- Qwen 和 Kimi 的国内、国际服务分开配置。请选择密钥所属区域。手动选择 Gemini 时也支持 `GOOGLE_API_KEY`。模型列表是可修改的建议，实际可用性取决于账号和地区。点击 **保存到本机** 会用当前 Windows 账户加密保存所选配置。

## 隐私与控制

任务出错时，程序会在本机覆盖写入一份故障摘要 `%LOCALAPPDATA%\OpenSkydive.Win\last-failure.json`。它只记录版本、时间、进度计数、异常类型和程序内部方法名，不含指令、聊天内容、截图和文件路径，不会自动上传。

遇到重复操作或需要快速反应的画面，模型可以编写或复用一段本机程序。例如连续追踪移动的图形，或按组勾选、取消选项。运行期间可按 **Esc** 停止。

输入 **技能库** 可查看、移除或停用学习到的技能。记忆和技能都开启时，程序会在本机加密保存经过验证的操作模板。每次执行都会重新定位目标。[了解学习和验证过程](docs/execution.md#learning-across-tasks)

**自动视觉默认开启。** 模型服务可能收到目标窗口截图、指令、近期对话、已启用的记忆和控件名称。为理解“把这里往下滚一屏”等指令，模型还可能收到当前前台应用和上次操作目标的进程名。使用纯文本模型时请关闭 **控件不足时自动看图**。关闭后仍会发送控件信息。

程序直接操作前台应用，可能按指令发送消息或修改文件，无需再次确认。有些游戏需要开启 **拖动与画布落笔时借用主鼠标**。

多步任务中，“当前页面”指发出指令时的窗口。要求将网页截图保存到新 Word 文档时，程序会截取可见网页，生成的 DOCX 保存在 `%USERPROFILE%\Documents\OpenSkydive`。

录屏过程中也可以请它在空白画布上画图，再把画作发给指定联系人。程序会对照落笔前后的画布，裁出本次画作并显示预览，发送时生成临时 PNG。接收应用需支持粘贴文件。

## 更新与开发

安装版启动时和此后每六小时检查一次 GitHub，校验安装包 SHA-256 后在退出时更新。可在设置中关闭 **自动更新**。

在 Windows 上安装 PowerShell 7 和 .NET 10 SDK 后运行以下命令。

```powershell
dotnet build src/OpenSkydive -c Debug -o artifacts/dev
./packaging/build-msi.ps1
```

[测试与发布](packaging/README.md) · [操作与测试详解](docs/guide.zh-CN.md)

[MIT 许可](LICENSE) · 本项目与 Skydive 官方无关联。
