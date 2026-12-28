"""Run content checks and build the development player with local Addressables."""
import argparse
import subprocess
from run_whole_world_validation import ROOT, UNITY, check_layout

parser=argparse.ArgumentParser();parser.add_argument('stage',choices=['tests','prepare','build']);args=parser.parse_args()
command=[str(UNITY),'-batchmode','-projectPath',str(ROOT),'-logFile',str(ROOT/f'Logs/ContentOwnership-{args.stage}.log')]
if args.stage=='tests':
    command+=['-runTests','-testPlatform','EditMode','-testFilter',
              'FFOne.Tests.ContentOwnershipTests;FFOne.Tests.TextureOwnershipTests;FFOne.Tests.ContentLayoutTests;'
              'FFOne.Tests.EnvironmentSharingTests;FFOne.Tests.GlbPrefabAuthoringTests;FFOne.Tests.WorldBoundaryRepairTests;'
              'FFOne.Tests.NativeEffectPublicationTests',
              '-testResults',str(ROOT/'Logs/ContentOwnershipTests.xml')]
else:
    command+=['-executeMethod','FFOne.Editor.ContentLayoutAcceptance.'+('Prepare' if args.stage=='prepare' else 'BuildWindows'),'-quit']
startup=subprocess.STARTUPINFO();startup.dwFlags|=subprocess.STARTF_USESHOWWINDOW;startup.wShowWindow=subprocess.SW_HIDE
print('Starting ownership',args.stage,flush=True)
result=subprocess.run(command,cwd=ROOT,startupinfo=startup,creationflags=subprocess.CREATE_NO_WINDOW,timeout=14400)
if result.returncode == 0 and args.stage == 'build':
    check_layout()
print('Ownership',args.stage,'exit',result.returncode,flush=True)
raise SystemExit(result.returncode)
