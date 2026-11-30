#!/usr/bin/env python3
# SC Panel, serveur pour Linux (Star Citizen lancé via Wine / Proton / Lutris / LUG Helper).
# Même panneau, mêmes fichiers et même jeton que la version Windows (ScPanel.cs) ; seules
# l'envoi des touches et la recherche du jeu changent.
#
#   python3 sc-panel-linux.py              envoie vraiment les touches au jeu
#   python3 sc-panel-linux.py --dry-run    simulation : affiche les touches sans les envoyer
#   python3 sc-panel-linux.py --local      n'écoute que sur ce PC (tests)
#   python3 sc-panel-linux.py --game-log ".../StarCitizen/LIVE/Game.log"   si le jeu n'est pas trouvé
#
# Les touches passent par /dev/uinput : un clavier virtuel que le système voit comme un vrai,
# sous X11 comme sous Wayland. Aucune dépendance : uniquement la bibliothèque standard de Python 3.
# Accès à /dev/uinput : voir Autoriser-clavier.sh (une seule fois, avec sudo).

import argparse
import datetime
import fcntl
import glob
import json
import os
import re
import secrets
import shutil
import socket
import ssl
import struct
import subprocess
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from urllib.parse import parse_qs, urlsplit

ROOT = os.path.dirname(os.path.abspath(__file__))
PERSO = os.path.join(ROOT, 'perso')
CHANNELS = ['LIVE', 'PTU', 'EPTU', 'HOTFIX', 'TECH-PREVIEW']

# --- Console -------------------------------------------------------------------
COLOR = sys.stdout.isatty()


def rgb(r, g, b):
    return '\033[38;2;%d;%d;%dm' % (r, g, b) if COLOR else ''


RESET = '\033[0m' if COLOR else ''
CYAN, DIM, AMBER, RED, GREEN = rgb(60, 200, 245), rgb(110, 130, 145), rgb(245, 181, 60), rgb(242, 86, 75), rgb(61, 220, 132)
LOG_LOCK = threading.Lock()


def log(msg):
    stamp = time.strftime('%H:%M:%S')
    prefix = '[simulation] ' if DRY_RUN else ''
    color = RED if msg.startswith('ECHEC') else AMBER if msg.startswith('tout relache') else CYAN if msg.startswith(('appui', 'relache')) else DIM
    with LOG_LOCK:
        print('%s%s%s │ %s%s%s%s' % (DIM, stamp, RESET, color, prefix, msg, RESET), flush=True)


# --- Clavier virtuel (uinput) ------------------------------------------------------
# Codes Linux : pour les touches de base, ce sont les scancodes PC du jeu 1 (ceux de ScPanel.cs).
KEYS = {}
for row, start in (('qwertyuiop', 0x10), ('asdfghjkl', 0x1E), ('zxcvbnm', 0x2C)):
    for i, ch in enumerate(row):
        KEYS[ch] = start + i
for i in range(1, 10):
    KEYS[str(i)] = 0x01 + i
KEYS['0'] = 0x0B
for i in range(1, 11):
    KEYS['f%d' % i] = 0x3A + i
KEYS.update({'f11': 87, 'f12': 88})
KEYS.update({
    'esc': 1, 'minus': 12, 'equals': 13, 'backspace': 14, 'tab': 15, 'lbracket': 26, 'rbracket': 27,
    'enter': 28, 'lctrl': 29, 'semicolon': 39, 'apostrophe': 40, 'grave': 41, 'lshift': 42,
    'backslash': 43, 'comma': 51, 'period': 52, 'slash': 53, 'rshift': 54, 'npmultiply': 55,
    'lalt': 56, 'space': 57, 'capslock': 58, 'np7': 71, 'np8': 72, 'np9': 73, 'npminus': 74,
    'np4': 75, 'np5': 76, 'np6': 77, 'npplus': 78, 'np1': 79, 'np2': 80, 'np3': 81, 'np0': 82,
    'npperiod': 83, 'scrolllock': 70, 'npequals': 117,
    # Touches « étendues » : codes Linux propres (KEY_RIGHTCTRL, KEY_HOME...).
    'npenter': 96, 'rctrl': 97, 'npdivide': 98, 'printscreen': 99, 'ralt': 100, 'home': 102,
    'up': 103, 'pgup': 104, 'left': 105, 'right': 106, 'end': 107, 'down': 108, 'pgdn': 109,
    'insert': 110, 'delete': 111,
})
MOUSE = {'mouse1': 0x110, 'mouse2': 0x111, 'mouse3': 0x112}  # BTN_LEFT, BTN_RIGHT, BTN_MIDDLE

