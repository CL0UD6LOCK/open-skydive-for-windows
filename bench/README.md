# Windows 桌面操作实测 · 2026-12-29

Windows 11 x64，系统构建 26300，Node 24.14.1，.NET 10，PowerShell 7。测试使用普通用户会话、独立测试窗口和临时文件。没有上传用户截图、真实文件或窗口列表。仅合成的文件清单、测试指令和两个预设按钮名发往官方 DeepSeek 接口。API 按账号实际用量计费。

**这组数据回答两个问题。Windows 后台按钮能否真的点中？让 DeepSeek 做一次小决策，再在本机执行，用户要等多久？** 三款产品的交互方式不同，测试绕开了托盘、语音、完整的界面探索和产品默认提示词。不能据此给完整产品排速度名次。

## 1. 后台点击

专用 WinForms 窗口有计数、清零两个按钮。以窗口进程实际收到点击并回传正确计数为准。首轮指执行器开始操作后的第一轮，不含构建、启动测试窗口、预先启动服务或导入包。每个组件连续运行 5 次。以下数值只取最终完成的本地测试批次。

| 实际执行路径 | 正确次数 | 第一次命中 | 5 次命中中位数 | 说明 |
|---|---:|---:|---:|---|
| [Mars 0.1.68](results/mars.jsonl) | 5/5 | 75 ms | 47 ms | 常驻 Rust 原生助手，绑定 PID 和窗口，读控件树后按编号点击 |
| [ThinkFlow 0.3.4](results/thinkflow.jsonl) | 5/5 | 793 ms | 66 ms | Windows 安装包内的 computer_use 驱动，禁止全局输入，按完整标题和控件名定位 |
| [Freefall 主线 0.4.0](results/freefall.jsonl) | 5/5 | 644 ms | 333 ms | 本地 brain 常驻，每轮重新启动命令行客户端，绑定专用进程，读取 UIA 控件后由本地规则返回 press 指令 |

