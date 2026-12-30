<div align="center">

<img src="docs/icon.png" alt="" width="68">

# OpenSkydive for Windows

**An open-source Computer Use agent for Windows 11, inspired by Skydive.**

Tell it what you want by text or voice. Watch a second cursor work across your apps.<br>
Add instructions while it works, or press **Esc** to stop.

[**Download for Windows x64 ↗**](https://github.com/CL0UD6LOCK/open-skydive-for-windows/releases/latest/download/OpenSkydive-Setup-x64.msi) · [简体中文](README.zh-CN.md) · [Quick start](#install-and-try-it) · [API setup](#connect-a-model) · [Releases](https://github.com/CL0UD6LOCK/open-skydive-for-windows/releases) · [MIT](LICENSE)

<img src="docs/handoff.gif" width="100%" alt="The second cursor calculates the square root of 30 in Windows Calculator. OpenSkydive writes 5.477 to Notepad and recalls the number in a follow-up.">

<sub><b>Calculator → Notepad → Chat</b>　·　 One task across two Windows apps, then a follow-up using the same conversation.</sub>

</div>

## See it in action

> Use Calculator to find the square root of 30. Round to three decimal places and write the result in Notepad. Include the local date and time, a short test sentence, and the smallest and largest primes between 100 and 150.

In the recording above, Calculator displays `5.477225…`. The agent types **5.477** into Notepad with the other requested details. Ask “What was the rounded value?” and it answers from the conversation without running Calculator again.

### Play two cards in Slay the Spire 2

> Strike the enemy on the right, then play Defend. Stop before ending the turn.

<img src="docs/spire-turn.gif" width="100%" alt="OpenSkydive drags Strike onto the rightmost enemy, checks the new hand, then plays Defend. The End Turn button stays untouched.">

The enemy goes from **13 HP to 7**. The remaining cards shift, so OpenSkydive reads the screen again before picking up Defend. The player gains **5 Block** and keeps control of the turn.

<details>
<summary><strong>Watch the targeting close-up</strong> · Pick the lowest HP among three enemies</summary>

> Play Twin Strike against the enemy with the least health, then stop.

<img src="docs/spire-target.gif" width="756" alt="Three enemies have 8, 33 and 13 HP. The pointer holds Twin Strike, aims at the one with 8 HP and releases. Both hits land.">

DeepSeek Flash chose the **8 HP** enemy from the game window. OpenSkydive held the mouse button through the drag and released over the target. Both hits landed.

</details>

These clips show a single-player run using window images and foreground mouse input. The recording build logged the pointer path for the enlarged blue cursor. The clips are cropped and retimed. No game API or scripted card coordinates were used.

To try it, enable **… → Settings → Use primary mouse for drags and canvas marks**. Leave the mouse still while it moves. The bar hides when it overlaps the game during continuous play. **Ctrl + Alt + Space** brings it back and pauses the task.

### Keep track of a tab as the others move

> Close the first Orbit tab in Chrome, maximize the window, switch to the last Orbit tab and ask what day it is.

<img src="docs/browser.gif" width="100%" alt="Chrome has eight tabs including two named Orbit. The first match closes. The other moves from position six to five, receives focus and accepts a single submission.">

The target moves from **tab 6 to tab 5**. OpenSkydive follows the original tab and submits the question once. This recording uses a separate Chrome profile and a local test page called Orbit. The page acknowledges receipt without contacting a chat service.

### Click a control or write a whole table

| Follow the pointer | Turn scores into a ranking |
| :--- | :--- |
| [![A magnifier follows the blue pointer through 48 × 25 in Windows Calculator.](docs/cursor.gif)](docs/cursor.gif) | [![A new Excel workbook fills with seven teams, sorted by total score and checked against the input.](docs/spreadsheet.gif)](docs/spreadsheet.gif) |
| **“Multiply 48 by 25 in Calculator.”** A 3× close-up follows the real button presses. The agent reads **1,200** from the display. | **“Rank the teams by total score in a new workbook.”** The agent writes the supplied scores to desktop Excel, formats the table and reads back all seven rows. The workbook stays unsaved. |

<details>
<summary>Copy a complete Excel example</summary>

```text
Create a new Excel workbook. Rank these teams by total score, highest first.
Use columns Rank, Team, Design, Code and Total. Do not save.
Atlas 42 38 80
Nimbus 48 46 94
Orbit 38 39 77
Delta 45 43 88
Lumen 46 45 91
Vega 40 42 82
Pixel 38 35 73
```

</details>

### React to what changes on screen

| Navigate around an obstacle | Calibrate a 3D view |
| :--- | :--- |
| [![The blue square follows a path under a barrier to reach the orange marker.](docs/tracking.gif)](docs/tracking.gif) | [![Three right-arrow pulses move an orange cube toward the center of a 3D viewport.](docs/viewport.gif)](docs/viewport.gif) |
| **“Reach the orange marker without touching the wall.”** The agent observes the moving square and changes direction with the arrow keys. The dotted line shows the recorded path. | **“Center the orange cube using the arrow keys.”** A short press reveals how the camera responds. Two more adjustments bring the cube within **1.6% of the viewport width** of center in this run. |

These two demos use developer test windows. The controller observes pixels and sends keyboard events. A model identifies the goal and local tracking handles rapid corrections. Performance in other apps depends on the scene, controls and model.

<sub>Recorded on Windows with Chinese prompts. English examples are shortened translations. The GIFs use cropped views, timing edits and explanatory overlays. Click a small demo to enlarge it.</sub>

## How it works

- **Find the target.** Describe the task in English or Chinese. The agent uses the request and recent conversation to choose a window and match the relevant controls.
- **Act and check.** It uses Windows accessibility controls, keyboard input and a visible software cursor. When controls are missing, automatic vision can inspect a window image. Some tasks use native app features, including Excel automation.
- **Read embedded views.** On supported desktop panels, the agent looks for visible buttons, links and input fields first. If the view responds slowly, it rechecks the target and focus without repeating the click.
- **Follow the pointer.** The blue pointer stays at the last action while the agent checks the screen or waits for the model. It disappears when you pause, cancel, or finish. The agent can drag within both web and desktop canvases.
- **Reveal hidden actions.** Ask for a menu item or a tool on a card. The agent can hover without clicking, wait for a new control, then select it. If a menu collapses immediately, move the primary pointer inside the app or enable **Full mouse compatibility** for this session.
- **Open a file in a desktop editor.** Give the app name and one quoted local path, for example `Open "C:\Photos\portrait.jpg" in my photo editor and isolate the subject. Leave it unsaved.` Name the editor you use. OpenSkydive checks the file picker and active document title before editing. For small controls it may send an enlarged crop of the same frame to the model.
- **Find a local file by description.** Try `Where is the latest internship résumé on my desktop? Just give me the path.` Follow up with `Open that one.` A time-limited search covers common folders. To resolve ambiguity the model may receive up to 12 filenames, folder categories, modification times and sizes. The search does not read file contents.
- **React to visual cues locally.** Try “Start the exercise, click once each time the background turns green and stop after five rounds.” The model can write a temporary visual program that waits for colors, scene changes or a matching shape before clicking. Each batch runs for up to 64 clicks or 30 seconds before another visual review. It operates in the target window and cannot run shell commands.
- **Click successive targets.** Try “Finish the sequence of targets on the current page and stop at the results.” The model selects an area, a graphic and a click budget. Against a plain background, the second cursor can follow each new appearance locally without a model request per click. If the target disappears, multiple matches appear or the scene changes, the model checks the screen again. Press **Esc** to stop.
- **Move through a scene.** With a running scene in focus, try `Move slowly for 15 seconds and adjust direction as you go.` The model can hold two movement keys (WASD or arrows), release them separately, and adjust from a new screenshot. Response time depends on model latency. Esc interrupts the task.
- **Draw on a canvas.** On a blank canvas, try `Draw a simple house with a door.` Or ask for a freehand landscape using only a brush. A stroke can pass through multiple points before the pointer lifts. If the editor ignores the second cursor, enable **Full mouse compatibility** in settings. This temporarily moves your primary pointer.
- **Reuse a screenshot.** Try `Isolate the person in my last screenshot and leave the background transparent.` The agent opens a temporary PNG copy in a local editor. You can name the clipboard, this chat's last capture, or the latest file in Windows Screenshots. Copy the intended image again if the clipboard has changed. Automatic vision can see the open image.
- **Edit on a canvas.** With automatic vision on, the agent can combine desktop editing shortcuts with controls in a dialog and return to the same document. Try it on a copy first.
- **Bring back a hidden app.** OpenSkydive can use a registered Start menu entry to bring supported desktop apps back from the system tray, including apps whose main window belongs to a helper process. It can match a verified localized name or executable name.
- **Work across windows.** Try “Start a timer, finish the target exercise in the current browser, then stop the timer.” The model groups related steps before taking action. Expand the conversation to follow progress. “Current” refers to the window you were using when you asked. The starting app must expose recognizable start and stop controls to Windows.
- **Retry a missing app.** If a phase finishes and the next app cannot be found, type “continue” when prompted. The agent locates the app again and rechecks any output file before proceeding. The checkpoint lives in memory for the current conversation. An uncertain send is never retried automatically.
- **Pass a new file to the next step.** If you explicitly request delivery, OpenSkydive can pass a recording to a named desktop chat. It checks which process was writing the new file, waits for it to close and verifies the attachment and recipient. It checks the corresponding Windows media folder and any local directories in `OPENSKYDIVE_OUTPUT_FOLDERS` (separated by semicolons). Automatic delivery requires an unambiguous file and a client that supports pasting files.
- **Check outgoing messages.** When asked to message a specific recipient, the agent replaces a verified draft in that conversation or reuses it if it already matches. It can choose a button or keyboard shortcut for text and try another approach before submission. It distinguishes stickers from emoji. After picking a sticker it checks the conversation, clicks Send once if the sticker is still a draft, and looks for a new outgoing message before reporting success.
- **Change direction.** Press **Ctrl + Alt + Space** during a task to pause and add constraints. Save recurring preferences or aliases in **Manage memory**.

Desktop Word and Excel are required for their respective workflows. For another cross-app task, try “Take a desktop screenshot and put it in a new Word document.”

## Install and try it

1. On **Windows 11 x64**, download `OpenSkydive-Setup-x64.msi` from [Releases](https://github.com/CL0UD6LOCK/open-skydive-for-windows/releases/latest). The installer includes the runtime. It is unsigned. Compare the SHA-256 with the release notes before running it.
2. Close any running copy. Install for your Windows account and open **OpenSkydive for Windows** from Start.
3. Open **… → ⚙**. Set up a provider below, then select **Test connection**. This sends a small JSON request that may be billed. It does not test image support.
4. Open an empty app window, press **Ctrl + Alt + Space** and type your request. Start with a disposable document.

| Shortcut | Action |
| --- | --- |
| Ctrl + Alt + Space | Summon the bar. During a task, pause and add instructions. |
| Enter / Shift + Enter | Send / insert a line break |
| Ctrl + M / Ctrl + H | Toggle local dictation / conversation history |
| Esc | Stop future actions. Previous clicks and edits remain. |

The bar briefly hides if it would block a click. Enable **Hide the bar during tasks** to hide it throughout an operation, except during voice listening. When dictation stays on after you submit, recognized follow-ups can change the running task. Say “stop” or “停止” in the selected language to stop.

## Switch languages

Open **… → ⚙ → 语言 / Language** and choose **English** or **简体中文**. The app starts in Chinese on Chinese Windows and English elsewhere. It remembers your choice after restart. Switching changes the interface, model response language, dictation and read-aloud voice. You can type in either language and refer to controls in the other. Existing messages, names and literal text stay as entered.

For voice, install the matching Windows desktop speech recognition pack and voice, and allow microphone access. Changing languages stops active dictation. Some low-level diagnostic details may appear in their original language.

## Connect a model

### Use an existing API key

On startup the app checks, in order, a saved profile, `OPENSKYDIVE_BASE_URL`, `DEEPSEEK_API_KEY`, then `OPENAI_API_KEY`. If you already set a provider key in Windows, restart the app. You can also add it under **Edit environment variables for your account → User variables → New**. Restart the launching shell to pick up changes.

| Provider | Key variable | Model ID and optional override |
| --- | --- | --- |
| [DeepSeek](https://platform.deepseek.com/api_keys) | `DEEPSEEK_API_KEY` | `deepseek-flash` · `DEEPSEEK_MODEL` |
| [OpenAI](https://platform.openai.com/api-keys) | `OPENAI_API_KEY` | `gpt-4.1-mini` · `OPENAI_MODEL` |
| OpenAI-compatible endpoint | `OPENSKYDIVE_API_KEY` | Set `OPENSKYDIVE_MODEL` and `OPENSKYDIVE_BASE_URL` together |

You can instead choose a provider, enter a model ID and paste a key in Settings. **Save locally** saves one profile, including its key, encrypted for your Windows account using DPAPI. Without saving, edits last for the session. **Clear saved profile** removes that profile and reloads environment settings. Environment variables are readable by other processes under your account. Do not put secrets in a repository, prompt or issue.

### Use a local model

1. Start [Ollama](https://ollama.com/) with a model installed, or load a model and start the local server in [LM Studio](https://lmstudio.ai/).
2. Click **Find local models**. OpenSkydive queries `/v1/models` on `127.0.0.1:11434` and `127.0.0.1:1234` without a key. Click again to cycle between available servers.
3. Pick a chat model that returns JSON. Leave the key blank if the loopback server allows it. Test, then save.

### Use another compatible gateway

Choose **OpenAI-compatible / Local** and enter the provider's base URL, for example `https://your-host.example/v1`. The client appends `/chat/completions` and expects a JSON object in `choices[0].message.content`. Remote endpoints require HTTPS and their own bearer key. Changing the URL clears the previous credential. The client never scans other apps for secrets.

For text-only models, turn off **Use screenshots when controls are insufficient**. Image tasks require a model and endpoint that accept `image_url` with a JPEG data URL. If you see HTTP 404, check the model ID and the base path. For 401, check the selected service and key.

## Privacy and control

- Multiline web edits can use the Windows clipboard for one paste. The app attempts to restore its previous contents unless another copy takes place. If a submission cannot be verified, check the page before trying again.

- **Actions run in your foreground session.** They can send messages or change files without another prompt. Keep sensitive apps out of the session. Some software ignores synthetic input. For games or canvases that poll mouse buttons, enable **… → Settings → Use primary mouse for drags and canvas marks**. This choice persists. Other gestures still use the second cursor unless you also enable full mouse compatibility for the session.
- The selected service can receive your instruction, recent conversation, enabled memories, window and control labels, tab titles and action history. **Automatic vision starts enabled** and can send a target-window screenshot on the first planning step. Disabling it still permits control metadata. A request to capture the desktop for a document is a separate local operation.
- Manage long-term preferences under **… → ⚙ → Manage memory**. They are encrypted for the current Windows user and independent of the conversation. API usage and retries may incur provider charges. Long tasks can take multiple attempts.

## Updates and source

MSI installations check GitHub at launch and every six hours. New stable installers are downloaded in the background, checked against GitHub's SHA-256 digest and installed on exit. Use **Check for updates** to check manually or turn off **Auto-update**. Uninstall from Windows **Settings → Apps → Installed apps**. Clear saved credentials and memories in the app first if you want them removed.

Build on Windows with the .NET 10 SDK and PowerShell 7.

```powershell
dotnet build src/OpenSkydive -c Debug -o artifacts/dev
Start-Process ./artifacts/dev/OpenSkydive.Win.exe -ArgumentList --delivery-test -Wait -WindowStyle Hidden -WorkingDirectory ./artifacts
Get-Content ./artifacts/delivery-test.txt
./packaging/build-msi.ps1
```

The packaging script installs WiX locally under `artifacts`. The MSI contains the self-contained client and license notices. Test entry points and sample games are excluded. See [publishing](packaging/README.md) and the [detailed guide in Chinese](docs/guide.zh-CN.md).

Independent community project. No affiliation with Skydive. [MIT License](LICENSE).