UI_SET_EVBIT, UI_SET_KEYBIT, UI_SET_RELBIT = 0x40045564, 0x40045565, 0x40045566
UI_DEV_SETUP, UI_DEV_CREATE, UI_DEV_DESTROY = 0x405C5503, 0x5501, 0x5502
EV_SYN, EV_KEY, EV_REL = 0, 1, 2


class VirtualDevice:
    def __init__(self, name, codes, pointer=False):
        self.fd = os.open('/dev/uinput', os.O_WRONLY | os.O_NONBLOCK)
        fcntl.ioctl(self.fd, UI_SET_EVBIT, EV_KEY)
        for c in codes:
            fcntl.ioctl(self.fd, UI_SET_KEYBIT, c)
        if pointer:  # sans axes, le système ne le reconnaît pas comme souris
            fcntl.ioctl(self.fd, UI_SET_EVBIT, EV_REL)
            fcntl.ioctl(self.fd, UI_SET_RELBIT, 0)
            fcntl.ioctl(self.fd, UI_SET_RELBIT, 1)
        setup = struct.pack('HHHH80sI', 0x03, 0x1209, 0x5C50 + (1 if pointer else 0), 1, name.encode()[:79], 0)
        fcntl.ioctl(self.fd, UI_DEV_SETUP, setup)
        fcntl.ioctl(self.fd, UI_DEV_CREATE)

    def emit(self, etype, code, value):
        t = time.time()
        os.write(self.fd, struct.pack('llHHi', int(t), int((t % 1) * 1e6), etype, code, value))

    def key(self, code, down):
        self.emit(EV_KEY, code, 1 if down else 0)
        self.emit(EV_SYN, 0, 0)

    def close(self):
        try:
            fcntl.ioctl(self.fd, UI_DEV_DESTROY)
            os.close(self.fd)
        except OSError:
            pass


KEYBOARD = POINTER = None


def send_key(name, down):
    if DRY_RUN:
        log('  touche %s %s' % (name, 'enfoncee' if down else 'relachee'))
        return
    try:
        if name in MOUSE:
            POINTER.key(MOUSE[name], down)
        else:
            KEYBOARD.key(KEYS[name], down)
    except OSError as e:
        log('ECHEC envoi de %s (%s)' % (name, e))


# --- État des touches (même logique que ScPanel.cs) ---------------------------------------
GATE = threading.Lock()
HELD = {}       # touche -> nombre de boutons qui la tiennent
DOWN_AT = {}    # combinaison -> instant de l'appui
LAST_SEEN = time.monotonic()
MIN_HOLD_MS = 40
WATCHDOG_MS = 3000
LAYER_LEAD_MS, LAYER_TAIL_MS = 150, 100


def is_layer(keys, i):
    # F4 ou Z ne servent de couche (caméra) que devant une autre touche.
    return i < len(keys) - 1 and keys[i] in ('f4', 'z')


def parse_combo(combo):
    keys = [k.strip() for k in combo.lower().split('+') if k.strip()]
    if not keys:
        return None, 'combinaison vide'
    for k in keys:
        if k not in KEYS and k not in MOUSE:
            return None, 'touche inconnue : ' + k
    return keys, None


def down(combo, keys, lead_ms=LAYER_LEAD_MS):
    for i, k in enumerate(keys):
        with GATE:
            n = HELD.get(k, 0)
            pressed = n == 0
            if pressed:
                send_key(k, True)
            HELD[k] = n + 1
        if pressed and is_layer(keys, i):
            time.sleep(lead_ms / 1000)
    with GATE:
        DOWN_AT[combo] = time.monotonic()
    log('appui    ' + combo)


