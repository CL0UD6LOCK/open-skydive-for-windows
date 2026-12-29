<div align="center">

<img src="docs/icon.png" alt="" width="74">

# OpenSkydive for Windows

**受 Skydive 启发，为 Windows 11 开发的开源 Computer Use 桌面智能体。**

打字或说出任务，看着蓝色的第二光标在应用里操作。<br>
执行中可以暂停、补充要求，也可以按 Esc 停止。

[**下载 x64 安装包**](https://github.com/CL0UD6LOCK/open-skydive-for-windows/releases/latest/download/OpenSkydive-Setup-x64.msi) · [English](README.md) · [版本记录](https://github.com/CL0UD6LOCK/open-skydive-for-windows/releases) · [MIT 许可](LICENSE)

<img src="docs/cursor.gif" alt="OpenSkydive 在 Windows 计算器中点击 48 × 25 并读出 1,200，放大镜跟随蓝色光标移动" width="100%">

<sub>Windows 计算器实录，慢放展示按键和光标轨迹，局部放大 3 倍。</sub>

</div>

## 试试这些指令

| 直接输入 | 观察结果 |
| --- | --- |
| 打开计算器，算 48 乘 25。 | 蓝色光标点击数字和运算符，程序回读计算结果。 |
| 把当前桌面截图放进一个新建的 Word 文档。 | 对话里出现本地截图预览，文档保留在前台供你检查。 |
| 新建 Excel 表格，Mia 92 分，Leo 87 分，Sam 96 分，按分数从高到低排列，不保存。 | 新工作簿按分数排序，程序回读并核对数据。 |

OpenSkydive 通过 Windows 辅助功能控件、键盘和可见的第二光标操作前台应用。遇到图标或自绘界面时，可以自动查看窗口截图。部分任务也会调用应用原生功能，例如 Office 自动化。操作效果受应用、界面语言和模型能力影响。文档和表格示例需安装相应的桌面版 Word 或 Excel。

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

- **程序直接操作前台桌面。** 它可能按指令发送消息或修改文件，无需再次确认。请避开敏感窗口。部分应用会忽略模拟输入，可选的系统鼠标兼容模式会短暂移动主鼠标。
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
