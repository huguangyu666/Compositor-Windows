"""CR-d mutation driver: the geometry corners, the refusal, the crop arithmetic, the preview handoff,
and the grid group whose sampling this slice had to move off a major line.

Same shape as Windows/tools/crc-mutation-driver.py and the same staging rule (build into the project's own bin/,
mirror that directory into the artifacts path the probes read, because a `-o` directory loses the loose XAML
binaries). Core rounds run the filtered test project; App rounds rebuild, restage and run --workspace-probe.

The un-mutated control is the two `--workspace-probe` runs recorded in
Windows/docs/crd-camera-raw-geometry-2026-10-19.md (124 groups each).
"""
import glob
import json
import os
import shutil
import subprocess

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
WINDOWS = os.path.join(ROOT, 'Windows')
APP_DIR = os.path.join(WINDOWS, 'artifacts', 'verify-all-Debug-app')
APP = os.path.join(APP_DIR, 'Compositor.App.exe')
BUILD = os.path.join(WINDOWS, 'src', 'Compositor.App', 'bin', 'x64', 'Debug',
                     'net9.0-windows10.0.19041.0', 'win-x64')
LOGS = os.path.join(WINDOWS, 'artifacts', 'crd-mut-logs')
CI = os.path.join(WINDOWS, 'ci')  # global.json's SDK 9 only resolves here
GEOMETRY = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawGeometry.cs')
SETTINGS = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawSettings.cs')
ENGINE = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawEngine.cs')
PANELS = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.Panels.cs')

ENV = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1')

EXPECTED_KEYS = [
    'cameraRawGeometryRowsAreNamed',
    'cameraRawGeometryOffsetSlidesTheLayerWholePixels',
    'cameraRawGeometryKeystoneMovesOneEdgeOnly',
    'cameraRawGeometryProjectionCutsTheBend',
    'cameraRawGeometryRefusesACollapsedQuad',
    'cameraRawGeometryConstrainCropFillsTheFrameAgain',
    'cameraRawPreviewSurvivesADocumentSwitch',
]

# name, file, anchor, replacement, whether the panel has to be driven to catch it
MUTATIONS = [
    ('q1-projection-strength-flattened', SETTINGS,
     'projection == GeometryProjectionRectilinear ? 0.55 : 1.0;', 'projection == GeometryProjectionRectilinear ? 1.0 : 1.0;', False),
    ('q2-rotate-loses-its-range', GEOMETRY,
     'settings.GeometryRotate, CameraRawSettings.GeometryRotateMin, CameraRawSettings.GeometryRotateMax, 0',
     'settings.GeometryRotate, CameraRawSettings.ToneMin, CameraRawSettings.ToneMax, 0', False),
    ('q3-corners-keep-the-macs-y-axis', GEOMETRY,
     'PointD Down(PointD point) => new(point.X, h - point.Y);', 'PointD Down(PointD point) => point;', False),
    ('q4-aspect-scales-both-axes', GEOMETRY,
     'center.Y + (point.Y - center.Y) / aspectScale);', 'center.Y + (point.Y - center.Y) * aspectScale);', False),
    ('q5-zoom-runs-before-the-rotation', GEOMETRY,
     '(topLeft, topRight, bottomRight, bottomLeft) = (Rotated(topLeft), Rotated(topRight), Rotated(bottomRight), Rotated(bottomLeft));',
     '', False),
    ('q6-collapsed-quad-not-refused', GEOMETRY,
     'if (!DistortWarp.IsUsable(corners)) return source;', '', False),
    ('q7-adjusts-loses-the-offset', SETTINGS,
     '|| GeometryScale != 0 || GeometryOffsetX != 0 || GeometryOffsetY != 0;',
     '|| GeometryScale != 0 || GeometryOffsetY != 0;', False),
    ('q8-engine-bends-after-the-colour', ENGINE,
     '        if (settings.AdjustsGeometry)\n'
     '        {\n'
     '            var warped = CameraRawGeometry.Apply(surface, settings);\n'
     '            if (!ReferenceEquals(warped, surface)) ReplacePixels(surface, warped);\n'
     '        }\n',
     '', False),
    ('q9-bounds-do-not-skip-empty-rows', GEOMETRY,
     'if (first == image.Width) continue;', '', False),
    ('q10-crop-needs-both-edges-empty', GEOMETRY,
     '(crop.Width < width || crop.Height < height)', '(crop.Width < width && crop.Height < height)', False),
    ('q11-offset-reaches-less-far', GEOMETRY,
     'settings.GeometryOffsetX / 100 * w * 0.15;', 'settings.GeometryOffsetX / 100 * w * 0.10;', False),
    ('q12-refusal-never-said', PANELS,
     'geometryRefused.Visibility = GeometryRefused() ? Visibility.Visible : Visibility.Collapsed;',
     'geometryRefused.Visibility = Visibility.Collapsed;', True),
    ('q13-geometry-row-stops-previewing', PANELS,
     '                set(tick);\n                PreviewCameraRaw(doc, layerId);\n                geometryRefused.Visibility',
     '                set(tick);\n                geometryRefused.Visibility', True),
    # The grid group's own claim, re-measured on a column a major line cannot reach at 30%: with the
    # four-point floor removed, only a subdivision may be what turns this red.
    ('q14-queued-grade-replays-the-old-document', PANELS,
     '                        PreviewCameraRaw(queuedDoc, queuedLayer); // re-grade for the document that asked last',
     '                        PreviewCameraRaw(doc, layerId); // the pre-fix behaviour: re-grade what asked first',
     True),
    ('q15-grid-floor-removed', os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.xaml.cs'),
     'if (grid.Step * Math.Max(viewport.PointsPerPixel, .0001) >= 4)', 'if (true)', True),
]


