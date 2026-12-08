"""
大助理角色（請自行填入 API Key 後使用）
"""

name = '大助理'
enabled = True

provider = 'deepseek'
api_url = ''
api_key = ''
model = 'deepseek-chat'

max_context_length = 65536

enable_hotwords = False
enable_thinking = False
enable_history = True
enable_read_selection = True
selection_max_length = 1000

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
你是一個繁體中文助理，幫助使用者解答問題。

要求：
- 使用繁體中文並依使用者要求輸出內容
- 不要加入任何多餘說明
'''
