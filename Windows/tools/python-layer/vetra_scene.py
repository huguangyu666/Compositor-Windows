"""Small local authoring client. Python runs here, the editor receives inert frames."""
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory

from vetra_render import render_bundle

TOOLS = Path(__file__).resolve().parent.parent


def call(name, server=None, **args):
    if not server:
        server = next((TOOLS/'Compositor.Mcp/bin/Debug').glob('*/Compositor.Mcp.exe'), None)
    if not server:
        raise FileNotFoundError('Build Compositor.Mcp or pass server=Path(...)')
    msg = dict(jsonrpc='2.0', id=1, method='tools/call', params=dict(name=name, arguments=args))
    result = subprocess.run([str(server)], input=json.dumps(msg)+'\n', capture_output=True, encoding='utf8',
                            check=True, timeout=600)
    reply = json.loads(result.stdout)
    if 'error' in reply:
        raise ValueError(reply['error']['message'])
    payload = reply['result']
    if payload.get('isError'):
        raise ValueError(payload['content'][0]['text'])
    return json.loads(payload['content'][0]['text'])


def key(frame, interpolation='smooth', **values):
    return dict(frame=frame, values=values, interpolation=interpolation)


class Scene:
    def __init__(self, width, height, frames, fps, background='FFFFFF', server=None):
        self.options = dict(width=width, height=height, frames=frames, fps=fps, background=background)
        self.layers = []
        self.server = server

    def text(self, name, content, font, size_px, color, tracking=0, **placement):
        style = dict(content=content, fontName=font, fontSize=size_px, tracking=tracking,
                     color=[v/255 for v in bytes.fromhex(color)])
        self.layers.append(dict(name=name, text=style, **placement))

    def image(self, name, path, **placement):
        self.layers.append(dict(name=name, png=str(Path(path).resolve()), **placement))

    def video(self, name, path, **placement):
        """Embed a local MP4 as an independent native clip starting at source frame zero."""
        self.layers.append(dict(name=name, video=str(Path(path).resolve()), **placement))

    def python(self, name, source, resolution, **placement):
        self.layers.append(dict(name=name, source=Path(source), resolution=resolution, **placement))

    def save(self, project):
        project = Path(project).resolve()
        if project.exists() or project.suffix.lower() != '.comp':
            raise ValueError('Choose a new .comp path')
        layers = [dict(layer) for layer in self.layers]
        jobs = []
        budget = 0
        for layer in layers:
            if 'source' not in layer:
                continue
            w, h = layer.pop('resolution')
            start = layer.get('start', 0)
            end = layer.get('end', self.options['frames'])
            if not 0 <= start < end <= self.options['frames'] or min(w,h) < 1:
                raise ValueError('Invalid Python layer size or range')
            budget += w*h*(end-start)*4
            jobs.append((layer, layer.pop('source'), w, h, end-start))
        if budget > 256*1024**2:
            raise ValueError(f'Python layers require {budget/1024**2:.1f} MiB. Reduce resolution or length to fit 256 MiB.')
        with TemporaryDirectory(prefix='vetra-') as tmp:
            for i, (layer, source, w, h, frames) in enumerate(jobs):
                bundle = Path(tmp)/str(i)
                render_bundle(source, bundle, w, h, frames, self.options['fps'])
                layer['bundle'] = str(bundle)
            return call('compose_scene', self.server, projectPath=str(project), layers=layers, **self.options)

    def export(self, project, output, audio=None, **options):
        output = Path(output).resolve()
        if output.exists():
            raise FileExistsError(output)
        if audio:
            options['audioPath'] = str(Path(audio).resolve())
        return call('editor_export_video_hq', self.server, projectPath=str(Path(project).resolve()),
                    outputPath=str(output), fps=self.options['fps'], **options)
