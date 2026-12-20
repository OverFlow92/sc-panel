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


def boot_sequence(checks):
    """Démarrage façon diagnostic de vaisseau (~1,3 s), comme sur Windows. Seulement dans un vrai terminal ;
    SC_PANEL_NO_ANIM=1 la désactive."""
    if not COLOR or os.environ.get('SC_PANEL_NO_ANIM'):
        return
    out = sys.stdout
    try:
        out.write('\033[?25l\n  %sSC PANEL%s  %s· diagnostic%s\n\n' % (CYAN, RESET, DIM, RESET))
        out.flush()
        for label, value, color in checks:
            out.write('    %-18s' % label); out.flush(); time.sleep(.02)
            out.write('%s%s %s' % (DIM, '·' * 16, RESET)); out.flush(); time.sleep(.035)
            out.write('%s%s%s\n' % (color, value, RESET)); out.flush()
        out.write('\n    %s%s%s\r    %s' % (DIM, ' '.join(['■'] * 24), RESET, CYAN))
        for _ in range(24):
            out.write('■ '); out.flush(); time.sleep(.015)
        out.write(RESET + '\n\n')
        for _ in range(2):
            out.write('\r    %sSYSTEMES EN LIGNE%s' % (CYAN, RESET)); out.flush(); time.sleep(.16)
            out.write('\r    ' + ' ' * 17); out.flush(); time.sleep(.09)
        out.write('\r    %sSYSTEMES EN LIGNE%s\n' % (CYAN, RESET)); out.flush(); time.sleep(.3)
    except (OSError, ValueError):
        pass
    finally:
        out.write('\033[?25h'); out.flush()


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
            fcntl.ioctl(self.fd, UI_SET_RELBIT, 8)  # REL_WHEEL : curseurs « molette » du panneau
        setup = struct.pack('HHHH80sI', 0x03, 0x1209, 0x5C50 + (1 if pointer else 0), 1, name.encode()[:79], 0)
        fcntl.ioctl(self.fd, UI_DEV_SETUP, setup)
        fcntl.ioctl(self.fd, UI_DEV_CREATE)

    def emit(self, etype, code, value):
        t = time.time()
        os.write(self.fd, struct.pack('llHHi', int(t), int((t % 1) * 1e6), etype, code, value))

    def key(self, code, down):
        self.emit(EV_KEY, code, 1 if down else 0)
        self.emit(EV_SYN, 0, 0)

    def wheel(self, notches):
        self.emit(EV_REL, 8, notches)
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
CHANNEL_RX = re.compile(r"(rejoint|quitt\S*|joined|left)\s+(?:the\s+|le\s+)?(?:canal|channel)\s+'(.+?) : (.+)'", re.I)
LOCATION_RX = re.compile(r'requested inventory for Location\[([^\]]+)\]')
JURISDICTION_RX = re.compile(r'(?:juridiction de|Entered) (.+?)(?: Jurisdiction)?$', re.I)
TAG_RX = re.compile(r'<[^>]+>')
REWARD_RX = re.compile(r'(\d[\d\s.,]*)\s*aUEC', re.I)
SHOP_RX = re.compile(r'shopName\[([^\]]*)\].*?client_price\[([\d.]+)\]')
QUANTUM_RX = re.compile(r'\|\s*([A-Za-z0-9_]+?)_\d+\[\d+\]\|CSCItemNavigation::OnQuantumDriveArrived')
VERSION_RX = re.compile(r'"Version"\s*:\s*"([^"]+)"')
MAX_EVENTS = 200


def reset_state():
    with STATE_LOCK:
        S.update(location=None, locationAt=0, jurisdiction=None, jurisdictionAt=0, armistice=None, armisticeAt=0,
                 monitored=None, notice=None, noticeAt=0, onBoard=None, ship=None, shipOwner=None, shipAt=0,
                 pilotSeatLeftAt=0, events=[], sessionStart=0, prompt=None, missions=0, quantum=0, injuries=0, earned=0, spent=0)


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
    if (any(x in low for x in ('party', 'friend', 'membre', 'member joined', 'member left', "chef d'équipe", ' groupe', 'expulsé', ' ami'))
            or low.startswith(('groupe', 'vous avez créé'))):
        return 'groupe'
    if (low.startswith(('nouvelle mission', 'nouvel objectif', 'mission ', 'objectif ', 'contrat ', 'new mission', 'new objective',
                        'objective ', 'contract ')) or 'échou' in low):
        return 'mission'
    if 'auec' in low or low.startswith('transaction '):
        return 'argent'
    if (low.startswith(('blessure', 'lit médicalisé'))
            or any(x in low for x in ("services d'urgence", 'injury', 'medical bed', 'emergency services'))):
        return 'sante'
    if any(x in low for x in ('voyage quanti', 'voyage quantum', 'quantum travel')):
        return 'quantique'
    if 'hangar' in low:
        return 'hangar'
    if CHANNEL_RX.search(low):
        return 'vaisseau'
    if any(x in low for x in ('propriété privée', 'private property', 'zone réglementée', 'restricted area', 'armistice',
                              'juridiction', 'jurisdiction', 'surveill', 'monitored')):
        return 'zone'
    return None


def ship_key(ship):
    words = (ship or '').strip().split(' ')
    return '_' + '_'.join(words[1:]).lower() if len(words) >= 2 else None


NOTICE_END_RX = re.compile(r'\[(\d+)\], Action: (?:Remove|StartFade)')
NOTICE_ID_RX = re.compile(r'^"\s*\[(\d+)\]')
PEND = None   # notification écrite sur plusieurs lignes : [texte, heure, nombre de lignes]


def parse_line(line):
    global PEND
    if PEND:
        rest = TIME_RX.sub('', line).strip()
        q = rest.find('"')
        PEND[2] += 1
        if q < 0 and PEND[2] < 5:
            PEND[0] += '\n' + rest
            return
        raw, pend_at, _ = PEND
        PEND = None
        if q >= 0:
            with STATE_LOCK:
                handle_notice(raw + '\n' + rest[:q], rest[q:], pend_at)
            return
    if '], Action: ' in line:
        m = NOTICE_END_RX.search(line)
        if m:
            with STATE_LOCK:
                if S['prompt'] and S['prompt']['id'] == m.group(1):
                    S['prompt'] = None
            return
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
        mark = 'Added notification "'
        start = line.find(mark)
        if start < 0:
            return
        start += len(mark)
        close = line.find('"', start)
        if close < 0:
            PEND = [line[start:], at, 0]
            return
        handle_notice(line[start:close], line[close:], at)


