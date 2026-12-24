"""CR-l mutation driver: the two permanent clipping indicators — what they read, what order they paint in,
what they never touch, and where they are outranked.

Same shape as Windows/tools/crk-mutation-driver.py and the same staging rule: build into the project's own
bin/, robocopy the whole win-x64 layout into Windows/artifacts/verify-all-Debug-app, then run
--workspace-probe once. Every round runs both layers (CR-h's h5 taught me that "the panel cannot see this" is
a guess until it has been run). CRL_MUTATION_ONLY=<name substrings> re-runs single rounds; every anchor is
counted before any file is touched, so a bad replacement costs a second rather than a round.

The verdict of a round is the driver's own `passedGroups` in Windows/docs/crl-mut-process.json — not the
"Exited PID … code=0" line, which is the app process's exit code (CR-k misread that once).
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
LOGS = os.path.join(WINDOWS, 'artifacts', 'crl-mut-logs')
CI = os.path.join(WINDOWS, 'ci')
ENGINE = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawEngine.cs')
PANELS = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.Panels.cs')
SCOPE = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.CameraRawScopePanel.cs')

ENV = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1')

EXPECTED_KEYS = [
    'cameraRawClippingIndicatorsDoNotMoveTheHistogram',
    'cameraRawOptionViewsOutrankTheClippingIndicators',
    'cameraRawClippingIndicatorsStayOutOfTheLayer',
]

MUTATIONS = [
    # The kernel's two thresholds and the order the branches run in (AdjustPixels.c:502-524).
    ('m1-shadows-flag-near-black-too', ENGINE,
     '                if (shadows && (r <= 0.5 / 255.0 || g <= 0.5 / 255.0 || b <= 0.5 / 255.0))',
     '                if (shadows && (r <= 4.5 / 255.0 || g <= 4.5 / 255.0 || b <= 4.5 / 255.0))'),
    ('m2-highlights-flag-near-white-too', ENGINE,
     '                if (highlights && (r >= 254.5 / 255.0 || g >= 254.5 / 255.0 || b >= 254.5 / 255.0))',
     '                if (highlights && (r >= 249.5 / 255.0 || g >= 249.5 / 255.0 || b >= 249.5 / 255.0))'),
    ('m3-the-shadow-blue-forgets-the-lift', ENGINE,
     '                    b = b * 0.35 + 0.65;',
     '                    b = b * 0.35;'),
    ('m4-the-highlight-red-forgets-the-lift', ENGINE,
     '                    r = r * 0.35 + 0.65;',
     '                    r = r * 0.35;'),
    ('m5-the-overlay-was-removed-altogether', ENGINE,
     '        if (!shadows && !highlights) return;',
     '        if (true) return;'),
    # Where the panel puts the overlay: after the count, and never while a view is up.
    ('m6-the-histogram-is-counted-after-painting', PANELS,
     '                scope = CameraRawScope.Make(plain);',
     '                CameraRawEngine.ClipOverlay(plain, shadowClip, highlightClip);\n'
     '                scope = CameraRawScope.Make(plain);'),
    ('m7-the-indicators-outrank-the-option-view', PANELS,
     '                    preview = source.Clone();\n'
     '                    CameraRawEngine.Apply(preview, settings, visualizePointColor, clipping, sharpenMaskView);',
     '                    preview = source.Clone();\n'
     '                    CameraRawEngine.Apply(preview, settings, visualizePointColor, clipping, sharpenMaskView);\n'
     '                    CameraRawEngine.ClipOverlay(preview, shadowClip, highlightClip);'),
    ('m8-ok-bakes-the-indicators', PANELS,
     '                        CameraRawEngine.Apply(graded, render);',
     '                        CameraRawEngine.Apply(graded, render);\n'
     '                        CameraRawEngine.ClipOverlay(graded, cameraRawShowsShadowClipping,\n'
     '                            cameraRawShowsHighlightClipping);'),
    ('m9-the-triangle-colour-does-not-follow-the-bit', SCOPE,
     '        cameraRawClipRefresh?.Invoke();\n',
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
        original = read(path)
        trimmed, _ = pair(anchor, replacement, original)
        found = original.count(trimmed)
        if found != 1:
            bad.append(f'{name}: {found} matches for {trimmed[:56]!r} in {os.path.basename(path)}')
    if bad:
        raise SystemExit('anchor pre-check failed:\n  ' + '\n  '.join(bad))
    print(f'anchors ok: {len(MUTATIONS)} rounds', flush=True)


def run_core():
    proc = subprocess.run(['dotnet', 'test', '--filter', 'FullyQualifiedName~CameraRawClippingViewTests', '-v', 'n',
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
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'crl-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'crl-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '600'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'crl-mut-*.report.json')), key=os.path.getmtime)
    groups, missing, message = 0, [], ''
    if reports:
        data = json.load(open(reports[-1], encoding='utf-8-sig'))
        groups = sum(1 for key, value in data.items() if value == 'passed' and key != 'status')
        missing = [key for key in dict.fromkeys(EXPECTED_KEYS) if data.get(key) != 'passed']
        message = str(data.get('error', '')).splitlines()[0][:240] if data.get('error') else ''
    return proc.returncode, f'groups={groups} missing={missing} "{message}"'


def main():
    check_anchors()
    only = [part.strip() for part in os.environ.get('CRL_MUTATION_ONLY', '').split(',') if part.strip()]
    for name, path, anchor, replacement in MUTATIONS:
        if only and not any(prefix in name for prefix in only):
            print(f'{name}: skipped by CRL_MUTATION_ONLY', flush=True)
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
