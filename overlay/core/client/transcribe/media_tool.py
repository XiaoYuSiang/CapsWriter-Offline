# coding: utf-8
import asyncio
import shutil
import subprocess
from pathlib import Path
from typing import List, Optional

from core.client.state import console
from . import logger

class MediaTool:
    """媒体工具类：负责 FFmpeg 相关操作"""

    @staticmethod
    def check_environment() -> bool:
        """检查 FFmpeg 和 ffprobe 环境"""
        ffmpeg_path = shutil.which('ffmpeg')
        ffprobe_path = shutil.which('ffprobe')
        
        if ffmpeg_path is None:
            console.print('\n[bold red]錯誤：未偵測到 FFmpeg 環境[/bold red]')
            console.print('    檔案轉錄功能依賴 FFmpeg 來提取音視訊中的音訊。')
            console.print('    [cyan]建議處理方案：[/cyan]')
            console.print('    1. 請確保已安裝 FFmpeg 並將其 [bold]bin[/bold] 目錄加入系統環境變數 [bold]Path[/bold] 中。')
            console.print('    2. 或者將 [bold]ffmpeg.exe[/bold] 放置在程式根目錄下。')
            console.print('    3. 也可以前往官方下載：[u]https://ffmpeg.org/download.html[/u]\n')
            logger.error("未偵測到 FFmpeg 環境，無法進行檔案轉錄")
            return False
            
        if ffprobe_path is None:
            console.print('\n[bold yellow]提示：未偵測到 ffprobe 環境[/bold yellow]')
            console.print('    程式將無法預先取得檔案時長，進度條將只顯示目前已傳送時長。')
            console.print('    [cyan]建議：[/cyan]若需完整進度條，請在安裝 FFmpeg 時確保 bin 目錄下包含 ffprobe.exe。\n')
            logger.warning("未偵測到 ffprobe 環境，進度顯示將受到限制")
            
        return True

    @staticmethod
    async def get_audio_duration(file: Path) -> float:
        """获取音视频文件时长"""
        cmd = [
            "ffprobe", "-v", "error", "-show_entries", "format=duration",
            "-of", "default=noprint_wrappers=1:nokey=1", str(file)
        ]
        try:
            process = await asyncio.create_subprocess_exec(
                *cmd,
                stdout=asyncio.subprocess.PIPE,
                stderr=asyncio.subprocess.PIPE
            )
            stdout, stderr = await process.communicate()
            if process.returncode == 0:
                return float(stdout.decode().strip())
        except Exception as e:
            logger.warning(f"无法通过 ffprobe 获取时长: {e}")
        return 0.0

    @staticmethod
    def build_ffmpeg_cmd(file: Path) -> List[str]:
        """构建提取音频的 FFmpeg 命令"""
        return [
            "ffmpeg", "-i", str(file),
            "-f", "f32le", "-ac", "1", "-ar", "16000", "-"
        ]