def handle_notice(raw, tail, at):
    """Notification complète du jeu ; tail : la suite de la ligne, qui porte son numéro."""
    parts = [re.sub(r'~mission\([^)]*\)', '…', x).strip().strip(':').strip() for x in TAG_RX.sub('', raw).split('\n')]
    parts = [x for x in parts if x]
    if not parts:
        return
    text = ' — '.join(parts)
    lowered = text.lower()
    shared = lowered.startswith(('contract shared', 'contrat partagé'))
    num = NOTICE_ID_RX.match(tail)
    if num and (shared or (len(parts) > 1 and lowered.endswith('?'))):
        S['prompt'] = {'id': num.group(1), 'at': at, 'who': '' if shared else parts[0], 'text': text if shared else parts[-1],
                       'kind': 'contrat' if shared else 'groupe' if 'party' in lowered or 'groupe' in lowered
                       else 'ami' if 'friend' in lowered or ' ami' in lowered else 'autre'}
    S['notice'], S['noticeAt'] = text, at
    low = text.lower()
    kind = notice_kind(low)
    if kind:
        add_event(at, kind, text)
        if low.startswith(('mission terminée', 'mission complete', 'contract complete')):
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
            'events': list(S['events']), 'prompt': S['prompt'],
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


def resolve_game_path(p):
    # Accepte un Game.log, un dossier de canal (LIVE...) ou le dossier StarCitizen qui les contient.
    p = os.path.expanduser(p.strip())
    if not p:
        return []
    if p.lower().endswith('.log'):
        return [os.path.realpath(p)] if os.path.isdir(os.path.dirname(p)) else []
    if os.path.isfile(os.path.join(p, 'Data.p4k')):
        return [os.path.realpath(os.path.join(p, 'Game.log'))]
    return [os.path.realpath(os.path.join(p, ch, 'Game.log')) for ch in CHANNELS
            if os.path.isfile(os.path.join(p, ch, 'Data.p4k'))]


def config_game_logs():
    path = os.path.join(PERSO, 'config.json')
    if not os.path.exists(path):
        return [], None
    try:
        with open(path, encoding='utf-8') as f:
            jeu = json.load(f).get('jeu')
    except (OSError, ValueError) as e:
        return [], 'perso/config.json illisible : %s' % e
    paths = jeu if isinstance(jeu, list) else [jeu] if jeu else []
    found = [r for p in paths if isinstance(p, str) for r in resolve_game_path(p)]
    return found, ('perso/config.json : jeu introuvable a %s' % ', '.join(map(str, paths)) if paths and not found else None)


# --- Raccourcis par défaut du jeu, lus dans Data.p4k ------------------------------------------
# Data.p4k est une archive ZIP64 dont les fichiers sont compressés en zstd (méthode 100). On en lit
# deux : defaultProfile.xml (XML binaire CryXmlB) et global.ini (textes français, anglais en secours).
# Résultat : raccourcis-jeu.json (LIVE) ou raccourcis-jeu-<CANAL>.json, identique à celui du serveur
# Windows (ScPanel.cs, classe GameShortcuts). Lecture seule.
try:
    from compression import zstd as _zstd_module  # Python 3.14 et plus
except ImportError:
    _zstd_module = None


class ZstdError(ValueError):
    pass


def _fse_table(norm, log):
    size = 1 << log
    high = size - 1
    nxt = [0] * len(norm)
    sym = [0] * size
    for s, c in enumerate(norm):
        if c == -1:
            sym[high] = s
            high -= 1
            nxt[s] = 1
        else:
            nxt[s] = c
    step = (size >> 1) + (size >> 3) + 3
    mask = size - 1
    pos = 0
    for s, c in enumerate(norm):
        for _ in range(c):
            sym[pos] = s
            pos = (pos + step) & mask
            while pos > high:
                pos = (pos + step) & mask
    if pos:
        raise ZstdError('table FSE invalide')
    bits = [0] * size
    base = [0] * size
    for u in range(size):
        n = nxt[sym[u]]
        nxt[sym[u]] = n + 1
        b = log - (n.bit_length() - 1)
        bits[u] = b
        base[u] = (n << b) - size
    return sym, bits, base, log


_LL_DEFAULT = (4, 3, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 3, 2, 1, 1, 1, 1, 1, -1, -1, -1, -1)
_ML_DEFAULT = (1, 4, 3, 2, 2, 2, 2, 2, 2) + (1,) * 37 + (-1,) * 7
_OF_DEFAULT = (1, 1, 1, 1, 1, 1, 2, 2, 2) + (1,) * 15 + (-1,) * 5
_LL_BASE = tuple(range(16)) + (16, 18, 20, 22, 24, 28, 32, 40, 48, 64, 128, 256, 512, 1024, 2048, 4096, 8192, 16384, 32768, 65536)
_LL_BITS = (0,) * 16 + (1, 1, 1, 1, 2, 2, 3, 3, 4, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16)
_ML_BASE = tuple(range(3, 35)) + (35, 37, 39, 41, 43, 47, 51, 59, 67, 83, 99, 131, 259, 515, 1027, 2051, 4099, 8195, 16387, 32771, 65539)
_ML_BITS = (0,) * 32 + (1, 1, 1, 1, 2, 2, 3, 3, 4, 4, 5, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16)
_TABLES = {}


