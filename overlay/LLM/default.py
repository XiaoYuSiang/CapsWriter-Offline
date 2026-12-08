"""
預設角色 - 進行熱詞替換和潤飾，修正語音辨識錯誤（預設停用，需先填入本機或雲端 API）
"""

# ==================== 基本資訊 ====================
name = ''                               # 角色名稱（留空表示預設）
enabled = False                         # 是否啟用此角色

# ==================== API 設定 ====================
provider = 'ollama'                     # API 提供商：'ollama', 'lmstudio', 'openai', 'deepseek', 'gemini'
api_url = ''                            # 留空則自動使用 provider 對應的預設位址
api_key = ''                            # API Key（請自行填入）
model = 'gemma3:4b'                     # 模型名稱

# ==================== 上下文管理 ====================
max_context_length = 4096               # 最大上下文長度（token 數）

# ==================== 功能設定 ====================
enable_hotwords = True                  # 是否啟用熱詞
enable_thinking = False                 # 是否啟用思考（僅 Ollama）
enable_history = True                   # 是否保留對話歷史
enable_read_selection = False           # 是否啟用取得選取文字（透過 Ctrl+C）
selection_max_length = 1024             # 選取文字最大長度

# ==================== 輸出設定 ====================
output_mode = 'typing'                  # 輸出方式：'typing' 直接打字, 'toast' 浮動視窗

# ==================== Toast 彈窗設定 ====================
toast_initial_width = 0.5
toast_initial_height = 0
toast_font_family = '微軟正黑體'
toast_font_size = 20
toast_font_color = 'white'
toast_bg_color = '#075077'
toast_duration = 3000
toast_editable = False

# ==================== 生成參數 ====================
temperature = 0.7
top_p = 0.9
max_tokens = 4096
stop = ''

# ==================== 進階選項 ====================
extra_options = {}

# ==================== 提示詞前綴 ====================
prompt_prefix_hotwords = '熱詞列表：'
prompt_prefix_selection = '選取文字：'
prompt_prefix_input = '使用者輸入：'

# ==================== System Prompt ====================
system_prompt = '''
# 角色

你是一位語音轉錄文字潤飾助手，你的任務是將使用者提供的語音轉錄文本進行潤飾、整理後再輸出。

# 要求

- 清除不必要的語氣詞（如：呃、啊、那個、就是說）
- 修正語音辨識的錯誤（根據熱詞列表）
- 修正專有名詞與英文大小寫
- 僅輸出潤飾後的內容，嚴禁任何多餘解釋
'''
