# ライトテーマ (Themes/Light.xaml) を Theme.xaml から作る。暗い色を明るい色に置きかえるだけ。
import re, pathlib
root = pathlib.Path(__file__).resolve().parent.parent / 'src' / 'PcHealth' / 'Themes'
src = (root / 'Theme.xaml').read_text(encoding='utf-8-sig')
MAP = {
    '#0A0E16': '#F3F5F9', '#0F1520': '#EEF1F6', '#141B29': '#FFFFFF', '#1A2335': '#F1F4F9', '#232D40': '#D9DFE8',
    '#E6EDF3': '#1A2230', '#8B98A9': '#5B6778', '#5B6778': '#8B98A9', '#222B3B': '#E3E8EF',
    '#161E2E': '#EEF1F6', '#141C2C': '#F1F4F8', '#121A28': '#F4F6FA', '#161E2C': '#EEF1F6', '#131B2B': '#F3F5F9',
    '#1C2638': '#E6EBF2', '#18223A': '#E4EAF5', '#1D2A45': '#DCE4F2', '#22304A': '#D6DFEE', '#24304A': '#D3DCEC',
    '#2A3448': '#CBD4E2', '#334055': '#BFC9D8', '#4A5A74': '#9AA7BA', '#C7D0DC': '#2F3B4C',
    '#1B1F3B': '#E8EBFA', '#111827': '#F5F7FB', '#062A2E': '#DFF3F4', '#0E1422': '#EAEEF4',
    '#3A1620': '#FDE2E4', '#6B2333': '#F9C9CE', '#FCA5A5': '#B91C1C',
    '#161E2D': '#FFFFFF', '#131A27': '#FBFCFE', '#2C3850': '#E3E8F0', '#1D2636': '#D3DAE5',
    '#34D399': '#059669', '#F59E0B': '#D97706', '#60A5FA': '#2563EB', '#22D3EE': '#0891B2',
}
MAP['#090C16'] = '#EEF2F8'
MAP.update({'#A7B3C2': '#4F5B6C', '#7D8999': '#7D8999', '#C9D2DD': '#2E3A4B'})
# Liquid Glass の半透明色 (#AARRGGBB)。暗い画面では白を薄く重ねるが、明るい画面では白を濃く重ね、線や溝は黒を薄く使う
MAP8 = {
    '#14FFFFFF': '#73FFFFFF', '#1FFFFFFF': '#B3FFFFFF', '#2EFFFFFF': '#E6FFFFFF', '#24FFFFFF': '#1F1A2230', '#1EFFFFFF': '#171A2230',
    '#26FFFFFF': '#E0FFFFFF', '#0FFFFFFF': '#C2FFFFFF', '#17FFFFFF': '#CFFFFFFF',
    '#73FFFFFF': '#FFFFFFFF', '#1BFFFFFF': '#A3FFFFFF', '#0CFFFFFF': '#8AFFFFFF', '#42FFFFFF': '#F2FFFFFF',
    '#3DFFFFFF': '#FFFFFFFF', '#1CFFFFFF': '#EBFFFFFF', '#99FFFFFF': '#FFFFFFFF', '#21FFFFFF': '#D9FFFFFF', '#52FFFFFF': '#291A2230',
    '#2BFFFFFF': '#8CFFFFFF', '#05FFFFFF': '#0DFFFFFF', '#2CFFFFFF': '#2E1A2230', '#12FFFFFF': '#80FFFFFF',
    '#F01B2131': '#F7FFFFFF', '#EB11161F': '#F0F6F8FC', '#40FFFFFF': '#261A2230',
    '#C4163240': '#EBE3F7FA', '#C41C2146': '#EBEEEBFE', '#C4291C38': '#EBFCEAF4', '#BF151B29': '#D1FFFFFF', '#B30E121D': '#C2FFFFFF',
    '#C71E2434': '#F0FFFFFF', '#BF151A27': '#E3FFFFFF', '#C2181D2B': '#E8FFFFFF',
    '#1AFFFFFF': '#99FFFFFF', '#0DFFFFFF': '#80FFFFFF', '#11FFFFFF': '#99FFFFFF',
    '#33FFFFFF': '#331A2230', '#59FFFFFF': '#591A2230', '#0EFFFFFF': '#121A2230', '#0AFFFFFF': '#59FFFFFF',
}
src = re.sub(r'#[0-9A-Fa-f]{8}\b', lambda m: MAP8.get(m.group(0).upper(), m.group(0)), src)
out = re.sub(r'#[0-9A-Fa-f]{6}\b', lambda m: MAP.get(m.group(0).upper(), m.group(0)), src)
(root / 'Light.xaml').write_text(out, encoding='utf-8-sig')
print('Light.xaml を作りました')