def up(combo, keys, tail_ms=LAYER_TAIL_MS):
    wait = 0
    with GATE:
        t0 = DOWN_AT.pop(combo, None)
        if t0 is not None:
            wait = MIN_HOLD_MS - (time.monotonic() - t0) * 1000
    if wait > 0:
        time.sleep(wait / 1000)
    for i in range(len(keys) - 1, -1, -1):
        k = keys[i]
        if is_layer(keys, i):
            with GATE:
                last = HELD.get(k, 0) <= 1
            if last:
                time.sleep(tail_ms / 1000)
        with GATE:
            n = HELD.get(k)
            if n is None:
                continue
            if n <= 1:
                send_key(k, False)
                del HELD[k]
            else:
                HELD[k] = n - 1
    log('relache  ' + combo)


def release_all(reason):
    with GATE:
        count = len(HELD)
        for k in list(HELD):
            send_key(k, False)
        HELD.clear()
        DOWN_AT.clear()
    if count:
        log('tout relache (%s)' % reason)


def watchdog():
    while True:
        time.sleep(0.5)
        with GATE:
            stale = bool(HELD) and (time.monotonic() - LAST_SEEN) * 1000 > WATCHDOG_MS
        if stale:
            release_all('plus de nouvelles de la tablette')


# --- Suivi du Game.log ----------------------------------------------------------------
STATE_LOCK = threading.Lock()
S = {}
LOG_CANDIDATES = []
LOG_PATH = None

TIME_RX = re.compile(r'^<(\d{4}-\d\d-\d\dT[\d:.]+)Z>')
NOTICE_RX = re.compile(r'Added notification "([^"]*)')
CHANNEL_RX = re.compile(r"(rejoint|quitt\S*|joined|left)\s+(?:canal|channel)\s+'(.+?) : (.+)'", re.I)
LOCATION_RX = re.compile(r'requested inventory for Location\[([^\]]+)\]')
JURISDICTION_RX = re.compile(r'(?:juridiction de|Entered) (.+?)(?: Jurisdiction)?$', re.I)
TAG_RX = re.compile(r'<[^>]+>')
REWARD_RX = re.compile(r'(\d[\d\s.,]*)\s*aUEC', re.I)
SHOP_RX = re.compile(r'shopName\[([^\]]*)\].*?client_price\[([\d.]+)\]')
QUANTUM_RX = re.compile(r'\|\s*([A-Za-z0-9_]+?)_\d+\[\d+\]\|CSCItemNavigation::OnQuantumDriveArrived')
VERSION_RX = re.compile(r'"Version"\s*:\s*"([^"]+)"')
MAX_EVENTS = 40


def reset_state():
    with STATE_LOCK:
        S.update(location=None, locationAt=0, jurisdiction=None, jurisdictionAt=0, armistice=None, armisticeAt=0,
                 monitored=None, notice=None, noticeAt=0, onBoard=None, ship=None, shipOwner=None, shipAt=0,
                 pilotSeatLeftAt=0, events=[], sessionStart=0, missions=0, quantum=0, injuries=0, earned=0, spent=0)


reset_state()
S.update(channel=None, gameVersion=None)


def add_event(at, kind, text):
    S['events'].append({'at': at, 'kind': kind, 'text': text})
    del S['events'][:-MAX_EVENTS]


def parse_amount(s):
    digits = ''
    for ch in s:
        if ch in '.,':
            break
        if ch.isdigit():
            digits += ch
    return int(digits) if digits else 0


def fr_number(n):
    return '{:,}'.format(n).replace(',', ' ')


def notice_kind(low):
    if (low.startswith(('nouvelle mission', 'mission terminée', 'objectif terminé', 'contrat partagé', 'contract accepted',
                        'mission disponible', 'objectif clos', 'mission complete', 'new mission')) or 'échou' in low):
        return 'mission'
    if 'auec' in low or low.startswith('transaction valid'):
        return 'argent'
    if ('membre' in low or "chef d'équipe" in low or low.startswith('groupe') or ' groupe' in low or 'expulsé' in low
            or low.startswith('vous avez créé') or 'party' in low):
        return 'groupe'
    if low.startswith('blessure') or "services d'urgence" in low or low.startswith('lit médicalisé') or 'injury' in low:
        return 'sante'
    if 'voyage quanti' in low or 'voyage quantum' in low or 'quantum travel' in low:
        return 'quantique'
    if 'propriété privée' in low or 'zone réglementée' in low or 'restricted area' in low:
        return 'zone'
    return None


def ship_key(ship):
    words = (ship or '').strip().split(' ')
    return '_' + '_'.join(words[1:]).lower() if len(words) >= 2 else None