Freefall 的 [开始菜单脚本](https://github.com/walidboulanouar/freefall/blob/v0.4.0/clients/windows/packaging/freefall.cmd) 使用 dry-run。手动调用 [Windows 客户端](https://github.com/walidboulanouar/freefall/blob/v0.4.0/clients/windows/README.md) 可以用 `--mode background --private 应用名` 实际操作单个应用。Drive 仍受限。测试中的 Freefall 截图仅走本机回环，脚本只读取测试窗口的控件编号。这里用的是主线 Windows 客户端，中文版只参加第 3 节。

首次调试中，Mars 报过窗口不存在，测试程序改为显式显示控件、校验窗口和进程并延长准备时间到 900 ms。Freefall 测试脚本曾把任务编号误识别为按钮编号，改为匹配控件行才完成点击。两种失败都不能据此归因于产品。初始化延迟未算进命中时间。

## 2. 中文指令到真实点击

每次用 deepseek-flash 非思考模式从两个预定义英文按钮名中选择，顺序会改变。只有返回正确按钮名才允许进入本机执行。计时从发出模型请求到计数器回传，包含模型等待。Freefall 仍由本地规则把选定按钮映射到该轮实际的控件编号。

| 路径 | 成功 / 尝试 | 成功耗时（ms） |
|---|---:|---|
| Mars | 3/3 | 514、347、410 |
| ThinkFlow | 4/5 | 1218、1392、386、462 |
| Freefall | 3/3 | 856、569、733 |

10 次成功的中位数为 **541.5 ms**，其中模型等待中位数为 332 ms。ThinkFlow 第一次运行的第二轮在公共模型请求阶段触发 7 秒超时，没有下发点击。原脚本在此退出，失败行按控制台记录补录并标记，之后修改脚本保留超时并继续，重跑了 ThinkFlow 三轮和 Freefall 三轮。两个批次样本量不同。[首次记录](results/live-window.jsonl) · [续测记录](results/live-window-resume.jsonl)

## 3. 文件归档

每轮给模型 5 个虚构文件名，从中选择 3 个明确指定的编号。包含同名不同扩展名、相近数字、中文和空格。正确答案由测试程序预先保留。只允许对本轮新建的临时目录操作，移动后核对归档目录、剩余文件和所有内容。每轮仅一次模型请求，未传真实路径或图片。

- **Freefall 中文版 0.2.8** 调用随包 DeepSeekProvider 的流式接口。
- **Mars 0.1.68** 使用源码 ChatBrain 的流式请求。
- **ThinkFlow 0.3.4** 使用随包的 live ASR chat 模块中的 Server 和 Reply，请求为非流式。未启动语音识别或完整 Agent。
- 适配器只拿到回环令牌。Node 服务验证请求并重建固定 DeepSeek 请求，统一模型、提示、温度与思考设置。所有适配器共用同一文件执行器。比较的是受控请求路径，无法代表各产品的原生归档策略。

[15 次原始记录](results/archive.jsonl)中 14 次归档正确。成功任务中位数 **305.5 ms**，本机移动和核对中位数 **5.615 ms**。Freefall 中文版适配器的第 3 次请求约 15.1 秒后失败，网关记录 DeepSeek HTTP 500。该轮未移动文件。上游流式请求结束时刻有两轮未记录，统计使用 totalMs。样本不足以区分服务商波动和客户端性能差异。

## 4. Windows 原生操作与中断

| 场景 | 观察到的结果 | 边界 |
|---|---|---|
| [记事本](results/notepad-visible.jsonl) | 临时文件写入 4.6 ms，启动到中文、换行和表情回读成功共 549 ms | 1 次，先写文件再打开，未模拟逐字输入和另存为。首次[隐藏启动](results/notepad.jsonl)超时，显示后已核对内容并关闭该测试窗口 |
| [Excel](results/excel.jsonl) | 新建实例和空表 1888 ms，五次筛选均留下正确的 7/40 行，筛选加核对中位数 49.5 ms | COM 操作新建工作簿，未操作筛选下拉菜单。关闭时不保存 |
| [Edge](results/browser.jsonl) | 新配置启动与本地页面准备 567 ms，输入、搜索和回读 39 ms | 单次无头 Edge，使用本地合成页面和随机订单号，不含外网加载 |
| [取消队列](results/cancel.jsonl) | 三个组件各执行一次，首击后取消等待中的第二步，450 ms 后计数仍为 1 | 测试程序 AbortController 队列取消，未测实体 Esc、应用全局热键或撤回已发出的输入 |

## 5. 复现

在项目根目录打开 PowerShell。默认测试不调用在线模型。带 `--live` 的命令从环境变量 `DEEPSEEK_API_KEY` 取密钥并产生用量。结果默认打印为 JSON 行，不覆盖本次记录。

```powershell
node bench/compare.mjs --rounds=5
node bench/compare.mjs --live --rounds=5
dotnet build bench/fixture -c Release
./bench/notepad.ps1
./bench/excel.ps1
node bench/browser.mjs
```

上面的归档测试使用自带执行器，无需第三方客户端。记事本和 Excel 如已有进程会跳过并提示。Edge 使用独立的临时配置文件夹。进行下面的第三方测试时，保持 Windows 桌面解锁，不要同时打开另一个 SkyBenchWindow。

```powershell
node bench/compare.mjs --adapters --rounds=5
node bench/compare.mjs --adapters --live --rounds=5
node bench/window.mjs Mars ThinkFlow Freefall
node bench/window.mjs --live Mars ThinkFlow Freefall
node bench/window.mjs --cancel Mars ThinkFlow Freefall
```

外部依赖使用调研缓存，默认根目录为 `%TEMP%\sky-research-01a2c179`，可用环境变量 `SKY_BENCH_ROOT` 替换。缓存可能被系统清理，不随仓库提交。复现时可按下表恢复，下载后核对 GitHub Release 中对应文件的 SHA-256。

| 项目 | 需要的文件 |
|---|---|
| [Mars 安装包](https://github.com/Mars-CRM-Agent/OpenSkydive/releases/tag/v0.1.68) | 安装到当前用户的 `%LOCALAPPDATA%\Programs\OpenSkydive`。适配器还需将 [源码](https://github.com/Mars-CRM-Agent/OpenSkydive/tree/e0456eabd2e9a7590a2a3684e885e4fecf7b60b1) 放在缓存的 `1` 下，保留 package.json |
| [Freefall 中文版](https://github.com/lingdujieshuo/freefall-windows/releases/tag/v0.2.8) | 解压 portable.zip 至 `bin-check\free`，包含 brain\python\python.exe |
| [ThinkFlow](https://github.com/ThinkFlowLab/openSkydive/releases/tag/v0.3.4) | 7-Zip 解包 Windows NSIS 安装器至 `bin-check\think`，包含 bridge\runtime\python.exe |
| [Freefall 主线](https://github.com/walidboulanouar/freefall/releases/tag/v0.4.0) | 使用 MSI 管理映像解包至 `bin-check\ffup`，包含 PFiles64\Freefall\bin，测试 brain 需要本机端口 18763 空闲 |

**开发建议。** 第一版用一个常驻 Windows 进程、一个明确的目标窗口、一个随时可停的动作队列。默认展示本次允许操作的范围，单独提供预览选项。使用 UIA 定位控件，对有可靠接口的文件与 Excel 操作直接用本地工具。模型请求超时应给出状态并允许取消。动作发出但未得到确认时先回读，避免重复执行。
