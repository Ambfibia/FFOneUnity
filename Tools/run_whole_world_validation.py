"""Run sequential Unity acceptance stages in a closed project (Windows)."""
from pathlib import Path
import argparse
import json
import subprocess

ROOT = Path(__file__).resolve().parents[1]
UNITY = Path(r'C:\Program Files\Unity\Hub\Editor\6000.7.1f1\Editor\Unity.exe')


def check_layout():
    latest = ROOT / 'Library/com.unity.addressables/buildlayout.json'
    with latest.open(encoding='utf-8-sig') as stream:
        layout = json.load(stream)
    if layout['BuildError'] or layout['DuplicatedAssetCount'] != 0:
        raise SystemExit(f'Addressables build errors or duplicated assets: {latest}')


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('stage', choices=['tests', 'build', 'player-build', 'boundary-tests'])
    args = parser.parse_args()
    methods = {'build': 'ContentLayoutAcceptance.BuildWindows',
               'player-build': 'ContentLayoutAcceptance.BuildPlayerOnly'}
    log = ROOT / 'Logs' / f'WholeWorld-{args.stage}.log'
    command = [str(UNITY), '-batchmode', '-projectPath', str(ROOT), '-logFile', str(log)]
    if args.stage in ('tests', 'boundary-tests'):
        fixtures = [
            'WorldCellAuthoringTests', 'WorldSourceBindingsTests', 'WorldContentTests',
            'WorldMotionLifecycleTests', 'WorldStreamingTests', 'NativeEnvironmentEffectsTests',
            'WorldJumpPadTests', 'WorldZiplineTests', 'WorldSlopeTests', 'NetworkWorldContractTests',
        ]
        if args.stage == 'boundary-tests':
            fixtures.append('WorldBoundaryRepairTests')
        command += ['-runTests', '-testPlatform', 'EditMode', '-testFilter',
                    ';'.join(f'FFOne.Tests.{fixture}' for fixture in fixtures),
                    '-testResults', str(ROOT / ('Logs/WorldBoundaryEditorTests.xml' if args.stage=='boundary-tests' else 'Logs/WholeWorldEditorTests.xml'))]
    else:
        command += ['-executeMethod', 'FFOne.Editor.' + methods[args.stage], '-quit']
    startup = subprocess.STARTUPINFO()
    startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
    startup.wShowWindow = subprocess.SW_HIDE
    print(f'Starting {args.stage}: {log}', flush=True)
    run = subprocess.run(command, cwd=ROOT, startupinfo=startup, creationflags=subprocess.CREATE_NO_WINDOW, timeout=14400, check=False)
    if run.returncode == 0 and args.stage == 'build':
        check_layout()
    print(f'{args.stage} exit code: {run.returncode}', flush=True)
    raise SystemExit(run.returncode)


if __name__ == '__main__':
    main()
