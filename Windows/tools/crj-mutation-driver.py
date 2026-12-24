"""CR-j mutation driver: the two Option views — what each paints, what it leaves out, and that neither commits.

Same shape as Windows/tools/cri-mutation-driver.py and the same staging rule: build into the project's own bin/,
robocopy the whole win-x64 layout into Windows/artifacts/verify-all-Debug-app, then run --workspace-probe once.
Every round runs the panel too, because CR-h's h5 round taught me that "the panel could not see this" is a
guess until it has been run. CRJ_MUTATION_ONLY=<name substrings> re-runs single rounds; anchors are all checked
before the first file is touched, so a bad replacement string costs a second, not a round.

The control is the 146-group run recorded in Windows/docs/crj-camera-raw-clipping-overlays-2026-10-20.md.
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
LOGS = os.path.join(WINDOWS, 'artifacts', 'crj-mut-logs')
CI = os.path.join(WINDOWS, 'ci')  # global.json's SDK 9 only resolves here
ENGINE = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawEngine.cs')
PANELS = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.Panels.cs')
TARGETED = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.CameraRawTargeted.cs')

ENV = dict(os.environ, DOTNET_CLI_UI_LANGUAGE='en', DOTNET_NOLOGO='1')

EXPECTED_KEYS = [
    'cameraRawClippingViewPaintsThePreviewAndLeavesTheNumberAlone',
    'cameraRawClippingViewNeverReachesTheLayer',
    'cameraRawSharpenMaskViewFollowsTheMaskingRow',
]

MUTATIONS = [
    # The kernel's own two clip maps (AdjustPixels.c:333-344).
    ('j1-the-highlights-map-reads-the-shadow-threshold', ENGINE,
     '                    bool rc = r >= 254.5 / 255.0, gc = g >= 254.5 / 255.0, bc = b >= 254.5 / 255.0;',
     '                    bool rc = r <= 0.5 / 255.0, gc = g <= 0.5 / 255.0, bc = b <= 0.5 / 255.0;'),
    ('j2-a-shadow-pixel-with-nothing-clipped-keeps-its-color', ENGINE,
     '                    else\n                    {\n                        r = g = b = 1;\n                    }',
     '                    else\n                    {\n                        // leaves the graded colors on the pixel\n                    }'),
    ('j3-the-clipping-read-runs-after-the-grade-is-skipped', ENGINE,
     '        if (settings.AdjustsLightColor || clipping != ClippingNone) ApplyLightColor(surface, settings, clipping);',
     '        if (settings.AdjustsLightColor) ApplyLightColor(surface, settings, clipping);'),
    ('j4-effects-and-grain-leak-into-the-view', ENGINE,
     '        bool paintEffects = clipping == ClippingNone && !sharpenMask && settings.AdjustsEffects;',
     '        bool paintEffects = settings.AdjustsEffects;'),
    ('j5-geometry-bends-the-view', ENGINE,
     '        if (clipping == ClippingNone && !sharpenMask && settings.AdjustsGeometry)',
     '        if (settings.AdjustsGeometry)'),
    ('j6-the-mask-stops-nothing', ENGINE,
     '            ApplySharpenMask(surface, settings);\n            return;',
     '            ApplySharpenMask(surface, settings);'),
    ('j7-the-mask-forgets-the-layer-alpha', ENGINE,
     '                byte gray = (byte)Math.Round(mask * alpha, MidpointRounding.AwayFromZero);',
     '                byte gray = (byte)Math.Round(mask * 255.0, MidpointRounding.AwayFromZero);'),
    ('j8-masking-is-not-scaled-into-the-threshold', ENGINE,
     '        double threshold = settings.SharpenMasking / 100.0 * 0.35;\n        double detailBoost = 0.5 + settings.SharpenDetail / 100.0;',
     '        double threshold = settings.SharpenMasking / 100.0;\n        double detailBoost = 0.5 + settings.SharpenDetail / 100.0;'),
    ('j9-the-divisor-ignores-the-threshold-it-just-took', ENGINE,
     '                double mask = Clamp01((edge * detailBoost - threshold) / Math.Max(0.04, 0.35 - threshold * 0.5));',
     '                double mask = Clamp01((edge * detailBoost - threshold) / Math.Max(0.04, 0.35));'),
    ('j10-contrast-asks-for-a-clip-map', ENGINE,
     '        nameof(CameraRawSettings.Blacks) => ClippingShadows,\n        _ => ClippingNone,',
     '        nameof(CameraRawSettings.Blacks) => ClippingShadows,\n'
     '        nameof(CameraRawSettings.Contrast) => ClippingShadows,\n        _ => ClippingNone,'),
    ('j11-the-mask-rounds-the-midpoint-down', ENGINE,
     '                byte gray = (byte)Math.Round(mask * alpha, MidpointRounding.AwayFromZero);',
     '                byte gray = (byte)Math.Round(mask * alpha);'),
    # Where the panel uses the views: the preview tick, the commit, and the two rules that switch them off.
    ('a1-the-preview-never-asks-for-a-view', PANELS,
     '                CameraRawEngine.Apply(preview, settings, visualizePointColor, clipping, sharpenMaskView);',
     '                CameraRawEngine.Apply(preview, settings, visualizePointColor, CameraRawEngine.ClippingNone, false);'),
    ('a2-ok-bakes-whatever-the-panel-is-showing', PANELS,
     '                        CameraRawEngine.Apply(graded, render);',
     '                        CameraRawEngine.Apply(graded, render, clipping: cameraRawClipping, sharpenMask: cameraRawSharpenMask);'),
    ('a3-a-row-without-a-mode-leaves-the-view-on', PANELS,
     '            SetCameraRawClipping(CameraRawEngine.ClippingNone, false);\n            MarkLayerBandDirty(layerId);',
     '            MarkLayerBandDirty(layerId);'),
    ('a4-the-masking-row-shows-the-mask-without-option', PANELS,
     '            => SetCameraRawSharpenMask(maskingSlider, KeyHeld(Windows.System.VirtualKey.Menu));',
     '            => SetCameraRawSharpenMask(maskingSlider, true);'),
    ('a5-another-detail-row-keeps-the-mask-up', PANELS,
     '            cameraRawDraft!.SharpenRadius = value;\n            SetMaskView(false);',
     '            cameraRawDraft!.SharpenRadius = value;'),
    ('a6-releasing-option-keeps-both-views', TARGETED,
     '        if (cameraRawClipping == CameraRawEngine.ClippingNone && !cameraRawSharpenMask) return;',
     '        if (true) return;'),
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
            bad.append(f'{name}: {found} matches for {trimmed[:60]!r} in {os.path.basename(path)}')
    if bad:
        raise SystemExit('anchor pre-check failed:\n  ' + '\n  '.join(bad))
    print(f'anchors ok: {len(MUTATIONS)} rounds', flush=True)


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
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'crj-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'crj-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '600'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace', timeout=900, env=ENV)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'crj-mut-*.report.json')), key=os.path.getmtime)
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
    check_anchors()
    only = [part.strip() for part in os.environ.get('CRJ_MUTATION_ONLY', '').split(',') if part.strip()]
    for name, path, anchor, replacement in MUTATIONS:
        if only and not any(prefix in name for prefix in only):
            print(f'{name}: skipped by CRJ_MUTATION_ONLY', flush=True)
            continue
        original = read(path)
        trimmed, swapped = pair(anchor, replacement, original)
        if original.count(trimmed) != 1:
            raise SystemExit(f'{name}: anchor found {original.count(trimmed)} times in {os.path.basename(path)}')
        try:
            write(path, original.replace(trimmed, swapped, 1))
            core_code, core_detail = run_core()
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
