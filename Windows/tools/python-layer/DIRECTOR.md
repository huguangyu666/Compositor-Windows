# Directing a sequence from Python

Implemented in the local Python SDK. Add Windows/tools/python-layer to sys.path in Blender and in the Python process creating the mix and native project. Keep the timeline below in a single module imported by all three processes.

~~~python
from vetra_director import Timeline

edit = Timeline(120, 30, cuts=[32, 90], events={"accent": 46})
~~~

Use zero-based frames throughout the edit. Cuts begin the next shot. A shot ends just before the next cut. Named events can coincide with cuts. Blender typically begins at 1, so add that offset only at the Blender boundary.

## Animate in Blender

~~~python
from vetra_director import aim, orbit, pulse, retime
from timing import edit

edit.markers(scene, first=scene.frame_start)
for f in range(edit.frames):
    number, local, length, progress = edit.shot(f)
    frame = f + scene.frame_start
    # Hold the subject while the camera continues moving.
    source = retime(f, [(0, 0), (40, 40), (56, 40), (119, 119)])
    subject.rotation_euler.z = source * 0.01
    subject.keyframe_insert("rotation_euler", frame=frame)
    camera.location = orbit((0, 0, 0), 6, 30*progress + 60*number, 12)
    aim(camera, (0, 0, 0))
    camera.keyframe_insert("location", frame=frame)
    camera.keyframe_insert("rotation_euler", frame=frame)
    lamp.data.energy = 300 + 150*pulse(f, edit.frame("accent"))
    lamp.data.keyframe_insert("energy", frame=frame)
~~~

This example assumes unparented objects, an Euler camera, no targeting constraints, and a scene configured to render the edit range at the matching frame rate. Set scene.render.fps and scene.render.fps_base accordingly. A retime maps a scalar clock. Apply it to each property to be held or reversed. It does not pause a physics simulation. For subframe motion blur at hard cuts, use separate cameras or render the shots separately to avoid blending the camera jump.

Orbit angles and roll are degrees. Orbit starts on negative Y with Z up. Use bridge(a, b, t, lift) for a smooth world-space move from a to b with the extra vector lift at t=0.5. Use ramp(f, start, end, mode) for clamped linear, smooth, smoother, in, out or slam curves.

## Align sound and native clips

~~~python
from timing import edit
from vetra_scene import Scene

sample_index = edit.sample("accent", rate=48000)  # 73600
project = Scene(1280, 720, edit.frames, edit.fps, server=server_path)
project.video("Render", video_path, start=0, end=edit.frames, cuts=edit.cuts)
project.save(new_project_path)
project.export(new_project_path, new_output_path, audio=mix_path)
~~~

Mix the accent into the WAV beginning at sample_index. The optional offset in sample() is in frames. Conversion uses the absolute frame to avoid accumulated rounding errors. Use fresh output paths. Supply a constant-frame-rate video matching the timeline. Clips share an embedded source. Keep the external audio mix and Blender scene alongside the project for future exports.

These helpers run inside trusted authoring scripts. They add no MCP endpoint, saved project fields or embedded script execution.

## Audition alternate cuts

Implemented for local constant-rate video. Install Python 3.11+, numpy, Pillow, opencv-python and imageio-ffmpeg. Keep one folder per revision.

~~~python
from vetra_director import Timeline
from vetra_preview import preview
from vetra_takes import review

edit = Timeline(360, 30, [90, 240])
a = preview("takes/a", edit, draw_a)
b = preview("takes/b", edit, draw_b)
c = preview("takes/c", edit, draw_c, previous="takes/b", redo=[1])
review("takes/compare", [a, b, c], interval=.5)
~~~

Supply draw functions taking a zero-based edit frame and returning an RGB Pillow image or uint8 RGB array at the requested size (default 640 by 360). The default 6 fps samples 72 frames over 12 seconds. The preview includes only content drawn by the callback. Include proposed text to evaluate its placement. Cached PNGs live alongside each silent preview. In the example, C redraws only the middle shot of B. Explicitly mark every shot affected by a shared change. Start a fresh version when cuts, rate, dimensions or duration change. The helper refuses to omit an entire shot, but brief motion inside a shot may still require a higher rate.

To review two to four existing videos of equal duration, run:

~~~powershell
python tools/python-layer/vetra_takes.py comparison a.mp4 b.mp4 c.mp4
~~~

The output contains a silent side-by-side movie, numbered contact sheets and index.json with source hashes and zero-based sample frames. Column order in the movie and row order in the sheets follow the supplied file order. The comparison uses the highest input frame rate and holds slower frames until their next presentation time. Judge audio separately on the originals. Review outputs must be new directories. The SDK does not score or choose the winner.
