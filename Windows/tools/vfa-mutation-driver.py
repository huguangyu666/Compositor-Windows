#!/usr/bin/env python3
"""VF-a mutation rounds: one injected bug at a time in the Vignette filter, checking that a named assertion
goes red on the layer meant to guard it. Same shape as lca-mutation-driver.py (anchor pre-check, rebuild into
the staged app, probe verdict from the report, failure names read from both the English [FAIL] lines and the
localized summary lines, LCA/VFA_MUTATION_ONLY for single rounds).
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
LOGS = os.path.join(WINDOWS, 'artifacts', 'vfa-mut-logs')
KERNEL = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'VignetteFilter.cs')
PANEL = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.Vignette.cs')

EXPECTED_KEYS = [
    'vignettePanelPaintsTheEdgesAndCancelsAsOneStep',
    'vignetteOkBakesTheColourTheChipWasGiven',
    'vignetteOkAtZeroIsCancel',
    'vignetteStaysInsideTheSelection',
]

FLOOR = '        double soft = feather / 100.0;\n        if (soft < 0.05) soft = 0.05;'
BRIGHT = '                    bright = CameraRawEngine.Clamp01((CameraRawEngine.Rec709(r, g, b) - 0.45) / 0.55);'
ALPHA = '                surface.Pixels[index + 3] = (byte)written;'
FRAME = '''        var source = new SizeD(imageWidth, imageHeight);'''
CANCEL = '''            // back inside the step the ticks opened, which then collapses and leaves no history at all.
            RestoreVignetteCapture(session);'''
CLIP = '                return clip is null ? painted : DitherEngine.ClipToCoverage(capture, painted, clip);'
PREVIEW = '            preview.Unchecked += (_, _) => owner.RestoreVignetteCapture(session);'
MIDPOINT = '            Row("L_VignetteMidpoint", 0, 100, midpoint, value => midpoint = value);'
IDENTITY = '        if (commit && values.Amount > 0)'

MUTATIONS = [
    ('m1-feather-floor-removed', KERNEL, FLOOR, '        double soft = feather / 100.0;'),
    ('m2-highlight-protection-pivot-moved', KERNEL, BRIGHT,
     '                    bright = CameraRawEngine.Clamp01((CameraRawEngine.Rec709(r, g, b) - 0.5) / 0.5);'),
    ('m3-clear-pixels-never-gain-coverage', KERNEL, ALPHA, ''),
    ('m4-frame-stops-following-the-canvas', KERNEL, FRAME,
     '        return (0, 0, imageWidth, imageHeight);\n        var source = new SizeD(imageWidth, imageHeight);'),
    ('m5-cancel-leaves-the-vignette', PANEL, CANCEL,
     '            // back inside the step the ticks opened, which then collapses and leaves no history at all.'),
    ('m6-ignores-the-selection', PANEL, CLIP, '                return painted;'),
    ('m7-preview-switch-stops-hiding', PANEL, PREVIEW,
     '            preview.Unchecked += (_, _) => { };'),
    ('m8-midpoint-slider-writes-amount', PANEL, MIDPOINT,
     '            Row("L_VignetteMidpoint", 0, 100, midpoint, value => amount = value);'),
    # OK at zero is Cancel (Filters.swift:604). EndTransform drops a session that ends where it started, so
    # "no pixels, no undo step" holds even with this rule gone — only the status line tells them apart.
    ('m9-identity-rule-removed', PANEL, IDENTITY, '        if (commit)'),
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
    proc = subprocess.run(['dotnet', 'test', '--filter', 'FullyQualifiedName~VignetteFilterTests', '-v', 'n', CORE],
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
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'vfa-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'vfa-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '600'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace',
                          timeout=900, env=os.environ)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'vfa-mut-*.report.json')), key=os.path.getmtime)
    groups, missing, message = 0, [], ''
    if reports:
        data = json.load(open(reports[-1], encoding='utf-8-sig'))
        groups = sum(1 for key, value in data.items() if value == 'passed' and key != 'status')
        missing = [key for key in dict.fromkeys(EXPECTED_KEYS) if data.get(key) != 'passed']
        message = str(data.get('error', '')).splitlines()[0][:240] if data.get('error') else ''
    return proc.returncode, f'groups={groups} missing={missing} "{message}"'


def main():
    check_anchors()
    only = [part.strip() for part in os.environ.get('VFA_MUTATION_ONLY', '').split(',') if part.strip()]
    for name, path, anchor, replacement in MUTATIONS:
        if only and not any(prefix in name for prefix in only):
            print(f'{name}: skipped by VFA_MUTATION_ONLY', flush=True)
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