def parse_line(line):
    is_notice = 'Added notification' in line
    seat_left = 'ClearDriver' in line
    shop = 'SendShopBuyRequest' in line
    quantum = 'OnQuantumDriveArrived' in line
    started = 'Log started on' in line
    if not (is_notice or seat_left or shop or quantum or started or 'requested inventory' in line):
        return
    at = 0
    tm = TIME_RX.match(line)
    if tm:
        try:
            dt = datetime.datetime.fromisoformat(tm.group(1)[:26]).replace(tzinfo=datetime.timezone.utc)
            at = int(dt.timestamp() * 1000)
        except ValueError:
            pass
    with STATE_LOCK:
        if seat_left:
            S['pilotSeatLeftAt'] = at
            return
        if started:
            S['sessionStart'] = at
            return
        if shop:
            m = SHOP_RX.search(line)
            if m:
                price = parse_amount(m.group(2))
                S['spent'] += price
                add_event(at, 'achat', 'Achat : %s aUEC' % fr_number(price))
            return
        if quantum:
            m = QUANTUM_RX.search(line)
            key = ship_key(S['ship']) if S['onBoard'] else None
            if m and key and (key + '_') in ('_' + m.group(1).lower() + '_'):
                S['quantum'] += 1
                add_event(at, 'quantique', 'Arrivée en quantique')
            return
        m = LOCATION_RX.search(line)
        if m:
            S['location'], S['locationAt'] = m.group(1), at
            return
        m = NOTICE_RX.search(line)
        if not m:
            return
        text = TAG_RX.sub('', m.group(1)).strip().rstrip(':').strip()
        if not text:
            return
        S['notice'], S['noticeAt'] = text, at
        low = text.lower()
        kind = notice_kind(low)
        if kind:
            add_event(at, kind, text)
            if low.startswith(('mission terminée', 'mission complete')):
                S['missions'] += 1
            if low.startswith('blessure') or 'injury' in low:
                S['injuries'] += 1
            if kind == 'argent':
                r = REWARD_RX.search(text)
                if r:
                    S['earned'] += parse_amount(r.group(1))
        c = CHANNEL_RX.search(text)
        if c:
            joined = c.group(1).lower() in ('rejoint', 'joined')
            if joined or S['ship'] is None or S['ship'] == c.group(2):
                S['ship'], S['shipOwner'], S['onBoard'], S['shipAt'] = c.group(2), c.group(3), joined, at
            return
        leaving = low.startswith(('départ', 'sortie')) or 'leaving' in low or 'exit' in low
        if 'armistice' in low:
            S['armistice'], S['armisticeAt'] = not leaving, at
        elif 'surveill' in low or 'monitored' in low:
            S['monitored'] = not leaving
        elif 'juridiction' in low or 'jurisdiction' in low:
            j = JURISDICTION_RX.search(text)
            if j:
                S['jurisdiction'], S['jurisdictionAt'] = j.group(1), at


def pick_log():
    best, newest = None, -1
    for c in LOG_CANDIDATES:
        try:
            t = os.path.getmtime(c)
        except OSError:
            continue
        if t > newest:
            best, newest = c, t
    return best or (LOG_CANDIDATES[0] if LOG_CANDIDATES else None)


def set_channel(path):
    folder = os.path.dirname(path)
    version = None
    try:
        with open(os.path.join(folder, 'build_manifest.id'), encoding='utf-8', errors='replace') as f:
            m = VERSION_RX.search(f.read())
            version = m.group(1) if m else None
    except OSError:
        pass
    with STATE_LOCK:
        S['channel'], S['gameVersion'] = os.path.basename(folder).upper(), version


def follow_log():
    global LOG_PATH
    pos, tick = 0, 0
    set_channel(LOG_PATH)
    while True:
        tick += 1
        if tick % 4 == 0 and len(LOG_CANDIDATES) > 1:
            nxt = pick_log()
            if nxt and nxt != LOG_PATH:
                LOG_PATH, pos = nxt, 0
                reset_state()
                set_channel(nxt)
                log('canal du jeu : %s %s (%s)' % (S['channel'], S['gameVersion'] or '', nxt))
        try:
            with open(LOG_PATH, 'rb') as f:
                size = os.fstat(f.fileno()).st_size
                if size < pos:  # le jeu a été relancé et a recréé son journal
                    pos = 0
                    reset_state()
                if size > pos:
                    f.seek(pos)
                    data = f.read(size - pos)
                    end = data.rfind(b'\n')
                    if end >= 0:
                        for line in data[:end].decode('utf-8', 'replace').split('\n'):
                            parse_line(line.rstrip('\r'))
                        pos += end + 1
        except OSError:
            pass
        time.sleep(0.5)


