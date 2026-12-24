"""CR-k mutation driver: the panel's scope — where it counts from, what it plots, and what it paints.

Same shape as Windows/tools/crj-mutation-driver.py and the same staging rule. Every round runs both layers.
CRJ_MUTATION_ONLY-style CRK_MUTATION_ONLY=<name substrings> re-runs single rounds; anchors are checked before
the first file is touched.

The control is the 149-group run recorded in Windows/docs/crk-camera-raw-scope-2026-10-20.md (to be written).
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
LOGS = os.path.join(WINDOWS, 'artifacts', 'crk-mut-logs')
CI = os.path.join(WINDOWS, 'ci')
SCOPE = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawScope.cs')
PANELS = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.Panels.cs')

ENV = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1')

EXPECTED_KEYS = [
    'cameraRawScopeDrawsRibbonsOfTheGradedPicture',
    'cameraRawScopeModeSwitchesBetweenRibbonsAndCells',
    'cameraRawScopeIsCountedBeforeAnythingIsPainted',
    'cameraRawScopeGridGoesEmptyWhenThePictureDoes',
]

MUTATIONS = [
    ('k1-grey-pixels-get-a-hue-they-do-not-have', SCOPE,
     '                if (chroma <= 1e-4 || max <= 1e-4) continue;',
     '                if (max <= 1e-4) continue;'),
    ('k2-the-scope-radius-is-not-048', SCOPE,
     '                int column = Math.Clamp((int)((0.5 + Math.Cos(angle) * saturation * 0.48) * ScopeSide), 0, ScopeSide - 1);\n'
     '                int cellRow = Math.Clamp((int)((0.5 + Math.Sin(angle) * saturation * 0.48) * ScopeSide), 0, ScopeSide - 1);',
     '                int column = Math.Clamp((int)((0.5 + Math.Cos(angle) * saturation * 0.44) * ScopeSide), 0, ScopeSide - 1);\n'
     '                int cellRow = Math.Clamp((int)((0.5 + Math.Sin(angle) * saturation * 0.44) * ScopeSide), 0, ScopeSide - 1);'),
    ('k3-green-and-blue-swap-their-hue-branches', SCOPE,
     '                double hue = (max == r ? (g - b) / chroma : max == g ? 2 + (b - r) / chroma : 4 + (r - g) / chroma) / 6.0;',
     '                double hue = (max == r ? (g - b) / chroma : max == g ? 4 + (r - g) / chroma : 2 + (b - r) / chroma) / 6.0;'),
    ('k4-the-grid-forgets-the-layer-alpha', SCOPE,
     '                scope[cellRow * ScopeSide + column] += alpha / 255.0;',
     '                scope[cellRow * ScopeSide + column] += 1.0;'),
    ('k5-each-ribbon-scales-itself-rather-than-sharing-one', SCOPE,
     '    public double Peak => Math.Max(Math.Max(LevelsHistogram.DisplayScale(Red), LevelsHistogram.DisplayScale(Green)),\n'
     '                                   LevelsHistogram.DisplayScale(Blue));',
     '    public double Peak => LevelsHistogram.DisplayScale(Red);'),
    ('k6-the-scope-is-counted-from-whatever-is-on-screen', PANELS,
     '                CameraRawEngine.Apply(plain, settings);',
     '                CameraRawEngine.Apply(plain, settings, visualizePointColor, clipping, sharpenMaskView);'),
    ('k7-the-panel-stops-keeping-the-scope-it-made', PANELS,
     '                        if (scope is not null) cameraRawScope = scope;',
     '                        _ = scope;'),
    ('k8-a-published-tick-does-not-redraw-the-frame', PANELS,
     '                        cameraRawScopeRefresh?.Invoke();\n',
     ''),
]


def read(path):
    with open(path, 'r', encoding='utf-8', newline='') as handle:
        return handle.read()


def write(path, text):
    with open(path, 'w', encoding='utf-8', newline='') as handle:
        handle.write(text)


def pair(anchor, replacement, original):
    if '\r\n' in original:
        return anchor.replace('\n', '\r\n'), replacement.replace('\n', '\r\n')
    return anchor, replacement


def check_anchors():
    bad = []
    for name, path, anchor, replacement in MUTATIONS:
        trimmed, _ = pair(anchor, replacement, read(path))
        found = read(path).count(trimmed)
        if found != 1:
            bad.append(f'{name}: {found} matches for {trimmed[:60]!r} in {os.path.basename(path)}')
    if bad:
        raise SystemExit('anchor pre-check failed:\n  ' + '\n  '.join(bad))
    print(f'anchors ok: {len(MUTATIONS)} rounds', flush=True)


def run_core():
    proc = subprocess.run(['dotnet', 'test', '--filter', 'FullyQualifiedName~CameraRawScope', '-v', 'n',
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
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'crk-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'crk-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '600'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'crk-mut-*.report.json')), key=os.path.getmtime)
    groups, missing, message = 0, [], ''
    if reports:
        data = json.load(open(reports[-1], encoding='utf-8-sig'))
        groups = sum(1 for key, value in data.items() if value == 'passed' and key != 'status')
        missing = [key for key in dict.fromkeys(EXPECTED_KEYS) if data.get(key) != 'passed']
        message = str(data.get('error', '')).splitlines()[0][:240] if data.get('error') else ''
    return proc.returncode, f'groups={groups} missing={missing} "{message}"'


def main():
    check_anchors()
    only = [part.strip() for part in os.environ.get('CRK_MUTATION_ONLY', '').split(',') if part.strip()]
    for name, path, anchor, replacement in MUTATIONS:
        if only and not any(prefix in name for prefix in only):
            print(f'{name}: skipped by CRK_MUTATION_ONLY', flush=True)
            continue
        original = read(path)
        trimmed, swapped = pair(anchor, replacement, original)
        if original.count(trimmed) != 1:
            raise SystemExit(f'{name}: anchor found {original.count(trimmed)} times')
        try:
            write(path, original.replace(trimmed, swapped, 1))
            core_code, core_detail = run_core()
            built, detail = build_and_stage_app()
            if not built:
                probe_code, probe_detail = 'build', str(detail)
            else:
                probe_code, probe_detail = run_probe_once()
            print(f'{name}: core exit={core_code} {core_detail} | probe exit={probe_code} {probe_detail}', flush=True)
        finally:
            write(path, original)
            build_and_stage_app()


if __name__ == '__main__':
    main()
