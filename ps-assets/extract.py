# 提取 Probably Stolen 的所有 Texture2D 为 PNG，用于浏览原版画风
import UnityPy, os, sys, json, re

GAME = r'D:\SteamLibrary\steamapps\common\Probably Stolen\Probably Stolen_Data'
OUT  = r'C:\Users\22659\Desktop\ps-assets\Textures'
os.makedirs(OUT, exist_ok=True)

def safe(name):
    return re.sub(r'[\\/:*?"<>|]+', '_', name)[:120]

env = UnityPy.load(GAME)
print(f'objects loaded: {len(env.objects)}')

count = 0
manifest = []
seen = set()
for obj in env.objects:
    if obj.type.name != 'Texture2D':
        continue
    try:
        data = obj.read()
        name = getattr(data, 'name', '') or f'tex_{obj.path_id}'
        # container path helps group by game folder (Items/Machines/UI...)
        cpath = ''
        try:
            cpath = obj.container or ''
        except Exception:
            cpath = ''
        base = safe(name)
        # dedup identical name+size
        key = (name, getattr(data, 'm_Width', 0), getattr(data, 'm_Height', 0))
        if key in seen:
            continue
        seen.add(key)
        img = data.image
        if img is None:
            continue
        # group subfolder by first segment of container path
        group = 'Misc'
        if cpath:
            parts = cpath.strip('/').split('/')
            group = safe(parts[0]) if parts else 'Misc'
        gdir = os.path.join(OUT, group)
        os.makedirs(gdir, exist_ok=True)
        fn = f'{base}__{obj.path_id}.png'
        fp = os.path.join(gdir, fn)
        img.save(fp)
        count += 1
        manifest.append({'name': name, 'container': cpath, 'w': getattr(data,'m_Width',None),
                         'h': getattr(data,'m_Height',None), 'file': os.path.relpath(fp, OUT)})
    except Exception as e:
        print('skip', obj.path_id, str(e)[:80])

with open(os.path.join(OUT, '_manifest.json'), 'w', encoding='utf-8') as f:
    json.dump(manifest, f, ensure_ascii=False, indent=1)
print(f'EXPORTED {count} textures -> {OUT}')
