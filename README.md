# CapsWriter 繁體中文離線語音輸入（正式出版版）

專為繁體中文 Windows 10/11 使用者打造的 **100% 離線、免手動設定、單檔安裝** 語音打字工具，基於 [CapsWriter-Offline](https://github.com/HaujetZhao/CapsWriter-Offline) 進行全介面台灣繁體中文化、現代化前台控制面板封裝與多顯卡運算裝置精準排程。

## 核心特色

- **單一執行檔安裝（`CapsWriterTW-Setup.exe`）**：無須預裝 Python 或環境套件，下載後雙擊即可安裝，不含任何個人設定與隱私殘留。
- **運算裝置自由切換（Auto / CPU / 內顯 iGPU / 獨顯 dGPU）**：
  - 支援在操控面板「偏好設定與模型管理」即時切換運算裝置並**平滑熱重啟**（自動確保舊行程與獨顯 VRAM 徹底歸零後再啟用新裝置）。
  - **DXGI / Vulkan 8-byte LUID 三層動態對齊**：不硬寫 `0=獨顯、1=內顯`，透過 Windows `dxgi.dll` 與 `vulkan-1.dll` 即時比對 `AdapterLuid` → `(VendorId, DeviceId)` → 名稱，精準映射 ONNX DirectML `device_id` 與 `GGML_VK_VISIBLE_DEVICES`，絕不漏流至獨顯。
  - **純 CPU 零顯存＋防遊戲卡頓**：純 CPU 模式跳過載入 `ggml-vulkan.dll` 與 DirectML，獨顯與內顯 VRAM 佔用皆為 **`0 MB`**；預設依實體核心限制推論執行緒上限（公式 `min(max(4, physical_cores // 2), 8)`，可手動調整 `4 / 6 / 8 / 12`），多開遊戲不搶滿核心。
  - **三層異常安全降級與真實狀態徽章**：Intel 內顯自動套用 `GGML_VK_DISABLE_F16=1` 防止熔斷亂碼；若指定裝置不可用或初始化失敗，自動安全降級至純 CPU（絕不偷流回獨顯），並透過 `logs/runtime_device.json` 於頂部徽章明確顯示實際生效硬體（如 `fun_asr_nano · CPU`、`fun_asr_nano · Intel UHD 770 (iGPU)`、`fun_asr_nano · RTX 4060 Ti (dGPU)`）。
- **零延遲真就緒啟動（v1.1.0+）**：Server 與 Client 並行啟動，以系統 `TCP ESTABLISHED` 狀態判定真就緒，消除模型載入後 10–20 秒無法輸入的緩衝死區。
- **自動偵測運算環境**：自動辨識 CPU、記憶體、獨立／整合顯示卡真實 VRAM 與共享記憶體、Vulkan／DirectML 狀態與 **AI PC NPU**，自動推薦最適合的模型權重：
  - NVIDIA 獨顯（4GB+ VRAM）：`Qwen3-ASR-1.7B (q5_k)`
  - AI PC NPU / 16GB+ RAM 內顯：`Qwen3-ASR-1.7B (q4_k)`
  - 一般筆電內顯：`Fun-ASR-Nano`
  - 純 CPU／低規電腦：`SenseVoice-Small`
- **100% 隱私保護**：所有語音辨識皆於本機完成、預設僅綁定 `127.0.0.1` 回環埠（自動避開 Windows Hyper-V/WSL 保留埠區間）、預設不留存錄音檔。

## 三模型 × 多裝置實機基準參考

測試環境：`Intel Core i7-13700K (16C/24T)` + `64 GB RAM` + `RTX 4060 Ti 16GB` + `Intel UHD Graphics 770`，測試音檔為 16.45 秒中文新聞語音（`demo.mp3`），CPU 模式採防遊戲卡頓預設 8 執行緒：

| 模型 | 運算裝置 | 16.45s 音檔轉錄耗時 | 獨顯 VRAM 佔用 | 內顯共享記憶體 | 適用情境 |
| :--- | :--- | :---: | :---: | :---: | :--- |
| **SenseVoice-Small** (`414 MB`) | **純 CPU (8T)** | **0.59s** | **0 MB** | **0 MB** | 多開遊戲／零顯存極速打字首選 |
| **SenseVoice-Small** (`414 MB`) | Intel UHD 770 (iGPU) | 2.62s | **0 MB** | 895 MB | 零獨顯 VRAM |
| **Fun-ASR-Nano** (`796 MB`) | **純 CPU (8T)** | **1.83–2.03s** | **0 MB** | **0 MB** | 多開遊戲兼顧高準確率＋零顯存 |
| **Fun-ASR-Nano** (`796 MB`) | Intel UHD 770 (iGPU) | 11.17s | **0 MB** | 2,354 MB | 零獨顯 VRAM（已含 FP32 安全補丁） |
| **Fun-ASR-Nano** (`796 MB`) | RTX 4060 Ti (dGPU) | **0.51s** | 2,252 MB | 0 MB | 極速低延遲 |
| **Qwen3-ASR-1.7B** (`q5_k`) | **純 CPU (8T)** | **6.18s** | **0 MB** | **0 MB** | 最高準確率＋零顯存 |
| **Qwen3-ASR-1.7B** (`q5_k`) | Intel UHD 770 (iGPU) | 6.46s | **0 MB** | 2,669 MB | 最高準確率＋零獨顯 VRAM |

> **小提示**：在現代多核桌機 CPU（如 i7-13700K 8 執行緒）上，**純 CPU 模式在三款模型上皆比 Intel UHD 770 內顯更快**，且獨顯與內顯 VRAM 皆為 `0 MB`，是多開遊戲與常駐其他本機 AI 模型時的最佳選擇。

## 使用方式（一般使用者）

1. 從 GitHub Releases 下載 `CapsWriterTW-Setup.exe`。
2. 雙擊執行，確認自動偵測的硬體環境、預設運算裝置與安裝路徑後，點擊「開始安裝並下載模型」。
3. 安裝完成後點擊「立即啟動 CapsWriter」，再點擊「啟動語音輸入」。
4. 亮起綠燈（已就緒）後，在任何視窗游標處**長按 `CapsLock`** 或**滑鼠側鍵 `X2`** 說話，放開即可自動打字上屏。
5. 若玩遊戲或需要釋放獨顯顯存，隨時可至「偏好設定與模型管理」切換為「僅 CPU 運算」或指定內顯並點擊「套用運算裝置」。

## 自行建置

需求：Windows 10/11、.NET 8 SDK（或任何支援 `.NET Framework 4.8` WPF 建置的 .NET SDK）。

```powershell
.\build.ps1
```

建置完成後的單檔執行檔位於 `dist\CapsWriterTW-Setup.exe` 與 `dist\CapsWriterTW.exe`，建置腳本將自動執行二進位零個資稽核（`AUDIT PASS`）。

完整版本變更紀錄請參閱 [CHANGELOG.md](CHANGELOG.md)。
