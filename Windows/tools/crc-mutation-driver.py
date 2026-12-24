"""CR-c mutation driver: the four optics kernels, the normalization around them, and the defringe picker.

Same shape as Windows/tools/crb-mutation-driver.py and the same staging rule (build into the project's own bin/,
copy that directory to the artifacts path the probes read, because a `-o` directory loses the loose XAML
binaries). The controls column says which assertion caught the round: Core test names for the pixel math, and the
report keys that never appeared for the behaviour the panel owns.

The un-mutated control is the `--workspace-probe` run recorded in
Windows/docs/crc-camera-raw-optics-2026-10-18.md.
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
LOGS = os.path.join(WINDOWS, 'artifacts', 'crc-mut-logs')
CI = os.path.join(WINDOWS, 'ci')  # global.json's SDK 9 only resolves here
OPTICS = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawOptics.cs')
SETTINGS = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawSettings.cs')
ENGINE = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawEngine.cs')
PANELS = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.Panels.cs')
OPTICS_APP = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.CameraRawOptics.cs')

ENV = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1')

EXPECTED_KEYS = [
    'cameraRawOpticsRowsAreNamed',
    'cameraRawDefringeAmountRowReachesTheLayer',
    'cameraRawDefringeHueRowsMoveTheBand',
    'cameraRawDefringePickerCentersTheBandOnTheFringe',
    'cameraRawDefringePickerStopsWhenDisarmed',
    'cameraRawOpticsProfileNeedsItsToggle',
    'cameraRawOpticsChromaticTogglePullsTheFringeApart',
    'cameraRawOpticsDistortionMovesTheSeam',
]

# name, file, anchor, replacement, whether the panel has to be driven to catch it
MUTATIONS = [
    ('p1-distort-bend-points-flipped', OPTICS,
     'double scale = 1.0 - k * (dx * dx + dy * dy) / halfDiagonalSquared;',
     'double scale = 1.0 + k * (dx * dx + dy * dy) / halfDiagonalSquared;', False),
    ('p2-distort-loses-the-x-weight', OPTICS,
     'double weight = wy * (i == 1 ? fx : 1 - fx);', 'double weight = wy;', False),
    ('p3-chromatic-never-shifts', OPTICS,
     'double shift = strength * radial * radial * 2.5;', 'double shift = 0;', False),
    # The row copy is the only thing that stops the inward pull walking one pixel per column.
    ('p4-chromatic-reads-what-it-wrote', OPTICS,
     'double r = Math.Min(1.0, copy.Pixels[redAt] / Math.Max(1.0, copy.Pixels[redAt + 3]));',
     'double r = Math.Min(1.0, surface.Pixels[redAt] / Math.Max(1.0, surface.Pixels[redAt + 3]));', False),
    ('p5-defringe-takes-the-smaller-band', OPTICS,
     'if (greenAmount > 0 && HueInRange(hue, greenLow, greenHigh)) reduce = Math.Max(reduce, greenAmount / 100.0);',
     'if (greenAmount > 0 && HueInRange(hue, greenLow, greenHigh)) reduce = Math.Min(reduce, greenAmount / 100.0);',
     False),
    ('p6-vignette-falloff-starts-later', OPTICS,
     'double start = midpoint / 100.0 * 0.85;', 'double start = midpoint / 100.0;', False),
    ('p7-normalize-stops-ordering-the-pair', OPTICS,
     '        if (settings.OpticsPurpleHueLow > settings.OpticsPurpleHueHigh)\n'
     '            (settings.OpticsPurpleHueLow, settings.OpticsPurpleHueHigh) = (settings.OpticsPurpleHueHigh, settings.OpticsPurpleHueLow);',
     '', False),
    ('p8-adjusts-loses-the-vignette-row', SETTINGS,
     '        || OpticsGreenAmount != 0 || OpticsVignetteAmount != 0;', '        || OpticsGreenAmount != 0;', False),
    ('p9-engine-runs-optics-after-detail', ENGINE,
     '        if (settings.AdjustsOptics) CameraRawOptics.Apply(surface, settings);\n'
     '        if (settings.AdjustsDetail) ApplyDetail(surface, settings);',
     '        if (settings.AdjustsDetail) ApplyDetail(surface, settings);\n'
     '        if (settings.AdjustsOptics) CameraRawOptics.Apply(surface, settings);', False),
    ('p10-picker-span-doubles', OPTICS,
     'public const double PurpleCenter = 290, GreenCenter = 90, PickerSpan = 25;',
     'public const double PurpleCenter = 290, GreenCenter = 90, PickerSpan = 50;', False),
    # The picker's band is stored raw and clamped by the same normalization the grade runs through.
    ('p11-picker-skips-the-normalization', OPTICS_APP, '        CameraRawOptics.Normalize(draft);', '', True),
    ('p12-arming-the-picker-stops-listening', PANELS,
     'defringeSelector.Checked += (_, _) => { cameraRawSamplesDefringe = true; defringeNote.Visibility = Visibility.Visible; };',
     'defringeSelector.Checked += (_, _) => { defringeNote.Visibility = Visibility.Visible; };', True),
    ('p13-optics-row-stops-previewing', PANELS,
     '                set(tick);\n                PreviewCameraRaw(doc, layerId);\n            }, markBand: mark);',
     '                set(tick);\n            }, markBand: mark);', True),
]


def read(path):
    with open(path, 'r', encoding='utf-8', newline='') as handle:
        return handle.read()


def write(path, text):
    with open(path, 'w', encoding='utf-8', newline='') as handle:
        handle.write(text)


def run_core():
    proc = subprocess.run(['dotnet', 'test', '--filter', 'FullyQualifiedName~CameraRawOptics', '-v', 'n',
                           '../tests/Compositor.Core.Tests'],
                          cwd=CI, capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    summary = next((line.strip() for line in proc.stdout.splitlines()
                    if 'Failed!' in line or 'Passed!' in line), '?')
    failed = sorted({line.split('Failed ')[1].split(' ')[0].split('.')[-1]
                     for line in proc.stdout.splitlines() if line.strip().startswith('Failed Compositor')})
    counts = ', '.join(part.strip() for part in summary.split(',')[1:4]) if ',' in summary else summary
    broken = proc.returncode != 0 and not failed and 'error' in proc.stdout.lower()
    return proc.returncode, f'{counts} failed={failed}{" BUILD-ERROR" if broken else ""}'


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
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'crc-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'crc-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '600'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'crc-mut-*.report.json')), key=os.path.getmtime)
    groups, missing, message = 0, [], ''
    if reports:
        data = json.load(open(reports[-1], encoding='utf-8-sig'))
        groups = sum(1 for key, value in data.items() if value == 'passed' and key != 'status')
        missing = [key for key in EXPECTED_KEYS if key not in data]
        message = str(data.get('error', '')).splitlines()[0][:200] if data.get('error') else ''
    return proc.returncode, f'groups={groups} missing={missing} "{message}"'


def main():
    for name, path, anchor, replacement, wants_probe in MUTATIONS:
        original = read(path)
        # Several anchors span lines, and these files are CRLF: an anchor written with bare newlines would
        # match nothing and the round would silently run unmutated.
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
