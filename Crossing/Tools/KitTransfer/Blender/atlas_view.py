"""Local inspection view. Keep in the same private directory as the images."""
import html
import json
from pathlib import Path


def write_view(directory: Path):
    score = json.loads((directory/'score.json').read_text())
    w, h = score['size']
    title = html.escape(score['asset'])
    views = [('clay','Clay'),('finish','Stage colors'),('silhouette-diff','Silhouette'),
             ('landmark-offsets','Landmarks'),('reference-mask','Trace'),('exclusion-mask','Exclusions')]
    buttons = ''.join(f'<button data-view="{key}">{label}</button>' for key,label in views
                      if (directory/(key+'.png')).exists())
    angles = ''.join(f'<figure><img src="{key}.png" alt="{key}"><figcaption>{key}</figcaption></figure>'
                     for key in ['reverse','plan','front','side'] if (directory/(key+'.png')).exists())
    detail = html.escape((directory/'summary.txt').read_text())
    (directory/'index.html').write_text(f"""<!doctype html><html lang="en"><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<link rel="icon" href="data:,"><title>{title} · Geometry review</title>
<style>
body{{margin:auto;padding:2.5vw;max-width:1380px;background:#11181b;color:#e8eeeb;font:16px system-ui}}
h1{{font-weight:500}}button,a{{color:#a6e2dc}}button{{border:1px solid #49706e;background:none;padding:.5rem .9rem;cursor:pointer}}
button[aria-pressed=true]{{background:#96ddcc;color:#11181b}}nav,label,footer{{display:flex;gap:8px;flex-wrap:wrap;align-items:center;margin:14px 0}}
input{{flex:1;accent-color:#8cdeca}}article{{display:grid;grid-template-columns:3fr 1fr;gap:22px}}section{{position:relative;background:#273338;aspect-ratio:{w}/{h};align-self:start;overflow:hidden}}
img{{display:block;width:100%}}section img{{position:absolute;inset:0}}#divider{{position:absolute;height:100%;border-left:1px solid white}}
pre{{font:14px/1.55 ui-monospace,monospace;white-space:pre-wrap}}figure{{margin:0;flex:1 0 150px;background:#223035}}figcaption{{padding:.6em;text-transform:capitalize}}
@media(max-width:840px){{article{{display:block}}}}
</style><h1>{title} · Geometry review</h1>
<nav>{buttons}<a href="original.png">Original</a><a href="camera.json">Camera</a><a href="score.json">Measurements</a></nav>
<label>Reference left<input aria-label="Comparison split" id="split" type="range" value="50" min="0" max="100">Study right</label>
<article><section><img src="original.png" alt="Published reference"><img id="study" src="clay.png" alt="Study"><div id="divider"></div></section><pre>{detail}</pre></article>
<footer>{angles}</footer>
<script>
const split=document.querySelector('#split'), study=document.querySelector('#study');
function update(){{
  study.style.clipPath='inset(0 0 0 '+split.value+'%)';
  document.querySelector('#divider').style.left=split.value+'%';
}}
for(const button of document.querySelectorAll('button')) button.onclick=()=>{{
  for(const other of document.querySelectorAll('button')) other.setAttribute('aria-pressed',String(button===other));
  study.src=button.dataset.view+'.png'; study.style.background='#273338'; update();
}};
split.oninput=update; document.querySelector('button').click();
</script></html>""",encoding='utf-8')
