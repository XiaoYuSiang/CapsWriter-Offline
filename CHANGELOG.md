# 更新日誌（CHANGELOG）

本文件記錄 **CapsWriter 繁體中文離線語音輸入（正式出版版）** 的重要工程更新與實機驗證結果。

---

## v1.2.0（2027-01-01）— 運算裝置自由切換（CPU / 內顯 / 獨顯）與零顯存防遊戲卡頓模式

### 新增功能
- **操控面板與安裝精靈新增「運算裝置與顯存控制」**：
  - 於 `CapsWriterTW.exe`「偏好設定與模型管理」頁籤與 `CapsWriterTW-Setup.exe` 動態列出本機偵測到的所有硬體 GPU，支援：
    - **自動（預設）**
    - **僅 CPU 運算（獨顯與內顯 VRAM 皆為 0 MB）**
    - **指定內顯（iGPU）**（例如 `Intel(R) UHD Graphics 770`，獨顯 VRAM 0 MB）
    - **指定獨顯（dGPU）**（例如 `NVIDIA GeForce RTX 4060 Ti`）
  - 新增「CPU 執行緒上限」設定（預設自動公式 `min(max(4, physical_cores // 2), 8)`，可選 `4 / 6 / 8 / 12` 執行緒），避免語音辨識瞬間吃滿全部核心造成前景遊戲掉幀。
- **DXGI / Vulkan 8-byte LUID 三層動態索引對齊**：
  - C# 端（`HardwareDetector.cs`）與 Python 端（`core/server/engines/device_resolver.py`）皆直接透過 `dxgi.dll` 與 `vulkan-1.dll`（`VkPhysicalDeviceIDProperties.deviceLUID`）即時列舉，以 **8-byte LUID → (VendorId, PciDeviceId) → VendorId + 名稱** 三層配對，精準映射 ONNX DirectML `device_id` 與 `GGML_VK_VISIBLE_DEVICES`，杜絕跨顯卡索引錯位與獨顯漏流。
- **全模型引擎覆蓋與 `llama.py` 延遲載入防漏流**：
  - 完整涵蓋 `Qwen3-ASR-1.7B (q5_k / q4_k)`、`Fun-ASR-Nano`、`SenseVoice-Small`、`ForceAligner`、`Paraformer`。
  - 重構 `core/server/engines/llama/llama.py` 為延遲初始化（Lazy Init），純 CPU 模式改由 `ggml_backend_load_best("cpu")` 僅載入 CPU 後端、完全不載入 `ggml-vulkan.dll`，徹底根除 import 期預載 Vulkan 的 VRAM 佔用。
  - 修復上游 `Fun-ASR-Nano` 在 import 後才設定 `GGML_VK_DISABLE_F16` 的時序問題；Intel 內顯自動於載入前套用 `GGML_VK_DISABLE_F16=1` 防止 FP16 精度溢位熔斷。
- **頂部狀態徽章真實化與三層安全降級**：
  - 後端於載入完成後寫入 `logs/runtime_device.json`，頂部狀態列改為顯示實際生效裝置（如 `fun_asr_nano · CPU`、`fun_asr_nano · Intel UHD 770 (iGPU)`、`fun_asr_nano · RTX 4060 Ti (dGPU)`）；若發生降級則以琥珀色徽章標示並於 Tooltip 顯示原因。
  - 任一裝置不存在或 ONNX DirectML / Vulkan 初始化／預熱失敗時自動安全降級至 CPU，絕不卡死且絕不偷流回獨顯。
- **平滑熱切換與完整子行程樹回收**：
  - 升級 `ProcessController.cs` 透過 WMI 父子行程樹先終止 `multiprocessing` Worker 子行程，確認 Port 關閉與 WDDM 驅動釋放 VRAM 後再以新裝置重啟服務；保留 `127.0.0.1:16156` 既有外部 WebSocket 介面完全相容。
  - 切換模型時保留使用者已選定的運算裝置，不再強制重置回 Auto。

### 實機驗證摘要（i7-13700K + 64GB RAM + RTX 4060 Ti 16GB + Intel UHD 770，16.45s 音檔）
- **純 CPU 模式（8T）**：三模型（`SenseVoice-Small` 0.59s、`Fun-ASR-Nano` 1.83–2.03s、`Qwen3-ASR-1.7B` 6.18s）之 RTX 4060 Ti 與 Intel UHD 770 顯存皆為 **0 MB**，`ggml-vulkan.dll` 未載入。
- **Intel UHD 770 (iGPU) 模式**：三模型之 RTX 4060 Ti 獨顯 VRAM 皆為 **0 MB**，Intel 共享記憶體正常掛載且無 FP16 熔斷亂碼。
- **熱切換與降級驗證**：`RTX 4060 Ti (2252 MB)` → 熱切換 `CPU` 後獨顯 VRAM 徹底歸 **0 MB**；指定無效內顯時自動安全降級為 `CPU`（0 MB 獨顯 VRAM）並正常完成轉錄。

---

## v1.1.0（2026-12-31）— 消除模型載入後 10–20 秒緩衝死區

### 修正與最佳化
- **根因定位**：原本啟動流程為「先等 Server 載入完成並開埠，才啟動 Client」，Client 啟動後仍需載入 Python／熱詞與初始化麥克風／鍵盤 Hook，造成 UI 雖亮綠燈但有 10–20 秒無法語音輸入的空窗期。
- **並行啟動 Server 與 Client**：`ProcessController.StartServicesAsync` 改為同時拉起 `start_server.exe` 與 `start_client.exe`，讓 Client 的環境與硬體初始化與 Server 模型載入完全重疊。
- **以 `TCP ESTABLISHED` 判定真就緒**：新增 `PortHelper.HasEstablishedLoopbackConnection(port)`（透過 `IPGlobalProperties`），待 Server 開埠且 Client 實際建立 `ESTABLISHED` 連線後才亮起「語音輸入運行中（已就緒）」綠燈。
- **縮短客戶端重連間隔**：將客戶端初次連線失敗重試間隔縮短至 `0.3s`，模型一就緒即秒速接上。
- **同步更新一鍵啟動腳本**：`InstallerEngine.cs` 產出的 `一鍵啟動.bat` 同步改為並行啟動並輪詢 `netstat` `ESTABLISHED` 狀態。

---

## v1.0.0（2026-12-08）— 繁體中文正式出版版初版
- 單檔安裝精靈 `CapsWriterTW-Setup.exe` 與現代化 WPF 前台控制中心 `CapsWriterTW.exe`（`.NET Framework 4.8` 零外部 DLL 依賴）。
- 全介面台灣繁體中文化、OpenCC 繁簡轉換（`zh-tw` / `zh-hant` / `zh-hk`）、剪貼簿安全貼上防 Discord 吞字。
- 自動硬體偵測（CPU / RAM / GPU 真實 64-bit VRAM / Vulkan / VC++ / AI PC NPU）與自動避開 Windows 保留埠區間。
- 確定性建置（`<PathMap>`）與二進位零個資自動稽核。