def state_json():
    with STATE_LOCK:
        d = {
            'log': LOG_PATH is not None, 'channel': S['channel'], 'gameVersion': S['gameVersion'],
            'location': S['location'], 'locationAt': S['locationAt'],
            'jurisdiction': S['jurisdiction'], 'jurisdictionAt': S['jurisdictionAt'],
            'armistice': S['armistice'], 'armisticeAt': S['armisticeAt'], 'monitored': S['monitored'],
            'notice': S['notice'], 'noticeAt': S['noticeAt'], 'onBoard': S['onBoard'],
            'ship': S['ship'], 'shipOwner': S['shipOwner'], 'shipAt': S['shipAt'], 'pilotSeatLeftAt': S['pilotSeatLeftAt'],
            'events': list(S['events']),
            'stats': {k: S[k] for k in ('sessionStart', 'missions', 'quantum', 'injuries', 'earned', 'spent')},
            'now': int(time.time() * 1000),
        }
    return json.dumps(d, ensure_ascii=False)


# --- Recherche du jeu (préfixes Wine courants) ----------------------------------------------
SC_DIR = os.path.join('drive_c', 'Program Files', 'Roberts Space Industries', 'StarCitizen')
PREFIX_PATTERNS = [
    '~/Games/*', '~/Games/*/*', '~/.wine', '~/*',
    '~/.local/share/Steam/steamapps/compatdata/*/pfx', '~/.steam/steam/steamapps/compatdata/*/pfx',
    '~/.var/app/net.lutris.Lutris/data/lutris/prefixes/*', '/mnt/*/Games/*', '/run/media/*/*/Games/*',
]


def find_game_logs():
    found = []
    for pattern in PREFIX_PATTERNS:
        for prefix in glob.glob(os.path.expanduser(pattern)):
            base = os.path.join(prefix, SC_DIR)
            for ch in CHANNELS:
                folder = os.path.join(base, ch)
                if os.path.isfile(os.path.join(folder, 'Data.p4k')):
                    p = os.path.realpath(os.path.join(folder, 'Game.log'))
                    if p not in found:
                        found.append(p)
    return found


# --- Fichiers servis ---------------------------------------------------------------------
def shortcuts_file():
    with STATE_LOCK:
        ch = S['channel']
    if ch:
        own = os.path.join(ROOT, 'raccourcis-jeu-%s.json' % ch)
        if os.path.isfile(own):
            return own
    return os.path.join(ROOT, 'raccourcis-jeu.json')


def user_actionmaps():
    if not LOG_PATH:
        return None
    real = os.path.join(os.path.dirname(LOG_PATH), 'user', 'client', '0', 'Profiles', 'default', 'actionmaps.xml')
    if not DRY_RUN:
        return real
    copy = os.path.join(PERSO, 'actionmaps-simulation.xml')
    if not os.path.exists(copy) and os.path.exists(real):
        shutil.copyfile(real, copy)
    return copy


def game_running():
    for cmd in glob.glob('/proc/[0-9]*/cmdline'):
        try:
            with open(cmd, 'rb') as f:
                if b'starcitizen.exe' in f.read().lower():
                    return True
        except OSError:
            pass
    return False


BACKUP_DIR = os.path.join(PERSO, 'sauvegardes')


