"""CR-e mutation driver: the Color Mixer's targeted points — the eight-point prefix, the ranges, the
eyedropper's space and guards, the point loop and the preview-only visualize pass, and the page picker.

Same shape as Windows/tools/crd2-mutation-driver.py and the same staging rule (build into the project's own
bin/, mirror that directory into the artifacts path the probes read, because a `-o` directory loses the loose
XAML binaries). Core rounds run the filtered test project; App rounds rebuild, restage and run --workspace-probe.

The un-mutated control is the run recorded in Windows/docs/cre-camera-raw-mixer-points-2026-10-19.md
(131 groups). One round (a4) is expected to come back GREEN and is kept as a negative result: the append path
it touches is a state the Mac's own UI never reaches, so no probe assertion can bite on it.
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
LOGS = os.path.join(WINDOWS, 'artifacts', 'cre-mut-logs')
CI = os.path.join(WINDOWS, 'ci')  # global.json's SDK 9 only resolves here
MIXER = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawMixer.cs')
ENGINE = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawEngine.cs')
SETTINGS = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawSettings.cs')
PICKER = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.CameraRawMixer.cs')
PANELS = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.Panels.cs')

ENV = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1')

EXPECTED_KEYS = [
    'cameraRawMixerPagesListWhatTheMacLists',
    'cameraRawMixerPickerFilesTheClickedPixel',
    'cameraRawMixerPicksAppendAndStopAtEight',
    'cameraRawMixerVisualizeIsPreviewOnly',
    'cameraRawGuidesBelongToTheSettingsNotTheMode',
]

# name, file, anchor, replacement, whether the panel has to be driven to catch it
MUTATIONS = [
    # The model: eight points, the ranges, the flag that must survive normalization, and the eyedropper's space.
    # Both of these ran with the panel first and came back GREEN there, so they are recorded as Core-only:
    # the picker's own `count < 8` guard makes normalization's prefix unreachable from the UI (the port's
    # probe fills the list and refuses a ninth through the picker, which is the guard it can reach), and
    # Visualize is not one of the nine floats, so losing it inside a render-local copy moves no pixel.
    ('c1-point-prefix-dropped', MIXER,
     'points.Take(PointsMax).Select(NormalizePoint).ToList()',
     'points.Select(NormalizePoint).ToList()', False),
    ('c2-visualize-lost-in-normalization', MIXER,
     '        point.Visualize);', '        false);', False),
    ('c3-half-width-floor-removed', MIXER,
     'double hueHalf = Math.Max(points[at + 6], 0.01);', 'double hueHalf = points[at + 6];', False),
    ('c4-sampler-files-the-hsl-saturation', MIXER,
     'return (hue, maxc == 0 ? 0 : chroma / maxc, (maxc + minc) / 2);',
     'return (hue, maxc == 0 ? 0 : chroma / (1.0 - Math.Abs(maxc + minc - 1.0)), (maxc + minc) / 2);', True),
    ('c5-adjusts-loses-the-points', SETTINGS,
     '        || MixerPoints.Any(point => point.HueShift != 0 || point.SaturationShift != 0 || point.LuminanceShift != 0);',
     '        || false;', True),
    ('c6-clone-drops-the-point-list', SETTINGS,
     '        MixerPoints = [.. MixerPoints],', '', True),
    # The kernel: which pass runs, what the weight loop reads, and where the dim decision is taken.
    ('e1-step-guard-loses-the-index', ENGINE,
     'settings.AdjustsCurve || settings.AdjustsMixer || settings.AdjustsGrading || visualizePointColor >= 0',
     'settings.AdjustsCurve || settings.AdjustsMixer || settings.AdjustsGrading', True),
    ('e2-dim-block-removed', ENGINE,
     '                if (visualizePointColor >= 0 && visualizePointColor < pointCount\n'
     '                    && CameraRawMixer.Weight(sourceHue, sourceSat, sourceLum, points, visualizePointColor) <= 0.05)\n'
     '                {\n                    r *= 0.35;\n                    g *= 0.35;\n                    b *= 0.35;\n'
     '                }\n', '', True),
    ('e3-dim-reads-the-shifted-color', ENGINE,
     'CameraRawMixer.Weight(sourceHue, sourceSat, sourceLum, points, visualizePointColor) <= 0.05',
     'CameraRawMixer.Weight(h, s, l, points, visualizePointColor) <= 0.05', False),
    ('e4-point-loop-always-reads-the-first-point', ENGINE,
     '                    int at = i * 9;', '                    int at = 0;', True),
    ('e5-saturation-arm-adds', ENGINE,
     's = Clamp01(s * (1 + points[at + 4] * w));', 's = Clamp01(s + points[at + 4] * w);', False),
    # The picker's own guards and branches.
    ('a1-picker-accepts-an-empty-pixel', PICKER,
     '        if (pixels.Pixels[at + 3] == 0) return false; // cameraRawSample', '        if (false) return false; // cameraRawSample', True),
    ('a2-repick-throws-away-the-shifts', PICKER,
     '            draft.MixerPoints[cameraRawPointIndex] = draft.MixerPoints[cameraRawPointIndex] with\n'
     '            {\n                Hue = hue,',
     '            draft.MixerPoints[cameraRawPointIndex] = new CameraRawMixerPoint(0, 0, 0, 0, 0, 0, 30, 0.4, 0.4, false) with\n'
     '            {\n                Hue = hue,', True),
    ('a3-picker-accepts-a-ninth-color', PICKER,
     '        else if (draft.MixerPoints.Count < CameraRawMixer.PointsMax)', '        else if (draft.MixerPoints.Count < 64)', True),
    # Expected GREEN: the append branch is only reachable with the index past the list, and the probe puts it
    # there itself, so leaving the index where the probe already had it changes nothing it can see.
    ('a4-append-leaves-the-selected-index', PICKER,
     '            cameraRawPointIndex = draft.MixerPoints.Count - 1;', '', True),
    ('a5-pick-does-not-refresh-the-band', PICKER,
     '        cameraRawMixerRefresh?.Invoke();\n', '', True),
    # The panel: which rows belong to which page, and whether OK is allowed to keep the dim.
    ('p1-family-picker-always-visible', PANELS,
     'mixerFamily.Visibility = pointPage || hslPage ? Visibility.Collapsed : Visibility.Visible;',
     'mixerFamily.Visibility = Visibility.Visible;', True),
    ('p2-ok-carries-the-dim-into-the-layer', PANELS,
     'CameraRawEngine.Apply(graded, draft.Clone());',
     'CameraRawEngine.Apply(graded, draft.Clone(), CameraRawPointVisualizeIndex(draft));', True),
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
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'cre-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'cre-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '600'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'cre-mut-*.report.json')), key=os.path.getmtime)
    groups, missing, message = 0, [], ''
    if reports:
        data = json.load(open(reports[-1], encoding='utf-8-sig'))
        groups = sum(1 for key, value in data.items() if value == 'passed' and key != 'status')
        missing = [key for key in EXPECTED_KEYS if key not in data]
        message = str(data.get('error', '')).splitlines()[0][:220] if data.get('error') else ''
    return proc.returncode, f'groups={groups} missing={missing} "{message}"'


def main():
    # CRE_MUTATION_ONLY=c1,c5,e3 re-runs single rounds after a round is found to be void (a build error in
    # the mutation itself is not evidence about the assertions).
    only = [part.strip() for part in os.environ.get('CRE_MUTATION_ONLY', '').split(',') if part.strip()]
    for name, path, anchor, replacement, wants_probe in MUTATIONS:
        if only and not any(name.startswith(prefix) or prefix in name for prefix in only):
            print(f'{name}: skipped by CRE_MUTATION_ONLY', flush=True)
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
