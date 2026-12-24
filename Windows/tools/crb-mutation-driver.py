"""CR-b mutation driver: the white-balance solve, the Auto answer, and the selector.

Same shape as Windows/tools/cra-mutation-driver.py and the same staging rule (build into the project's own
bin/, copy that directory to the artifacts path the probes are pointed at, because a `-o` directory loses the
loose XAML binaries). The controls column says which assertion caught the round: Core test names for the solve
and the mapping, and the report keys that never appeared for the behaviour the panel owns.

The un-mutated control is the `--workspace-probe` run recorded in
Windows/docs/crb-camera-raw-white-balance-2026-10-18.md.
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
LOGS = os.path.join(WINDOWS, 'artifacts', 'crb-mut-logs')
CI = os.path.join(WINDOWS, 'ci')  # global.json's SDK 9 only resolves here
BALANCE = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawWhiteBalance.cs')
TRANSFORM = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Project', 'LayerTransform.cs')
PANELS = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.Panels.cs')
BALANCE_APP = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.CameraRawBalance.cs')

ENV = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1')

EXPECTED_KEYS = [
    'cameraRawWhiteBalanceAutoSolvesTheLayer',
    'cameraRawWhiteBalanceSelectorPicksTheClickedPixel',
    'cameraRawWhiteBalanceSelectorStopsWhenDisarmed',
]

# name, file, anchor, replacement, whether the panel has to be driven to catch it
MUTATIONS = [
    ('n1-srgb-knee-moved', BALANCE, 'encoded <= 0.04045', 'encoded <= 0.2', False),
    ('n2-tint-green-swing-tenthed', BALANCE, 'CameraRawSettings.TintGreen * green', '0.03 * green', False),
    ('n3-auto-balance-ignores-alpha', BALANCE, 'Math.Min(1.0, surface.Pixels[index] / alpha)',
     'Math.Min(1.0, surface.Pixels[index] / 255.0)', False),
    ('n4-empty-layer-answers-zero', BALANCE, 'if (count == 0) return null;', 'if (count == 0) return (0, 0);', False),
    ('n5-flip-dropped-from-the-mapping', TRANSFORM, '(FlipX ? 1 - unit.X : unit.X) * source.Width',
     'unit.X * source.Width', False),
    # A manual edit has to drop Auto; if it does not, a stale answer can land over the user's own numbers.
    ('n6-slider-keeps-the-auto-mode', PANELS,
     'if (!cameraRawBalanceWriting) cameraRawDraft!.WhiteBalance = CameraRawSettings.WhiteBalanceCustom;',
     '', True),
    ('n7-selector-skips-the-clamp', BALANCE_APP,
     'draft.Temperature = Math.Clamp(solved.Temperature, CameraRawSettings.ToneMin, CameraRawSettings.ToneMax);',
     'draft.Temperature = solved.Temperature;', True),
]


def read(path):
    with open(path, 'r', encoding='utf-8', newline='') as handle:
        return handle.read()


def write(path, text):
    with open(path, 'w', encoding='utf-8', newline='') as handle:
        handle.write(text)


def run_core():
    proc = subprocess.run(['dotnet', 'test', '--filter', 'FullyQualifiedName~CameraRawWhiteBalance', '-v', 'n',
                           '../tests/Compositor.Core.Tests'],
                          cwd=CI, capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    summary = next((line.strip() for line in proc.stdout.splitlines()
                    if 'Failed!' in line or 'Passed!' in line), '?')
    failed = sorted({line.split('Failed ')[1].split(' ')[0].split('.')[-1]
                     for line in proc.stdout.splitlines() if line.strip().startswith('Failed Compositor')})
    counts = ', '.join(part.strip() for part in summary.split(',')[1:4]) if ',' in summary else summary
    return proc.returncode, f'{counts} failed={failed}'


def build_and_stage_app():
    proc = subprocess.run(['dotnet', 'build', '../src/Compositor.App/Compositor.App.csproj', '-c', 'Debug',
                           '-t:Rebuild', '-p:Platform=x64', '-p:RuntimeIdentifier=win-x64'],
                          cwd=CI, capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    if proc.returncode != 0:
        return False, [line for line in proc.stdout.splitlines() if ': error' in line][:2]
    staged = glob.glob(os.path.join(WINDOWS, 'src', 'Compositor.App', 'bin', 'x64', 'Debug', '*', 'win-x64',
                                    'Compositor.App.exe'))
    if not staged:
        return False, 'no build under bin/x64/Debug'
    source = os.path.dirname(staged[0])
    os.makedirs(APP_DIR, exist_ok=True)
    for path in glob.glob(os.path.join(source, '*')):
        if os.path.isdir(path):
            shutil.copytree(path, os.path.join(APP_DIR, os.path.basename(path)), dirs_exist_ok=True)
        else:
            shutil.copy2(path, APP_DIR)
    return True, source


def run_probe():
    shutil.rmtree(LOGS, ignore_errors=True)
    os.makedirs(LOGS, exist_ok=True)
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'crb-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'crb-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json', '-ExpectedGroups', '0', '-TimeoutSeconds', '420'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=700, env=ENV)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'crb-mut-*.report.json')), key=os.path.getmtime)
    groups, missing, message = 0, [], ''
    if reports:
        data = json.load(open(reports[-1], encoding='utf-8-sig'))
        groups = len([v for v in data.values() if v == 'passed'])
        missing = [key for key in EXPECTED_KEYS if key not in data]
        message = str(data.get('error', '')).splitlines()[0][:200] if data.get('error') else ''
    return proc.returncode, f'groups={groups} missing={missing} "{message}"'


def main():
    for name, path, anchor, replacement, wants_probe in MUTATIONS:
        original = read(path)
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
