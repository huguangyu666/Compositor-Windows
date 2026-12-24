"""CR-g mutation driver: the curve's Parametric page — which region a tone belongs to, the two drags inside the
graph, the floors the kernel puts on the dividers, and the page that decides what the band shows and what the
picture's drag writes.

Same shape as Windows/tools/crf-mutation-driver.py and the same staging rule. Core rounds run the filtered test
project; the rest rebuild, restage into Windows/artifacts/verify-all-Debug-app and run --workspace-probe once.
CRG_MUTATION_ONLY=<prefix,list> re-runs single rounds without the rest.

The control is the 137-group run recorded in
Windows/docs/crg-camera-raw-curve-parametric-page-2026-10-19.md.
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
LOGS = os.path.join(WINDOWS, 'artifacts', 'crg-mut-logs')
CI = os.path.join(WINDOWS, 'ci')  # global.json's SDK 9 only resolves here
DRAG = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawTargetedDrag.cs')
ENGINE = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawEngine.cs')
PARAMETRIC = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.CameraRawParametric.cs')
TARGETED = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.CameraRawTargeted.cs')
PANELS = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.Panels.cs')

ENV = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1')

EXPECTED_KEYS = [
    'cameraRawCurvePageListsRegionsNotAnchors',
    'cameraRawGraphDragLiftsTheRegionUnderThePointer',
    'cameraRawDividerDragKeepsItsNeighbourAndThePictureFollowsThePage',
    'cameraRawTargetedDragNudgesTheCurveUnderThePointer',
]

# name, file, anchor, replacement, whether the panel has to be driven to catch it
MUTATIONS = [
    # The region a tone belongs to.
    ('g1-a-tone-on-a-divider-belongs-below-it', DRAG,
     'if (tone < shadowSplit / 100) return 0;', 'if (tone <= shadowSplit / 100) return 0;', True),
    ('g2-darks-merged-into-lights', DRAG,
     'if (tone < darkSplit / 100) return 1;', 'if (tone < darkSplit / 100) return 2;', True),
    ('g3-the-region-under-the-pointer-is-ignored', DRAG,
     'int region = Region(tone, settings.CurveShadowSplit, settings.CurveDarkSplit, settings.CurveLightSplit);',
     'int region = 0;', True),
    # The two laws of the graph's own drag.
    ('g4-the-graph-drags-at-the-picture-s-rate', DRAG,
     'Math.Clamp(start - translationHeight / Math.Max(graphHeight, 1) * 200,',
     'Math.Clamp(start - translationHeight / Math.Max(graphHeight, 1) * PixelsToSlider,', True),
    ('g5-the-graph-drag-keeps-its-fractions', DRAG,
     '=> Math.Round(Math.Clamp(start - translationHeight / Math.Max(graphHeight, 1) * 200,\n'
     '               CameraRawSettings.ToneMin, CameraRawSettings.ToneMax), MidpointRounding.AwayFromZero);',
     '=> Math.Clamp(start - translationHeight / Math.Max(graphHeight, 1) * 200,\n'
     '               CameraRawSettings.ToneMin, CameraRawSettings.ToneMax);', True),
    ('g6-the-middle-divider-crosses-its-neighbours', DRAG,
     'case 1: splits[1] = Math.Min(splits[2] - 2, Math.Max(splits[0] + 2, value)); break;',
     'case 1: splits[1] = value; break;', True),
    ('g7-the-divider-has-no-floor-or-ceiling', DRAG,
     'double value = Math.Min(98, Math.Max(2, x / Math.Max(width, 1) * 100));',
     'double value = x / Math.Max(width, 1) * 100;', True),
    # The floors the kernel puts on the numbers, and the fact that the graph does not.
    ('g8-the-dark-divider-stops-chaining-off-the-shadow-one', ENGINE,
     'double darkSplit = CameraRawSettings.SliderValue(settings.CurveDarkSplit, shadowSplit + 2, 95, 50);',
     'double darkSplit = CameraRawSettings.SliderValue(settings.CurveDarkSplit, 0, 95, 50);', True),
    ('g9-the-graph-reads-the-floored-dividers', ENGINE,
     'var anchors = ParametricAnchors(settings.CurveShadows, settings.CurveDarks, settings.CurveLights,\n'
     '            settings.CurveHighlights, settings.CurveShadowSplit, settings.CurveDarkSplit, settings.CurveLightSplit);',
     'var (ns, nd, nl) = NormalizedSplits(settings);\n'
     '        var anchors = ParametricAnchors(settings.CurveShadows, settings.CurveDarks, settings.CurveLights,\n'
     '            settings.CurveHighlights, ns, nd, nl);', True),
    ('g10-the-kernel-reads-the-dividers-as-stored', ENGINE,
     'var (shadowSplit, darkSplit, lightSplit) = NormalizedSplits(settings);',
     'var (shadowSplit, darkSplit, lightSplit) = (settings.CurveShadowSplit, settings.CurveDarkSplit, settings.CurveLightSplit);',
     True),
    # Core-only: the panel cannot hand an amount beyond +-100 to the kernel.
    ('g11-the-kernel-stops-clamping-amounts', ENGINE,
     'CameraRawSettings.SliderValue(settings.CurveShadows, -100, 100, 0),', 'settings.CurveShadows,', False),
    # The app side: the page that decides what is shown, and what the picture's drag writes.
    ('a1-the-picture-drag-ignores-the-page', TARGETED,
     'if (cameraRawCurvePage == CameraRawSettings.CurvePageParametric)', 'if (false)', True),
    ('a2-changing-the-page-keeps-the-grab', PANELS,
     '            EndCameraRawCurveGraphDrag();\n            ShowCurvePage();',
     '            ShowCurvePage();', True),
    ('a3-refine-saturation-is-shown-on-every-page', PANELS,
     'SetRowShown(refineRow, pointPage && cameraRawPointChannel == 0);', 'SetRowShown(refineRow, true);', True),
    ('a4-the-region-rows-are-in-the-divider-order', PANELS,
     'int region = CameraRawSettings.CurveRegionNames.Length - 1 - row;', 'int region = row;', True),
    ('a5-the-press-forgets-the-region-s-own-value', PARAMETRIC,
     'cameraRawGraphDrag = (false, region, CurveRegionValue(draft, region), y);',
     'cameraRawGraphDrag = (false, region, 0, y);', True),
    ('p1-the-bottom-band-never-belongs-to-a-divider', PARAMETRIC,
     'if (y > CurveGraphSize - CurveGraphBand)', 'if (false)', True),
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


def run_probe_once():
    shutil.rmtree(LOGS, ignore_errors=True)
    os.makedirs(LOGS, exist_ok=True)
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'crg-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'crg-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '600'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'crg-mut-*.report.json')), key=os.path.getmtime)
    groups, missing, message = 0, [], ''
    if reports:
        data = json.load(open(reports[-1], encoding='utf-8-sig'))
        groups = sum(1 for key, value in data.items() if value == 'passed' and key != 'status')
        missing = [key for key in EXPECTED_KEYS if key not in data]
        message = str(data.get('error', '')).splitlines()[0][:240] if data.get('error') else ''
    return proc.returncode, f'groups={groups} missing={missing} "{message}"'


def run_probe():
    """The layer-drop hit test is a precondition that fails on its own — it did the same in 2 of 4 runs of the
    pre-CR-g binary, dying before any Camera Raw group. A round that dies there says nothing about the mutation it
    carries, so retry once and say so in the line rather than reading a foreign red as a bite."""
    code, summary = run_probe_once()
    if 'did not name that row' in summary:
        second_code, second = run_probe_once()
        if 'did not name that row' in second:
            return code, f'{summary} | drop-flake twice, this round says nothing'
        return second_code, f'{second} (first attempt died on the layer-drop flake)'
    return code, summary


def main():
    only = [part.strip() for part in os.environ.get('CRG_MUTATION_ONLY', '').split(',') if part.strip()]
    for name, path, anchor, replacement, wants_probe in MUTATIONS:
        if only and not any(prefix in name for prefix in only):
            print(f'{name}: skipped by CRG_MUTATION_ONLY', flush=True)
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
                if not built:
                    probe_code, probe_detail = 'build', str(detail)
                else:
                    code, summary = run_probe()
                    probe_code, probe_detail = code, summary
            print(f'{name}: core exit={core_code} {core_detail} | probe exit={probe_code} {probe_detail}', flush=True)
        finally:
            write(path, original)
            # Restore the staged app too, not just the source: a later probe would otherwise run against the
            # mutated binary, and a round that way reads as a control while it is not.
            build_and_stage_app()

if __name__ == '__main__':
    main()
