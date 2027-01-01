"""Build and exercise the production Unity C# transport against an isolated RustyFusion.

Only the unique ignored RustyFusion/target/unity-gameplay-* directory is mutated.
Two normal accounts are tested; the automatic first Master account is not used for gameplay.
"""
from datetime import datetime
from pathlib import Path
from contextlib import contextmanager
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from threading import Thread
from urllib.parse import parse_qs
from xml.sax.saxutils import escape
import json
import math
import argparse
import os
import hashlib
import re
import shutil
import socket
import sqlite3
import subprocess
import time
import uuid
import sys

sys.path.insert(0, str(Path(__file__).resolve().parent / 'LiveGameplay'))
import instances

ROOT = Path(__file__).resolve().parents[1]
SERVER = ROOT.parent / 'RustyFusion'
HARNESS = ROOT / 'Logs/LiveGameplayHarness/bin/net10.0/LiveGameplay.dll'


def port():
    with socket.socket() as s:
        s.bind(('127.0.0.1', 0))
        return s.getsockname()[1]


@contextmanager
def rank_provider(database):
    # Serve OFAPI's wire format from the disposable shard's actual finish records.
    class Rankings(BaseHTTPRequestHandler):
        def do_POST(self):
            if self.path != '/getranks':
                self.send_error(404)
                return
            fields = parse_qs(self.rfile.read(int(self.headers['Content-Length'])).decode())
            uid, episode = int(fields['PCUID'][0]), int(fields['EP_ID'][0])
            body = ['SUCCESS']
            with sqlite3.connect(database) as connection:
                for period, window in [('day', '-1 day'), ('week', '-7 days'), ('month', '-1 month'), ('alltime', '-999 years')]:
                    rows = connection.execute("""
                        SELECT r.PlayerID, MAX(r.Score), p.FirstName, p.LastName FROM RaceResults r
                        JOIN Players p ON p.PlayerID=r.PlayerID
                        WHERE r.EPID=? AND r.Timestamp >= strftime('%s','now',?)
                        GROUP BY r.PlayerID ORDER BY MAX(r.Score) DESC, r.PlayerID
                    """, (episode, window))
                    all_scores, personal = [], []
                    for rank, (player, score, first, last) in enumerate(rows, 1):
                        tag = f'<score>PCUID="{player}" Score="{score}" Rank="{rank}" FirstName="{escape(first)}" LastName="{escape(last)}"</score>'
                        if rank <= 10:
                            all_scores.append(tag)
                        if player == uid:
                            personal.append(tag)
                    for section, values in [('my'+period, personal), (period, all_scores)]:
                        body.append(f'<{section}>'+''.join(values)+f'</{section}>')
            data = ''.join(body).encode()
            try:
                self.send_response(200)
                self.send_header('Content-Length', str(len(data)))
                self.end_headers()
                self.wfile.write(data)
            except ConnectionError:
                # The client can cancel a rankings request while switching tabs or closing the window.
                return

        def log_message(self, *args):
            pass

    with ThreadingHTTPServer(('127.0.0.1', 0), Rankings) as server:
        thread = Thread(target=server.serve_forever, daemon=True)
        thread.start()
        try:
            yield f'http://127.0.0.1:{server.server_port}/getranks'
        finally:
            server.shutdown()
            thread.join()


def run(command, **kwargs):
    subprocess.run(command, check=True, creationflags=subprocess.CREATE_NO_WINDOW, **kwargs)


