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

The browser checks the document identity and full address again after capturing pixels. If a page changes between the controls read and the image, the agent drops the stale observation and rechecks the page with short delays. Only observations are retried. A completed submission moves to receipt checks and cannot trigger a second submission.

Recognized password fields are excluded from the control list. The capture path masks their visible rectangles before resizing, OCR and JPEG encoding. If a protected region cannot be located, the image is withheld. Custom surfaces can omit accessibility metadata, so other private content may still appear.

The executor reads Windows UI Automation directly. During the [Windows-MCP source review](https://github.com/CursorTouch/Windows-MCP/tree/ac46422f5803fe13d9f20a05f17b20b6f80f4c86/src/windows_mcp) we borrowed three design ideas and implemented them in C# with no new service or runtime dependency.

* [Batch property reads](https://github.com/CursorTouch/Windows-MCP/blob/ac46422f5803fe13d9f20a05f17b20b6f80f4c86/src/windows_mcp/tree/cache_utils.py#L60-L132). A scan includes available shortcuts, slider ranges and scroll percentages. Zero is a valid value. Browser documents filter offscreen elements before marshaling and use cached link hints. The executor still checks the live destination before input.
* [Compact observations](https://github.com/CursorTouch/Windows-MCP/blob/ac46422f5803fe13d9f20a05f17b20b6f80f4c86/src/windows_mcp/tree/views.py#L39-L124). A scan retains up to 512 actionable controls and reports overflow in `omitted`. The planner gets up to 128 per page, with focus, label overlap, selected controls and uncommon roles informing the first page. IDs and positions remain stable within the snapshot. `{"inspectPage":2,"actions":[],"finish":false}` asks for another page from the same observation. Each additional page costs a model request, with no input or fresh capture. Repeated pages, mixed navigation and input, and IDs from outside the current page trigger replanning.
* [Local condition waits](https://github.com/CursorTouch/Windows-MCP/blob/ac46422f5803fe13d9f20a05f17b20b6f80f4c86/src/windows_mcp/tools/input.py#L560-L637). A single `{"op":"wait","waitFor":{"role":"Edit","focused":true}}` polls locally for an editable field with keyboard focus. An optional `name` matches a case-insensitive label fragment. Conditions must match one control. A timeout or surface change returns control to the planner for a fresh observation. Waiting never confirms the requested operation.

## Working with control state

* `{"op":"setRange","id":5,"value":42}` requests an absolute value on one writable UI Automation slider. The executor checks the live element, bounds and previous value before writing. The planner gets a fresh observation to catch rounding or a delayed response. Custom canvases without a range provider still need visual interaction.
* `{"op":"wait","waitFor":{"name":"Grid","state":"On"}}` polls for a state on the same control. The supported states are `On`, `Off`, `Selected`, `Unselected`, `Expanded` and `Collapsed`. With `{"name":"Cancel import","gone":true}`, a previously visible match must be absent in two consecutive nonempty, complete observations. Disappearance alone cannot establish that an import succeeded.
* Local routines skip a target whose requested state is already visible. A pending transition can wait once for acknowledgement, and a temporarily absent next control can reappear at a different position. The interpreter rebinds each unique label and checks its role. Skipped transitions do not earn credit toward skill promotion.

## Learning across tasks

Before the first click on a practice surface, the model weighs the cost of a local loop against the delay of repeated remote decisions. It can write a small JSON program, adapt a known one or keep deciding step by step. The interpreter has no shell, file access or arbitrary code execution. Each input goes through the existing checks. A target that moves away from a fixed change detector can trigger early replanning.

* **Control transitions.** For example, `{"routine":["selected","on"],"targetIds":[6,2],"actions":[],"finish":false}` selects a row, then checks an option. The two IDs belong to the first observation only. Each step resolves a unique current label, checks the starting state, dispatches once and verifies the resulting state on a fresh observation. A lost target, duplicate label or unexpected state returns control to the planner. The interpreter can also expand a tree, focus a field or uncheck an option. It stores only the operation sequence after every transition has been observed.
* **Visual signals.** Repeated visual rules can reuse trigger types, colors, memory modes and timing. The model supplies new regions, click points, counts, and a budget. The regular pointer compiler validates the resulting program. Promotion requires actual responses, a subsequent change of scene and a result assessment.
* **Workflow structure.** A successful run can teach the planner how phases depended on each other. Only the abstract structure is offered as an example. Each new goal must supply its own phase spans, destinations, recipient and authorization. Partial workflows and cleanup after failure do not qualify.
* **Image verification.** Once an outgoing attachment is verified, the library credits the draft method used at dispatch and any independent visual receipt method. It ranks small and regular previews separately for each stage. A preferred method that was tried and failed loses priority when another succeeds. An unconfirmed submission teaches nothing. Every attempt checks fresh evidence.

For a single repeated color or change rule, the executor also learns within a run. It samples the area while waiting, records which samples responded at dispatch, and waits for them to return to the idle appearance. A strong first example lets a narrower cue trigger subsequent responses in the same region. The executor still checks the live signal before clicking. It retains the original click point, color constraint and action budget. This temporary mask expires with the program. It cannot anticipate a cue by timing or learn from a first signal too small to trigger.

For example, `{"routine":["on","off"],"forEach":true,"targetIds":[1,2,3,4],"actions":[],"finish":false}` applies the same pair of operations twice. The compiler also folds an expanded list into a loop when the pattern repeats exactly. A control program has at most eight instructions per group and binds up to 32 distinct targets in complete groups.

The model can supply a `skillId` with fresh bindings, retain instructions with `use` or generate new code. Up to three learned candidates per kind are ranked by observed outcomes. Two consecutive recorded misses suppress a suggestion. A successful modified program gets a separate entry. This learning changes local templates and their ranking. Model weights stay unchanged.

Releases include four generic templates in `SkillLibrary.BuiltIns` for shape tracking, fixed-region change detection, checking and unchecking options. The planner sees compatible defaults alongside learned variants, deduplicated by program ID. To ship a new skill, review its parameter-free rules, add them to the catalogue and test with different bindings. Packaging never reads personal skill files.

Type **manage skills** to inspect counts, remove entries or turn off learning and retrieval. Both memory and skills must be enabled. Up to 64 entries are stored in `%LOCALAPPDATA%\OpenSkydive\skills-v1.dat`, encrypted for the current Windows user. The skill file excludes user text, labels, process names, contacts, paths, screenshots and coordinates. Relevant templates may be included in model requests.

## Local visual probes

When an application shows an unnamed image, the planner can propose a short, read-only program such as `"probes":["detail","delta"]`. The executor accepts up to three distinct operations, appends missing fallbacks, and tries the last successful method first within this delivery. After a verified outgoing attachment it can remember which comparison worked.

| Operation | Observation |
| --- | --- |
| `box` | Compare the proposed region against a reference using the local frame. |
| `detail` | Recheck small or thin features using the higher-resolution image already captured. |
| `delta` | Bound the changed pixels within the proposed draft area and compare their contents against the reference. This requires the same surface before and after paste. |

A match returns a region. Only the normal executor can perform input. It checks the recipient, single attachment, current draft and destination. The model gets a specific observation request if a check fails. After dispatch, only receipt verification is allowed. The first consumer of this mechanism is image delivery. The instruction list cannot run shell commands, paste again, click, or replace those checks.

Scrollable editors may show only the top or bottom of a thumbnail. The executor can match a newly changed tile inside the reviewed draft against the corresponding edge of the source. This requires at least half the image, a stronger visual match and an independently identified single draft. A receipt still needs the complete image or explicit file evidence.

The library can prioritize a local refinement such as correcting the aspect ratio (`fit`) or finding the visible thumbnail boundary (`tile`). Only drafts can use the latter. These refinements stay inside the executor and require the same before-and-after checks on reuse.

The executor prefers a Send button. If none is available or a click failed **before dispatch**, it can use Enter or Ctrl+Enter with a known shortcut and the original keyboard focus. The attachment stage has its own deadline so that a stalled review can still leave time to stop a paired session. User cancellation takes precedence over cleanup.

## Verify locally

Build with `dotnet build src/OpenSkydive/OpenSkydive.csproj -c Release -p:DevTools=true -o artifacts/dev`. Run the development executable from an empty working directory, one check at a time, with an idle desktop.

* `--skills-test` checks binding, reload, invalidation, redaction and corruption handling. `--skills-live` also asks the configured planner to decompose multi-app tasks without dispatching input.
* `--state-test` uses real WPF controls to check stale slider snapshots, negative fractional values and a delayed checkbox that moves. `--state-live` asks the configured model to operate the temporary slider. The offline `--observation-test` also writes and reads back an HTML slider on local pages in both browsers and checks transient disappearance in WPF.
* `--skill-window-test` and `--skill-window-live` operate six temporary WPF windows with different labels, reversed layouts and up to 12 controls. The first uses a fixture transport, the second uses the configured model. Both reload an isolated skill file between tasks and test alternating operations across two and three groups.
* `--repeat-pointer-test` and `--repeat-pointer-shape-test` use different moving shapes on local pages in Edge and count trusted hits and errors. `--repeat-pointer-live` opens the public Aim Trainer in an isolated browser. Run them from the same temporary directory to share their test library. Inspect the final screenshot and compare routing calls, execution calls and local frames separately.
* `--skill-workflow-live` uses the configured planner, a cold Paint window, a local recording switch and a local receiver. It verifies handoff and retention without contacting a messaging service.
* `--reaction-adaptive-test` and `--reaction-adaptive-chrome-test` run isolated local pages in Edge and Chrome with scripted planner replies. The signal narrows after the first of five randomized trials. The page counts trusted mouse clicks and rejects early or extra clicks. `--reaction-program-test` uses the configured model and a full-area signal.
* `--probe-test` checks thin lines, stale frames, conflicting targets, duplicate prevention and painted button recognition using generated pixels and local OCR. It reloads an isolated library and checks how many comparisons the next task needs for a tiny or clipped preview.
* `--probe-live` sends the generated test window image to the configured planner and validates the returned proposal without clicking.
* `--workflow-test` covers a local WPF receiver, file-drop paste, one-shot clicks and keyboard submission, focus loss, delayed receipts and paired cleanup after a stalled review.
* `--work-edge-test` and `--work-chrome-test` use isolated local pages with a password box, a template editor and a delayed receipt. They force an address change or a full navigation during the request for vision, inspect masked JPEG pixels and verify one edit and one local submission despite premature completion proposals.
* `--draft-live` uses the configured model on a local receiver with a clipped thumbnail. It resumes a workflow with a generated image and a running local sampler, verifies the outgoing image and stops the sampler. Neither check contacts a messaging service.
* `--observation-test` uses temporary Edge and Chrome profiles, a generated local page, a native WPF list and a fake model transport. It reports seven warm tree scans per browser, the median and the serialized size of identical controls. These timings exclude model inference, browser startup, target binding and input.
* `--observation-live` additionally sends generated control rows to the saved provider (or the environment default), checking which IDs the model proposes. It dispatches no proposed actions.
* `--execution-test` injects a stale ID, a premature finish and delayed result verification. It checks that two real inputs suffice and that an independent assessment cannot override the result check.
* `--execution-live` uses the configured model and an isolated test window. The first control reveals that the primary path is unavailable. The model must choose an alternative and observe the result.
* `--activation-live`, `--menu-live` and `--recovery-live` exercise selection, activation, menus and scrolling in local windows.
* `--workflow-drawing-live` needs an otherwise closed Paint and a vision model. It uses actual mouse input and the clipboard. Local test windows stand in for recording and delivery. The check compares received pixels with the verified output.
* `--update-live` downloads the public stable MSI and verifies its size and digest without installing it.
