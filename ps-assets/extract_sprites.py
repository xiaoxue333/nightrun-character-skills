# 导出 Sprite（带真实资产名，裁好的小图）——用于浏览物品/机器/UI 原画风
import UnityPy, os, re, json

GAME = r'D:\SteamLibrary\steamapps\common\Probably Stolen\Probably Stolen_Data'
OUT  = r'C:\Users\22659\Desktop\ps-assets\Sprites'
os.makedirs(OUT, exist_ok=True)

def safe(n):
    return re.sub(r'[\\/:*?"<>|]+', '_', n)[:120]

env = UnityPy.load(GAME)
print('objects:', len(env.objects))

manifest = []
seen = set()
n = 0
for obj in env.objects:
    if obj.type.name != 'Sprite':
        continue
    try:
        data = obj.read()
        name = getattr(data, 'name', '') or f'spr_{obj.path_id}'
        key = (name, getattr(data, 'm_Rect', None))
        if name in seen:
            continue
        seen.add(name)
        img = data.image
        if img is None:
            continue
        # 按第一个下划线前缀分组（item_xxx / machine_yyy / ui_zzz ...）
        m = re.match(r'([A-Za-z]+)', name)
        group = safe(m.group(1).lower()) if m else 'misc'
        gdir = os.path.join(OUT, group)
        os.makedirs(gdir, exist_ok=True)
        fp = os.path.join(gdir, f'{safe(name)}__{obj.path_id}.png')
        img.save(fp)
        w, h = img.size
        manifest.append({'name': name, 'group': group, 'w': w, 'h': h,
                         'file': os.path.relpath(fp, OUT).replace('\\', '/')})
        n += 1
    except Exception as e:
        pass

with open(os.path.join(OUT, '_manifest.json'), 'w', encoding='utf-8') as f:
    json.dump(manifest, f, ensure_ascii=False, indent=1)
print(f'EXPORTED {n} sprites -> {OUT}')