def player_content_hashes(player):
    player = Path(player).resolve()
    root = player.parent / (player.stem + '_Data') / 'StreamingAssets/aa'
    paths = [root / 'settings.json'] + sorted(p for p in root.glob('catalog*')
                                             if p.is_file() and p.suffix in ('.bin', '.json', '.hash'))
    if len(paths) < 2 or not all(p.is_file() for p in paths):
        raise ValueError('The accepted player requires its built Addressables settings and catalog.')
    return {p.relative_to(root).as_posix(): hashlib.sha256(p.read_bytes()).hexdigest() for p in paths}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('--player', type=Path)
    parser.add_argument('--server', type=Path, help='Run this already-built hybrid executable against the isolated fixture.')
    parser.add_argument('--nano-reward', action='store_true', help='Resume first tuning, check power selection, slot assignment and relog.')
    parser.add_argument('--nano-converter', action='store_true', help='Check Nano conversion, observer appearance, roster guide and saved state over 0104.')
    parser.add_argument('--corruption', action='store_true', help='Capture a level 2 Fusion Spawn charging and draining the active Nano.')
    parser.add_argument('--mission-markers', action='store_true', help='Switch tracked missions near two warp agents and the Crocpot attendant.')
    parser.add_argument('--radar', action='store_true', help='Mark one live mob, kill it, wait for the next marker and recall the Nano.')
    parser.add_argument('--holosuit', action='store_true', help='Visit Holosuit Hannah and sell and buy back a weapon at her empty shop.')
    parser.add_argument('--escort', action='store_true', help='Enter the lair, rescue Eduardo, escort him to Jack and check the party HUD and dialogue.')
    barber = parser.add_mutually_exclusive_group()
    barber.add_argument('--barber', choices=('en', 'ru'), help='Check the barber mirror, palettes, quote, insufficient funds, cancellation and purchase.')
    barber.add_argument('--barber-faces', choices=('en', 'ru'), help='Create faces 11–14, inspect all forty eye textures at the barber and buy face 14.')
    parser.add_argument('--result-path', type=Path, default=ROOT / 'Logs/LiveGameplayResult.json')
    parser.add_argument('--skip-build', action='store_true', help='Use frozen validated server/harness binaries without replacing a running executable.')
    parser.add_argument('--instances', action='store_true', help='Run the separate source-map instance matrix as well.')
    parser.add_argument('--automatic-revival', action='store_true', help='Wait for the player resurrection countdown to send the request.')
    parser.add_argument('--player-interaction-input', action='store_true',
                        help='Run the player interaction smoke in a visible, focused player window using the Input System.')
    parser.add_argument('--zipline', action='store_true', help='Exercise the authored route and real inputs in a focused player window.')
    parser.add_argument('--platforming', action='store_true', help='Check launcher and slide input, animation, sound and HUD in a focused player window.')
    parser.add_argument('--personal-vehicles', action='store_true', help='Check local and remote mounts, exhaust, movement and engine audio.')
    args = parser.parse_args()
    if args.nano_converter and (args.player or args.instances):
        parser.error('--nano-converter is a standalone headless scenario.')
    if args.server and not args.server.is_file():
        parser.error('--server requires an existing hybrid executable.')
    other_scenario = args.platforming or args.zipline or args.personal_vehicles or args.automatic_revival or args.player_interaction_input
    barber_locale = args.barber or args.barber_faces
    if args.radar and (not args.player or other_scenario or args.escort or args.holosuit or args.mission_markers or args.nano_reward or args.corruption or args.instances or barber_locale):
        parser.error('--radar requires --player and runs separately.')
    if barber_locale and (not args.player or other_scenario or args.escort or args.holosuit or args.mission_markers or args.nano_reward or args.corruption or args.instances):
        parser.error('A barber scenario requires --player and runs separately.')
    if args.escort and (not args.player or other_scenario or args.holosuit or args.mission_markers or args.nano_reward or args.corruption or args.instances):
        parser.error('--escort requires --player and selects a separate player scenario.')
    if args.holosuit and (not args.player or other_scenario or args.mission_markers or args.nano_reward or args.corruption or args.instances):
        parser.error('--holosuit requires --player and selects a separate player scenario.')
    if args.mission_markers and (not args.player or other_scenario or args.nano_reward or args.corruption or args.instances):
        parser.error('--mission-markers requires --player and selects a separate player scenario.')
    if args.corruption and (not args.player or other_scenario or args.nano_reward or args.instances):
        parser.error('--corruption requires --player and selects a separate player scenario.')
    if args.nano_reward and (not args.player or other_scenario or args.instances):
        parser.error('--nano-reward requires --player and selects a separate player scenario.')
    if args.platforming and (not args.player or args.zipline or args.personal_vehicles or args.automatic_revival or args.player_interaction_input):
        parser.error('--platforming requires --player and selects a separate player scenario.')
    if args.personal_vehicles and (not args.player or args.zipline or args.automatic_revival or args.player_interaction_input):
        parser.error('--personal-vehicles requires --player and selects a separate player scenario.')
    if args.player_interaction_input and (args.player is None or args.automatic_revival):
        parser.error('--player-interaction-input requires --player and runs independently of --automatic-revival.')
    if args.zipline and (args.player is None or args.automatic_revival or args.player_interaction_input):
        parser.error('--zipline requires --player and selects a separate player scenario.')
    folder = SERVER / 'target' / ('unity-gameplay-' + datetime.now().strftime('%Y%m%d-%H%M%S') + '-' + uuid.uuid4().hex[:6])
    folder.mkdir(parents=True)
    login, shard = port(), port()
    while shard == login:
        shard = port()
    database = folder / 'database.db'
    tables = folder / 'tabledata'
    shutil.copytree(SERVER / 'tabledata', tables, ignore=shutil.ignore_patterns('.git'))
    if args.corruption:
        # Keep the published skill and its damage. Only the isolated shard rolls it on every attack.
        xdt = json.loads((tables / 'xdt.json').read_bytes())
        spawn = next(n for n in xdt['m_pNpcTable']['m_pNpcData'] if n['m_iNpcNumber'] == 249)
        if spawn['m_iNpcLevel'] != 2 or spawn['m_iCorruptionType'] != 118 or spawn['m_iCorruptionTypeProb'] <= 0:
            raise AssertionError('Level 2 Fusion Spawn has no published Corruption attack')
        spawn.update(m_iCorruptionTypeProb=2_000_000, m_iIdleRange=0)
        (tables / 'xdt.json').write_text(json.dumps(xdt, ensure_ascii=False), encoding='utf-8')
    mobs = json.loads((tables / 'mobs.json').read_text('utf-8'))
    if args.radar:
        # Isolate a ring of twelve killable targets. Keep the published reward amounts.
        xdt = json.loads((tables / 'xdt.json').read_bytes())
        spawn = next(n for n in xdt['m_pNpcTable']['m_pNpcData'] if n['m_iNpcNumber'] == 249)
        spawn.update(m_iHP=1, m_iIdleRange=0, m_iSightRange=0)
        (tables / 'xdt.json').write_text(json.dumps(xdt, ensure_ascii=False), encoding='utf-8')
        mobs['mobs'] = {i: p for i, p in mobs['mobs'].items() if p.get('iMapNum', 0) != 0 or
                        (p['iX'] - 687700)**2 + (p['iY'] - 125700)**2 > 16000**2}
        first = max(map(int, mobs['mobs'])) + 1
        for i in range(12):
            angle = math.tau * i / 12
            mobs['mobs'][str(first + i)] = dict(iNPCType=249, iX=687700 + round(4200 * math.cos(angle)),
                iY=125700 + round(4200 * math.sin(angle)), iZ=-5263, iAngle=0, iMapNum=0)
    if args.player_interaction_input:
        # A separate, stationary target for Bobby's finishing shot. Only this
        # disposable shard guarantees all three pickup lanes in the same frame.
        xdt = json.loads((tables / 'xdt.json').read_bytes())
        spawn = next(n for n in xdt['m_pNpcTable']['m_pNpcData'] if n['m_iNpcNumber'] == 249)
        spawn.update(m_iHP=1, m_iIdleRange=0, m_iSightRange=0)
        (tables / 'xdt.json').write_text(json.dumps(xdt, ensure_ascii=False), encoding='utf-8')
        mobs['mobs'][str(max(map(int, mobs['mobs'])) + 1)] = {
            'iNPCType': 249, 'iX': 630532, 'iY': 187177, 'iZ': -5500, 'iAngle': 0, 'iMapNum': 0}
        drops = json.loads((tables / 'drops.json').read_bytes())
        drop = drops['MobDrops'][str(next(m['MobDropID'] for m in drops['Mobs'].values() if m['MobID'] == 249))]
        drop.update(MiscDropTypeID=17, CrateDropChanceID=1)
        chance = drops['MiscDropChances'][str(drop['MiscDropChanceID'])]
        for key in ('PotionDropChance', 'BoostDropChance'):
            chance[key] = chance[key + 'Total']
        (tables / 'drops.json').write_text(json.dumps(drops), encoding='utf-8')
    if args.mission_markers:
        # Keep both groups within minimap range but well outside their aggro radii.
        for npc_type, x in ((55, 682700), (249, 692700)):
            for y in (123300, 128100):
                mobs['mobs'][str(max(map(int, mobs['mobs'])) + 1)] = {
                    'iNPCType': npc_type, 'iX': x, 'iY': y, 'iZ': -5263, 'iAngle': 0, 'iMapNum': 0}
    mobs['mobs'][str(max(map(int, mobs['mobs'])) + 1)] = {
        'iNPCType': 1, 'iX': 632832, 'iY': 187177, 'iZ': -5500, 'iAngle': 0, 'iMapNum': 0}
    (tables / 'mobs.json').write_text(json.dumps(mobs), encoding='utf-8')
    npcs = json.loads((tables / 'npcs.json').read_text('utf-8'))
    next_npc = max(map(int, npcs['NPCs'])) + 1
    for i, npc_type in enumerate((3076, 3075, 651, 686, 2586, 2507, 3124, 3129, 967, 968, 995, 2591, 680, 2567, 3133, 640, 3470, 655)):
        npcs['NPCs'][str(next_npc + i)] = {'iNPCType': npc_type, 'iX': 632032, 'iY': 187277 + 100 * i,
                                          'iZ': -5500, 'iAngle': 0, 'iMapNum': 0}
    npcs['NPCs'][str(next_npc + 10)].update(iX=444813,iY=346594,iZ=-5264)
    if args.nano_converter:
        npcs['NPCs'][str(next_npc + 18)] = dict(iNPCType=1982, iX=632032, iY=187177, iZ=-5500, iAngle=0, iMapNum=0)
    if args.mission_markers:
        # Place both Dexbot models next to the existing Thermidor/Crocpot pair.
        for npc_type, x, y in ((1042, 687410, 126260), (1043, 687990, 126260), (771, 687700, 120700), (959, 692700, 125700)):
            npcs['NPCs'][str(max(map(int, npcs['NPCs'])) + 1)] = {
                'iNPCType': npc_type, 'iX': x, 'iY': y, 'iZ': -5263, 'iAngle': 180, 'iMapNum': 0}
    (tables / 'npcs.json').write_text(json.dumps(npcs), encoding='utf-8')
    drops_path = tables / 'drops.json'
    drops = json.loads(drops_path.read_text('utf-8'))
    drops['CodeItems'] = [{'Code': 'StudioUiSmoke', 'ItemReferenceIDs': [0]}]
    drops_path.write_text(json.dumps(drops), encoding='utf-8')
    config = folder / 'config.toml'
    config.write_text((SERVER / 'config.toml').read_text('utf-8'), encoding='utf-8')
    motd = folder / 'motd.txt'
    motd.write_text('Welcome to RustyFusion!', encoding='utf-8')
    if not args.skip_build:
        if not args.server:
            run(['cargo', 'build', '--bin', 'hybrid', '--locked'], cwd=SERVER)
        run(['dotnet', 'build', str(ROOT / 'Tools/LiveGameplay/LiveGameplay.csproj'), '--nologo', '-v', 'quiet'], cwd=ROOT)
    server = (args.server or SERVER / 'target/debug/hybrid.exe').resolve()
    command = [str(server), 'config=' + str(config),
               'general.enable_tui=false', 'general.db_path=' + str(database),
               'general.table_data_path=' + str(tables), 'general.combined_log_path=',
               'login.motd_path=' + str(motd),
               'login.listen_addr=127.0.0.1:' + str(login), 'login.allow_plaintext_passwords=true',
               'shard.listen_addr=127.0.0.1:' + str(shard), 'shard.external_addr=127.0.0.1:' + str(shard),
               'shard.login_server_addr=127.0.0.1:' + str(login), 'general.live_check_time=5']
    result = {'passed': False, 'directory': str(folder), 'database': str(database), 'loginPort': login,
              'serverExecutable': str(server), 'serverExecutableSha256': hashlib.sha256(server.read_bytes()).hexdigest(),
              'shardPort': shard, 'fixture': 'one additional type-1 mob; mission/vendor/bank/SCAMPER/Skyway/portal/escort/barber NPC placements; four normal accounts with isolated inventories, currency, cards and Nano',
              'serverIncludesExistingWorkingChanges': True}
    with (folder / 'server.log').open('w', encoding='utf-8') as output:
        process = subprocess.Popen(command, cwd=SERVER, stdout=output, stderr=subprocess.STDOUT,
                                   creationflags=subprocess.CREATE_NO_WINDOW)
        result['ownedProcessId'] = process.pid
        try:
            deadline = time.monotonic() + 90
            while True:
                if process.poll() is not None:
                    raise RuntimeError('RustyFusion exited during startup; see ' + str(folder / 'server.log'))
                try:
                    with socket.create_connection(('127.0.0.1', login), timeout=.2):
                        break
                except OSError:
                    if time.monotonic() > deadline:
                        raise TimeoutError('Isolated login server not ready')
                    time.sleep(.2)
            # Listening sockets precede SQLite migration and the login/shard handshake.
            # Do not race the first account creation against those initialization steps.
            while True:
                startup_log = (folder / 'server.log').read_text('utf-8', errors='replace')
                if 'Connected to database' in startup_log and ' as shard ' in startup_log:
                    break
                if process.poll() is not None or time.monotonic() > deadline:
                    raise TimeoutError('Isolated database/shard handshake not ready')
                time.sleep(.2)
            print('Isolated server:', folder, flush=True)
            run(['dotnet', str(HARNESS), 'create', str(login), str(folder / 'create.json')], cwd=ROOT, timeout=120)
            time.sleep(.5)
            with sqlite3.connect(database, timeout=20) as db:
                accounts = db.execute("SELECT AccountID, AccountLevel FROM Accounts WHERE Login IN ('unityalice','unitybobby','unitytrava','unitytravb')").fetchall()
                if len(accounts) != 4 or any(level != 99 for _, level in accounts):
                    raise AssertionError('Gameplay accounts must have normal privileges: ' + str(accounts))
                players = db.execute("SELECT PlayerID FROM Players WHERE FirstName IN ('Alice','Bobby') ORDER BY FirstName").fetchall()
                if len(players) != 2:
                    raise AssertionError('Expected two disposable players')
                for i, (uid,) in enumerate(players):
                    for slot, item in ((47, 1), (48, 4)):
                        db.execute('INSERT INTO Inventory(PlayerID,Slot,ID,Type,Opt,TimeLimit) VALUES(?,?,?,?,1,0)', (uid, 9 + slot, item, 10))
                    db.execute('UPDATE Players SET TutorialFlag=1, XCoordinate=?,YCoordinate=?,ZCoordinate=?,HP=700,Taros=1000,BatteryW=100,BatteryN=100,Nano1=1,Nano2=0,Nano3=0 WHERE PlayerID=?', (632032 + i * 100, 187177, -5500, uid))
                    db.execute('INSERT INTO Inventory(PlayerID,Slot,ID,Type,Opt,TimeLimit) VALUES(?,?,?,?,?,0) ON CONFLICT(PlayerID,Slot) DO UPDATE SET ID=excluded.ID,Type=excluded.Type,Opt=excluded.Opt,TimeLimit=0', (uid, 9, 67, 1, 1))
                    db.execute('INSERT INTO Nanos(PlayerID,ID,Skill,Stamina) VALUES(?,1,1,150) ON CONFLICT(PlayerID,ID) DO UPDATE SET Skill=1,Stamina=150', (uid,))
                    if i == 0:
                        if args.nano_converter:
                            db.execute('UPDATE Players SET Level=4,Mentor=4,Taros=600000 WHERE PlayerID=?', (uid,))
                        db.execute('UPDATE Players SET Nano2=9 WHERE PlayerID=?', (uid,))
                        db.execute('INSERT INTO Nanos(PlayerID,ID,Skill,Stamina) VALUES(?,9,25,150) ON CONFLICT(PlayerID,ID) DO UPDATE SET Skill=25,Stamina=150', (uid,))
                        for slot,item in ((40,67),(41,68)):
                            db.execute('INSERT INTO Inventory(PlayerID,Slot,ID,Type,Opt,TimeLimit) VALUES(?,?,?,?,1,0)',(uid,9+slot,item,1))
                    if i == 1:
                        for slot, card in enumerate((5, 29, 30, 32), 10):
                            db.execute('INSERT INTO Inventory(PlayerID,Slot,ID,Type,Opt,TimeLimit) VALUES(?,?,?,?,1,0)', (uid, 9 + slot, card, 7))
                        for slot in range(41, 45):
                            db.execute('INSERT INTO Inventory(PlayerID,Slot,ID,Type,Opt,TimeLimit) VALUES(?,?,?,?,1,0)', (uid, 9 + slot, 67, 1))
                for uid, in db.execute("SELECT PlayerID FROM Players WHERE FirstName IN ('Trava','Travb')").fetchall():
                    db.execute('UPDATE Players SET TutorialFlag=1,XCoordinate=632032,YCoordinate=187177,ZCoordinate=-5500,HP=700,Taros=100000 WHERE PlayerID=?',(uid,))
                    db.execute('UPDATE Players SET Nano2=9 WHERE PlayerID=?', (uid,))
                    db.execute('INSERT INTO Nanos(PlayerID,ID,Skill,Stamina) VALUES(?,9,25,150) ON CONFLICT(PlayerID,ID) DO UPDATE SET Skill=25,Stamina=150', (uid,))
                    for slot,item in ((40,67),(41,68),(42,67),(43,67)):
                        db.execute('INSERT INTO Inventory(PlayerID,Slot,ID,Type,Opt,TimeLimit) VALUES(?,?,?,?,1,0)',(uid,9+slot,item,1))
            if args.radar or args.nano_reward or args.corruption or args.mission_markers or args.holosuit or args.escort or barber_locale:
                result['create'] = json.loads((folder / 'create.json').read_text('utf-8'))
                result['passed'] = result['create']['passed']
            else:
                mode = 'nano-converter' if args.nano_converter else 'exercise'
                run(['dotnet', str(HARNESS), mode, str(login), str(folder / 'exercise.json')], cwd=ROOT, timeout=420)
                result['exercise'] = json.loads((folder / 'exercise.json').read_text('utf-8'))
                result['passed'] = result['exercise']['passed']
            result['normalAccountLevels'] = [level for _, level in accounts]
            result['serverHead'] = subprocess.check_output(['git', 'rev-parse', 'HEAD'], cwd=SERVER, text=True).strip()
            if args.player:
                player = args.player.resolve()
                assembly = player.parent / (player.stem + '_Data') / 'Managed/FFOne.Runtime.dll'
                result['playerExecutable'] = str(player)
                result['playerExecutableSha256'] = hashlib.sha256(player.read_bytes()).hexdigest()
                result['playerAssemblySha256'] = hashlib.sha256(assembly.read_bytes()).hexdigest()
                result['playerContentCatalogHashes'] = player_content_hashes(player)
                profile = folder / 'player-profile'
                profile.mkdir()
                env = dict(os.environ, FFONE_DEV_SERVER='127.0.0.1:' + str(login), FFONE_DEV_PROFILES=str(profile))
                startup = subprocess.STARTUPINFO()
                if not (args.player_interaction_input or args.zipline or args.platforming):
                    startup.dwFlags |= subprocess.STARTF_USESHOWWINDOW
                    startup.wShowWindow = subprocess.SW_HIDE
                with sqlite3.connect(database) as db:
                    uid = db.execute("SELECT PlayerID FROM Players WHERE FirstName='Alice'").fetchone()[0]
                    # Other focused tests start after first tuning, outside its modal camera.
                    db.execute('INSERT OR REPLACE INTO Nanos(PlayerID,ID,Skill,Stamina) VALUES(?,2,?,150)', (uid, 4 if other_scenario or args.radar or args.corruption or args.mission_markers or args.holosuit or args.escort or barber_locale else 0))
                    if args.barber:
                        # Exactly one haircut is affordable. A second paid change must lock the button.
                        db.execute('UPDATE Players SET Taros=100 WHERE PlayerID=?', (uid,))
                    if barber_locale:
                        appearance = ('SELECT Taros,HairStyle,HairColor,EyeColor,FaceStyle,Gender,Body,Height,SkinColor '
                                      'FROM Players JOIN Appearances USING(PlayerID) WHERE PlayerID=?')
                        barber_before = db.execute(appearance, (uid,)).fetchone()
                    db.execute('UPDATE Players SET FusionMatter=2000 WHERE PlayerID=?', (uid,))
                    if args.radar:
                        db.execute('UPDATE Players SET Level=4,Nano3=4,FusionMatter=0,XCoordinate=687700,YCoordinate=125700,ZCoordinate=-5263 WHERE PlayerID=?', (uid,))
                        db.execute('INSERT OR REPLACE INTO Nanos(PlayerID,ID,Skill,Stamina) VALUES(?,4,11,150)', (uid,))
                    if args.escort:
                        # Start at the outer door. Both portals and all subsequent tasks run through the normal server.
                        db.execute('UPDATE Players SET Level=3,HP=1150,Nano2=2,Nano3=3,XCoordinate=745366,YCoordinate=127455,ZCoordinate=-5158,CurrentMissionID=516 WHERE PlayerID=?', (uid,))
                        db.execute('INSERT OR REPLACE INTO Nanos(PlayerID,ID,Skill,Stamina) VALUES(?,3,8,150)', (uid,))
                        db.execute('INSERT OR REPLACE INTO Inventory(PlayerID,Slot,ID,Type,Opt,TimeLimit) VALUES(?,0,48,0,1,0)', (uid,))
                        db.execute('INSERT INTO RunningQuests VALUES(?,578,0,0,0)', (uid,))
                        db.execute('INSERT OR REPLACE INTO QuestItems VALUES(?,0,202,1)', (uid,))
                    if args.holosuit:
                        hannah = next(row for row in npcs['NPCs'].values() if row['iNPCType'] == 3277)
                        db.execute('UPDATE Players SET Level=2,Nano3=2,XCoordinate=?,YCoordinate=?,ZCoordinate=? WHERE PlayerID=?',
                                   (round(hannah['iX']), round(hannah['iY']) - 150, round(hannah['iZ']), uid))
                        db.execute('INSERT OR REPLACE INTO Inventory(PlayerID,Slot,ID,Type,Opt,TimeLimit) VALUES(?,9,366,0,1,0)', (uid,))
                    if args.mission_markers:
                        db.execute('UPDATE Players SET Level=2,Nano3=2,XCoordinate=687700,YCoordinate=125700,ZCoordinate=-5263,CurrentMissionID=501 WHERE PlayerID=?', (uid,))
                        for task, remaining in ((450, 3), (548, 4), (452, 0)):
                            db.execute('INSERT INTO RunningQuests VALUES(?,?,?,?,?)', (uid, task, remaining, 0, 0))
                    if args.corruption:
                        # Start just outside placement 397's sight range so the model loads before READY.
                        db.execute('UPDATE Players SET Level=2,Nano3=2,XCoordinate=628202,YCoordinate=134333,ZCoordinate=-5600 WHERE PlayerID=?', (uid,))
                    if args.nano_reward:
                        db.execute('UPDATE Players SET Level=2,Nano2=0,Nano3=0,FusionMatter=0 WHERE PlayerID=?', (uid,))
                    db.execute('INSERT OR REPLACE INTO Inventory(PlayerID,Slot,ID,Type,Opt,TimeLimit) VALUES(?,55,162,7,5,0)', (uid,))
                    if args.personal_vehicles:
                        db.execute('UPDATE Players SET Level=MAX(Level,30) WHERE PlayerID=?', (uid,))
                        db.executemany('INSERT OR REPLACE INTO Inventory(PlayerID,Slot,ID,Type,Opt,TimeLimit) VALUES(?,?,?,10,1,0)',
                                       ((uid, 9 + slot, item) for slot, item in enumerate((132, 139, 148, 161, 31, 32), 32)))
                    if args.player_interaction_input:
                        db.execute("""INSERT OR REPLACE INTO Inventory(PlayerID,Slot,ID,Type,Opt,TimeLimit)
                                      SELECT PlayerID,0,703,0,1,0 FROM Players WHERE FirstName='Bobby'""")
                        db.executemany('INSERT OR REPLACE INTO Inventory(PlayerID,Slot,ID,Type,Opt,TimeLimit) VALUES(?,?,?,0,1,0)',
                                       ((uid, 9 + slot, item) for slot, item in ((38, 706), (39, 781))))
                    if args.zipline or args.platforming:
                        db.execute('UPDATE Players SET Level=MAX(Level,6) WHERE PlayerID=?', (uid,))
                        # Weapon 22 is the accepted grenade. Slot 0 is equipped; type 0 is weapon.
                        db.execute('INSERT OR REPLACE INTO Inventory(PlayerID,Slot,ID,Type,Opt,TimeLimit) VALUES(?,0,22,0,1,0)', (uid,))
                with rank_provider(database) as env['FFONE_RACE_RANK_URL']:
                    width, height = (1024, 768) if barber_locale == 'en' else (1280, 720)
                    command = [str(args.player.resolve()), '--live-gameplay-smoke', '-screen-width', str(width),
                               '-screen-height', str(height), '-logFile', str(folder / 'player.log')]
                    if args.player_interaction_input:
                        command.extend(['--live-player-interaction-input', '-screen-fullscreen', '0'])
                    elif args.zipline:
                        command.extend(['--live-zipline-smoke', '-screen-fullscreen', '0'])
                    elif args.platforming:
                        command.extend(['--live-platforming-smoke', '-screen-fullscreen', '0'])
                    else:
                        command.insert(1, '-batchmode')
                    if args.automatic_revival:
                        command.append('--automatic-revival')
                    if args.personal_vehicles:
                        command.append('--live-personal-vehicles')
                    if args.nano_reward:
                        command.extend(['--live-nano-reward', '--ui-locale', 'ru'])
                    if args.corruption:
                        command.extend(['--live-corruption', '--ui-locale', 'ru'])
                    if args.mission_markers:
                        command.extend(['--live-mission-markers', '--ui-locale', 'ru'])
                    if args.radar:
                        command.extend(['--live-radar', '--ui-locale', 'ru'])
                    if args.holosuit:
                        command.extend(['--live-holosuit', '--ui-locale', 'ru'])
                    if args.escort:
                        command.extend(['--live-escort', '--ui-locale', 'ru'])
                    if barber_locale:
                        command.extend(['--live-barber', '--ui-locale', barber_locale])
                        if args.barber_faces:
                            command.append('--live-barber-faces')
                    run(command, cwd=ROOT, env=env, startupinfo=startup, timeout=600)
                result['player'] = json.loads((profile / 'result.json').read_text('utf-8'))
                result['passed'] = result['passed'] and result['player']['passed']
                if args.radar:
                    captures = [profile / f'radar-{phase}.png' for phase in ('before', 'marked', 'waiting', 'next', 'off')]
                    if not all(path.is_file() and path.stat().st_size for path in captures):
                        raise AssertionError('Incomplete Radar captures')
                    result['radar'] = [str(path) for path in captures]
                if barber_locale:
                    with sqlite3.connect(database) as db:
                        saved = db.execute(appearance, (uid,)).fetchone()
                        if args.barber_faces:
                            created = db.execute("SELECT FaceStyle,Gender,EyeColor FROM Players JOIN Appearances USING(PlayerID) "
                                                 "WHERE LastName='Facecheck' ORDER BY FaceStyle").fetchall()
                            if created != [(11, 1, 1), (12, 2, 1), (13, 1, 10), (14, 2, 10)]:
                                raise AssertionError(f'Unexpected face creation results: {created}')
                            result['createdFaces'] = created
                    if args.barber_faces:
                        # The gender switch also changes the face and hair. Only these and the eye variant cost Taros.
                        expected = (250, 25, barber_before[2], 10, 14, 2, *barber_before[6:])
                        if saved != expected:
                            raise AssertionError(f'Expected face 14 and eye 10 for 750 Taros, got {barber_before} -> {saved}')
                    elif not saved or saved[0] != 0 or saved[1] == barber_before[1] or saved[2:] != barber_before[2:]:
                        raise AssertionError(f'Expected exactly one saved haircut for 100 Taros, got {barber_before} -> {saved}')
                    result['barber'] = {'locale': barber_locale, 'taros': [barber_before[0], saved[0]],
                                        'hairStyle': [barber_before[1], saved[1]], 'faceStyle': [barber_before[4], saved[4]],
                                        'eyeColor': [barber_before[3], saved[3]]}
                if args.escort:
                    captures = [profile / f'escort-{phase}.png' for phase in ('group', 'arrived', 'reply')]
                    if not all(path.is_file() and path.stat().st_size for path in captures):
                        raise AssertionError('Missing Eduardo group or delivery captures')
                    result['escort'] = [str(path) for path in captures]
                if args.holosuit:
                    captures = [profile / f'vendor-hannah-{phase}.png' for phase in
                                ('empty', 'confirm', 'quick-sale', 'buyback', 'restored', 'stack')]
                    if not all(path.is_file() and path.stat().st_size for path in captures):
                        raise AssertionError('Missing Holosuit vendor captures')
                    result['holosuit'] = [str(path) for path in captures]
                if args.mission_markers:
                    captures = [profile / f'markers-{phase}.png' for phase in
                                ('501', '512', '502', 'services', 'journal', 'journal-current', 'zoom-in', 'zoom-out')]
                    if not all(path.is_file() and path.stat().st_size for path in captures):
                        raise AssertionError('Missing mission marker or service icon captures')
                    result['missionMarkers'] = [str(path) for path in captures]
                if args.corruption:
                    captures = [profile / f'corruption-{phase}{layer}.png'
                                for phase in ('ready', 'hit') for layer in ('', '-hud')]
                    captures.extend(profile / f'corruption-{phase}.png' for phase in ('recall', 'counter'))
                    if not all(path.is_file() and path.stat().st_size for path in captures):
                        raise AssertionError('Missing Corruption world or HUD captures')
                    result['corruption'] = {'npcType': 249, 'testWeight': 2_000_000,
                                            'captures': [str(path) for path in captures]}
                if args.nano_reward:
                    with sqlite3.connect(database) as db:
                        saved = db.execute('SELECT p.Nano1,p.Nano2,p.Nano3,n.Skill FROM Players p JOIN Nanos n '
                                           'ON p.PlayerID=n.PlayerID WHERE p.PlayerID=? AND n.ID=2', (uid,)).fetchone()
                    if saved != (1, 2, 0, 4):
                        raise AssertionError('Unexpected saved Nano slots or power: ' + str(saved))
                    result['savedNanoSlotsAndSkill'] = saved
                log = (folder / 'player.log').read_text('utf-8', errors='replace')
                result['playerExceptions'] = re.findall(r'^\w+(?:\.\w+)*Exception:.*$', log, re.MULTILINE)
                if result['playerExceptions']:
                    raise AssertionError('Unexpected C# exception in live player')
                result['playerAssemblySha256After'] = hashlib.sha256(assembly.read_bytes()).hexdigest()
                result['playerContentCatalogHashesAfter'] = player_content_hashes(player)
                if result['playerContentCatalogHashesAfter'] != result['playerContentCatalogHashes']:
                    raise AssertionError('Player Addressables content changed during gameplay acceptance.')
                if result['playerAssemblySha256After'] != result['playerAssemblySha256']:
                    raise AssertionError('Gameplay player assembly changed while acceptance was running.')
            if args.instances:
                plan_path = folder / 'instance-plan.json'
                matrix = instances.plan(SERVER / 'tabledata', plan_path)
                result['instancePlan'] = {k: v for k, v in matrix.items() if k != 'cases'}
                run(['dotnet', str(HARNESS), 'create-instances', str(login), str(folder / 'instance-create.json'), str(plan_path)], cwd=ROOT, timeout=600)
                time.sleep(.5)
                instances.seed(database, plan_path)
                run(['dotnet', str(HARNESS), 'exercise-instances', str(login), str(folder / 'instance-network.json'), str(plan_path)], cwd=ROOT, timeout=3600)
                result['instanceNetwork'] = json.loads((folder / 'instance-network.json').read_text('utf-8'))
                result['passed'] = result['passed'] and result['instanceNetwork']['passed']
                if args.player:
                    time.sleep(.5)
                    instances.seed(database, plan_path)
                    profile = folder / 'instance-profile'
                    profile.mkdir()
                    env = dict(os.environ, FFONE_DEV_SERVER='127.0.0.1:' + str(login), FFONE_DEV_PROFILES=str(profile), FFONE_INSTANCE_PLAN=str(plan_path))
                    run([str(args.player.resolve()), '-batchmode', '--live-instance-smoke', '-screen-width', '1280', '-screen-height', '720',
                         '-logFile', str(folder / 'instance-player.log')], cwd=ROOT, env=env, startupinfo=startup, timeout=3600)
                    result['instancePlayer'] = json.loads((profile / 'instances-result.json').read_text('utf-8'))
                    result['passed'] = result['passed'] and result['instancePlayer']['passed']
            server_log = (folder / 'server.log').read_text('utf-8', errors='replace')
            result['serverScriptErrors'] = [line for line in server_log.splitlines() if 'AI script error' in line]
            if result['serverScriptErrors']:
                raise AssertionError('AI script failure during the live gameplay cycle')
            sources = list((ROOT / 'Assets/Runtime/Network').glob('*.cs')) + [
                SERVER / 'src/scripting/entity.rs', SERVER / 'scripts/lib/behaviors.luau', SERVER / 'src/server/shard/item.rs',
                SERVER / 'src/item.rs', SERVER / 'src/economy.rs', SERVER / 'src/server/shard/email.rs',
                SERVER / 'src/server/shard/buddy.rs', SERVER / 'src/server/shard/group.rs', SERVER / 'src/server/shard/login.rs', SERVER / 'src/server/shard/transport.rs']
            sources += list((ROOT / 'Assets/Runtime/UI/Gameplay').glob('*.cs')) + [ROOT / ('Assets/Runtime/UI/' + name) for name in ('FrontendGameplay.cs', 'FrontendController.cs', 'FrontendWorldFlow.cs', 'FrontendTravel.cs')]
            sources += list((ROOT / 'Assets/Runtime/World').glob('*.cs'))
            sources += list((ROOT / 'Assets/Runtime/Characters/Humanoids').glob('*.cs'))
            sources += [ROOT / ('Tools/LiveGameplay/' + name) for name in ('Program.cs', 'Program.Slider.cs', 'Program.Vehicle.cs', 'Program.Recall.cs')]
            sources += [SERVER / 'src/chunk.rs', SERVER / 'src/entity/slider.rs', SERVER / 'src/server/shard/pc.rs']
            sources += [SERVER / 'src/server/shard/nano.rs', SERVER / 'src/server/shard/combat.rs', SERVER / 'src/entity/player.rs', SERVER / 'src/skills.rs']
            if args.nano_converter:
                sources += [SERVER / 'src' / name for name in ('nano.rs', 'net/packet.rs', 'database/sqlite.rs', 'server/login/login.rs')]
                sources.append(SERVER / 'tabledata/xdt.json')
            if args.corruption:
                sources.append(SERVER / 'src/corruption.rs')
            if args.radar:
                sources += [SERVER / 'src' / name for name in ('entity/npc.rs', 'entity/player/radar.rs', 'helpers.rs', 'tabledata.rs', 'net/packet.rs')]
            result['networkAndAiSourceHashes'] = {str(p.relative_to(ROOT.parent)): hashlib.sha256(p.read_bytes()).hexdigest() for p in sources}
        except Exception as error:
            result['passed'] = False
            result['error'] = str(error)
            raise
        finally:
            # Clients use acknowledged saved exit first; terminate only this runner's owned isolated process.
            if process.poll() is None:
                process.terminate()
                process.wait(timeout=20)
            result['serverStopped'] = process.poll() is not None
            if (folder / 'exercise.json').exists():
                result['exercise'] = json.loads((folder / 'exercise.json').read_text('utf-8'))
            if (folder / 'player-profile/result.json').exists():
                result['player'] = json.loads((folder / 'player-profile/result.json').read_text('utf-8'))
            (folder / 'result.json').write_text(json.dumps(result, indent=2), encoding='utf-8')
            args.result_path.resolve().write_text(json.dumps(result, indent=2), encoding='utf-8')
            print('Result:', folder / 'result.json', flush=True)


if __name__ == '__main__':
    main()