# --- HTTP -------------------------------------------------------------------------------
class Handler(BaseHTTPRequestHandler):
    protocol_version = 'HTTP/1.1'
    server_version = 'SCPanel'

    def log_message(self, *args):
        pass

    def reply(self, code, body, ctype='text/plain; charset=utf-8'):
        data = body if isinstance(body, bytes) else body.encode('utf-8')
        self.send_response(code)
        self.send_header('Content-Type', ctype)
        self.send_header('Content-Length', str(len(data)))
        self.send_header('Cache-Control', 'no-store')
        self.end_headers()
        self.wfile.write(data)

    def send_file(self, path, ctype):
        if not path or not os.path.isfile(path):
            return self.reply(404, 'absent')
        try:
            with open(path, 'rb') as f:
                self.reply(200, f.read(), ctype)
        except OSError as e:
            self.reply(500, 'illisible : %s' % e)

    def do_GET(self):
        path = urlsplit(self.path).path
        files = {
            '/': (os.path.join(ROOT, 'panel.html'), 'text/html; charset=utf-8'),
            '/index.html': (os.path.join(ROOT, 'panel.html'), 'text/html; charset=utf-8'),
            '/layout.json': (os.path.join(ROOT, 'layout.json'), 'application/json; charset=utf-8'),
            '/perso-layout.json': (os.path.join(PERSO, 'layout.json'), 'application/json; charset=utf-8'),
            '/version.txt': (os.path.join(ROOT, 'version.txt'), 'text/plain; charset=utf-8'),
        }
        if path in files:
            return self.send_file(*files[path])
        if path == '/raccourcis-jeu.json':
            return self.send_file(shortcuts_file(), 'application/json; charset=utf-8')
        if path == '/actionmaps.xml':
            return self.send_file(user_actionmaps(), 'application/xml; charset=utf-8')
        self.reply(404, 'introuvable')

    def do_POST(self):
        global LAST_SEEN
        parts = urlsplit(self.path)
        length = int(self.headers.get('Content-Length') or 0)
        if length > 2 * 1024 * 1024:
            return self.reply(413, 'trop gros')
        body = self.rfile.read(length) if length else b''
        q = {k: v[0] for k, v in parse_qs(parts.query).items()}
        path = parts.path
        if not path.startswith('/api/'):
            return self.reply(405, 'methode non autorisee')
        if q.get('t') != TOKEN:
            return self.reply(403, 'jeton invalide')
        with GATE:
            LAST_SEEN = time.monotonic()
        if path == '/api/beat':
            return self.reply(200, 'ok')
        if path == '/api/state':
            return self.reply(200, state_json(), 'application/json; charset=utf-8')
        if path == '/api/release':
            release_all('demande de la tablette')
            return self.reply(200, 'ok')
        if path == '/api/binds/write':
            return self.write_binds(q, body)
        if path == '/api/binds/restore':
            return self.restore_binds()
        if path != '/api/key':
            return self.reply(404, 'introuvable')
        keys, error = parse_combo(q.get('k', ''))
        if keys is None:
            return self.reply(400, error)
        combo = '+'.join(keys)
        action = q.get('a')

        def ms(name, fallback, high):
            try:
                return max(0, min(int(q[name]), high))
            except (KeyError, ValueError):
                return fallback

        if action == 'down':
            down(combo, keys)
        elif action == 'up':
            up(combo, keys)
        elif action == 'press':
            hold = max(MIN_HOLD_MS, ms('ms', 500, 10000))
            lead, tail = ms('lead', LAYER_LEAD_MS, 3000), ms('tail', LAYER_TAIL_MS, 1000)

            def run():
                down(combo, keys, lead)
                time.sleep(hold / 1000)
                up(combo, keys, tail)
            threading.Thread(target=run, daemon=True).start()
        elif action == 'double':
            def run2():
                down(combo, keys)
                up(combo, keys)
                time.sleep(0.08)
                down(combo, keys)
                up(combo, keys)
            threading.Thread(target=run2, daemon=True).start()
        else:
            return self.reply(400, 'action inconnue')
        self.reply(200, 'ok')

    def write_binds(self, q, body):
        target = user_actionmaps()
        if not target:
            return self.reply(404, 'Game.log introuvable : dossier du jeu inconnu')
        if game_running():
            return self.reply(409, 'Star Citizen est lance : ferme le jeu, puis recommence (il reecrit ce fichier en quittant)')
        text = body.decode('utf-8', 'replace')
        if '<ActionMaps' not in text or '</ActionMaps>' not in text:
            return self.reply(400, 'contenu invalide')
        try:
            backup = None
            if os.path.exists(target):
                if 'taille' in q and q['taille'].isdigit() and os.path.getsize(target) != int(q['taille']):
                    return self.reply(409, "actionmaps.xml a change depuis l'apercu : recharge la page et recommence")
                os.makedirs(BACKUP_DIR, exist_ok=True)
                backup = os.path.join(BACKUP_DIR, 'actionmaps-%s.xml' % time.strftime('%Y%m%d-%H%M%S'))
                shutil.copyfile(target, backup)
                for old in sorted(glob.glob(os.path.join(BACKUP_DIR, 'actionmaps-*.xml')), reverse=True)[20:]:
                    os.remove(old)
            else:
                os.makedirs(os.path.dirname(target), exist_ok=True)
            tmp = target + '.sc-panel.tmp'
            with open(tmp, 'wb') as f:
                f.write(text.encode('utf-8'))
            os.replace(tmp, target)
            log('raccourcis ecrits dans actionmaps.xml' + (' (sauvegarde %s)' % os.path.basename(backup) if backup else ''))
            self.reply(200, json.dumps({'ok': True, 'sauvegarde': os.path.basename(backup) if backup else None}),
                       'application/json; charset=utf-8')
        except OSError as e:
            self.reply(500, 'ecriture impossible : %s' % e)

    def restore_binds(self):
        target = user_actionmaps()
        if not target:
            return self.reply(404, 'Game.log introuvable : dossier du jeu inconnu')
        if game_running():
            return self.reply(409, 'Star Citizen est lance : ferme le jeu, puis recommence')
        backups = sorted(glob.glob(os.path.join(BACKUP_DIR, 'actionmaps-*.xml')), reverse=True)
        if not backups:
            return self.reply(404, 'aucune sauvegarde')
        try:
            shutil.copyfile(backups[0], target)
            log('actionmaps.xml restaure depuis ' + os.path.basename(backups[0]))
            self.reply(200, json.dumps({'ok': True, 'sauvegarde': os.path.basename(backups[0])}), 'application/json; charset=utf-8')
        except OSError as e:
            self.reply(500, 'restauration impossible : %s' % e)


