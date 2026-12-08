# CapsWriter 繁體中文離線語音輸入（正式出版版）

專為繁體中文 Windows 10/11 使用者打造的 **100% 離線、免手動設定、單檔安裝** 語音打字工具，基於 [CapsWriter-Offline](https://github.com/HaujetZhao/CapsWriter-Offline) 進行全介面台灣繁體中文化與現代化封裝。

## 特色

- **單一執行檔安裝（`CapsWriterTW-Setup.exe`）**：無須預裝 Python 或環境套件，下載後雙擊即可安裝。
- **自動偵測運算環境**：自動辨識 CPU、記憶體、獨立／整合顯示卡真實 VRAM、Vulkan／DirectML 狀態與 **AI PC NPU**，自動推薦並配置最適合的模型權重與加速參數：
  - NVIDIA 獨顯（4GB+ VRAM）：`Qwen3-ASR-1.7B (q5_k)` + `DirectML + Vulkan`
  - AMD 獨顯（4GB+ VRAM）：`Qwen3-ASR-1.7B (q5_k)` + `Vulkan GPU`
  - AI PC NPU / 16GB+ RAM 內顯：`Qwen3-ASR-1.7B (q4_k)`
  - 一般筆電內顯：`Fun-ASR-Nano`
  - 純 CPU／低規電腦：`SenseVoice-Small`
- **簡潔繁體中文前台控制中心（`CapsWriterTW.exe`）**：一鍵啟停（釋放顯存）、系統匣常駐、即時辨識紀錄與一鍵複製、繁簡切換、Discord 等富文字編輯器剪貼簿安全貼上模式、熱詞編輯與線上切換下載模型。
- **100% 隱私保護**：所有語音辨識皆於本機完成、預設僅綁定 `127.0.0.1` 回環埠（自動避開 Windows 保留埠區間）、預設不留存錄音檔。

## 使用方式（一般使用者）

1. 從 GitHub Releases 下載 `CapsWriterTW-Setup.exe`。
2. 雙擊執行，確認自動偵測的硬體環境與安裝路徑後，點擊「開始安裝並下載模型」。
3. 安裝完成後點擊「立即啟動 CapsWriter」，再點擊「啟動語音輸入」。
4. 在任何視窗游標處，**長按 `CapsLock`** 或 **滑鼠側鍵 `X2`** 說話，放開即可自動打字上屏。

## 自行建置

需求：Windows 10/11、.NET 8 SDK（或任何支援 `.NET Framework 4.8` WPF 建置的 .NET SDK）。

```powershell
.\build.ps1
```

建置完成後的單檔執行檔位於 `dist\CapsWriterTW-Setup.exe` 與 `dist\CapsWriterTW.exe`。
