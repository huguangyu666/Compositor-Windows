"""CR-i mutation driver: the ten eyes — what each group gives up, that the two predicates are two, and where the
stripped settings are used.

Same shape as Windows/tools/crh-mutation-driver.py and the same staging rule. Core rounds run the filtered test
project; the rest rebuild, restage into Windows/artifacts/verify-all-Debug-app and run --workspace-probe once.
CRI_MUTATION_ONLY=<prefix list> re-runs single rounds. A round that dies on the layer-drop hit test is retried
once and labelled rather than read as a bite.

The control is the 143-group run recorded in Windows/docs/cri-camera-raw-group-eyes-2026-10-19.md.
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
LOGS = os.path.join(WINDOWS, 'artifacts', 'cri-mut-logs')
CI = os.path.join(WINDOWS, 'ci')  # global.json's SDK 9 only resolves here
SETTINGS = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawSettings.cs')
PANELS = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.Panels.cs')

ENV = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1')

EXPECTED_KEYS = [
    'cameraRawEyesAppearOnlyForGroupsThatAdjustSomething',
    'cameraRawEyeHidesItsGroupAndLeavesTheDraftAlone',
    'cameraRawOkBakesOnlyWhatTheEyesLeftOpen',
]

MUTATIONS = [
    # Which fields a hidden group gives up (CameraRaw.swift:171-204).
    ('k1-hiding-light-also-hides-color', SETTINGS,
     '                Shadows = fresh.Shadows; Whites = fresh.Whites; Blacks = fresh.Blacks;\n                break;',
     '                Shadows = fresh.Shadows; Whites = fresh.Whites; Blacks = fresh.Blacks;\n'
     '                Temperature = fresh.Temperature;\n                break;', True),
    ('k2-hiding-effects-also-clears-subcontrols', SETTINGS,
     '                Glow = fresh.Glow; VignetteAmount = fresh.VignetteAmount; GrainAmount = fresh.GrainAmount;',
     '                Glow = fresh.Glow; VignetteAmount = fresh.VignetteAmount; GrainAmount = fresh.GrainAmount;\n'
     '                GrainSize = fresh.GrainSize; VignetteMidpoint = fresh.VignetteMidpoint;', False),
    ('k3-hiding-curve-keeps-the-anchors', SETTINGS,
     '                CurveRgb = fresh.CurveRgb; CurveRed = fresh.CurveRed;',
     '                CurveRgb = CurveRgb; CurveRed = CurveRed;', True),
    ('k4-hiding-mixer-keeps-the-picked-points', SETTINGS,
     'MixerLuminance = fresh.MixerLuminance; MixerPoints = fresh.MixerPoints;',
     'MixerLuminance = fresh.MixerLuminance; MixerPoints = MixerPoints;', True),
    ('k5-hiding-geometry-keeps-the-guide-lines', SETTINGS,
     '                GeometryGuides = fresh.GeometryGuides;', '                GeometryGuides = GeometryGuides;', True),
    ('k6-the-color-eye-follows-the-light-numbers', SETTINGS,
     '    public bool AdjustsColor =>\n        Temperature != 0 || Tint != 0 || Vibrance != 0 || Saturation != 0;',
     '    public bool AdjustsColor =>\n        Exposure != 0 || Contrast != 0;', True),
    ('k7-a-group-the-panel-did-not-mention-is-hidden', SETTINGS,
     'if (group >= shown.Count || shown[group]) continue;', 'if (group < shown.Count && shown[group]) continue;', True),
    # Where the stripped settings are used: the preview, the commit, and the two things a reader sees.
    ('a1-the-preview-grades-the-draft-not-the-render', PANELS,
     '        var settings = draft.Clone().Applying(cameraRawShows);', '        var settings = draft.Clone();', True),
    ('a2-ok-commits-the-draft-not-the-render', PANELS,
     '                var render = draft.Clone().Applying(cameraRawShows);', '                var render = draft.Clone();', True),
    ('a3-closing-an-eye-does-not-redraw', PANELS,
     '                RefreshCameraRawEyes();\n                PreviewCameraRaw(doc, layerId);',
     '                RefreshCameraRawEyes();', True),
    ('a4-every-group-offers-its-eye', PANELS,
     '                eye.Visibility = settings.AdjustsGroup(group) ? Visibility.Visible : Visibility.Collapsed;',
     '                eye.Visibility = Visibility.Visible;', True),
    ('a5-the-eyes-survive-the-session', PANELS,
     '        cameraRawShows = Enumerable.Repeat(true, CameraRawSettings.Groups).ToArray();',
     '        cameraRawShows = (bool[])cameraRawShows.Clone();', True),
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
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'cri-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'cri-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '600'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'cri-mut-*.report.json')), key=os.path.getmtime)
    groups, missing, message = 0, [], ''
    if reports:
        data = json.load(open(reports[-1], encoding='utf-8-sig'))
        groups = sum(1 for key, value in data.items() if value == 'passed' and key != 'status')
        missing = [key for key in dict.fromkeys(EXPECTED_KEYS) if data.get(key) != 'passed']
        message = str(data.get('error', '')).splitlines()[0][:240] if data.get('error') else ''
    return proc.returncode, f'groups={groups} missing={missing} "{message}"'


def run_probe():
    code, summary = run_probe_once()
    if 'did not name that row' in summary:
        second_code, second = run_probe_once()
        if 'did not name that row' in second:
            return code, f'{summary} | drop-flake twice, this round says nothing'
        return second_code, f'{second} (first attempt died on the layer-drop flake)'
    return code, summary


def main():
    only = [part.strip() for part in os.environ.get('CRI_MUTATION_ONLY', '').split(',') if part.strip()]
    for name, path, anchor, replacement, wants_probe in MUTATIONS:
        if only and not any(prefix in name for prefix in only):
            print(f'{name}: skipped by CRI_MUTATION_ONLY', flush=True)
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
