# coding: utf-8
"""
提示信息显示模块

提供 TipsDisplay 类用于显示启动提示信息。
"""

from __future__ import annotations

import os

from rich.markdown import Markdown

from core.client.state import console
from config_client import ClientConfig as Config, __version__
from . import logger



def _format_shortcut_name(key: str) -> str:
    """
    格式化快捷键名称用于显示

    Args:
        key: 快捷键名称（如 'caps_lock', 'f12'）

    Returns:
        str: 格式化后的名称（如 'CapsLock', 'F12'）
    """
    # 将下划线替换为空格，然后标题化
    return key.replace('_', ' ').title()


def _get_shortcuts_display() -> str:
    """
    获取所有启用快捷键的显示字符串

    Returns:
        str: 格式化的快捷键列表，用逗号分隔
    """
    enabled_shortcuts = [sc for sc in Config.shortcuts if sc.get('enabled', True)]
    if not enabled_shortcuts:
        return '未設定快捷鍵'

    # 格式化每个快捷键名称
    formatted = [_format_shortcut_name(sc['key']) for sc in enabled_shortcuts]
    return '、'.join(formatted)


class TipsDisplay:
    """
    提示信息显示器
    
    显示客户端启动时的提示信息。
    """
    
    @staticmethod
    def show_mic_tips() -> None:
        """显示麦克风模式的启动提示"""
        shortcuts_display = _get_shortcuts_display()

        console.rule('[bold #d55252]CapsWriter Offline Client[/]')
        console.print(f'\n版本：[bold green]{__version__}[/]')

        markdown = f'''

專案位址：https://github.com/HaujetZhao/CapsWriter-Offline

**CapsWriter-Offline** 是一個專為 Windows 打造的**完全離線**語音輸入工具。

使用步驟：

1. 執行 **Server** 端，它作為「大腦」負責 AI 推理，約佔用 1.5G 記憶體／顯存。
2. 執行 **Client** 端，它作為「耳朵」負責聽音和打字上屏。
3. 按住快捷鍵（`{shortcuts_display}`）說話，放開即輸入。
4. 將音視訊檔案拖曳到 **Client** 端 exe 檔案後放開，可轉錄產生字幕。


特性：

1. **快、準、穩**：完全離線執行，回應極快，支援自動標點、數字 ITN 和中英間距調整。
2. **熱詞系統**：支援 `hot.txt` 音素級模糊比對，準確替換專業術語，支援中英。
3. **正則替換**：支援 `hot-rule.txt` 強制替換規則。
4. **LLM 助手**：支援呼叫大語言模型，用於潤飾、翻譯、程式碼助手等角色，可設定讀取選取文字。
5. **日記歸檔**：自動歸檔每日語音紀錄及其辨識結果。
6. **托盤管理**：右鍵托盤圖示可快速查看日記、編輯上下文、新增熱詞或隱藏視窗。


注意事項：

1. 目前快捷鍵：`{shortcuts_display}`，可在 `config_client.py` 中修改。
2. 如需在以系統管理員權限執行的程式（如工作管理員、遊戲）中輸入，請**以系統管理員權限執行客戶端**。
3. 短句辨識結果預設去除末尾逗句號。
4. 錄音儲存功能：若偵測到 `FFmpeg`，會以 `mp3` 壓縮儲存；否則儲存為 `wav`。
        '''

        console.print(Markdown(markdown), highlight=True)
        console.rule()
        console.print(f'\n目前基資料夾：[cyan underline]{os.getcwd()}[/]')
        console.print(f'\n服務端位址： [cyan underline]{Config.addr}:{Config.port}[/]')
        console.print(f'\n目前所用快捷鍵：[green4]{shortcuts_display}[/]')
        console.line()

        logger.debug("已顯示麥克風模式啟動提示")
    
    @staticmethod
    def show_file_tips() -> None:
        """显示文件转录模式的启动提示"""
        console.print(f'\n版本：[bold green]{__version__}[/]')

        markdown = '\n專案位址：https://github.com/HaujetZhao/CapsWriter-Offline'
        console.print(Markdown(markdown), highlight=True)
        console.print(f'目前基資料夾：[cyan underline]{os.getcwd()}[/]')
        console.print(f'服務端位址： [cyan underline]{Config.addr}:{Config.port}[/]')
        
        logger.debug("已顯示檔案轉錄模式啟動提示")
