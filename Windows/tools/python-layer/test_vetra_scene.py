"""Windows integration tests against a built Debug MCP server."""
import base64
import json
from pathlib import Path
import subprocess
import tempfile
import unittest

from vetra_scene import TOOLS, Scene, call, key
from vetra_looks import search


class SceneTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory(dir=Path.cwd())
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.project = self.root/'Test.comp'

    def test_roundtrip(self):
        scene = Scene(240, 120, 8, 24)
        source = self.root/'tiny.py'
        source.write_text('def render(i,w,h,fps): return bytes([i,20,30,255])*w*h')
        scene.python('Art', source, (16,16), start=2, end=7, size=[80,80])
        scene.text('Label', '09.18', 'Arial', 28, '111122',
                   keys=[key(0,positionX=30),key(7,positionX=120)])
        scene.save(self.project)
        tracks = call('editor_motion_scene', projectPath=str(self.project))['tracks']
        self.assertEqual([t['backend'] for t in tracks], ['raster','python','text'])
        self.assertEqual((tracks[1]['inFrame'],tracks[1]['outFrame']), (2,7))
        self.assertEqual(tracks[1]['transform']['size'], [80,80])
        self.assertEqual(tracks[2]['channels'], ['positionX'])
        manifest = self.project/'manifest.json'
        before = manifest.read_bytes()
        with self.assertRaises(ValueError):
            call('compose_scene',projectPath=str(self.project),layers=[scene.layers[-1]],**scene.options)
        self.assertEqual(before,manifest.read_bytes())

    def test_invalid(self):
        scene = Scene(240,120,8,24)
        scene.text('Label','09.18','Arial',28,'111122')
        for keys in ['bad',[key(8,positionX=2)],[key(1,wrong=2)]]:
            scene.layers[0]['keys'] = keys
            with self.assertRaises(ValueError):
                scene.save(self.project)
            self.assertFalse(self.project.exists())

    def test_catalog(self):
        server = next((TOOLS/'Compositor.Mcp/bin/Debug').glob('*/Compositor.Mcp.exe'))
        def rpc(method, **params):
            msg = dict(jsonrpc='2.0', id=1, method=method, params=params)
            response = subprocess.check_output([str(server)],input=json.dumps(msg)+'\n',encoding='utf8')
            return json.loads(response)['result']
        names = {t['name'] for t in rpc('tools/list')['tools']}
        self.assertTrue({'compose_scene','list_motion_looks'} <= names)
        result = rpc('tools/call',name='list_motion_looks',arguments=dict(query='METAL dark',previews=True))
        self.assertEqual(result['structuredContent']['looks'][0]['id'],search('metal dark')[0]['id'])
        self.assertTrue(base64.b64decode(result['content'][1]['data']).startswith(b'\xff\xd8'))
        self.assertEqual(call('list_motion_looks',query='absent')['looks'],[])

    def test_budget_before_execution(self):
        scene = Scene(1280,720,180,30)
        scene.python('Oversize',self.root/'absent.py',(1280,720))
        with self.assertRaisesRegex(ValueError,'256 MiB'):
            scene.save(self.project)
