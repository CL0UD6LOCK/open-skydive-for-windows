# Execution and recovery

An agent runs one execution loop per workflow stage. The model proposes an action and can describe its intended effect in `move`. The executor validates the proposal, dispatches it if allowed, and supplies the next observation. Results from earlier stages stay with the workflow runner.

| Signal | Meaning |
| --- | --- |
| `move.observe` | Request controls, vision or a detailed image on the next turn. Capture permissions and mandatory checks still apply. |
| `execution.recent` | Up to six proposals with their intended effects and dispatch status. A skipped proposal caused no input. |
| `change` | A window, navigation, control or pixel change since dispatch. Unchanged controls alone say nothing about pixels. |
| `obstacle` | A reason to reconsider the next action. A fresh proposal goes through the same validation as the original. |
| `checkResult` | Check the latest observation for the requested result. Give evidence or continue the unfinished work. |

Repeated inputs or consecutive blocked plans can trigger an independent assessment. The reviewer sees the current goal, revisions and fresh observations. It cannot dispatch actions. A stage with an `IResultCheck` still needs to pass that check before handing off its output.

Only recoverable failures request a new plan. The loop allows four consecutive replans without a dispatch. It preserves existing limits on duplicate sends and destructive actions. Cancellation, loss of the verified target and uncertain partial input do not authorize a replay.

## Observing a busy window

The executor reads Windows UI Automation directly. During the [Windows-MCP source review](https://github.com/CursorTouch/Windows-MCP/tree/ac46422f5803fe13d9f20a05f17b20b6f80f4c86/src/windows_mcp) we borrowed three design ideas and implemented them in C# with no new service or runtime dependency.

* [Batch property reads](https://github.com/CursorTouch/Windows-MCP/blob/ac46422f5803fe13d9f20a05f17b20b6f80f4c86/src/windows_mcp/tree/cache_utils.py#L60-L132). A scan includes available shortcuts, slider ranges and scroll percentages. Zero is a valid value. Browser documents filter offscreen elements before marshaling and use cached link hints. The executor still checks the live destination before input.
* [Compact observations](https://github.com/CursorTouch/Windows-MCP/blob/ac46422f5803fe13d9f20a05f17b20b6f80f4c86/src/windows_mcp/tree/views.py#L39-L124). A scan retains up to 512 actionable controls and reports overflow in `omitted`. The planner gets up to 128 per page, with focus, label overlap, selected controls and uncommon roles informing the first page. IDs and positions remain stable within the snapshot. `{"inspectPage":2,"actions":[],"finish":false}` asks for another page from the same observation. Each additional page costs a model request, with no input or fresh capture. Repeated pages, mixed navigation and input, and IDs from outside the current page trigger replanning.
* [Local condition waits](https://github.com/CursorTouch/Windows-MCP/blob/ac46422f5803fe13d9f20a05f17b20b6f80f4c86/src/windows_mcp/tools/input.py#L560-L637). A single `{"op":"wait","waitFor":{"role":"Edit","focused":true}}` polls locally for an editable field with keyboard focus. An optional `name` matches a case-insensitive label fragment. Conditions must match one control. A timeout or surface change returns control to the planner for a fresh observation. Waiting never confirms the requested operation.

## Verify locally

Build with `dotnet build src/OpenSkydive/OpenSkydive.csproj -c Release -p:DevTools=true -o artifacts/dev`. Run the development executable from an empty working directory, one check at a time, with an idle desktop.

* `--observation-test` uses temporary Edge and Chrome profiles, a generated local page, a native WPF list and a fake model transport. It reports seven warm tree scans per browser, the median and the serialized size of identical controls. These timings exclude model inference, browser startup, target binding and input.
* `--observation-live` additionally sends generated control rows to the saved provider (or the environment default), checking which IDs the model proposes. It dispatches no proposed actions.
* `--execution-test` injects a stale ID, a premature finish and delayed result verification. It checks that two real inputs suffice and that an independent assessment cannot override the result check.
* `--execution-live` uses the configured model and an isolated test window. The first control reveals that the primary path is unavailable. The model must choose an alternative and observe the result.
* `--activation-live`, `--menu-live` and `--recovery-live` exercise selection, activation, menus and scrolling in local windows.
* `--workflow-drawing-live` needs an otherwise closed Paint and a vision model. It uses actual mouse input and the clipboard. Local test windows stand in for recording and delivery. The check compares received pixels with the verified output.
* `--update-live` downloads the public stable MSI and verifies its size and digest without installing it.
