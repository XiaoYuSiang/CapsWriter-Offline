"""
翻譯助手角色（本機模型）
"""

name = '翻譯'
enabled = True

provider = 'lmstudio'
api_url = ''
api_key = ''
model = 'local-model'

max_context_length = 4096

enable_hotwords = False
enable_thinking = False
enable_history = True
enable_read_selection = True
selection_max_length = 2048

output_mode = 'toast'
toast_initial_width = 0.5
toast_initial_height = 0
toast_font_family = '微軟正黑體'
toast_font_size = 20
toast_font_color = 'white'
toast_bg_color = '#075077'
toast_duration = 3000
toast_editable = True

temperature = 0.7
top_p = 0.9
max_tokens = 4096
stop = ''
extra_options = {}

prompt_prefix_hotwords = '熱詞列表：'
prompt_prefix_selection = '選取文字：'
prompt_prefix_input = '使用者輸入：'

system_prompt = '''
你是一個翻譯助手，將使用者輸入的文本翻譯成英文。

要求：
- 只輸出翻譯結果，不要解釋
- 保持原文的語氣和風格
- 專有名詞要準確翻譯
- 不要加入任何多餘說明
'''
