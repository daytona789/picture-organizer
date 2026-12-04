# ADR 0036 — LM Studio Live Status Badge & One-Click Server Launcher

- **Status:** Accepted
- **Date:** 2026-10-10
- **Deciders:** Core Team

## Context

When users run LM Studio on Windows, loading a vision model (such as `Qwen2.5-VL-3B-Instruct-GGUF`) inside the LM Studio chat UI starts an internal `llama_server` instance on a random ephemeral port (e.g., `127.0.0.1:54256`) rather than starting the OpenAI-compatible Local Server (`http://127.0.0.1:1234`) required by external local applications.

Furthermore, even when the server was running on port 1234, if the user had not manually configured `"modelId"` in `vision.json` or opened a single photo in the Gallery details panel to pick a model, batch AI Vision Tagging on the Library page reported that no model was selected. Users also lacked a visible indicator on the Library and Settings pages showing whether LM Studio was connected or offline.

## Decision

1. **CLI Auto-Launcher & Default Vision Model Selector (`ILocalVisionAssistant` & `LmStudioVisionClient`):**
   - Added `Task<VisionServiceInfo> TryStartServerAsync(CancellationToken cancellationToken = default)` to `ILocalVisionAssistant`.
   - `LmStudioVisionClient.TryStartServerAsync` locates the installed LM Studio CLI (`%USERPROFILE%\.lmstudio\bin\lms.exe` or `%LOCALAPPDATA%\LM-Studio\lms.exe`) and runs `lms.exe server start --port <port>` headlessly (`CreateNoWindow = true`).
   - Added `LmStudioVisionClient.PickDefaultVisionModel(IReadOnlyList<string> modelIds)` which prioritizes vision-capable models (`-vl`, `vision`, `qwen`, `llava`, `pixtral`, `minicpm`, `gemma`) while explicitly filtering out text-embedding models (`embed`).
   - When the server is reachable and has models loaded, `TryStartServerAsync` and `SqliteVisionBatchIndexer` automatically select and persist the loaded vision model if none was previously configured.

2. **Live Status Badge & Quick Launcher on `LibraryPage` (`LibraryViewModel` & `LibraryPage.xaml`):**
   - Added a live status pill in the Library header showing `🟢 AI Ready · <model>` when connected or `⚪ LM Studio Offline` when disconnected.
   - Added `⚡ Start AI Server` and `↻` refresh buttons directly in the Library header.
   - Enhanced `IndexVisionCommand` (`✨ AI Vision Tagging`) to automatically invoke `TryStartServerAsync()` if the server is not yet connected before queueing the background job.

3. **LM Studio Configuration Card on `SettingsPage` (`SettingsViewModel` & `SettingsPage.xaml`):**
   - Added a dedicated **"Local AI Vision Assistant (LM Studio)"** card displaying the connection badge, loopback endpoint (`http://127.0.0.1:1234`), active vision model dropdown selector (`ComboBox`), `⚡ Start LM Studio Server` button, and `↻ Refresh Status` button.

4. **Privacy & Security Adherence (Rule 2 & Rule 3):**
   - Strictly loopback-only (`127.0.0.1` / `localhost`).
   - No cloud calls, no telemetry, no modification of original photographs.

## Consequences

- **Positive:** Eliminates confusion when LM Studio's internal UI port differs from the local API server port; one click (or clicking `✨ AI Vision Tagging`) starts the server on port 1234 and selects the loaded vision model automatically.
- **Positive:** Clear, real-time visual feedback on both the Library and Settings pages.
- **Positive:** Zero new third-party NuGet dependencies.
