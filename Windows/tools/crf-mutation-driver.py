"""CR-f mutation driver: the Targeted Adjustment drag — the 0.35 and its sign, the forty-degree overlap, the
tab and channel the drag writes, the press snapshot that keeps a move repeatable, the release that ends it,
and the two arms that must not both listen.

Same shape as Windows/tools/cre-mutation-driver.py and the same staging rule. Core rounds run the filtered test
project; App rounds rebuild, restage and run --workspace-probe. CRE_MUTATION_ONLY-style filtering is inherited
from the driver's own CRF_MUTATION_ONLY variable, so a void round can be re-run without the rest.

The control is the run recorded in Windows/docs/crf-camera-raw-targeted-drag-2026-10-19.md (134 groups).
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
LOGS = os.path.join(WINDOWS, 'artifacts', 'crf-mut-logs')
CI = os.path.join(WINDOWS, 'ci')  # global.json's SDK 9 only resolves here
DRAG = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawTargetedDrag.cs')
TARGETED = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.CameraRawTargeted.cs')
PANELS = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.Panels.cs')

ENV = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1')

EXPECTED_KEYS = [
    'cameraRawTargetedArmsOneDragAtATime',
    'cameraRawTargetedDragMovesTheFamiliesItOverlaps',
    'cameraRawTargetedDragNudgesTheCurveUnderThePointer',
    'cameraRawMixerVisualizeIsPreviewOnly',
]

# name, file, anchor, replacement, whether the panel has to be driven to catch it
MUTATIONS = [
    ('f1-slider-units-per-pixel', DRAG,
     'public const double PixelsToSlider = 0.35;', 'public const double PixelsToSlider = 0.5;', True),
    ('f2-drag-measures-downward-as-upward', DRAG,
     'public static double Delta(double startY, double currentY) => (startY - currentY) * PixelsToSlider;',
     'public static double Delta(double startY, double currentY) => (currentY - startY) * PixelsToSlider;', True),
    ('f3-only-the-strongest-family-moves', DRAG,
     '            if (weights[index] <= 0) continue;\n'
     '            target[index] = Math.Clamp(target[index] + delta * weights[index], CameraRawSettings.ToneMin, CameraRawSettings.ToneMax);',
     '            if (index != Array.IndexOf(weights, weights.Max())) continue;\n'
     '            target[index] = Math.Clamp(target[index] + delta * weights[index], CameraRawSettings.ToneMin, CameraRawSettings.ToneMax);', True),
    ('f4-the-tab-shown-is-ignored', DRAG,
     '        double[] target = tab switch\n'
     '        {\n'
     '            1 => settings.MixerSaturation,\n'
     '            2 => settings.MixerLuminance,\n'
     '            _ => settings.MixerHue,\n'
     '        };',
     '        double[] target = settings.MixerHue;', True),
    ('f5-the-first-curve-point-is-always-the-one', DRAG,
     '            if (distance < best)', '            if (false && distance < best)', True),
    # Core-only: an unclamped nudge is only observable where a point is already against an end, and the panel's
    # rows never sit there (the probe drags from a linear curve's endpoint downward).
    ('f6-the-nudge-does-not-clamp', DRAG,
     'moved[index] = new CurvePoint(moved[index].X, Math.Clamp(moved[index].Y + delta, 0, 1));',
     'moved[index] = new CurvePoint(moved[index].X, moved[index].Y + delta);', False),
    # The app side: what a press is allowed to start from, where the numbers are written back to, and what ends it.
    ('a1-a-press-without-an-arm-starts-a-drag', TARGETED,
     'if (cameraRawDraft is not { } draft || !(cameraRawTargetsCurve || cameraRawTargetsMixer)) return false;',
     'if (cameraRawDraft is not { } draft) return false;', True),
    ('a2-a-press-on-nothing-starts-a-drag', TARGETED,
     '        if (pixels.Pixels[at + 3] == 0) return false;\n', '', True),
    ('a3-a-move-accumulates-onto-the-last-move', TARGETED,
     '        var settings = drag.Settings.Clone();', '        var settings = cameraRawDraft.Clone();', True),
    ('a4-the-release-leaves-the-drag-live', TARGETED,
     'internal void EndCameraRawTargetedDrag() => cameraRawDrag = null;',
     'internal void EndCameraRawTargetedDrag() { /* the release forgets to let go */ }', True),
    ('p1-arming-the-mixer-leaves-the-curve-armed', PANELS,
     '            cameraRawTargetsMixer = true;\n            cameraRawTargetsCurve = false;',
     '            cameraRawTargetsMixer = true;', True),
    ('p2-arming-the-curve-leaves-the-mixer-button-on', PANELS,
     '            if (mixerTarget is { } other) other.IsChecked = false;', '            // mutated away', True),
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
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'crf-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'crf-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '600'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'crf-mut-*.report.json')), key=os.path.getmtime)
    groups, missing, message = 0, [], ''
    if reports:
        data = json.load(open(reports[-1], encoding='utf-8-sig'))
        groups = sum(1 for key, value in data.items() if value == 'passed' and key != 'status')
        missing = [key for key in EXPECTED_KEYS if key not in data]
        message = str(data.get('error', '')).splitlines()[0][:220] if data.get('error') else ''
    return proc.returncode, f'groups={groups} missing={missing} "{message}"'


def main():
    only = [part.strip() for part in os.environ.get('CRF_MUTATION_ONLY', '').split(',') if part.strip()]
    for name, path, anchor, replacement, wants_probe in MUTATIONS:
        if only and not any(prefix in name for prefix in only):
            print(f'{name}: skipped by CRF_MUTATION_ONLY', flush=True)
            continue
        original = read(path)
        # Several anchors span lines and these files are CRLF: an anchor with bare newlines would match nothing
        # and the round would silently run unmutated.
        if '\r\n' in original:
            anchor, replacement = anchor.replace('\n', '\r\n'), replacement.replace('\n', '\r\n')
        if original.count(anchor) != 1:
            raise SystemExit(f'{name}: anchor found {original.count(anchor)} times in {os.path.basename(path)}: {anchor[:70]}')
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