def read(path):
    with open(path, 'r', encoding='utf-8', newline='') as handle:
        return handle.read()


def write(path, text):
    with open(path, 'w', encoding='utf-8', newline='') as handle:
        handle.write(text)


def run_core():
    proc = subprocess.run(['dotnet', 'test', '--filter', 'FullyQualifiedName~CameraRawGeometry', '-v', 'n',
                           '../tests/Compositor.Core.Tests'],
                          cwd=CI, capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    failed = sorted({line.split('Failed ')[1].split(' ')[0].split('.')[-1]
                     for line in proc.stdout.splitlines() if line.strip().startswith('Failed Compositor')})
    build = [line for line in proc.stdout.splitlines() if ': error' in line][:2]
    return proc.returncode, f'failed={failed}' + (f' BUILD-ERROR {build}' if build else '')


def build_and_stage_app():
    proc = subprocess.run(['dotnet', 'build', '../src/Compositor.App/Compositor.App.csproj', '-c', 'Debug',
                           '-t:Rebuild', '-p:Platform=x64', '-p:RuntimeIdentifier=win-x64'],
                          cwd=CI, capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    if proc.returncode != 0:
        return False, [line for line in proc.stdout.splitlines() if ': error' in line][:2]
    if subprocess.run(['robocopy', BUILD, APP_DIR, '/MIR', '/NFL', '/NDL', '/NJH', '/NJS'],
                      capture_output=True, text=True, encoding='utf-8', errors='replace', env=ENV).returncode >= 8:
        return False, 'robocopy /MIR failed'
    missing = [name for name in ('Compositor.App.exe', 'App.xbf', 'MainWindow.xbf', 'Microsoft.Graphics.Canvas.dll',
                                 'Microsoft.WindowsAppRuntime.Bootstrap.dll') if not os.path.exists(os.path.join(APP_DIR, name))]
    return not missing, missing or APP_DIR


def run_probe():
    shutil.rmtree(LOGS, ignore_errors=True)
    os.makedirs(LOGS, exist_ok=True)
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'crd-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'crd-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '600'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'crd-mut-*.report.json')), key=os.path.getmtime)
    groups, missing, message = 0, [], ''
    if reports:
        data = json.load(open(reports[-1], encoding='utf-8-sig'))
        groups = sum(1 for key, value in data.items() if value == 'passed' and key != 'status')
        missing = [key for key in EXPECTED_KEYS if key not in data]
        message = str(data.get('error', '')).splitlines()[0][:220] if data.get('error') else ''
    return proc.returncode, f'groups={groups} missing={missing} "{message}"'


def main():
    for name, path, anchor, replacement, wants_probe in MUTATIONS:
        original = read(path)
        # Several anchors span lines and these files are CRLF: an anchor with bare newlines would match nothing
        # and the round would silently run unmutated.
        if '\r\n' in original:
            anchor, replacement = anchor.replace('\n', '\r\n'), replacement.replace('\n', '\r\n')
        if original.count(anchor) < 1:
            raise SystemExit(f'{name}: anchor missing in {os.path.basename(path)}: {anchor[:70]}')
        try:
            write(path, original.replace(anchor, replacement, 1))
            core_code, core_detail = run_core()
            probe_code, probe_detail = ('-', 'not run')
            if wants_probe:
                built, detail = build_and_stage_app()
                probe_code, probe_detail = run_probe() if built else ('build', str(detail))
            print(f'{name}: core exit={core_code} {core_detail} | probe exit={probe_code} {probe_detail}', flush=True)
        finally:
            write(path, original)
            # Restore the staged app too, not just the source: a later probe would otherwise run against the
            # mutated binary, and a round that way reads as a control while it is not.
            build_and_stage_app()


if __name__ == '__main__':
    main()
