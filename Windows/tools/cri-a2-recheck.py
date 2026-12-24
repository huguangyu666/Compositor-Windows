"""One-off re-check of the CR-i a2 round (OK commits the draft instead of the eyes-applied render).

The driver reported a2 green on both layers, which contradicts the probe's own wording. This script does the
same replacement once, prints the staged DLL's timestamp before and after the build, runs the probe, prints the
three eye groups and the report's error, then restores by the exact inverse replacement and rebuilds.
"""
import glob
import json
import os
import subprocess

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..', '..'))
WINDOWS = os.path.join(ROOT, 'Windows')
APP_DIR = os.path.join(WINDOWS, 'artifacts', 'verify-all-Debug-app')
APP = os.path.join(APP_DIR, 'Compositor.App.exe')
DLL = os.path.join(APP_DIR, 'Compositor.App.dll')
BUILD = os.path.join(WINDOWS, 'src', 'Compositor.App', 'bin', 'x64', 'Debug',
                     'net9.0-windows10.0.19041.0', 'win-x64')
LOGS = os.path.join(WINDOWS, 'artifacts', 'cri-a2-logs')
CI = os.path.join(WINDOWS, 'ci')
PANELS = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.Panels.cs')
ANCHOR = '                var render = draft.Clone().Applying(cameraRawShows);'
REPLACEMENT = '                var render = draft.Clone();'
KEYS = ['cameraRawEyesAppearOnlyForGroupsThatAdjustSomething',
        'cameraRawEyeHidesItsGroupAndLeavesTheDraftAlone',
        'cameraRawOkBakesOnlyWhatTheEyesLeftOpen']
ENV = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1')


def stamp(label):
    print(f'{label}: dll mtime={os.path.getmtime(DLL) if os.path.exists(DLL) else "absent"} '
          f'size={os.path.getsize(DLL) if os.path.exists(DLL) else 0}', flush=True)


def run(argv, timeout):
    return subprocess.run(argv, cwd=CI, capture_output=True, text=True,
                          encoding='utf-8', errors='replace', timeout=timeout, env=ENV)


def build():
    proc = run(['dotnet', 'build', '../src/Compositor.App/Compositor.App.csproj', '-c', 'Debug',
                '-t:Rebuild', '-p:Platform=x64', '-p:RuntimeIdentifier=win-x64'], 900)
    errors = [line for line in proc.stdout.splitlines() if ': error' in line][:3]
    print(f'build exit={proc.returncode} errors={errors}', flush=True)
    if proc.returncode != 0:
        raise SystemExit('build failed')
    stage = run(['robocopy', BUILD, APP_DIR, '/MIR', '/NFL', '/NDL', '/NJH', '/NJS'], 300)
    print(f'robocopy exit={stage.returncode}', flush=True)


def probe():
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'cri-a2-*.report.json')):
        os.remove(stale)
    proc = run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'cri-a2',
                '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                '-ExpectedGroups', '0', '-TimeoutSeconds', '600'], 900)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'cri-a2-*.report.json')), key=os.path.getmtime)
    print(f'probe exit={proc.returncode} report={os.path.basename(reports[-1]) if reports else "NONE"}', flush=True)
    if not reports:
        return
    data = json.load(open(reports[-1], encoding='utf-8-sig'))
    print('groups=', sum(1 for k, v in data.items() if v == 'passed' and k != 'status'),
          'status=', data.get('status'), flush=True)
    for key in KEYS:
        print(f'  {key}: {data.get(key)}', flush=True)
    if data.get('error'):
        print('error:', str(data['error']).splitlines()[0][:300], flush=True)


def main():
    with open(PANELS, 'r', encoding='utf-8', newline='') as handle:
        original = handle.read()
    if original.count(ANCHOR) != 1:
        raise SystemExit(f'anchor found {original.count(ANCHOR)} times')
    try:
        with open(PANELS, 'w', encoding='utf-8', newline='') as handle:
            handle.write(original.replace(ANCHOR, REPLACEMENT, 1))
        print('mutation applied', flush=True)
        stamp('before build')
        build()
        stamp('after build')
        probe()
    finally:
        with open(PANELS, 'w', encoding='utf-8', newline='') as handle:
            handle.write(original)
        print('mutation restored', flush=True)
        build()
        stamp('after restore build')


if __name__ == '__main__':
    main()
