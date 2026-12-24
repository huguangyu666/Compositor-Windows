"""CR-a mutation driver: each mutation must turn a green control red, and say which assertion caught it.

The un-mutated controls are the two `--workspace-probe` runs recorded in
Windows/docs/cra-camera-raw-calibration-2026-10-18.md. This re-runs the Core filter for every mutation and,
where the behaviour belongs to the panel rather than to the kernel, the workspace probe, with one
Mac-faithful line of the port broken at a time.

The app is staged the way Windows/ci/verify-all.ps1 stages it now: build into the project's own bin/ and copy
that directory to the path the probes are pointed at. A `-o` build leaves the two loose XAML binaries behind
in bin/, and Microsoft.UI.Xaml.dll then kills the process at init (0xC000027B) before any managed code —
every probe would go red for the harness instead of for the mutation.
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
ENGINE = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawEngine.cs')
SETTINGS = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawSettings.cs')
PANELS = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.Panels.cs')
LOGS = os.path.join(WINDOWS, 'artifacts', 'cra-mut-logs')
# Windows/ci, not Windows: global.json pins .NET SDK 9 there, and a machine-wide SDK 10 compiles WinUI to a
# layout the probes cannot start.
CI = os.path.join(WINDOWS, 'ci')

# English console for every child process: the parsers below key on "Failed!" and "Passed!", and a zh-CN
# console answers 中文, which reads as green.
ENV = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1')


def reorder_calibration(text):
    """Puts the calibration pass behind the light pass, which is the order the Mac does not use."""
    lines = text.split('\n')
    index = next(i for i, line in enumerate(lines) if 'ApplyCalibration(surface, settings);' in line)
    moved = lines.pop(index)
    light = next(i for i, line in enumerate(lines) if 'ApplyLightColor(surface, settings);' in line)
    lines.insert(light + 1, moved)
    return '\n'.join(lines)


# name, file, edits (anchor pairs, or a callable), whether the panel has to be driven to catch it
MUTATIONS = [
    ('m1-shadow-tint-window-widened', ENGINE,
     [('if (l < 0.35 && tint != 0)', 'if (l < 0.65 && tint != 0)')], True),
    ('m2-primary-branch-always-red', ENGINE,
     [('if (r >= g && r >= b) { h += redHue; s = Clamp01(s * (1 + redSaturation)); }',
       'if (true) { h += redHue; s = Clamp01(s * (1 + redSaturation)); }')], True),
    ('m3-process-scale-ignored', SETTINGS,
     [('process <= 1 ? 0.55 : process == 2 ? 0.65 : process == 3 ? 0.75 : process == 4 ? 0.85 : process == 5 ? 0.92 : 1.0;',
       '1.0;')], True),
    ('m4-calibration-after-light', ENGINE, reorder_calibration, False),
    ('m5-red-hue-slider-writes-green', PANELS,
     [('cameraRawDraft!.CalibrationRedHue = value;', 'cameraRawDraft!.CalibrationGreenHue = value;')], True),
    # The replacement has to keep compiling: an earlier attempt blanked the statement out and the round's
    # "red" was a build failure, not the gate.
    ('m6-process-picker-loses-its-name', PANELS,
     [('Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(calibrationProcess, Loc.T("L_Process"));',
       'calibrationProcess.Width = 120;')], True),
]


def read(path):
    with open(path, 'r', encoding='utf-8', newline='') as handle:
        return handle.read()


def write(path, text):
    with open(path, 'w', encoding='utf-8', newline='') as handle:
        handle.write(text)


def apply_edits(text, edits):
    if callable(edits):
        return edits(text)
    for old, new in edits:
        if text.count(old) < 1:
            raise SystemExit(f'anchor missing: {old[:70]}')
        text = text.replace(old, new, 1)
    return text


def run_core():
    proc = subprocess.run(['dotnet', 'test', '--filter', 'FullyQualifiedName~CameraRawEngineTests', '-v', 'n',
                           '../tests/Compositor.Core.Tests'],
                          cwd=CI,
                          capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    summary = next((line.strip() for line in proc.stdout.splitlines()
                    if 'Failed!' in line or 'Passed!' in line), '?')
    failed = sorted({line.split('Failed ')[1].split(' ')[0].split('.')[-1]
                     for line in proc.stdout.splitlines() if line.strip().startswith('Failed Compositor')})
    counts = ', '.join(part.strip() for part in summary.split(',')[1:4]) if ',' in summary else summary
    return proc.returncode, f'{counts} failed={failed}'


def build_and_stage_app():
    proc = subprocess.run(['dotnet', 'build', '../src/Compositor.App/Compositor.App.csproj', '-c', 'Debug',
                           '-t:Rebuild', '-p:Platform=x64', '-p:RuntimeIdentifier=win-x64'],
                          cwd=CI, capture_output=True, text=True,
                          encoding='utf-8', errors='replace', timeout=900, env=ENV)
    if proc.returncode != 0:
        return False, [line for line in proc.stdout.splitlines() if ': error' in line][:2]
    staged = glob.glob(os.path.join(WINDOWS, 'src', 'Compositor.App', 'bin', 'x64', 'Debug', '*', 'win-x64',
                                    'Compositor.App.exe'))
    if not staged:
        return False, 'no build under bin/x64/Debug'
    source = os.path.dirname(staged[0])
    for binary in ('App.xbf', 'MainWindow.xbf'):
        if not os.path.exists(os.path.join(source, binary)):
            return False, f'{binary} missing from {source}'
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
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'cra-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'cra-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '420'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=700, env=ENV)
    # The app writes its report before it rethrows. A group that never ran is *absent* from the report, while
    # the accessibility line sits there with an inventory string rather than "passed" — so the honest signal is
    # which expected keys are missing, not which values differ.
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'cra-mut-*.report.json')), key=os.path.getmtime)
    missing, groups = [], 0
    if reports:
        data = json.load(open(reports[-1], encoding='utf-8-sig'))
        groups = len([v for v in data.values() if v == 'passed'])
        expected = ['cameraRawCalibrationRedHueReachesTheLayer', 'cameraRawCalibrationShadowTintStaysInTheShadows',
                    'cameraRawCalibrationProcessVersionScalesTheSliders']
        missing = [key for key in expected if key not in data]
    message = next((line.strip()[:240] for line in (proc.stdout + proc.stderr).splitlines()
                    if 'the ' in line and ('Camera Raw' in line or 'Calibration' in line or 'process' in line)), '')
    return proc.returncode, f'groups={groups} missing={missing} "{message}"'


def main():
    for name, path, edits, wants_probe in MUTATIONS:
        original = read(path)
        try:
            write(path, apply_edits(original, edits))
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