class _Zstd:
    """Décompression zstd (RFC 8878) en Python pur, faute de module zstd avant Python 3.14."""

    def __init__(self, data):
        self.src = bytes(data) + bytes(16)
        self.n = len(data)
        self.ip = 0
        self.out = bytearray()
        if not _TABLES:
            _TABLES['ll'] = _fse_table(_LL_DEFAULT, 6)
            _TABLES['ml'] = _fse_table(_ML_DEFAULT, 6)
            _TABLES['of'] = _fse_table(_OF_DEFAULT, 5)

    # Flux de bits lu à rebours : rpos = nombre de bits restant à lire.
    def back(self, start, length):
        if length <= 0 or not self.src[start + length - 1]:
            raise ZstdError('flux invalide')
        self.rs = start
        self.rp = (length - 1) * 8 + self.src[start + length - 1].bit_length() - 1

    def read(self, n):
        s = self.rp - n
        self.rp = s
        if s >= 0:
            a = self.rs + (s >> 3)
            return (int.from_bytes(self.src[a:a + 8], 'little') >> (s & 7)) & ((1 << n) - 1)
        if s + n <= 0:
            return 0
        return (int.from_bytes(self.src[self.rs:self.rs + 8], 'little') << -s) & ((1 << n) - 1)

    def counts(self, max_sym, max_log):
        src, ip = self.src, self.ip

        def peek(bp, n):
            a = ip + (bp >> 3)
            return (int.from_bytes(src[a:a + 4], 'little') >> (bp & 7)) & ((1 << n) - 1)
        norm = [0] * (max_sym + 1)
        log = peek(0, 4) + 5
        bp = 4
        if log > max_log:
            raise ZstdError('precision FSE trop grande')
        remaining = (1 << log) + 1
        threshold = 1 << log
        bits = log + 1
        s = 0
        prev0 = False
        while remaining > 1 and s <= max_sym:
            if prev0:
                n0 = s
                while True:
                    r = peek(bp, 2)
                    bp += 2
                    n0 += r
                    if r != 3:
                        break
                if n0 > max_sym:
                    raise ZstdError('symbole FSE hors limites')
                while s < n0:
                    norm[s] = 0
                    s += 1
            mx = (2 * threshold - 1) - remaining
            low = peek(bp, bits - 1)
            if low < mx:
                count = low
                bp += bits - 1
            else:
                count = peek(bp, bits)
                if count >= threshold:
                    count -= mx
                bp += bits
            count -= 1
            remaining -= -count if count < 0 else count
            norm[s] = count
            s += 1
            prev0 = count == 0
            while remaining < threshold:
                bits -= 1
                threshold >>= 1
        if remaining != 1:
            raise ZstdError('probabilites FSE invalides')
        self.ip = ip + ((bp + 7) >> 3)
        return norm, log

    def huffman(self):
        src = self.src
        header = src[self.ip]
        self.ip += 1
        w = []
        if header >= 128:
            n = header - 127
            for i in range(n):
                b = src[self.ip + (i >> 1)]
                w.append(b >> 4 if i % 2 == 0 else b & 15)
            self.ip += (n + 1) >> 1
        else:
            end = self.ip + header
            norm, log = self.counts(255, 6)
            sym, bits, base, _ = _fse_table(norm, log)
            self.back(self.ip, end - self.ip)
            s1, s2 = self.read(log), self.read(log)
            while True:
                if len(w) > 253:
                    raise ZstdError('trop de poids Huffman')
                w.append(sym[s1])
                s1 = base[s1] + self.read(bits[s1])
                if self.rp < 0:
                    w.append(sym[s2])
                    break
                w.append(sym[s2])
                s2 = base[s2] + self.read(bits[s2])
                if self.rp < 0:
                    w.append(sym[s1])
                    break
            self.ip = end
        total = sum(1 << (x - 1) for x in w if x)
        if not total:
            raise ZstdError('poids Huffman nuls')
        log = total.bit_length()
        rest = (1 << log) - total
        if log > 11 or rest & (rest - 1):
            raise ZstdError('arbre Huffman invalide')
        w.append(rest.bit_length())
        start = [0] * (log + 2)
        nxt = 0
        for k in range(1, log + 1):
            start[k] = nxt
            nxt += w.count(k) << (k - 1)
        size = 1 << log
        hsym = [0] * size
        hbits = [0] * size
        for s, k in enumerate(w):
            if k:
                n = 1 << (k - 1)
                a = start[k]
                hsym[a:a + n] = [s] * n
                hbits[a:a + n] = [log + 1 - k] * n
                start[k] += n
        # Table à plusieurs symboles : tout ce que les log prochains bits décodent en entier.
        mask = size - 1
        msym = [None] * size
        mbits = [0] * size
        for v in range(size):
            out = []
            used = 0
            cur = v
            while True:
                nb = hbits[cur]
                if used + nb > log:
                    break
                out.append(hsym[cur])
                used += nb
                cur = (cur << nb) & mask
            msym[v] = bytes(out)
            mbits[v] = used
        self.huf = (log, hsym, hbits, msym, mbits, max(len(x) for x in msym))

    def huffman_stream(self, start, length, count, parts):
        src = self.src
        last = src[start + length - 1]
        if not last:
            raise ZstdError('flux Huffman invalide')
        pos = (length - 1) * 8 + last.bit_length() - 1
        log, hsym, hbits, msym, mbits, most = self.huf
        mask = (1 << log) - 1
        frombytes = int.from_bytes
        chunks = []
        done = 0
        fast_end = count - most
        while done <= fast_end and pos >= log:
            s = pos - log
            a = start + (s >> 3)
            v = (frombytes(src[a:a + 3], 'little') >> (s & 7)) & mask
            b = msym[v]
            chunks.append(b)
            done += len(b)
            pos -= mbits[v]
        tail = bytearray()
        while done < count:
            s = pos - log
            if s >= 0:
                a = start + (s >> 3)
                v = (frombytes(src[a:a + 3], 'little') >> (s & 7)) & mask
            else:
                v = (frombytes(src[start:start + 3], 'little') << -s) & mask if pos > 0 else 0
            tail.append(hsym[v])
            pos -= hbits[v]
            done += 1
        if pos != 0:
            raise ZstdError('flux Huffman mal termine')
        chunks.append(bytes(tail))
        parts.append(b''.join(chunks))

    def literals(self):
        src, ip = self.src, self.ip
        b0 = src[ip]
        kind, sf = b0 & 3, (b0 >> 2) & 3
        if kind < 2:
            if sf & 1 == 0:
                size, ip = b0 >> 3, ip + 1
            elif sf == 1:
                size, ip = (b0 >> 4) + (src[ip + 1] << 4), ip + 2
            else:
                size, ip = (b0 >> 4) + (src[ip + 1] << 4) + (src[ip + 2] << 12), ip + 3
            if kind == 0:
                self.lit = src[ip:ip + size]
                self.ip = ip + size
            else:
                self.lit = bytes([src[ip]]) * size
                self.ip = ip + 1
            return
        hlen = 3 if sf < 2 else sf + 2
        h = int.from_bytes(src[ip:ip + hlen], 'little')
        self.ip = ip + hlen
        bits = 10 if sf < 2 else 14 if sf == 2 else 18
        regen = (h >> 4) & ((1 << bits) - 1)
        comp = (h >> (4 + bits)) & ((1 << bits) - 1)
        end = self.ip + comp
        if kind == 2:
            self.huffman()
        elif getattr(self, 'huf', None) is None:
            raise ZstdError('table Huffman absente')
        parts = []
        p = self.ip
        if sf == 0:
            self.huffman_stream(p, end - p, regen, parts)
        else:
            s1 = src[p] | src[p + 1] << 8
            s2 = src[p + 2] | src[p + 3] << 8
            s3 = src[p + 4] | src[p + 5] << 8
            p += 6
            s4 = end - p - s1 - s2 - s3
            q = (regen + 3) // 4
            if s4 <= 0:
                raise ZstdError('flux Huffman invalides')
            for size, count in ((s1, q), (s2, q), (s3, q), (s4, regen - 3 * q)):
                self.huffman_stream(p, size, count, parts)
                p += size
        self.lit = b''.join(parts)
        self.ip = end

    def table(self, mode, max_sym, max_log, name):
        if mode == 0:
            return _TABLES[name]
        if mode == 1:
            s = self.src[self.ip]
            self.ip += 1
            return [s], [0], [0], 0
        if mode == 2:
            norm, log = self.counts(max_sym, max_log)
            return _fse_table(norm, log)
        prev = self.tables.get(name)
        if prev is None:
            raise ZstdError('table a reprendre absente')
        return prev

    def sequences(self, end):
        src = self.src
        ip = self.ip
        b0 = src[ip]
        ip += 1
        if b0 < 128:
            count = b0
        elif b0 < 255:
            count = ((b0 - 128) << 8) + src[ip]
            ip += 1
        else:
            count = src[ip] + (src[ip + 1] << 8) + 0x7F00
            ip += 2
        self.ip = ip
        lit = self.lit
        out = self.out
        lp = 0
        if count:
            modes = src[self.ip]
            self.ip += 1
            t = self.tables
            t['ll'] = self.table(modes >> 6, 35, 9, 'll')
            t['of'] = self.table((modes >> 4) & 3, 31, 8, 'of')
            t['ml'] = self.table((modes >> 2) & 3, 52, 9, 'ml')
            ll_sym, ll_bits, ll_base, ll_log = t['ll']
            of_sym, of_bits, of_base, of_log = t['of']
            ml_sym, ml_bits, ml_base, ml_log = t['ml']
            self.back(self.ip, end - self.ip)
            ls = self.read(ll_log)
            os_ = self.read(of_log)
            ms = self.read(ml_log)
            pos = self.rp
            start = self.rs
            frombytes = int.from_bytes
            r0, r1, r2 = self.rep
            LLB, LLN, MLB, MLN = _LL_BASE, _LL_BITS, _ML_BASE, _ML_BITS
            for i in range(count):
                oc = of_sym[os_]
                mc = ml_sym[ms]
                lc = ll_sym[ls]
                mb = MLN[mc]
                lb = LLN[lc]
                tot = oc + mb + lb
                if tot:
                    s = pos - tot
                    if s < 0:
                        raise ZstdError('flux de sequences epuise')
                    a = start + (s >> 3)
                    v = frombytes(src[a:a + 9], 'little') >> (s & 7)
                    pos = s
                    llen = LLB[lc] + (v & ((1 << lb) - 1))
                    v >>= lb
                    mlen = MLB[mc] + (v & ((1 << mb) - 1))
                    v >>= mb
                    ofv = (1 << oc) + (v & ((1 << oc) - 1))
                else:
                    llen = LLB[lc]
                    mlen = MLB[mc]
                    ofv = 1
                if ofv > 3:
                    off = ofv - 3
                    r0, r1, r2 = off, r0, r1
                else:
                    idx = ofv - (0 if llen else -1) - 1
                    if idx == 0:
                        off = r0
                    elif idx == 1:
                        off = r1
                        r0, r1 = off, r0
                    else:
                        off = r2 if idx == 2 else r0 - 1
                        r0, r1, r2 = off, r0, r1
                if i < count - 1:
                    a1, a2, a3 = ll_bits[ls], ml_bits[ms], of_bits[os_]
                    tot = a1 + a2 + a3
                    if tot:
                        s = pos - tot
                        if s < 0:
                            raise ZstdError('flux de sequences epuise')
                        a = start + (s >> 3)
                        v = frombytes(src[a:a + 5], 'little') >> (s & 7)
                        pos = s
                        os_ = of_base[os_] + (v & ((1 << a3) - 1))
                        v >>= a3
                        ms = ml_base[ms] + (v & ((1 << a2) - 1))
                        v >>= a2
                        ls = ll_base[ls] + (v & ((1 << a1) - 1))
                    else:
                        os_ = of_base[os_]
                        ms = ml_base[ms]
                        ls = ll_base[ls]
                if llen:
                    if lp + llen > len(lit):
                        raise ZstdError('litteraux epuises')
                    out += lit[lp:lp + llen]
                    lp += llen
                n = len(out)
                if off <= 0 or off > n:
                    raise ZstdError('distance invalide')
                if off >= mlen:
                    out += out[n - off:n - off + mlen]
                else:
                    chunk = out[n - off:]
                    out += (chunk * (mlen // off + 1))[:mlen]
            if pos != 0:
                raise ZstdError('flux de sequences mal termine')
            self.rep = [r0, r1, r2]
        out += lit[lp:]

    def run(self):
        src, n = self.src, self.n
        while self.ip + 4 <= n:
            magic = int.from_bytes(src[self.ip:self.ip + 4], 'little')
            if magic & 0xFFFFFFF0 == 0x184D2A50:
                self.ip += 8 + int.from_bytes(src[self.ip + 4:self.ip + 8], 'little')
                continue
            if magic != 0xFD2FB528:
                raise ZstdError('trame inconnue')
            ip = self.ip + 4
            fhd = src[ip]
            ip += 1
            fcs_flag, single, did = fhd >> 6, fhd & 0x20, fhd & 3
            if fhd & 8:
                raise ZstdError('en-tete invalide')
            if not single:
                ip += 1
            if did:
                raise ZstdError('dictionnaire non pris en charge')
            ip += (1 if single else 0) if fcs_flag == 0 else 1 << fcs_flag
            self.rep = [1, 4, 8]
            self.huf = None
            self.tables = {}
            while True:
                if ip + 3 > n:
                    raise ZstdError('bloc tronque')
                bh = src[ip] | src[ip + 1] << 8 | src[ip + 2] << 16
                ip += 3
                kind, size = (bh >> 1) & 3, bh >> 3
                if kind == 0:
                    self.out += src[ip:ip + size]
                    ip += size
                elif kind == 1:
                    self.out += bytes([src[ip]]) * size
                    ip += 1
                elif kind == 2:
                    self.ip = ip
                    self.literals()
                    self.sequences(ip + size)
                    ip += size
                else:
                    raise ZstdError('type de bloc reserve')
                if bh & 1:
                    break
            if fhd & 4:
                ip += 4
            self.ip = ip
        return bytes(self.out)


def zstd_decompress(data):
    if _zstd_module:
        return _zstd_module.decompress(data)
    return _Zstd(data).run()


SHORTCUT_FILES = (
    ('data\\libs\\config\\defaultprofile.xml', 'profile'),
    ('data\\localization\\french_(france)\\global.ini', 'fr'),
    ('data\\localization\\english\\global.ini', 'en'),
)


def _p4k_entries(f):
    """Repère les fichiers voulus dans le répertoire central (ZIP64) de Data.p4k."""
    f.seek(0, 2)
    size = f.tell()
    tail_len = min(65536, size)
    f.seek(size - tail_len)
    tail = f.read(tail_len)
    loc = tail.rfind(b'PK\x06\x07', 0, len(tail) - 16)
    if loc < 0:
        raise ValueError("Data.p4k : fin d'archive ZIP64 introuvable")
    f.seek(int.from_bytes(tail[loc + 8:loc + 16], 'little'))
    eocd = f.read(56)
    cd_size = int.from_bytes(eocd[40:48], 'little')
    cd_pos = int.from_bytes(eocd[48:56], 'little')
    # Le répertoire central pèse plusieurs centaines de Mo : on y cherche les noms par morceaux
    # (recherche en C, bien plus rapide que de lire les 1,4 million d'entrées une à une).
    names = [(n.encode('ascii'), key) for n, key in SHORTCUT_FILES]
    found = {}
    chunk = 32 << 20
    overlap = 64 + max(len(n) for n, _ in names)
    pos = cd_pos
    end = cd_pos + cd_size
    while pos < end:
        f.seek(pos)
        block = f.read(min(chunk + overlap, end - pos))
        low = block.lower()
        for name, key in names:
            i = low.find(name)
            while i >= 0:
                h = i - 46
                if (0 <= h < chunk and block[h:h + 4] == b'PK\x01\x02'
                        and int.from_bytes(block[h + 28:h + 30], 'little') == len(name)):
                    found[key] = pos + h  # en cas de doublon, le dernier l'emporte
                i = low.find(name, i + 1)
        pos += chunk
    entries = {}
    for key, at in found.items():
        f.seek(at)
        head = f.read(46)
        nlen, xlen = int.from_bytes(head[28:30], 'little'), int.from_bytes(head[30:32], 'little')
        extra = f.read(nlen + xlen)[nlen:]
        method = int.from_bytes(head[10:12], 'little')
        csize = int.from_bytes(head[20:24], 'little')
        usize = int.from_bytes(head[24:28], 'little')
        off = int.from_bytes(head[42:46], 'little')
        x = 0
        while x + 4 <= len(extra):
            tag, length = int.from_bytes(extra[x:x + 2], 'little'), int.from_bytes(extra[x + 2:x + 4], 'little')
            if tag == 1:
                q = x + 4
                if usize == 0xFFFFFFFF:
                    usize = int.from_bytes(extra[q:q + 8], 'little')
                    q += 8
                if csize == 0xFFFFFFFF:
                    csize = int.from_bytes(extra[q:q + 8], 'little')
                    q += 8
                if off == 0xFFFFFFFF:
                    off = int.from_bytes(extra[q:q + 8], 'little')
            x += 4 + length
        entries[key] = (method, csize, off)
    return entries


def _p4k_read(f, entry):
    import zlib
    method, csize, off = entry
    f.seek(off)
    h = f.read(30)
    f.seek(off + 30 + int.from_bytes(h[26:28], 'little') + int.from_bytes(h[28:30], 'little'))
    data = f.read(csize)
    if method == 100:
        return zstd_decompress(data)
    if method == 8:
        return zlib.decompress(data, -15)
    return data


def _read_ini(data):
    out = {}
    if data is None:
        return out
    text = data.decode('utf-8', 'replace')
    if text.startswith('﻿'):
        text = text[1:]
    for line in text.split('\n'):
        if line.endswith('\r'):
            line = line[:-1]
        i = line.find('=')
        if i > 0:
            k = line[:i]
            if k.endswith(',P'):
                k = k[:-2]
            out[k] = line[i + 1:]
    return out


def _parse_cryxml(b):
    if b[:7] != b'CryXmlB':
        raise ValueError('format inattendu pour defaultProfile.xml')

    def u(o):
        return int.from_bytes(b[o:o + 4], 'little')
    node_pos, node_count, attr_pos, child_pos, str_pos = u(12), u(16), u(20), u(28), u(36)
    cache = {}

    def text(o):
        s = cache.get(o)
        if s is None:
            start = str_pos + o
            end = b.find(b'\0', start)
            s = cache[o] = b[start:end if end >= 0 else len(b)].decode('utf-8', 'replace')
        return s
    nodes = []
    for i in range(node_count):
        o = node_pos + i * 28
        ac, first = int.from_bytes(b[o + 8:o + 10], 'little'), u(o + 16)
        attrs = {}
        for a in range(ac):
            p = attr_pos + (first + a) * 8
            attrs[text(u(p))] = text(u(p + 4))
        nodes.append({'tag': text(u(o)), 'attrs': attrs, 'n': int.from_bytes(b[o + 10:o + 12], 'little'),
                      'first': u(o + 20), 'children': []})
    for n in nodes:
        for c in range(n['n']):
            n['children'].append(nodes[u(child_pos + (n['first'] + c) * 4)])
    return nodes[0]


_MODS = ('lalt', 'ralt', 'lctrl', 'rctrl', 'lshift', 'rshift')
_ALIAS = {'np_add': 'npplus', 'np_subtract': 'npminus', 'np_multiply': 'npmultiply', 'np_divide': 'npdivide',
          'np_period': 'npperiod', 'np_enter': 'npenter', 'print': 'printscreen', 'pgdown': 'pgdn',
          'escape': 'esc', 'capslock': 'capslock'}


def _to_panel(value):
    if not value:
        return None
    s = re.sub(r'^(kb|mo)[0-9]+_', '', value.strip().lower(), count=1)
    if not s:
        return None
    parts = [_ALIAS.get(x) or re.sub(r'^np_([0-9])$', r'np\1', x) for x in s.split('+')]
    return '+'.join(sorted(x for x in parts if x in _MODS) + [x for x in parts if x not in _MODS])


def _js_order(d):
    """Ordre des clés d'un objet JavaScript : clés entières d'abord, croissantes."""
    def index(k):
        return k.isascii() and k.isdigit() and (k == '0' or k[0] != '0') and int(k) < 4294967295
    ints = [k for k in d if index(k)]
    if not ints:
        return d
    return {k: d[k] for k in sorted(ints, key=int) + [k for k in d if not index(k)]}


def shortcuts_target(game_dir):
    ch = os.path.basename(os.path.normpath(os.path.abspath(game_dir))).upper()
    return os.path.join(ROOT, 'raccourcis-jeu.json' if ch == 'LIVE' else 'raccourcis-jeu-%s.json' % ch)


def _game_build(game_dir):
    try:
        with open(os.path.join(game_dir, 'build_manifest.id'), encoding='utf-8') as f:
            return json.load(f)['Data'].get('Branch')
    except (OSError, ValueError, KeyError, TypeError, AttributeError):
        return ''


def shortcuts_stale(game_dir):
    """Raison de régénérer le JSON du canal, ou None s'il est à jour."""
    dest = shortcuts_target(game_dir)
    try:
        t = os.path.getmtime(dest)
    except OSError:
        return 'absent'
    for name in ('Data.p4k', 'build_manifest.id'):
        try:
            if os.path.getmtime(os.path.join(game_dir, name)) > t:
                return 'jeu mis a jour'
        except OSError:
            pass
    try:
        with open(dest, encoding='utf-8', errors='replace') as f:
            head = f.read(4096)
    except OSError:
        return 'illisible'
    if re.search(r'"public"\s*:\s*true', head):
        return 'sans libelles'
    build = _game_build(game_dir)
    m = re.search(r'"jeu"\s*:\s*"((?:[^"\\]|\\.)*)"', head)
    if build and m and m.group(1) != build:
        return 'autre version'
    return None


def extract_shortcuts(game_dir):
    """Lit Data.p4k et écrit le JSON du canal. Renvoie le résumé affiché dans la console."""
    with open(os.path.join(game_dir, 'Data.p4k'), 'rb') as f:
        entries = _p4k_entries(f)
        if 'profile' not in entries:
            raise ValueError('defaultProfile.xml absent de Data.p4k')
        profile = _parse_cryxml(_p4k_read(f, entries['profile']))
        fr = _read_ini(_p4k_read(f, entries['fr']) if 'fr' in entries else None)
        en = _read_ini(_p4k_read(f, entries['en']) if 'en' in entries else None)

    def label(k):
        if not k or not k.startswith('@'):
            return ''
        return fr.get(k[1:]) or en.get(k[1:]) or ''

    def is_english(k):
        return bool(k and k.startswith('@') and not fr.get(k[1:]) and en.get(k[1:]))
    modes = {}
    actions = {}
    for node in profile['children']:
        if node['tag'] == 'ActivationModes':
            for m in node['children']:
                modes[m['attrs'].get('name', 'undefined')] = _js_order(m['attrs'])
        if node['tag'] != 'actionmap':
            continue
        name = node['attrs'].get('name', 'undefined')
        for a in node['children']:
            if a['tag'] != 'action':
                continue
            keys = []
            for dev in ('keyboard', 'mouse'):
                keys.append(_to_panel(a['attrs'].get(dev)))
                for c in a['children']:
                    if c['tag'] == dev:
                        keys.append(_to_panel(c['attrs'].get('input')))
                        keys.extend(_to_panel(d['attrs'].get('input')) for d in c['children'])
            act = {'keys': list(dict.fromkeys(k for k in keys if k)),
                   'mode': a['attrs'].get('activationMode') or '',
                   'label': label(a['attrs'].get('UILabel')) or label(a['attrs'].get('UIDescription')),
                   'group': label(node['attrs'].get('UILabel'))}
            # Sans UILabel, l'action n'apparaît pas dans le menu des touches du jeu, mais elle fonctionne.
            if not a['attrs'].get('UILabel'):
                act['hidden'] = True
            elif is_english(a['attrs'].get('UILabel')):
                act['en'] = True
            actions[name + '/' + a['attrs'].get('name', 'undefined')] = act
    channel = os.path.basename(os.path.normpath(os.path.abspath(game_dir))).upper()
    out = {'source': 'Data.p4k'}
    build = _game_build(game_dir)
    if build is not None:
        out['jeu'] = build
    out['extrait'] = datetime.datetime.now(datetime.timezone.utc).strftime('%Y-%m-%d')
    out['activationModes'] = _js_order(modes)
    out['actions'] = _js_order(actions)
    out['canal'] = channel
    text = json.dumps(out, indent=1, ensure_ascii=False)
    dest = shortcuts_target(game_dir)
    generic = os.path.join(ROOT, 'raccourcis-jeu.json')
    targets = [dest] + ([generic] if dest != generic and not os.path.exists(generic) else [])
    for path in targets:
        with open(path + '.tmp', 'w', encoding='utf-8', newline='') as f:
            f.write(text)
        os.replace(path + '.tmp', path)
    bound = sum(1 for a in actions.values() if a['keys'])
    return '%d actions, dont %d avec une touche clavier ou souris' % (len(actions), bound)


def refresh_shortcuts():
    """Régénère raccourcis-jeu*.json pour chaque canal dont le fichier manque ou date d'avant la
    dernière mise à jour du jeu. En cas d'échec, le fichier existant (celui de l'archive) reste servi."""
    dirs = []
    for p in LOG_CANDIDATES:
        d = os.path.dirname(p)
        if os.path.isfile(os.path.join(d, 'Data.p4k')) and d not in dirs:
            dirs.append(d)
    for d in dirs:
        ch = os.path.basename(d).upper()
        try:
            why = shortcuts_stale(d)
            if not why:
                continue
            how = '' if _zstd_module else ', decodeur zstd en Python : quelques secondes'
            log('raccourcis %s : lecture de Data.p4k (%s%s)...' % (ch, why, how))
            log('raccourcis %s a jour : %s' % (ch, extract_shortcuts(d)))
        except Exception as e:  # le panneau garde le fichier existant
            log('ECHEC raccourcis %s : %s (le fichier existant reste utilise)' % (ch, e))


# --- Fichiers servis ---------------------------------------------------------------------
def shortcuts_file():
    with STATE_LOCK:
        ch = S['channel']
    if ch:
        own = os.path.join(ROOT, 'raccourcis-jeu-%s.json' % ch)
        if os.path.isfile(own):
            return own
    return os.path.join(ROOT, 'raccourcis-jeu.json')


def profile_file(name='SC-Panel'):
    # Profil de contrôle importable : depuis la 5.0, le jeu ignore actionmaps.xml au démarrage (vérifié sur le
    # PTU le 8 déc. 2026). Le profil se charge jeu lancé par la console : pp_rebindkeys <nom>.
    if not LOG_PATH:
        return None
    if DRY_RUN:
        return os.path.join(PERSO, name + '-simulation.xml')
    return os.path.join(os.path.dirname(LOG_PATH), 'user', 'client', '0', 'controls', 'mappings', name + '.xml')


def profile_only():
    # Version 5 et plus : on n'écrit plus actionmaps.xml, seul le profil compte.
    try:
        return int((S.get('gameVersion') or '').split('.')[0]) >= 5
    except ValueError:
        return False


def live_actionmaps():
    # Fichier de touches du LIVE, lu seulement, jamais modifié.
    if not LOG_PATH:
        return None
    channel_dir = os.path.dirname(LOG_PATH)
    return os.path.join(os.path.dirname(channel_dir), 'LIVE', 'user', 'client', '0', 'Profiles', 'default', 'actionmaps.xml')


def to_profile(text, name='SC-Panel', description='Touches de SC Panel et reglages du joueur'):
    p, e = text.find('<ActionProfiles'), text.rfind('</ActionProfiles>')
    if p >= 0 and e > p:
        inner = text[text.index('>', p) + 1:e]
    else:
        a = text.index('>', text.index('<ActionMaps'))
        inner = text[a + 1:text.rindex('</ActionMaps>')]
    return ('<ActionMaps version="1" optionsVersion="2" rebindVersion="2" profileName="%s">\n' % name
            + ' <CustomisationUIHeader label="%s" description="%s" image="">\n' % (name, description)
            + '  <devices>\n   <keyboard instance="1"/>\n   <mouse instance="1"/>\n  </devices>\n </CustomisationUIHeader>\n'
            + inner.strip('\r\n') + '\n</ActionMaps>\n')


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


def backup_dir():
    # Simulation : sauvegardes à part, pour qu'un « Restaurer » en vrai ne remette jamais une copie de test.
    return os.path.join(PERSO, 'sauvegardes-simulation' if DRY_RUN else 'sauvegardes')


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
        if path == '/profil-sc-panel.xml':
            return self.send_file(profile_file(), 'application/xml; charset=utf-8')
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
        if path == '/api/binds/live-copy':
            return self.live_copy()
        if path == '/api/binds/loaded':
            name = q.get('nom', '')
            if not re.match(r'^[A-Za-z0-9_\-]{1,40}$', name):
                return self.reply(400, 'nom invalide')
            n = 0
            try:
                with open(LOG_PATH, encoding='utf-8', errors='replace') as f:
                    needle = ('/' + name + '.xml loaded').lower()
                    n = sum(1 for line in f if needle in line.lower())
            except (OSError, TypeError):
                pass
            return self.reply(200, json.dumps({'chargements': n}), 'application/json; charset=utf-8')
        if path != '/api/key':
            return self.reply(404, 'introuvable')
        action = q.get('a')
        if action == 'chat':
            return self.reply(501, 'messages rapides indisponibles sous Linux pour le moment')
        if action == 'console':
            # Saisie Unicode impossible de façon fiable par uinput : le panneau affiche la commande à taper.
            return self.reply(501, 'sous Linux, tape la commande dans la console du jeu')
        if action == 'wheel':
            # n crans de molette (-10..10), avec des touches tenues facultatives (ex. lalt).
            try:
                n = max(-10, min(10, int(q.get('n', '1'))))
            except ValueError:
                n = 1
            mods = None
            if q.get('k'):
                mods, error = parse_combo(q['k'])
                if mods is None:
                    return self.reply(400, error)
            if n:
                def run_wheel():
                    held = '+'.join(mods) if mods else None
                    if mods:
                        down(held, mods)
                    if DRY_RUN:
                        log('molette %+d' % n)
                    elif POINTER:
                        POINTER.wheel(n)
                    if mods:
                        up(held, mods)
                threading.Thread(target=run_wheel, daemon=True).start()
            return self.reply(200, 'ok')
        keys, error = parse_combo(q.get('k', ''))
        if keys is None:
            return self.reply(400, error)
        combo = '+'.join(keys)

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
        text = body.decode('utf-8', 'replace')
        if '<ActionMaps' not in text or '</ActionMaps>' not in text:
            return self.reply(400, 'contenu invalide')
        # Jeu lancé : il réécrirait actionmaps.xml en quittant, on n'écrit donc que le profil, à charger en jeu.
        running = game_running()
        only_profile = profile_only()
        try:
            backup = None
            if not running and not only_profile:
                if os.path.exists(target):
                    if 'taille' in q and q['taille'].isdigit() and os.path.getsize(target) != int(q['taille']):
                        return self.reply(409, "actionmaps.xml a change depuis l'apercu : recharge la page et recommence")
                    os.makedirs(backup_dir(), exist_ok=True)
                    backup = os.path.join(backup_dir(), 'actionmaps-%s.xml' % time.strftime('%Y%m%d-%H%M%S'))
                    shutil.copyfile(target, backup)
                    for old in sorted(glob.glob(os.path.join(backup_dir(), 'actionmaps-*.xml')), reverse=True)[20:]:
                        os.remove(old)
                else:
                    os.makedirs(os.path.dirname(target), exist_ok=True)
                tmp = target + '.sc-panel.tmp'
                with open(tmp, 'wb') as f:
                    f.write(text.encode('utf-8'))
                os.replace(tmp, target)
            profile, profile_error = profile_file(), None
            try:
                os.makedirs(os.path.dirname(profile), exist_ok=True)
                with open(profile, 'wb') as f:
                    f.write(to_profile(text).encode('utf-8'))
            except (OSError, ValueError) as pe:
                profile, profile_error = None, str(pe)
            log(('jeu lance : profil SC-Panel ecrit %s' if running else 'raccourcis ecrits dans actionmaps.xml et le profil SC-Panel %s')
                % (S['channel'] or '') + (' (sauvegarde %s)' % os.path.basename(backup) if backup else ''))
            # Canal et fichiers visés, pour que le panneau dise où il a écrit (LIVE ou PTU...) et quoi faire en jeu.
            self.reply(200, json.dumps({'ok': True, 'sauvegarde': os.path.basename(backup) if backup else None,
                                        'canal': S['channel'], 'version': S['gameVersion'],
                                        'fichier': None if running or only_profile else target, 'profilSeulement': only_profile, 'profil': profile,
                                        'erreurProfil': profile_error, 'jeuLance': running, 'simulation': DRY_RUN}),
                       'application/json; charset=utf-8')
        except OSError as e:
            self.reply(500, 'ecriture impossible : %s' % e)

    def live_copy(self):
        src = live_actionmaps()
        if not src or not os.path.exists(src):
            return self.reply(404, 'actionmaps.xml du LIVE introuvable')
        try:
            with open(src, encoding='utf-8', errors='replace') as f:
                text = f.read()
            if '<ActionMaps' not in text:
                return self.reply(400, 'actionmaps.xml du LIVE illisible')
            dst = profile_file('SC-Panel-LIVE')
            os.makedirs(os.path.dirname(dst), exist_ok=True)
            with open(dst, 'wb') as f:
                f.write(to_profile(text, 'SC-Panel-LIVE', 'Copie des touches du LIVE (SC Panel)').encode('utf-8'))
            count = text.count('<rebind ')
            log('copie des touches du LIVE : profil SC-Panel-LIVE (%d assignations) pour %s' % (count, S.get('channel') or '?'))
            self.reply(200, json.dumps({'ok': True, 'profil': dst, 'assignations': count, 'canal': S.get('channel'),
                                        'source': src, 'simulation': DRY_RUN}), 'application/json; charset=utf-8')
        except (OSError, ValueError) as e:
            self.reply(500, 'copie impossible : %s' % e)

    def restore_binds(self):
        target = user_actionmaps()
        if not target:
            return self.reply(404, 'Game.log introuvable : dossier du jeu inconnu')
        if game_running():
            return self.reply(409, 'Star Citizen est lance : ferme le jeu, puis recommence')
        backups = sorted(glob.glob(os.path.join(backup_dir(), 'actionmaps-*.xml')), reverse=True)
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

    # Ordre : --game-log, variable SC_PANEL_GAME_LOG, perso/config.json ("jeu"), puis recherche automatique.
    env_logs = [p for p in os.environ.get('SC_PANEL_GAME_LOG', '').split(':') if p]
    config_logs, config_warning = config_game_logs()
    LOG_CANDIDATES = [os.path.realpath(p) for p in (args.game_log or env_logs)] or config_logs or find_game_logs()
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
    boot_sequence([
        ('ALIMENTATION', 'OK', GREEN),
        ('SERVEUR', 'PORT %d' % args.port, GREEN),
        ('ECRAN ON', 'PORT %d' % (args.port + 1) if len(servers) > 1 else 'INDISPONIBLE', GREEN if len(servers) > 1 else AMBER),
        ('JOURNAL DU JEU', ', '.join(os.path.basename(os.path.dirname(p)) for p in LOG_CANDIDATES) if LOG_CANDIDATES else 'INTROUVABLE',
         RESET if LOG_CANDIDATES else AMBER),
        ('ENVOI DES TOUCHES', 'SIMULATION' if DRY_RUN else 'ACTIF', AMBER if DRY_RUN else GREEN),
        ('VERSION', version, RESET),
    ])
    print()
    print('  %sSC PANEL%s %s · serveur Linux' % (CYAN, RESET, version))
    if DRY_RUN:
        print('  %sMODE SIMULATION : aucune touche ne sera envoyee.%s' % (AMBER, RESET))
    if LOG_CANDIDATES:
        names = ', '.join(os.path.basename(os.path.dirname(p)) for p in LOG_CANDIDATES)
        print('  Journal du jeu : %s' % (names + ' (suit le plus recent)' if len(LOG_CANDIDATES) > 1 else LOG_CANDIDATES[0]))
    else:
        print('  %sJeu introuvable : indique son dossier dans perso/config.json, ex. { "jeu": "~/Games/star-citizen/drive_c/Program Files/Roberts Space Industries/StarCitizen" }%s' % (AMBER, RESET))
    if config_warning:
        print('  %s%s%s' % (AMBER, config_warning, RESET))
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
    # Raccourcis par défaut relus dans Data.p4k si le jeu a changé (après l'accueil, pour ne pas s'y mêler).
    threading.Thread(target=refresh_shortcuts, daemon=True).start()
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
