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

## Verify locally

Build with `dotnet build src/OpenSkydive/OpenSkydive.csproj -c Release -p:DevTools=true -o artifacts/dev`. Run the development executable from an empty working directory, one check at a time, with an idle desktop.

* `--execution-test` injects a stale ID, a premature finish and delayed result verification. It checks that two real inputs suffice and that an independent assessment cannot override the result check.
* `--execution-live` uses the configured model and an isolated test window. The first control reveals that the primary path is unavailable. The model must choose an alternative and observe the result.
* `--activation-live`, `--menu-live` and `--recovery-live` exercise selection, activation, menus and scrolling in local windows.
* `--workflow-drawing-live` needs an otherwise closed Paint and a vision model. It uses actual mouse input and the clipboard. Local test windows stand in for recording and delivery. The check compares received pixels with the verified output.
* `--update-live` downloads the public stable MSI and verifies its size and digest without installing it.
