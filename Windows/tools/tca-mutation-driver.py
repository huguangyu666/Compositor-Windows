#!/usr/bin/env python3
"""TC-a mutation rounds: one injected bug at a time in the Tonal Contrast filter, checking that a named
assertion goes red on the layer meant to guard it. Same shape as vfa-mutation-driver.py.
"""
import glob
import json
import os
import re
import shutil
import subprocess

HERE = os.path.dirname(os.path.abspath(__file__))
WINDOWS = os.path.dirname(HERE)
APP = os.path.join(WINDOWS, 'artifacts', 'verify-all-Debug-app', 'Compositor.App.exe')
APP_DIR = os.path.dirname(APP)
BUILD = os.path.join(WINDOWS, 'src', 'Compositor.App', 'bin', 'x64', 'Debug',
                     'net9.0-windows10.0.19041.0', 'win-x64')
CI = os.path.join(WINDOWS, 'ci')
CORE = os.path.join(WINDOWS, 'tests', 'Compositor.Core.Tests')
LOGS = os.path.join(WINDOWS, 'artifacts', 'tca-mut-logs')
KERNEL = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'TonalContrastFilter.cs')
PANEL = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.TonalContrast.cs')

EXPECTED_KEYS = [
    'tonalContrastPanelLiftsDetailAndCancelsAsOneStep',
    'tonalContrastOkWithSilentBandsIsCancel',
    'tonalContrastStaysInsideTheSelection',
]

STRENGTH = '        double strength = amount / 50.0;'
BASEGUARD = '                if (alpha == 0 || baseAlpha == 0) continue;'
EDGE = '        double shadow = 1.0 - Smooth(0.15, 0.5, baseLuminance);'
DELTA = '                double delta = 0.18 * Math.Tanh((lum - baseLum) * 6.0) * weight * strength * (4.0 * lum * (1.0 - lum));'
BANDS = '                var (shadowWeight, midtoneWeight, highlightWeight) = Weights(baseLum);'
IDENTITY = '            public bool IsIdentity => Amount <= 0 || (Shadows == 0 && Midtones == 0 && Highlights == 0);'
CLIP = '                return clip is null ? painted : DitherEngine.ClipToCoverage(capture, painted, clip);'
PREVIEW = '            preview.Unchecked += (_, _) => owner.RestoreTonalContrastCapture(session);'

MUTATIONS = [
    ('m1-strength-halved', KERNEL, STRENGTH, '        double strength = amount / 100.0;'),
    ('m2-ignores-an-empty-base', KERNEL, BASEGUARD, '                if (alpha == 0) continue;'),
    ('m3-shadow-band-edge-moved', KERNEL, EDGE, '        double shadow = 1.0 - Smooth(0.25, 0.5, baseLuminance);'),
    ('m4-drops-the-luminance-fold', KERNEL, DELTA,
     '                double delta = 0.18 * Math.Tanh((lum - baseLum) * 6.0) * weight * strength;'),
    ('m5-detail-stops-saturating', KERNEL, DELTA,
     '                double delta = 0.18 * ((lum - baseLum) * 6.0) * weight * strength * (4.0 * lum * (1.0 - lum));'),
    ('m6-band-read-off-the-pixel', KERNEL, BANDS,
     '                var (shadowWeight, midtoneWeight, highlightWeight) = Weights(lum);'),
    ('m7-identity-only-reads-amount', PANEL, IDENTITY,
     '            public bool IsIdentity => Amount <= 0;'),
    ('m8-ignores-the-selection', PANEL, CLIP, '                return painted;'),
    ('m9-preview-switch-stops-hiding', PANEL, PREVIEW, '            preview.Unchecked += (_, _) => { };'),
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
    proc = subprocess.run(['dotnet', 'test', '--filter', 'FullyQualifiedName~TonalContrastFilterTests', '-v', 'n', CORE],
                          cwd=CI, capture_output=True, text=True, encoding='utf-8', errors='replace',
                          timeout=900, env=os.environ)
    lines = (proc.stdout + proc.stderr).splitlines()

    def tail(marker):
        found = set()
        for line in lines:
            if marker in line and 'Compositor.Core.Tests.' in line:
                found.add(line.split('Compositor.Core.Tests.')[-1].split()[0].split('[')[0].split('.')[-1])
        return found
    # Per-test lines carry "[FAIL]"; the summary lines arrive in the console's own language
    # ("失败 Compositor.Core.Tests.Class.Name [3 ms]"). Read both, and read stderr as well as stdout:
    # a round that is red with nothing named is worse than useless, it reads like a checked bug.
    failed = sorted(tail('[FAIL]') | tail('Failed ') | tail('失败 '))
    # vstest writes the per-test [FAIL] lines to stderr, so reading only stdout gives a round
    # that is red with no name attached — exit=1 said 'something failed', nothing said what.
    build = [line for line in (proc.stdout + proc.stderr).splitlines() if ': error' in line][:2]
    return proc.returncode, f'failed={failed}' + (f' BUILD-ERROR {build}' if build else '')


def build_and_stage_app():
    proc = subprocess.run(['dotnet', 'build', '../src/Compositor.App/Compositor.App.csproj', '-c', 'Debug',
                           '-t:Rebuild', '-p:Platform=x64', '-p:RuntimeIdentifier=win-x64'],
                          cwd=CI, capture_output=True, text=True, encoding='utf-8', errors='replace',
                          timeout=900, env=os.environ)
    if proc.returncode != 0:
        return False, [line for line in proc.stdout.splitlines() if ': error' in line][:2]
    if subprocess.run(['robocopy', BUILD, APP_DIR, '/MIR', '/NFL', '/NDL', '/NJH', '/NJS'],
                      capture_output=True, text=True, encoding='utf-8', errors='replace',
                      env=os.environ).returncode >= 8:
        return False, 'robocopy /MIR failed'
    missing = [name for name in ('Compositor.App.exe', 'App.xbf', 'MainWindow.xbf', 'Microsoft.Graphics.Canvas.dll',
                                 'Microsoft.WindowsAppRuntime.Bootstrap.dll')
               if not os.path.exists(os.path.join(APP_DIR, name))]
    return not missing, missing or APP_DIR


def run_probe_once():
    shutil.rmtree(LOGS, ignore_errors=True)
    os.makedirs(LOGS, exist_ok=True)
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'tca-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'tca-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '600'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace',
                          timeout=900, env=os.environ)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'tca-mut-*.report.json')), key=os.path.getmtime)
    groups, missing, message = 0, [], ''
    if reports:
        data = json.load(open(reports[-1], encoding='utf-8-sig'))
        groups = sum(1 for key, value in data.items() if value == 'passed' and key != 'status')
        missing = [key for key in dict.fromkeys(EXPECTED_KEYS) if data.get(key) != 'passed']
        message = str(data.get('error', '')).splitlines()[0][:240] if data.get('error') else ''
    return proc.returncode, f'groups={groups} missing={missing} "{message}"'


def main():
    check_anchors()
    only = [part.strip() for part in os.environ.get('TCA_MUTATION_ONLY', '').split(',') if part.strip()]
    for name, path, anchor, replacement in MUTATIONS:
        if only and not any(prefix in name for prefix in only):
            print(f'{name}: skipped by TCA_MUTATION_ONLY', flush=True)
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
