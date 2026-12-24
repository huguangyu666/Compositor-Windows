"""Rebuild the three bundled motion reference strips from trusted sources."""
from pathlib import Path
import json,runpy
from PIL import Image

root=Path(__file__).resolve().parent/'looks'
if __name__ == '__main__':
    for row in json.loads((root/'catalog.json').read_text(encoding='utf-8-sig')):
        render=runpy.run_path(str(root/row['source']))['render']
        strip=Image.new('RGB',(1200,250),'#'+row['palette'][0])
        for i,f in enumerate([0,19,44,71]):
            art=render(f,300,250,30)
            if not isinstance(art,Image.Image):
                art=Image.fromarray(art)
            strip.paste(art,(i*300,0),art)
        strip.save(root/row['preview'],quality=94)
