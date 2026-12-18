# 导出 TextAsset（CSV/JSON/XML），找 spr_ID -> 显示名 的映射
import UnityPy, os, json

GAME = r'D:\SteamLibrary\steamapps\common\Probably Stolen\Probably Stolen_Data'
OUT  = r'C:\Users\22659\Desktop\ps-assets\Texts'
os.makedirs(OUT, exist_ok=True)

env = UnityPy.load(GAME)
n = 0
for obj in env.objects:
    if obj.type.name != 'TextAsset':
        continue
    try:
        data = obj.read()
        name = getattr(data, 'name', '') or f'text_{obj.path_id}'
        script = data.script
        if isinstance(script, bytes):
            try:
                script = script.decode('utf-8')
            except Exception:
                continue
        if not script or len(script) < 2:
            continue
        # 只存可能含物品/机器定义的：csv/json/txt/locale/xml
        with open(os.path.join(OUT, f'{name}.txt'), 'w', encoding='utf-8') as f:
            f.write(script)
        n += 1
    except Exception:
        pass
print(f'EXPORTED {n} text assets -> {OUT}')
