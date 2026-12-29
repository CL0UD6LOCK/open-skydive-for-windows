<div align="center">

<img src="docs/icon.png" alt="" width="74">

# OpenSkydive for Windows

**An open-source Computer Use agent for Windows 11, inspired by Skydive.**

Give an instruction by text or voice. Watch a second cursor work in your apps.<br>
Pause, change the request, or stop the next action at any time.

[**Download the x64 installer**](https://github.com/CL0UD6LOCK/open-skydive-for-windows/releases/latest/download/OpenSkydive-Setup-x64.msi) · [简体中文](README.zh-CN.md) · [Release notes](https://github.com/CL0UD6LOCK/open-skydive-for-windows/releases) · [MIT](LICENSE)

<img src="docs/cursor.gif" alt="OpenSkydive clicks 48 × 25 in Windows Calculator and gets 1,200. A magnified view follows the blue cursor." width="100%">

<sub>Windows Calculator · Recorded button presses and cursor path, with a 3× close-up and slowed playback.</sub>

</div>

## What you can do

| Try saying | What to watch for |
| --- | --- |
| Open Calculator and multiply 48 by 25. | The blue cursor presses the keys. OpenSkydive reads back the result. |
| Take a desktop screenshot and put it in a new Word document. | A local screenshot preview appears. The document stays open for review. |
| Create an Excel sheet with Mia 92, Leo 87 and Sam 96. Sort by score, highest first. Don't save. | A new workbook opens with the rows in score order. |

OpenSkydive uses Windows accessibility controls, keyboard input and a visible software cursor. It can inspect a window image for icons or custom surfaces. It also uses native application features for some tasks, including Office integration. Compatibility varies with the app, language and model. Windows desktop Word or Excel is required for the corresponding examples.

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

- **Actions run in your foreground session.** They can send messages or change files without another prompt. Keep sensitive apps out of the session. Some software ignores synthetic input. Optional system mouse mode temporarily moves the main pointer.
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
