import os
from pathlib import Path
import subprocess
import tempfile
import unittest
from vetra_scene import Scene, call


class VideoSceneTests(unittest.TestCase):
    def setUp(self):
        import shutil
        self.ffmpeg = os.getenv('FRAMESTAGE_FFMPEG') or shutil.which('ffmpeg') or str(Path.home()/'.vcut/bin/ffmpeg.exe')
        probe = os.getenv('FRAMESTAGE_FFPROBE') or Path(self.ffmpeg).with_name('ffprobe.exe')
        if not Path(self.ffmpeg).exists() or not Path(probe).exists():
            self.skipTest('Local FFmpeg and FFprobe required')
        folder = tempfile.TemporaryDirectory(dir=Path.cwd())
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name)
        self.video = self.root/'shot.mp4'
        self.project = self.root/'Spot.comp'
        data = (bytes([255,0,0])*160*90*5 + bytes([0,0,255])*160*90*5)
        subprocess.run([self.ffmpeg,'-v','error','-f','rawvideo','-pix_fmt','rgb24','-s','160x90','-r','30','-i','-',
                        '-c:v','libx264','-pix_fmt','yuv420p',str(self.video)],input=data,check=True)

    def test_motion_after_source_is_gone(self):
        scene = Scene(160,90,14,30,'000000')
        scene.video('Product',self.video,start=2,end=12)
        scene.text('Copy','ONE','Arial',20,'FFFFFF',start=6,end=13)
        scene.save(self.project)
        self.video.unlink()
        tracks = call('editor_motion_scene',projectPath=str(self.project))['tracks']
        self.assertEqual((tracks[1]['name'],tracks[1]['inFrame'],tracks[1]['outFrame']),('Product',2,12))
        self.assertEqual(tracks[2]['backend'],'text')
        out = self.root/'output.mp4'
        scene.export(self.project,out,ffmpegPath=self.ffmpeg,hardwareEncoder='none',shutterAngleDeg=0)
        data = subprocess.check_output([self.ffmpeg,'-v','error','-i',str(out),'-f','rawvideo','-pix_fmt','rgb24','-'])
        self.assertEqual(len(data),14*160*90*3)
        def pixel(i):
            k = (i*160*90+160*10+10)*3
            return list(data[k:k+3])
        self.assertLess(max(pixel(0)+pixel(13)),20)
        self.assertGreater(pixel(2)[0],220)
        self.assertGreater(pixel(11)[2],220)

    def test_two_clips_and_tail_trim(self):
        scene = Scene(160,90,14,30)
        scene.video('First',self.video)
        scene.video('Tail',self.video,start=10,end=14)
        scene.save(self.project)
        tracks = call('editor_motion_scene',projectPath=str(self.project))['tracks']
        self.assertEqual([(t['inFrame'],t['outFrame']) for t in tracks[1:]],[(0,10),(10,14)])

    def test_split_shares_media_and_preserves_source_time(self):
        scene = Scene(160,90,12,30)
        scene.video('Shot',self.video,start=2,cuts=[5,7,10])
        scene.save(self.project)
        self.assertEqual(len(list((self.project/'media').glob('*.mp4'))),1)
        tracks = call('editor_motion_scene',projectPath=str(self.project))['tracks']
        self.assertEqual(sorted((t['inFrame'],t['outFrame']) for t in tracks[1:]),[(2,5),(5,7),(7,10),(10,12)])
        out = self.root/'split.mp4'
        scene.export(self.project,out,ffmpegPath=self.ffmpeg,hardwareEncoder='none',shutterAngleDeg=0)
        raw = subprocess.check_output([self.ffmpeg,'-v','error','-i',str(out),'-f','rawvideo','-pix_fmt','rgb24','-'])
        for frame in range(2,12):
            self.assertGreater(raw[frame*160*90*3+(0 if frame<7 else 2)],220,frame)

    def test_invalid_cuts_never_publish(self):
        for cuts in ([0], [10], [8,4], [3,3]):
            scene = Scene(160,90,10,30)
            scene.video('Product',self.video,cuts=cuts)
            with self.assertRaisesRegex(ValueError,'cuts'):
                scene.save(self.project)
            self.assertEqual(list(self.root.iterdir()),[self.video])

    def test_bad_duration_never_publishes(self):
        scene = Scene(160,90,20,30)
        scene.video('Product',self.video,end=18)
        with self.assertRaisesRegex(ValueError,'exceeds'):
            scene.save(self.project)
        self.assertEqual(list(self.root.iterdir()),[self.video])
