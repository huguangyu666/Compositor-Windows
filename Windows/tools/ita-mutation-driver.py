#!/usr/bin/env python3
"""IT-a mutation rounds: one injected bug at a time in the inline text box's own undo stack, checking that a
named assertion goes red. App-level only - this slice changes no Core kernel, so there is no test half to run.

Same shape as tca-mutation-driver.py: read the original, swap one unique anchor, rebuild, robocopy /MIR into the
staged app directory, run --transform-probe, restore in `finally` and rebuild again. Set ITA_MUTATION_ONLY to
re-run a single round by name fragment.

The transform probe also carries the #33/#57 focus flake ("the position field was enabled but could not take
focus"). Measured on this machine today: 1 red in 3 on the baseline binary (commit c30326d) and 3 reds in 8 with
this slice's group in place, the last five of those green - so no evidence the group raises it, and the family
stays open. A round is therefore only read as a bite when the failing group list names this slice's key;
anything else says nothing and gets re-run.
"""
import glob
import json
import os
import shutil
import subprocess

HERE = os.path.dirname(os.path.abspath(__file__))
WINDOWS = os.path.dirname(HERE)
APP = os.path.join(WINDOWS, 'artifacts', 'verify-all-Debug-app', 'Compositor.App.exe')
APP_DIR = os.path.dirname(APP)
BUILD = os.path.join(WINDOWS, 'src', 'Compositor.App', 'bin', 'x64', 'Debug',
                     'net9.0-windows10.0.19041.0', 'win-x64')
CI = os.path.join(WINDOWS, 'ci')
LOGS = os.path.join(WINDOWS, 'artifacts', 'ita-mut-logs')
PANEL = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.xaml.cs')
EDIT = os.path.join(WINDOWS, 'src', 'Compositor.App', 'MainWindow.InlineText.cs')

EXPECTED_KEYS = ['inlineTextUndoStepsInsideTheBox']

ROUTE_UNDO = '        if (inlineEditor is not null) { UndoInlineText(); return; }'
ROUTE_REDO = '        if (inlineEditor is not null) { RedoInlineText(); return; }'
JOIN = ('        if (typing && inlineTextTyping && edit.Location == inlineTextRunEnd + 1'
        ' && inlineTextUndo.TryPeek(out var top))')
SEED = '        inlineTextShown = style.Content;'
GUARD = '        if (inlineTextRestoring) return;'
CARET = '            inlineEditor.Select(style.Content.Length, 0);'
SPLICE = ('        style.ReplaceCharacters(step.Location, forward ? step.Length : step.WithLength,\n'
          '            forward ? step.WithLength : step.Length);')

MUTATIONS = [
    # The route: with a box open the words answer Ctrl+Z, not the document.
    ('m1-route-to-box-removed', PANEL, ROUTE_UNDO,
     '        // mutant: the box no longer answers Ctrl+Z'),
    ('m2-redo-route-to-box-removed', PANEL, ROUTE_REDO,
     '        // mutant: the box no longer answers Ctrl+Y'),
    # One step per run of typing, not one per keystroke. The mutant keeps the out-variable in scope (a bare
    # `if (false)` would not compile, and a round that never built is not a round that tested nothing).
    ('m3-every-keystroke-its-own-step', EDIT, JOIN,
     '        if (typing && inlineTextTyping && edit.Location == inlineTextRunEnd + 999'
     ' && inlineTextUndo.TryPeek(out var top))'),
    # The box opens clean: the seed is what there is to take back to.
    ('m4-open-not-seeded', EDIT, SEED, '        inlineTextShown = "";'),
    # The restore's own write must not be recorded as an edit.
    ('m5-restore-recorded-as-typing', EDIT, GUARD, '        if (inlineTextRestoring && false) return;'),
    # Undo has to splice the run books at the recorded range against the style as it now stands; without the
    # splice an attribute applied after the typing no longer lines up with the words.
    ('m6-run-books-not-spliced', EDIT, SPLICE, '        // mutant: the runs are left alone'),
    # Re-editing a layer's words puts the caret after them, so the first keystroke joins the end.
    ('m7-caret-not-moved-on-open', EDIT, CARET,
     '            // mutant: the caret stays where the programmatic set left it'),
]