class Server(ThreadingHTTPServer):
    daemon_threads = True

    def handle_error(self, request, client_address):
        # Tablette qui coupe la connexion (veille, Wi-Fi) : rien d'anormal, on ne l'affiche pas.
        if not isinstance(sys.exc_info()[1], (ConnectionError, ssl.SSLError, TimeoutError)):
            super().handle_error(request, client_address)


def local_ips():
    ips = set()
    try:
        out = subprocess.run(['hostname', '-I'], capture_output=True, text=True, timeout=2).stdout
        ips.update(ip for ip in out.split() if re.match(r'^\d+\.\d+\.\d+\.\d+$', ip))
    except (OSError, subprocess.SubprocessError):
        pass
    try:
        s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
        s.connect(('10.255.255.255', 1))  # aucun paquet envoyé : sert à connaître l'adresse locale
        ips.add(s.getsockname()[0])
        s.close()
    except OSError:
        pass
    return sorted(ip for ip in ips if not ip.startswith(('127.', '169.254.')))


def make_cert():
    # Certificat autosigné pour l'adresse HTTPS (le navigateur n'autorise le maintien de l'écran qu'en HTTPS).
    cert, key = os.path.join(PERSO, 'cert.pem'), os.path.join(PERSO, 'key.pem')
    if os.path.exists(cert) and os.path.exists(key):
        return cert, key
    if not shutil.which('openssl'):
        return None
    try:
        subprocess.run(['openssl', 'req', '-x509', '-newkey', 'rsa:2048', '-nodes', '-keyout', key, '-out', cert,
                        '-days', '3650', '-subj', '/CN=SC Panel'], check=True, capture_output=True, timeout=30)
        return cert, key
    except (OSError, subprocess.SubprocessError):
        return None


UINPUT_HELP = """
  Impossible d'ouvrir /dev/uinput : le panneau ne peut pas envoyer de touches.
  A faire une seule fois :   sh Autoriser-clavier.sh   (demande le mot de passe sudo),
  puis ferme ta session et reconnecte-toi. Ou teste sans touches :  sh Lancer.sh --dry-run
"""


