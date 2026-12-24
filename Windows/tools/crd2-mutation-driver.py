"""CR-d2 mutation driver: Upright ▸ Guided — the space the guide picker stores lines in, the three functions the
canvas routes a drag through, the row that shows and hides them, and the solve that turns two lines into a bend.

Same shape as Windows/tools/crd-mutation-driver.py and the same staging rule (build into the project's own bin/,
mirror that directory into the artifacts path the probes read, because a `-o` directory loses the loose XAML
binaries). Core rounds run the filtered test project; App rounds rebuild, restage and run --workspace-probe.

The un-mutated control is the run recorded in Windows/docs/crd2-camera-raw-upright-guides-2026-10-19.md
(127 groups). Two rounds (g9, g10) are marked Core-only on purpose: their difference is not observable through
the panel at all, and that is written down rather than claimed as probe coverage.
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
LOGS = os.path.join(WINDOWS, 'artifacts', 'crd2-mut-logs')
CI = os.path.join(WINDOWS, 'ci')  # global.json's SDK 9 only resolves here
GEOMETRY = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawGeometry.cs')
SETTINGS = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawSettings.cs')
GUIDES = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.CameraRawGeometry.cs')
PANELS = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.Panels.cs')

ENV = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1')

EXPECTED_KEYS = [
    'cameraRawGuidesArmAndDrawALine',
    'cameraRawGuidesBendTheLayerTheWayTheSlidersDo',
    'cameraRawGuidesBelongToTheSettingsNotTheMode',
    'cameraRawGeometryConstrainCropFillsTheFrameAgain',
]

# name, file, anchor, replacement, whether the panel has to be driven to catch it
MUTATIONS = [
    # The picker's own coordinate space. The Mac's comment on the struct says lower-left; the code that files the
    # click divides a top-down pixel row by the height. This round puts the comment's reading back in.
    ('g1-guide-point-flips-the-axis', GUIDES,
     'return (point.X / pixels.Width, point.Y / pixels.Height);',
     'return (point.X / pixels.Width, 1 - point.Y / pixels.Height);', True),
    ('g2-commit-leaves-the-mode-alone', GUIDES,
     '        draft.GeometryUpright = CameraRawSettings.GeometryUprightGuided;\n', '', True),
    ('g3-begin-ignores-the-arming', GUIDES,
     'if (cameraRawDraft is null || !cameraRawDrawsGuide || CameraRawGuidePoint(documentPoint) is not { } at)',
     'if (cameraRawDraft is null || CameraRawGuidePoint(documentPoint) is not { } at)', True),
    ('g4-continue-clamps-a-point-off-the-layer', GUIDES,
     'if (point.X < 0 || point.Y < 0 || point.X >= pixels.Width || point.Y >= pixels.Height) return null;',
     'point = new PointD(Math.Clamp(point.X, 0, pixels.Width - 1.0), Math.Clamp(point.Y, 0, pixels.Height - 1.0));', True),
    ('g5-continue-ignores-the-arming', GUIDES,
     '        if (!cameraRawDrawsGuide) return;\n', '', True),
    ('g6-clear-also-takes-the-drawing-off', PANELS,
     '            cameraRawDraft!.GeometryGuides.Clear();\n            PreviewCameraRaw(doc, layerId);',
     '            cameraRawDraft!.GeometryGuides.Clear();\n'
     '            cameraRawDrawsGuide = false;\n            drawGuides.IsChecked = false;\n            PreviewCameraRaw(doc, layerId);', True),
    ('g7-leaving-guided-keeps-drawing', PANELS,
     '            if (uprightPicker.SelectedIndex != 1)\n            {\n'
     '                cameraRawDrawsGuide = false;\n                drawGuides.IsChecked = false;\n            }\n', '', True),
    # Guided adds to the seven numbers; this round lets the lines replace them.
    ('g8-guided-replaces-the-sliders', GEOMETRY,
     'return (settings.GeometryVertical + guided.Vertical, settings.GeometryHorizontal + guided.Horizontal,\n'
     '            settings.GeometryRotate + guided.Rotate);', 'return guided;', True),
    ('g9-keystone-sign-flipped', GEOMETRY,
     'vertical = Math.Abs(angle) > 45 ? (angle > 0 ? 25 : -25) : 0;',
     'vertical = Math.Abs(angle) > 45 ? (angle > 0 ? -25 : 25) : 0;', True),
    # Both of these are invisible to the panel: a line too short to read still bends nothing, and every line this
    # probe draws is inside the ±45 fold. The Core goldens are what hold them.
    ('g10-tiny-lines-kept-as-guides', SETTINGS,
     'GeometryGuides.Any(guide => guide.Length > 0.01)', 'GeometryGuides.Count > 0', False),
    ('g11-rotation-fold-dropped', GEOMETRY,
     '        if (rotate > 45) rotate -= 90; else if (rotate < -45) rotate += 90;\n', '', False),
]


def read(path):
    with open(path, 'r', encoding='utf-8', newline='') as handle:
        return handle.read()


def write(path, text):
    with open(path, 'w', encoding='utf-8', newline='') as handle:
        handle.write(text)


def run_core():
    proc = subprocess.run(['dotnet', 'test', '--filter', 'FullyQualifiedName~CameraRaw', '-v', 'n',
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
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'crd2-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'crd2-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '600'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'crd2-mut-*.report.json')), key=os.path.getmtime)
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
