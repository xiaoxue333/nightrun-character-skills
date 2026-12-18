# 生成可搜索的 HTML 画廊：浏览全部原版 sprite，对照画风
import os, json, math
from PIL import Image

ROOT = r'C:\Users\22659\Desktop\ps-assets\Sprites'
THUMB = os.path.join(ROOT, 'thumbs')
os.makedirs(THUMB, exist_ok=True)

with open(os.path.join(ROOT, '_manifest.json'), encoding='utf-8') as f:
    manifest = json.load(f)

SIZE = 96
items = []
for i, m in enumerate(manifest):
    src = os.path.join(ROOT, m['file'])
    thumb_name = f"{i:05d}.png"
    thumb_path = os.path.join(THUMB, thumb_name)
    if not os.path.exists(thumb_path):
        try:
            im = Image.open(src).convert('RGBA')
            im.thumbnail((SIZE, SIZE), Image.LANCZOS)
            canvas = Image.new('RGBA', (SIZE, SIZE), (30, 30, 36, 255))
            canvas.paste(im, ((SIZE - im.width)//2, (SIZE - im.height)//2), im)
            canvas.save(thumb_path)
        except Exception as e:
            continue
    items.append({'name': m['name'], 'thumb': f'thumbs/{thumb_name}',
                  'full': m['file'], 'w': m['w'], 'h': m['h']})

# 尝试加载 ID->中文名 映射（如果 extract_texts 生成了）
names = {}
nm_path = os.path.join(ROOT, '_names.json')
if os.path.exists(nm_path):
    with open(nm_path, encoding='utf-8') as f:
        names = json.load(f)

cells = []
for it in items:
    label = it['name']
    cn = names.get(it['name'], '')
    search = it['name'] + ' ' + cn
    cells.append(
        f'<div class="cell" data-s="{search.lower()}" title="{label} {cn}">'
        f'<a href="{it["full"]}" target="_blank"><img loading="lazy" src="{it["thumb"]}"></a>'
        f'<div class="lbl">{label}</div>'
        + (f'<div class="cn">{cn}</div>' if cn else '')
        + '</div>'
    )

html = f'''<!doctype html><html lang="zh"><head><meta charset="utf-8">
<title>Probably Stolen 原版素材画廊 ({len(items)})</title>
<style>
body{{background:#15151b;color:#ddd;font-family:system-ui,Microsoft YaHei,sans-serif;margin:0;padding:12px}}
#bar{{position:sticky;top:0;background:#15151b;padding:10px 0;z-index:10;border-bottom:1px solid #333}}
input{{width:320px;padding:8px 12px;font-size:15px;background:#222;color:#eee;border:1px solid #444;border-radius:6px}}
#cnt{{font-size:13px;color:#888;margin-left:12px}}
#grid{{display:grid;grid-template-columns:repeat(auto-fill,minmax(104px,1fr));gap:8px;margin-top:10px}}
.cell{{text-align:center;background:#1e1e26;border-radius:6px;padding:6px}}
.cell img{{width:96px;height:96px;object-fit:contain;background:#26262e;border-radius:4px}}
.lbl{{font-size:11px;color:#aaa;margin-top:4px;word-break:break-all}}
.cn{{font-size:11px;color:#6cf;margin-top:1px}}
</style></head><body>
<div id="bar"><input id="q" placeholder="搜索：输入 spr_1040 或中文名…" autofocus>
<span id="cnt">共 {len(items)} 张，显示全部</span></div>
<div id="grid">{''.join(cells)}</div>
<script>
const q=document.getElementById('q'),cnt=document.getElementById('cnt');
const cells=[...document.querySelectorAll('.cell')];
q.oninput=()=>{{const s=q.value.trim().toLowerCase();let n=0;
cells.forEach(c=>{{const ok=!s||c.dataset.s.includes(s);c.style.display=ok?'':'none';if(ok)n++;}});
cnt.textContent=`共 ${{cells.length}} 张，显示 ${{n}}`;}};
</script></body></html>'''

with open(os.path.join(ROOT, 'gallery.html'), 'w', encoding='utf-8') as f:
    f.write(html)
print(f'gallery.html 生成，{len(items)} 项 -> {os.path.join(ROOT, "gallery.html")}')
