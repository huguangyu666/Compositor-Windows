#!/usr/bin/env python3
"""LC-a mutation rounds: inject one bug at a time into the Lens Correction filter and check that a named
assertion goes red on the layer that is supposed to guard it.

Shape copied from crl-mutation-driver.py, with the two lessons that slice learned:
  * anchors are pre-checked before anything is written, so a round cannot silently mutate nothing;
  * a round whose probe died in an *earlier* group says nothing about the later ones — the report line keeps
    the first failing group so the reader can tell a bite from a cascade;
  * the probe verdict comes from the report's passed count, never from the app's `Exited … code=0`.

Set LCA_MUTATION_ONLY=m5,m7 to re-run single rounds after strengthening an assertion.
"""
import glob
import re
import json
import os
import shutil
import subprocess
import sys

HERE = os.path.dirname(os.path.abspath(__file__))
WINDOWS = os.path.dirname(HERE)
APP = os.path.join(WINDOWS, 'artifacts', 'verify-all-Debug-app', 'Compositor.App.exe')
APP_DIR = os.path.dirname(APP)
BUILD = os.path.join(WINDOWS, 'src', 'Compositor.App', 'bin', 'x64', 'Debug',
                     'net9.0-windows10.0.19041.0', 'win-x64')
CI = os.path.join(WINDOWS, 'ci')
CORE = os.path.join(WINDOWS, 'tests', 'Compositor.Core.Tests')
LOGS = os.path.join(WINDOWS, 'artifacts', 'lca-mut-logs')
OPTICS = os.path.join(WINDOWS, 'src', 'Compositor.Core', 'Compositing', 'CameraRawOptics.cs')
PANEL = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.LensCorrection.cs')

EXPECTED_KEYS = [
    'lensCorrectionPanelPreviewsAndCancelsAsOneStep',
    'lensCorrectionOkBakesTheWarpAndUndoesAsOneStep',
    'lensCorrectionOkAtZeroIsCancel',
    'lensCorrectionStaysInsideTheSelection',
]

MUTATIONS = [
    # The number itself: half the kernel's input is what the slider claims to ask for.
    ('m1-strength-doubled', OPTICS,
     'public static double SliderK(double slider, double strength = ProfileStrength) => slider / 100.0 * strength;',
     'public static double SliderK(double slider, double strength = ProfileStrength) => slider / 100.0 * (strength * 2);'),
    ('m2-sign-of-the-slider-dropped', OPTICS,
     'public static double SliderK(double slider, double strength = ProfileStrength) => slider / 100.0 * strength;',
     'public static double SliderK(double slider, double strength = ProfileStrength) => Math.Abs(slider) / 100.0 * strength;'),
    ('m3-slider-scale-off-by-ten', OPTICS,
     'public static double SliderK(double slider, double strength = ProfileStrength) => slider / 100.0 * strength;',
     'public static double SliderK(double slider, double strength = ProfileStrength) => slider / 10.0 * strength;'),
    ('m4-kernel-bends-the-other-way', OPTICS,
     '                double scale = 1.0 - k * (dx * dx + dy * dy) / halfDiagonalSquared;',
     '                double scale = 1.0 + k * (dx * dx + dy * dy) / halfDiagonalSquared;'),
    # The session: a tick that never clears Busy parks every later change in the queue.
    ('m5-tick-never-clears-busy', PANEL,
     '            try { await ApplyLensCorrectionAsync(session, session.Form.Amount); }\n'
     '            finally { session.Busy = false; }',
     '            await ApplyLensCorrectionAsync(session, session.Form.Amount);'),
    ('m6-cancel-leaves-the-warp', PANEL,
     '            // The Mac says nothing on this path either — closing the panel is the feedback.\n'
     '            RestoreLensCorrectionCapture(session);',
     '            // The Mac says nothing on this path either — closing the panel is the feedback.'),
    ('m7-ignores-the-selection', PANEL,
     '                return clip is null ? warped : DitherEngine.ClipToCoverage(capture, warped, clip);',
     '                return warped;'),
    ('m8-slider-loses-its-name', PANEL,
     'owner.SliderRow(Loc.T("L_RemoveDistortion"), -100, 100, 0, value =>',
     'owner.SliderRow(Loc.T("L_Vignette"), -100, 100, 0, value =>'),
    # OK while the slider sits at zero is Cancel (Filters.swift:603). EndTransform drops a session that ends
    # where it started, so "no warp, no undo step" holds even with this rule gone — the status line is the tell.
    ('m9-identity-rule-removed', PANEL,
     '        if (commit && amount != 0)',
     '        if (commit)'),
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
    proc = subprocess.run(['dotnet', 'test', '--filter',
                           'FullyQualifiedName~LensCorrectionFilterTests|FullyQualifiedName~CameraRawOpticsTests',
                           '-v', 'n', CORE],
                          cwd=CI, capture_output=True, text=True, encoding='utf-8', errors='replace',
                          timeout=900, env=os.environ)
    # The console is localized: per-test failures arrive as "… Tests.Class.Name [FAIL]" and the summary line as
    # "失败 Compositor.Core.Tests.Class.Name [3 ms]", so a grep for "Failed Compositor" finds nothing and a round
    # would report core exit=1 with an empty list — a red that names nobody.
    def tail(marker):
        found = set()
        for line in (proc.stdout + proc.stderr).splitlines():
            if marker in line and 'Compositor.Core.Tests.' in line:
                found.add(line.split('Compositor.Core.Tests.')[-1].split()[0].split('[')[0].split('.')[-1])
        return found
    # The per-test line is English with a "[FAIL]" suffix, the summary line arrives in the console's own
    # language ("失败 Compositor.Core.Tests.Class.Name [3 ms]"). Matching only one of them reported rounds red
    # with failed=[] — a red that names nobody.
    failed = sorted(tail('[FAIL]') | tail('Failed ') | tail('失败 '))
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
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'lca-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'lca-mut',
                           '-Argument', '--workspace-probe', '-ReportFile', 'workspace-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '600'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace',
                          timeout=900, env=os.environ)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'lca-mut-*.report.json')), key=os.path.getmtime)
    groups, missing, message = 0, [], ''
    if reports:
        data = json.load(open(reports[-1], encoding='utf-8-sig'))
        groups = sum(1 for key, value in data.items() if value == 'passed' and key != 'status')
        missing = [key for key in dict.fromkeys(EXPECTED_KEYS) if data.get(key) != 'passed']
        message = str(data.get('error', '')).splitlines()[0][:240] if data.get('error') else ''
    return proc.returncode, f'groups={groups} missing={missing} "{message}"'


def main():
    check_anchors()
    only = [part.strip() for part in os.environ.get('LCA_MUTATION_ONLY', '').split(',') if part.strip()]
    for name, path, anchor, replacement in MUTATIONS:
        if only and not any(prefix in name for prefix in only):
            print(f'{name}: skipped by LCA_MUTATION_ONLY', flush=True)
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
