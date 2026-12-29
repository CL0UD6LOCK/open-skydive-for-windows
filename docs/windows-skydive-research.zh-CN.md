# Windows 桌面助手调研 · 2026-12-29

后续已完成第一轮 [本机组件测试与复现说明](../bench/README.md)。下文记录测试前的源码调研，实测数据和范围以测试报告为准。

目标是让中文用户在 Windows 上填入 DeepSeek API Key 后，能快速、可控地操作现有窗口，后续能切换其他服务商。优先验证普通电脑上不依赖本地大模型的体验。

## 结论

Freefall 在这组项目里关注度最高，查询时约 4.67 万颗 GitHub 星。其 Windows 主线还处于预览阶段。其余几个项目已经覆盖中文语音、托盘、后台操作、多模型和 DeepSeek 直连。值得投入验证的差异是日常任务完成速度、复杂窗口中的成功率，以及操作失误时能否及时停止。[Freefall 项目](https://github.com/walidboulanouar/freefall)

本次检查了下表 10 个仓库的发布记录和默认分支快照，重点阅读执行、模型适配和 Windows 相关代码。版本链接指向发布记录，源码链接固定在调研时的提交，两者可能存在差异。没有安装、运行这些客户端或调用付费模型。项目自测、用户报告和设计建议分别标注。

## 哪些已经能在 Windows 上使用

| 项目 | 查到的发布版 | 主要能力与限制 |
|---|---|---|
| Freefall 主线 | [v0.4.0](https://github.com/walidboulanouar/freefall/releases/tag/v0.4.0) · MSI | [Windows 客户端](https://github.com/walidboulanouar/freefall/blob/97f98bf46f8c0a16b076d06df7ee9cda64954deb/clients/windows/README.md)支持演练、指引和绑定单个应用的后台模式。无界面客户端缺少授权交互，拒绝 Drive 模式。另有 [DeepSeek 直连适配器](https://github.com/walidboulanouar/freefall/blob/97f98bf46f8c0a16b076d06df7ee9cda64954deb/src/freefall/providers/deepseek.py)。 |
| Mars-CRM-Agent/OpenSkydive | [v0.1.68](https://github.com/Mars-CRM-Agent/OpenSkydive/releases/tag/v0.1.68) · EXE | [Rust 执行器](https://github.com/Mars-CRM-Agent/OpenSkydive/blob/e0456eabd2e9a7590a2a3684e885e4fecf7b60b1/docs/windows-executor.md)结合 UIA 和 Win32。部分 Chromium 应用需要短暂切换焦点。[可配自定义 API](https://github.com/Mars-CRM-Agent/OpenSkydive/blob/e0456eabd2e9a7590a2a3684e885e4fecf7b60b1/docs/relay-providers.md)。 |
| ThinkFlowLab/openSkydive | [v0.3.4](https://github.com/ThinkFlowLab/openSkydive/releases/tag/v0.3.4) · EXE | [快捷键、语音、跨平台界面](https://github.com/ThinkFlowLab/openSkydive/blob/91940718dfd79387d94e7390225da7c806b92033/README.zh-CN.md)和 [DeepSeek 配置](https://github.com/ThinkFlowLab/openSkydive/blob/91940718dfd79387d94e7390225da7c806b92033/docs/models.md)已提供。快速连续点击的演示有额外的本地模型条件。 |
| Anil-matcha/open-skydive | [v0.1.4](https://github.com/Anil-matcha/open-skydive/releases/tag/v0.1.4) · MSI | [源自 Freefall](https://github.com/Anil-matcha/open-skydive/blob/6bfd3c241493bc6109068fadbc0887607bf60f04/LICENSE)。[Windows 任务窗口](https://github.com/Anil-matcha/open-skydive/blob/6bfd3c241493bc6109068fadbc0887607bf60f04/README.md)支持单应用后台执行，需要交互确认的步骤会被拒绝。 |
| aninstein/openskydive | [v1.4.1](https://github.com/aninstein/openskydive/releases/tag/v1.4.1) · Mac | [面向 Apple Silicon](https://github.com/aninstein/openskydive/blob/a65ad808e335c25f39f8d62ebb4866340a5d673f/README.md)。可研究 [如何记录和筛选可复用的导航路径](https://github.com/aninstein/openskydive/blob/a65ad808e335c25f39f8d62ebb4866340a5d673f/src/navigation-learning.mjs)。 |
| lingdujieshuo/freefall-windows | [v0.2.8](https://github.com/lingdujieshuo/freefall-windows/releases/tag/v0.2.8) · EXE / ZIP | [中文托盘、语音、指引、后台与接管](https://github.com/lingdujieshuo/freefall-windows/blob/7812d2a648657771d8d686844145329b51460d24/README.md)，支持 DeepSeek 和自定义接口。很适合作为首个产品对照。 |
| wuhene/freefall-windows | [v0.3.3](https://github.com/wuhene/freefall-windows/releases/tag/v0.3.3) · ZIP | [WPF 与跨应用输入](https://github.com/wuhene/freefall-windows/blob/a43194b5eaf116c5cff2f49af93f2d7764d1d64e/README.zh-CN.md)。[DeepSeek Harness 会话](https://github.com/wuhene/freefall-windows/blob/a43194b5eaf116c5cff2f49af93f2d7764d1d64e/harness.py)依赖本机 DSH 环境，评估时需区分账号接入和 API 直连。 |
| Dezijer/freefall-windows | [windows-0.2.1-preview.1](https://github.com/Dezijer/freefall-windows/releases/tag/windows-0.2.1-preview.1) · MSI | [原生托盘与单应用后台模式](https://github.com/Dezijer/freefall-windows/blob/6499eb2eb8d9bf6bfd8fb115af370babe6ba0652/clients/windows/DESKTOP.md)，适合对照桌面授权流程。 |
| jockeyvv/freefall-win11 | [v0.3.14](https://github.com/jockeyvv/freefall-win11/releases/tag/v0.3.14) | [Windows 11 视觉操作与任务授权](https://github.com/jockeyvv/freefall-win11/blob/cd096fe7f11f329dc6dd1bee4f6b84c6c774ba2c/README.zh-CN.md)，可观察整次授权和逐步确认的取舍。 |
| ChenlizheMe/deepseek-open-skydive | [v1.0.0](https://github.com/ChenlizheMe/deepseek-open-skydive/releases/tag/v1.0.0) · ZIP | [中文界面、DeepSeek Key 和语音](https://github.com/ChenlizheMe/deepseek-open-skydive/blob/35c9ad9aafb7a10005b1aa3cf775a969b6d17a4d/README.md)。作者说明默认 All 可运行模型生成的 Python，若试用先关 All。[耗时统计](https://github.com/ChenlizheMe/deepseek-open-skydive/blob/35c9ad9aafb7a10005b1aa3cf775a969b6d17a4d/skydive/latency.py)可借鉴。 |

另外两项参考是 [DeepSeek Harness 官方 Computer Use](https://api-docs.deepseek.com/guides/computer_use/) 与 [微软 UFO²](https://github.com/microsoft/UFO)。前者是检验 DeepSeek 自身能力的对照，后者把 Windows 控件、系统接口和视觉结合起来。另可参考 [Windows-Use](https://github.com/Jeomon/Windows-Use) 如何用控件文本驱动无视觉模型。

## 为什么演示很快，日常操作却可能慢

1. **动作时间和任务时间差异很大。** Mars 在 Mac 上的计算器按钮测试中位数为 147 ms。另一组自然语言任务加入模型后，三个任务、四个模型合并的中位数为 12.2 秒。两组任务不同，不能相减推算推理耗时。作者明确说明尚无同条件 Windows 对比。[项目自测](https://openskydive.bot/benchmarks.html) · [方法与限制](https://github.com/Mars-CRM-Agent/OpenSkydive/blob/e0456eabd2e9a7590a2a3684e885e4fecf7b60b1/docs/benchmarks.md)
2. **高频点击可以在本机完成。** ThinkFlowLab 测试中，Windows 安装版在 60 秒内默认命中 17 次，加入本地 GUI-Actor-2B 后两轮分别命中 146、149 次。Windows 用 A100 80 GB，云端用 Claude Haiku，样本很小。不能据此预测家用电脑的 DeepSeek 表现。[测试配置与数据](https://github.com/ThinkFlowLab/openSkydive/blob/91940718dfd79387d94e7390225da7c806b92033/docs/benchmarks.md)
3. **动作拆得太细。** 一份 Windows 用户报告记录了三文件归档共 18 步、21 次模型请求、约 324 秒。另一份报告描述 Excel 筛选菜单被授权框抢走焦点。这些是复现线索，不能当平均成绩。[归档案例](https://github.com/ThinkFlowLab/openSkydive/issues/1092) · [Excel 案例](https://github.com/ThinkFlowLab/openSkydive/issues/1089)
4. **本地准备也能花掉几秒。** Mars 曾反复启动 PowerShell 探测浏览器调试端口，每次约 2–3 秒。该问题已关闭，当前实现按进程缓存确定的探测结果。[历史问题](https://github.com/Mars-CRM-Agent/OpenSkydive/issues/272) · [当前代码](https://github.com/Mars-CRM-Agent/OpenSkydive/blob/e0456eabd2e9a7590a2a3684e885e4fecf7b60b1/src/executor/cdp.js#L125-L133)

## 建议借鉴的实现

- **减少第一步等待。** [Freefall 规划循环](https://github.com/walidboulanouar/freefall/blob/97f98bf46f8c0a16b076d06df7ee9cda64954deb/src/freefall/brain/loop.py#L1-L8)边接收模型输出边把完整指令排队，单独按顺序校验和执行。窗口切换时给目标重新定位，过期指令作废。[DeepSeek 适配](https://github.com/walidboulanouar/freefall/blob/97f98bf46f8c0a16b076d06df7ee9cda64954deb/src/freefall/providers/deepseek.py)默认关闭思考并采用 0–1000 坐标。该约定由适配层处理，其他模型可以有不同的坐标体系。
- **减少云端往返。** [Mars 执行引擎](https://github.com/Mars-CRM-Agent/OpenSkydive/blob/e0456eabd2e9a7590a2a3684e885e4fecf7b60b1/src/engine.js#L1-L7)一次接收多个步骤，在本机检查控件或画面变化，等待中也能停止。优先将打开应用、文件批处理、写入并回读等确定性操作封装为带前置条件的工具。
- **保持最新画面。** [ThinkFlowLab 屏幕流](https://github.com/ThinkFlowLab/openSkydive/blob/91940718dfd79387d94e7390225da7c806b92033/bridge/openskydive_bridge/screen_stream.py)让本地观察程序获取新帧。只在需要视觉推理时上传授权区域。控件和截图都带上窗口标识和版本，避免窗口变了还按旧编号执行。[Freefall 旧控件编号问题](https://github.com/walidboulanouar/freefall/issues/3524)
- **分开测快捷指令和通用能力。** [中文分支](https://github.com/lingdujieshuo/freefall-windows/blob/7812d2a648657771d8d686844145329b51460d24/clients/windows-app/src-tauri/src/agent.rs#L206-L224)专门匹配“打开记事本”。测试时加上未写进规则的同义说法、不同应用和新文件名，区分规则命中率与模型泛化能力。

## 第一轮 Windows 实测方案

先比较 lingdujieshuo、Mars 和自己的最小原型。用同一台电脑、同一显示缩放和网络、相同的 DeepSeek 官方端点与模型，记录思考模式、提示词、后台模式和授权策略。无法统一的配置单列。先做纯文字任务，语音转写另测。

| 测试任务 | 独立验收方式 | 想发现的问题 |
|---|---|---|
| 在已打开的空白记事本写入指定中文、换行、表情并另存 | 读取临时目录中的新文件，比较完整内容 | 中文输入丢字、覆盖旧文件、虚报完成 |
| 将指定的三个测试文件归档，保留相似文件名的干扰项 | 对比归档前后目录、文件内容及干扰项 | 逐个剪贴、重复调用、误选 |
| 从本地测试网页读取随机订单号，写入指定记事本窗口 | 检查目标内容和另一个窗口中的哨兵文本 | 跨应用定位和焦点误切 |
| 执行中打断，再切到另一个输入框 | 记录停止信号后发出的输入，检查另一个窗口未变化 | 取消未生效、残留按键或队列 |

先各跑 5 次定位问题，冷启动和热启动分开。记录下达指令到首次有效动作的时间、验证完成时间、模型请求数、输入输出用量、重试、授权等待和最终结果。失败与超时单列，报告成功率与中位数。任何写错窗口或停止后继续输入都单独报告。文件任务分别标明是否允许直接调系统 API，确保比较公平。

**技术选择先留到测试之后。** 如果等待主要集中在云端，优先减少请求并让执行与生成重叠。如果相同动作在本地仍慢，先看控件读取、进程探测和固定等待。第一版可以用 .NET 做小型 Windows 执行程序来测这些开销，再决定是否引入 Rust 或复用现成执行器。
