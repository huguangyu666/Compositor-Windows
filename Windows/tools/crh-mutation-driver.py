"""CR-h mutation driver: the curve point page's presets and its In／Out readout — the three shapes, the
whole-list equality that reads them back, the channel a preset is installed into, Custom writing nothing, the
sixteen-point ceiling of the page, and the selection the readout describes.

Same shape as Windows/tools/crg-mutation-driver.py and the same staging rule. Core rounds run the filtered test
project; the rest rebuild, restage into Windows/artifacts/verify-all-Debug-app and run --workspace-probe once.
CRH_MUTATION_ONLY=<prefix list> re-runs single rounds without the rest. A round that dies on the layer-drop
hit-test flake is retried once and labelled "this round says nothing" rather than read as a bite.

The control is the 140-group run recorded in
Windows/docs/crh-camera-raw-curve-presets-and-readout-2026-10-19.md.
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
LOGS = os.path.join(WINDOWS, 'artifacts', 'crh-mut-logs')
CI = os.path.join(WINDOWS, 'ci')  # global.json's SDK 9 only resolves here
PRESETS = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawCurvePresets.cs')
PANELS = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.Panels.cs')

ENV = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1')

EXPECTED_KEYS = [
    'cameraRawCurvePresetListsWhatTheMacLists',
    'cameraRawCurvePresetWritesOnlyTheChannelShown',
    'cameraRawSelectedPointReadsItsInAndOut',
    'cameraRawGraphDragLiftsTheRegionUnderThePointer',
]

MUTATIONS = [
    # The data and the equality, in Core.
    ('h1-no-match-still-looks-like-linear', PRESETS,
     '        return Custom;\n    }',
     '        return Linear;\n    }', True),
    ('h2-medium-contrast-literal-wrong', PRESETS,
     'new CurvePoint(0.25, 0.18)', 'new CurvePoint(0.25, 0.20)', True),
    ('h3-strong-contrast-loses-a-point', PRESETS,
     'StrongContrast => [new CurvePoint(0, 0), new CurvePoint(0.25, 0.10),\n'
     '                           new CurvePoint(0.75, 0.90), new CurvePoint(1, 1)],',
     'StrongContrast => [new CurvePoint(0, 0), new CurvePoint(0.75, 0.90), new CurvePoint(1, 1)],', True),
    ('h4-custom-installs-the-straight-line', PRESETS,
     '        _ => null,\n    };', '        _ => [new CurvePoint(0, 0), new CurvePoint(1, 1)],\n    };', True),
    # This round was first set to skip the panel on a guess — "the probe compares shapes, so counting points
    # alone would slip through". The guess was wrong: driven once on its own (Windows/docs/crh-h5-<pid>) it went
    # red in the panel at "a curve one-fifth of a step off Medium Contrast still read back as a preset", so the
    # panel is where this claim is checked too.
    ('h5-matching-only-counts-the-points', PRESETS,
     '                if (shape[index] != points[index]) { same = false; break; }',
     '                same = true;', True),
    ('h6-the-page-accepts-a-seventeenth-point', PRESETS,
     'public const int PointsMax = 16;', 'public const int PointsMax = 32;', True),
    # The panel: which channel gets written, what the picker reads back, and what the readout says.
    ('a1-a-preset-always-writes-rgb', PANELS,
     '            StoreCurve(curveChannel.SelectedIndex,\n'
     '                shape.Select(point => new CurvePoint(point.X * 255, point.Y * 255)).ToList());',
     '            StoreCurve(0,\n                shape.Select(point => new CurvePoint(point.X * 255, point.Y * 255)).ToList());',
     True),
    ('a3-a-preset-is-installed-unconverted', PANELS,
     '            StoreCurve(curveChannel.SelectedIndex,\n'
     '                shape.Select(point => new CurvePoint(point.X * 255, point.Y * 255)).ToList());',
     '            StoreCurve(curveChannel.SelectedIndex, shape);', True),
    ('a2-the-picker-reads-rgb-whatever-channel-is-shown', PANELS,
     'curvePreset.SelectedIndex = CameraRawCurvePresets.Matching(DraftCurve(cameraRawPointChannel));',
     'curvePreset.SelectedIndex = CameraRawCurvePresets.Matching(DraftCurve(0));', True),
    ('a4-the-readout-reports-zero-to-one', PANELS,
     'Loc.F("CE_InOut", Math.Round(point.X), Math.Round(point.Y))',
     'Loc.F("CE_InOut", Math.Round(point.X / 255), Math.Round(point.Y / 255))', True),
    ('a5-changing-the-channel-keeps-the-selection', PANELS,
     '            curveCanvas.ClearSelection();\n            ShowCurvePage();', '            ShowCurvePage();', True),
    ('a6-removing-a-point-leaves-it-selected', PANELS,
     '                    _points.RemoveAt(hit);\n'
     '                    // Removing takes the selection away, as the Mac\'s removePoint does (`selected = nil`, :210).\n'
     '                    _selected = -1;',
     '                    _points.RemoveAt(hit);', True),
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
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'crh-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'crh-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '600'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'crh-mut-*.report.json')), key=os.path.getmtime)
    groups, missing, message = 0, [], ''
    if reports:
        data = json.load(open(reports[-1], encoding='utf-8-sig'))
        groups = sum(1 for key, value in data.items() if value == 'passed' and key != 'status')
        missing = [key for key in EXPECTED_KEYS if key not in data]
        message = str(data.get('error', '')).splitlines()[0][:240] if data.get('error') else ''
    return proc.returncode, f'groups={groups} missing={missing} "{message}"'


def run_probe():
    """The layer-drop hit test still fails on its own now and then (9 of 20 runs before CR-g's fix, 2 of 4 on the
    pre-CR-g binary). A round that dies there says nothing about its mutation, so retry once and say so."""
    code, summary = run_probe_once()
    if 'did not name that row' in summary:
        second_code, second = run_probe_once()
        if 'did not name that row' in second:
            return code, f'{summary} | drop-flake twice, this round says nothing'
        return second_code, f'{second} (first attempt died on the layer-drop flake)'
    return code, summary


def main():
    only = [part.strip() for part in os.environ.get('CRH_MUTATION_ONLY', '').split(',') if part.strip()]
    for name, path, anchor, replacement, wants_probe in MUTATIONS:
        if only and not any(prefix in name for prefix in only):
            print(f'{name}: skipped by CRH_MUTATION_ONLY', flush=True)
            continue
        original = read(path)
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
                    probe_code, probe_detail = run_probe()
            print(f'{name}: core exit={core_code} {core_detail} | probe exit={probe_code} {probe_detail}', flush=True)
        finally:
            write(path, original)
            build_and_stage_app()


if __name__ == '__main__':
    main()