def read(path):
    with open(path, 'r', encoding='utf-8-sig', newline='') as handle:
        return handle.read()


def write(path, text):
    with open(path, 'w', encoding='utf-8-sig', newline='') as handle:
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
            bad.append('%s: %d matches for %r in %s' % (name, found, trimmed[:60], os.path.basename(path)))
    if bad:
        raise SystemExit('anchor pre-check failed:\n  ' + '\n  '.join(bad))
    print('anchors ok: %d rounds' % len(MUTATIONS), flush=True)


def build_and_stage_app():
    proc = subprocess.run(['dotnet', 'build', '../src/Compositor.App/Compositor.App.csproj', '-c', 'Debug',
                           '-t:Rebuild', '-p:Platform=x64', '-p:RuntimeIdentifier=win-x64'],
                          cwd=CI, capture_output=True, text=True, encoding='utf-8', errors='replace',
                          timeout=900, env=os.environ)
    if proc.returncode != 0:
        errors = [line for line in (proc.stdout + proc.stderr).splitlines() if ': error' in line][:2]
        return False, 'BUILD-ERROR %s' % errors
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
    # A round that dies without a report must not be read off a previous round's file. Nothing tracked matches
    # this prefix while the rounds run; the files worth keeping are copied out before they are committed.
    for stale in glob.glob(os.path.join(WINDOWS, 'docs', 'ita-mut-*.report.json')):
        os.remove(stale)
    proc = subprocess.run(['pwsh', '-NoProfile', '-File', os.path.join(WINDOWS, 'tools', 'run-app-probe.ps1'),
                           '-AppPath', APP, '-LogDirectory', LOGS, '-EvidencePrefix', 'ita-mut',
                           '-Argument', '--transform-probe', '-ReportFile', 'transform-probe.json',
                           '-ExpectedGroups', '0', '-TimeoutSeconds', '600'],
                          capture_output=True, text=True, encoding='utf-8', errors='replace',
                          timeout=900, env=os.environ)
    reports = sorted(glob.glob(os.path.join(WINDOWS, 'docs', 'ita-mut-*.report.json')), key=os.path.getmtime)
    if not reports:
        return proc.returncode, 'NO-REPORT (the process died before writing one)'
    data = json.load(open(reports[-1], encoding='utf-8-sig'))
    groups = sum(1 for key, value in data.items() if value == 'passed' and key != 'status')
    missing = [key for key in EXPECTED_KEYS if data.get(key) != 'passed']
    message = str(data.get('error', '')).splitlines()[0][:220] if data.get('error') else ''
    return proc.returncode, 'groups=%d missing=%s "%s"' % (groups, missing, message)


def main():
    check_anchors()
    only = [part.strip() for part in os.environ.get('ITA_MUTATION_ONLY', '').split(',') if part.strip()]
    for name, path, anchor, replacement in MUTATIONS:
        if only and not any(prefix in name for prefix in only):
            print('%s: skipped by ITA_MUTATION_ONLY' % name, flush=True)
            continue
        original = read(path)
        trimmed, swapped = pair(anchor, replacement, original)
        if original.count(trimmed) != 1:
            raise SystemExit('%s: anchor found %d times' % (name, original.count(trimmed)))
        try:
            write(path, original.replace(trimmed, swapped, 1))
            built, detail = build_and_stage_app()
            if not built:
                code, outcome = 'build', detail
            else:
                code, outcome = run_probe_once()
            print('%s: probe exit=%s %s' % (name, code, outcome), flush=True)
        finally:
            write(path, original)
            build_and_stage_app()


if __name__ == '__main__':
    main()