def main():
    global DRY_RUN, TOKEN, LOG_CANDIDATES, LOG_PATH, KEYBOARD, POINTER
    ap = argparse.ArgumentParser(description='Serveur SC Panel pour Linux')
    ap.add_argument('--port', type=int, default=8765)
    ap.add_argument('--dry-run', action='store_true', help='simulation : aucune touche envoyee')
    ap.add_argument('--local', action='store_true', help="n'ecoute que sur ce PC")
    ap.add_argument('--game-log', action='append', default=[], help='chemin du Game.log (plusieurs possibles)')
    args = ap.parse_args()
    DRY_RUN = args.dry_run
    sys.stdout.reconfigure(line_buffering=True)

    os.makedirs(PERSO, exist_ok=True)
    token_file = os.path.join(PERSO, 'token.txt')
    if os.path.exists(token_file):
        with open(token_file, encoding='ascii', errors='ignore') as f:
            TOKEN = f.read().strip()
    else:
        TOKEN = secrets.token_hex(4)
        with open(token_file, 'w', encoding='ascii') as f:
            f.write(TOKEN + '\n')
    try:
        with open(os.path.join(ROOT, 'version.txt'), encoding='utf-8') as f:
            version = f.read().strip()
    except OSError:
        version = '?'

    if not DRY_RUN:
        try:
            KEYBOARD = VirtualDevice('SC Panel clavier', sorted(set(KEYS.values())))
            POINTER = VirtualDevice('SC Panel souris', sorted(MOUSE.values()), pointer=True)
            time.sleep(0.3)  # le temps que le système branche les deux périphériques virtuels
        except OSError:
            print(AMBER + UINPUT_HELP + RESET)
            sys.exit(1)

    env_logs = [p for p in os.environ.get('SC_PANEL_GAME_LOG', '').split(':') if p]
    LOG_CANDIDATES = [os.path.realpath(p) for p in (args.game_log or env_logs)] or find_game_logs()
    LOG_PATH = pick_log()
    if LOG_PATH:
        threading.Thread(target=follow_log, daemon=True).start()
    threading.Thread(target=watchdog, daemon=True).start()

    host = '127.0.0.1' if args.local else '0.0.0.0'
    servers = [Server((host, args.port), Handler)]
    https_error = None
    pair = make_cert()
    if pair:
        try:
            ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
            ctx.load_cert_chain(*pair)
            secure = Server((host, args.port + 1), Handler)
            secure.socket = ctx.wrap_socket(secure.socket, server_side=True)
            servers.append(secure)
        except (OSError, ssl.SSLError) as e:
            https_error = str(e)
    else:
        https_error = 'openssl absent'
    for srv in servers:
        srv.daemon_threads = True
        threading.Thread(target=srv.serve_forever, daemon=True).start()

    ips = ['127.0.0.1'] if args.local else local_ips() or ['127.0.0.1']
    print()
    print('  %sSC PANEL%s %s · serveur Linux' % (CYAN, RESET, version))
    if DRY_RUN:
        print('  %sMODE SIMULATION : aucune touche ne sera envoyee.%s' % (AMBER, RESET))
    if LOG_CANDIDATES:
        names = ', '.join(os.path.basename(os.path.dirname(p)) for p in LOG_CANDIDATES)
        print('  Journal du jeu : %s' % (names + ' (suit le plus recent)' if len(LOG_CANDIDATES) > 1 else LOG_CANDIDATES[0]))
    else:
        print('  %sJournal du jeu introuvable : bandeau d\'infos indisponible (voir --game-log).%s' % (AMBER, RESET))
    print('  Ouvre une de ces adresses sur la tablette (meme reseau) :')
    for ip in ips:
        print('    %shttp://%s:%d/?t=%s%s' % (GREEN, ip, args.port, TOKEN, RESET))
    if len(servers) > 1:
        print('  Pour garder l\'ecran allume (accepte l\'avertissement de certificat) :')
        for ip in ips:
            print('    https://%s:%d/?t=%s' % (ip, args.port + 1, TOKEN))
    else:
        print('  %sAdresse HTTPS indisponible (%s) : l\'ecran de la tablette pourra se mettre en veille.%s' % (DIM, https_error, RESET))
    print('  Ctrl+C pour arreter.\n')
    try:
        while True:
            time.sleep(3600)
    except KeyboardInterrupt:
        pass
    finally:
        release_all('arret du serveur')
        for dev in (KEYBOARD, POINTER):
            if dev:
                dev.close()


DRY_RUN = False
TOKEN = ''

if __name__ == '__main__':
    main()
