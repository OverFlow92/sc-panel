// Serveur du panneau tactile : HTTP minimal + injection de touches via SendInput.
// Compilé au lancement par sc-panel.ps1 (Add-Type, C# 5 : pas de $"" ni de ?.).
using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

public static class ScPanel
{
    // --- SendInput -----------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Explicit)]
    struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }

    [StructLayout(LayoutKind.Sequential)]
    struct INPUT { public uint type; public InputUnion u; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
    [DllImport("user32.dll")] static extern short VkKeyScanExW(char ch, IntPtr hkl);
    [DllImport("user32.dll")] static extern uint MapVirtualKeyExW(uint code, uint mapType, IntPtr hkl);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, IntPtr pid);
    [DllImport("user32.dll")] static extern IntPtr GetKeyboardLayout(uint thread);

    const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2, KEYEVENTF_SCANCODE = 0x8;

    // Nom -> code de balayage (0x100 = touche étendue). Les noms suivent la position
    // QWERTY des touches, comme Star Citizen les affiche dans ses options.
    static readonly Dictionary<string, int> Scan = BuildScanTable();

    // Boutons souris : nom -> { drapeau appui, drapeau relâche }
    static readonly Dictionary<string, uint[]> Mouse = new Dictionary<string, uint[]> {
        { "mouse1", new uint[] { 0x02, 0x04 } },
        { "mouse2", new uint[] { 0x08, 0x10 } },
        { "mouse3", new uint[] { 0x20, 0x40 } },
    };

    static Dictionary<string, int> BuildScanTable()
    {
        var t = new Dictionary<string, int>();
        string[] rows = { "qwertyuiop", "asdfghjkl", "zxcvbnm" };
        int[] starts = { 0x10, 0x1E, 0x2C };
        for (int r = 0; r < rows.Length; r++)
            for (int i = 0; i < rows[r].Length; i++)
                t[rows[r][i].ToString()] = starts[r] + i;
        for (int i = 1; i <= 9; i++) t[i.ToString()] = 0x01 + i;
        t["0"] = 0x0B;
        for (int i = 1; i <= 10; i++) t["f" + i] = 0x3A + i;
        t["f11"] = 0x57; t["f12"] = 0x58;
        for (int i = 13; i <= 23; i++) t["f" + i] = 0x64 + (i - 13);
        t["f24"] = 0x76;
        string[] pairs = {
            "esc:01", "minus:0C", "equals:0D", "backspace:0E", "tab:0F", "lbracket:1A", "rbracket:1B",
            "enter:1C", "lctrl:1D", "semicolon:27", "apostrophe:28", "grave:29", "lshift:2A",
            "backslash:2B", "comma:33", "period:34", "slash:35", "rshift:36", "npmultiply:37",
            "lalt:38", "space:39", "capslock:3A", "np7:47", "np8:48", "np9:49", "npminus:4A",
            "np4:4B", "np5:4C", "np6:4D", "npplus:4E", "np1:4F", "np2:50", "np3:51", "np0:52",
            "npperiod:53", "npenter:11C", "rctrl:11D", "npdivide:135", "ralt:138", "home:147",
            "up:148", "pgup:149", "left:14B", "right:14D", "end:14F", "down:150", "pgdn:151",
            "insert:152", "delete:153", "printscreen:137",
            // Touches absentes des claviers français, pratiques comme raccourcis sans conflit.
            "scrolllock:46", "npequals:59", "kana:70", "ro:73", "henkan:79", "muhenkan:7B",
            "yen:7D", "abntc2:7E",
        };
        foreach (var p in pairs)
        {
            var kv = p.Split(':');
            t[kv[0]] = Convert.ToInt32(kv[1], 16);
        }
        return t;
    }

    // Texte tapé caractère par caractère en Unicode : indépendant de la disposition du clavier (AZERTY, QWERTY).
    static void SendText(string text)
    {
        if (DryRun) { Log("  texte \"" + text + "\""); return; }
        foreach (char c in text)
        {
            var inp = new INPUT[2];
            for (int i = 0; i < 2; i++)
            {
                inp[i].type = INPUT_KEYBOARD;
                inp[i].u.ki.wScan = c;
                inp[i].u.ki.dwFlags = 0x0004 | (i == 1 ? KEYEVENTF_KEYUP : 0u); // KEYEVENTF_UNICODE
            }
            if (SendInput(2, inp, Marshal.SizeOf(typeof(INPUT))) == 0) { Log("ECHEC SendInput sur le texte"); return; }
            Thread.Sleep(8);
        }
    }

    // Texte tapé en vraies touches, comme au clavier : chaque caractère est traduit en touche (et Maj / Alt Gr)
    // selon la disposition du clavier de la fenêtre au premier plan (AZERTY, QWERTY...). Le chat du jeu
    // n'accepte que des touches ; un caractère introuvable sur le clavier part en Unicode.
    static void SendRawKey(uint scan, bool down)
    {
        var inp = new INPUT[1];
        inp[0].type = INPUT_KEYBOARD;
        inp[0].u.ki.wScan = (ushort)(scan & 0xFF);
        inp[0].u.ki.dwFlags = KEYEVENTF_SCANCODE | (scan > 0xFF ? KEYEVENTF_EXTENDEDKEY : 0u) | (down ? 0u : KEYEVENTF_KEYUP);
        SendInput(1, inp, Marshal.SizeOf(typeof(INPUT)));
    }

    static void TypeWithKeys(string text)
    {
        if (DryRun) { Log("  frappe \"" + text + "\""); return; }
        IntPtr hkl = GetKeyboardLayout(GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero));
        foreach (char c in text)
        {
            short vks = VkKeyScanExW(c, hkl);
            uint scan = vks == -1 ? 0 : MapVirtualKeyExW((uint)(vks & 0xFF), 0, hkl);
            if (vks == -1 || scan == 0) { SendText(c.ToString()); continue; }
            int state = (vks >> 8) & 0xFF;
            bool altGr = (state & 6) == 6, shift = (state & 1) != 0;
            if (altGr) { SendRawKey(0x1D, true); SendRawKey(0x138, true); }   // Ctrl gauche + Alt droite = Alt Gr
            if (shift) SendRawKey(0x2A, true);
            SendRawKey(scan, true); Thread.Sleep(12); SendRawKey(scan, false);
            if (shift) SendRawKey(0x2A, false);
            if (altGr) { SendRawKey(0x138, false); SendRawKey(0x1D, false); }
            Thread.Sleep(14);
        }
    }

    // Console du jeu : touche ² (position de ` en QWERTY), commande, Entrée, puis on la referme.
    static void RunConsole(string command)
    {
        var grave = new[] { "grave" };
        var enter = new[] { "enter" };
        Down("grave", grave, 0); Thread.Sleep(40); Up("grave", grave, 0);
        Thread.Sleep(350);
        SendText(command);
        Thread.Sleep(120);
        Down("enter", enter, 0); Thread.Sleep(40); Up("enter", enter, 0);
        Thread.Sleep(300);
        Down("grave", grave, 0); Thread.Sleep(40); Up("grave", grave, 0);
    }

    // Message rapide : Entrée ouvre la saisie du chat, le texte est tapé en Unicode, Entrée l'envoie.
    static void RunChat(string message)
    {
        var enter = new[] { "enter" };
        Down("enter", enter, 0); Thread.Sleep(40); Up("enter", enter, 0);
        Thread.Sleep(400);
        TypeWithKeys(message);
        Thread.Sleep(100);
        Down("enter", enter, 0); Thread.Sleep(40); Up("enter", enter, 0);
    }

    // Crans de molette (120 = un cran, positif vers le haut). Sert aux curseurs « molette » du panneau.
    static void SendWheel(int notches)
    {
        if (DryRun) { Log("  molette " + (notches > 0 ? "+" : "") + notches); return; }
        var inp = new INPUT[1];
        inp[0].type = INPUT_MOUSE;
        inp[0].u.mi.dwFlags = 0x0800; // MOUSEEVENTF_WHEEL
        inp[0].u.mi.mouseData = unchecked((uint)(notches * 120));
        if (SendInput(1, inp, Marshal.SizeOf(typeof(INPUT))) == 0) Log("ECHEC SendInput sur la molette");
    }

    static void SendKey(string name, bool down)
    {
        if (DryRun) { Log("  touche " + name + (down ? " enfoncee" : " relachee")); return; }
        var inp = new INPUT[1];
        uint[] m;
        if (Mouse.TryGetValue(name, out m))
        {
            inp[0].type = INPUT_MOUSE;
            inp[0].u.mi.dwFlags = down ? m[0] : m[1];
        }
        else
        {
            int sc = Scan[name];
            inp[0].type = INPUT_KEYBOARD;
            inp[0].u.ki.wScan = (ushort)(sc & 0xFF);
            inp[0].u.ki.dwFlags = KEYEVENTF_SCANCODE
                | (sc > 0xFF ? KEYEVENTF_EXTENDEDKEY : 0u)
                | (down ? 0u : KEYEVENTF_KEYUP);
        }
        if (SendInput(1, inp, Marshal.SizeOf(typeof(INPUT))) == 0)
            Log("ECHEC SendInput sur " + name + " (le jeu tourne-t-il en administrateur ?)");
    }

    // --- Etat des touches ----------------------------------------------------

    static string Root, Token;
    static bool DryRun;
    static readonly object Gate = new object();
    // Compteur par touche : deux boutons qui partagent lalt ne se relâchent pas l'un l'autre.
    static readonly Dictionary<string, int> Held = new Dictionary<string, int>();
    static readonly Dictionary<string, DateTime> DownAt = new Dictionary<string, DateTime>();
    static DateTime LastSeen = DateTime.UtcNow;

    // Un tapotement très bref peut tomber entre deux images du jeu : on garantit un appui minimal.
    const int MinHoldMs = 40;
    // Sans nouvelles de la tablette pendant ce délai, on relâche tout (veille, Wi-Fi coupé...).
    const int WatchdogMs = 3000;

    static string[] ParseCombo(string combo, out string error)
    {
        error = null;
        var keys = combo.ToLowerInvariant().Split(new[] { '+' }, StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < keys.Length; i++)
        {
            keys[i] = keys[i].Trim();
            if (!Scan.ContainsKey(keys[i]) && !Mouse.ContainsKey(keys[i]))
            {
                error = "touche inconnue : " + keys[i];
                return null;
            }
        }
        if (keys.Length == 0) error = "combinaison vide";
        return keys.Length == 0 ? null : keys;
    }

    // F4 et Z ne sont pas de vrais modificateurs clavier : le jeu active les commandes de caméra
    // tant qu'ils sont maintenus. On lui laisse le temps de le voir, et F4 maintenu assez longtemps
    // ne doit pas passer pour un simple appui (qui change de vue).
    const int LayerLeadMs = 150;
    const int LayerTailMs = 100;

    static bool IsLayerKey(string k) { return k == "f4" || k == "z"; }

    // F4 ou Z ne servent de couche que devant une autre touche (f4+w, z+mouse1). En dernière
    // position (rctrl+f4), c'est la touche principale : on ne la garde pas enfoncée plus longtemps,
    // sinon le jeu passe la souris en caméra libre et le vaisseau ne répond plus.
    static bool IsLayer(string[] keys, int i) { return i < keys.Length - 1 && IsLayerKey(keys[i]); }

    static void Down(string combo, string[] keys) { Down(combo, keys, LayerLeadMs); }

    static void Down(string combo, string[] keys, int leadMs)
    {
        for (int i = 0; i < keys.Length; i++)
        {
            string k = keys[i];
            bool pressed;
            lock (Gate)
            {
                int n;
                Held.TryGetValue(k, out n);
                pressed = n == 0;
                if (pressed) SendKey(k, true);
                Held[k] = n + 1;
            }
            if (pressed && IsLayer(keys, i)) Thread.Sleep(leadMs);
        }
        lock (Gate) DownAt[combo] = DateTime.UtcNow;
        Log("appui    " + combo);
    }

    static void Up(string combo, string[] keys) { Up(combo, keys, LayerTailMs); }

    static void Up(string combo, string[] keys, int tailMs)
    {
        DateTime t0;
        int wait = 0;
        lock (Gate)
        {
            if (DownAt.TryGetValue(combo, out t0))
            {
                wait = MinHoldMs - (int)(DateTime.UtcNow - t0).TotalMilliseconds;
                DownAt.Remove(combo);
            }
        }
        if (wait > 0) Thread.Sleep(wait);
        for (int i = keys.Length - 1; i >= 0; i--)
        {
            string k = keys[i];
            if (IsLayer(keys, i))
            {
                int count;
                bool last;
                lock (Gate) last = Held.TryGetValue(k, out count) && count <= 1;
                if (last) Thread.Sleep(tailMs);
            }
            lock (Gate)
            {
                int n;
                if (!Held.TryGetValue(k, out n)) continue;
                if (n <= 1) { SendKey(k, false); Held.Remove(k); }
                else Held[k] = n - 1;
            }
        }
        Log("relache  " + combo);
    }

    public static void ReleaseAll(string reason)
    {
        int count;
        lock (Gate)
        {
            count = Held.Count;
            foreach (var k in Held.Keys) SendKey(k, false);
            Held.Clear();
            DownAt.Clear();
        }
        if (count > 0) Log("tout relache (" + reason + ")");
    }

    // --- Suivi du Game.log -----------------------------------------------------
    // Le jeu n'a pas d'API : on lit les notifications du HUD qu'il écrit dans son journal.
    // Textes relevés sur un client en français ; les variantes anglaises sont supposées.

    static string LogPath;
    // Un Game.log par canal du jeu (LIVE, PTU, EPTU, HOTFIX, TECH-PREVIEW) : on suit celui qui bouge le plus récemment.
    static string[] LogCandidates = new string[0];
    static string Channel, GameVersion;
    static readonly Regex VersionRx = new Regex(@"""Version""\s*:\s*""([^""]+)""");
    static readonly object StateGate = new object();
    static string Location, Jurisdiction, Notice;
    static long LocationAt, JurisdictionAt, NoticeAt, ArmisticeAt; // horodatages du journal, ms epoch
    static int Armistice = -1, Monitored = -1;                      // -1 inconnu, 0 non, 1 oui
    // A bord : le jeu fait rejoindre le canal de comms "<vaisseau> : <propriétaire>" et le quitter à la descente.
    static string Ship, ShipOwner;
    static long ShipAt, PilotSeatLeftAt;
    static int OnBoard = -1;

    static readonly Regex TimeRx = new Regex(@"^<(\d{4}-\d\d-\d\dT[\d:.]+Z)>");
    // Certaines notifications continuent sur la ligne suivante : on ne demande pas le guillemet fermant.
    static readonly Regex ChannelRx = new Regex(@"(rejoint|quitt\S*|joined|left)\s+(?:the\s+|le\s+)?(?:canal|channel)\s+'(.+?) : (.+)'", RegexOptions.IgnoreCase);
    static readonly Regex LocationRx = new Regex(@"requested inventory for Location\[([^\]]+)\]");
    static readonly Regex JurisdictionRx = new Regex(@"(?:juridiction de|Entered) (.+?)(?: Jurisdiction)?$", RegexOptions.IgnoreCase);
    static readonly Regex TagRx = new Regex("<[^>]+>");
    static readonly Regex RewardRx = new Regex(@"(\d[\d\s.,]*)\s*aUEC", RegexOptions.IgnoreCase);
    static readonly Regex ShopRx = new Regex(@"shopName\[([^\]]*)\].*?client_price\[([\d.]+)\]");
    static readonly Regex QuantumRx = new Regex(@"\|\s*([A-Za-z0-9_]+?)_\d+\[\d+\]\|CSCItemNavigation::OnQuantumDriveArrived");

    // --- Journal de session : événements notables et totaux, remis à zéro quand le jeu recrée son journal.
    class Ev { public long At; public string Kind, Text; }
    static readonly List<Ev> Events = new List<Ev>();
    const int MaxEvents = 40;
    static long SessionStart;
    static int StatMissions, StatQuantum, StatInjuries;
    static long StatEarned, StatSpent;

    static void AddEvent(long at, string kind, string text)
    {
        var e = new Ev { At = at, Kind = kind, Text = text };
        Events.Add(e);
        if (Events.Count > MaxEvents) Events.RemoveAt(0);
        if (History == null) LoadHistory();
        // Au lancement, le Game.log est relu depuis le début : ce qui est déjà noté ne l'est pas deux fois.
        if (!HistorySeen.Add(at + "|" + text)) return;
        History.Add(e);
        if (History.Count > MaxHistory) History.RemoveAt(0);
        JournalRev++;
        if (DryRun && TelePort == 2942) return;
        try { File.AppendAllText(HistoryFile, HistoryLine(e), new UTF8Encoding(false)); } catch (Exception) { }
    }

    // Journal gardé d'une session à l'autre : perso\journal.txt, une ligne par événement (heure, genre, texte).
    const int MaxHistory = 600;
    static List<Ev> History;
    static readonly HashSet<string> HistorySeen = new HashSet<string>();
    static int JournalRev;
    static string HistoryFile { get { return Path.Combine(Path.Combine(Root, "perso"), "journal.txt"); } }
    static string HistoryLine(Ev e) { return e.At + "\t" + e.Kind + "\t" + e.Text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ') + "\n"; }

    static void LoadHistory()
    {
        History = new List<Ev>();
        try
        {
            if (!File.Exists(HistoryFile)) return;
            string[] lines = File.ReadAllLines(HistoryFile, Encoding.UTF8);
            for (int i = Math.Max(0, lines.Length - MaxHistory); i < lines.Length; i++)
            {
                string[] p = lines[i].Split(new[] { '\t' }, 3);
                long at;
                if (p.Length < 3 || !long.TryParse(p[0], out at)) continue;
                if (HistorySeen.Add(p[0] + "|" + p[2])) History.Add(new Ev { At = at, Kind = p[1], Text = p[2] });
            }
            if (lines.Length > MaxHistory * 2)
            {
                var sb = new StringBuilder();
                foreach (var e in History) sb.Append(HistoryLine(e));
                File.WriteAllText(HistoryFile, sb.ToString(), new UTF8Encoding(false));
            }
        }
        catch (Exception) { }
    }

    static string JournalJson()
    {
        lock (StateGate)
        {
            if (History == null) LoadHistory();
            var all = new List<Ev>(History);
            all.Sort((a, b) => a.At.CompareTo(b.At));
            var sb = new StringBuilder("[");
            foreach (var e in all)
            {
                if (sb.Length > 1) sb.Append(',');
                sb.Append("{\"at\":").Append(e.At).Append(",\"kind\":").Append(Json(e.Kind)).Append(",\"text\":").Append(Json(e.Text)).Append('}');
            }
            return sb.Append(']').ToString();
        }
    }

    // Invitation ou demande en cours à l'écran du jeu : affichée en fenêtre sur le panneau jusqu'à ce que le jeu la retire.
    class Ask { public string Id, Kind, Who, Text; public long At; }
    static Ask Prompt;
    static string PendNotice;          // notification écrite sur plusieurs lignes, en cours de lecture
    static long PendAt;
    static int PendLines;
    static readonly Regex NoticeEndRx = new Regex(@"\[(\d+)\], Action: (?:Remove|StartFade)");
    static readonly Regex NoticeIdRx = new Regex(@"^""\s*\[(\d+)\]");

    static string PromptJson()
    {
        var p = Prompt;
        if (p == null) return "null";
        return "{\"id\":" + Json(p.Id) + ",\"kind\":" + Json(p.Kind) + ",\"who\":" + Json(p.Who) + ",\"text\":" + Json(p.Text) + ",\"at\":" + p.At + "}";
    }

    static long ParseAmount(string s)
    {
        var digits = new StringBuilder();
        foreach (char ch in s) { if (ch == '.' || ch == ',') break; if (char.IsDigit(ch)) digits.Append(ch); }
        long v;
        return long.TryParse(digits.ToString(), out v) ? v : 0;
    }

    // Classe une notification du HUD pour le journal ; null si elle n'y a pas sa place.
    static string NoticeKind(string lower)
    {
        Func<string[], bool> starts = a => { foreach (string x in a) if (lower.StartsWith(x)) return true; return false; };
        Func<string[], bool> has = a => { foreach (string x in a) if (lower.Contains(x)) return true; return false; };
        if (has(new[] { "party", "friend", "membre", "member joined", "member left", "chef d'équipe", " groupe", "expulsé", " ami" })
            || starts(new[] { "groupe", "vous avez créé" })) return "groupe";
        if (starts(new[] { "nouvelle mission", "nouvel objectif", "mission ", "objectif ", "contrat ", "new mission", "new objective", "objective ", "contract " })
            || lower.Contains("échou")) return "mission";
        if (lower.Contains("auec") || starts(new[] { "transaction " })) return "argent";
        if (starts(new[] { "blessure", "lit médicalisé" }) || has(new[] { "services d'urgence", "injury", "medical bed", "emergency services" })) return "sante";
        if (has(new[] { "voyage quanti", "voyage quantum", "quantum travel" })) return "quantique";
        if (lower.Contains("hangar")) return "hangar";
        if (ChannelRx.IsMatch(lower)) return "vaisseau";
        if (has(new[] { "propriété privée", "private property", "zone réglementée", "restricted area", "armistice", "juridiction", "jurisdiction", "surveill", "monitored" })) return "zone";
        return null;
    }

    // "Anvil Terrapin Medic" -> "_terrapin_medic", pour reconnaître son propre vaisseau dans "ANVL_Terrapin_Medic_123".
    static string ShipKey(string ship)
    {
        if (string.IsNullOrEmpty(ship)) return null;
        var words = ship.Trim().Split(' ');
        if (words.Length < 2) return null;
        return "_" + string.Join("_", words, 1, words.Length - 1).ToLowerInvariant();
    }

    static string PickLog()
    {
        string best = null;
        DateTime newest = DateTime.MinValue;
        foreach (var c in LogCandidates)
        {
            try
            {
                if (!File.Exists(c)) continue;
                var t = File.GetLastWriteTimeUtc(c);
                if (best == null || t > newest) { best = c; newest = t; }
            }
            catch (Exception) { }
        }
        return best ?? (LogCandidates.Length > 0 ? LogCandidates[0] : null);
    }

    static void SetChannel(string log)
    {
        string dir = Path.GetDirectoryName(log);
        string version = null;
        try
        {
            var m = VersionRx.Match(File.ReadAllText(Path.Combine(dir, "build_manifest.id")));
            if (m.Success) version = m.Groups[1].Value;
        }
        catch (Exception) { }
        lock (StateGate) { Channel = Path.GetFileName(dir).ToUpperInvariant(); GameVersion = version; }
    }

    static void FollowLog()
    {
        long pos = 0;
        int tick = 0;
        SetChannel(LogPath);
        while (true)
        {
            // Toutes les 2 s : si un autre canal écrit plus récemment (PTU lancé après LIVE...), on bascule dessus.
            if (++tick % 4 == 0 && LogCandidates.Length > 1)
            {
                string next = PickLog();
                if (next != null && next != LogPath)
                {
                    LogPath = next;
                    pos = 0;
                    ResetState();
                    SetChannel(next);
                    Log("canal du jeu : " + Channel + (GameVersion != null ? " " + GameVersion : "") + " (" + next + ")");
                }
            }
            try
            {
                using (var f = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    // Fichier plus court qu'avant : le jeu a été relancé et a recréé son journal.
                    if (f.Length < pos) { pos = 0; ResetState(); }
                    if (f.Length > pos)
                    {
                        f.Seek(pos, SeekOrigin.Begin);
                        var bytes = new byte[f.Length - pos];
                        int read = 0, n;
                        while (read < bytes.Length && (n = f.Read(bytes, read, bytes.Length - read)) > 0) read += n;
                        // On s'arrête à la dernière ligne complète, la suite sera relue au prochain tour.
                        int end = read > 0 ? Array.LastIndexOf(bytes, (byte)'\n', read - 1) : -1;
                        if (end >= 0)
                        {
                            foreach (var line in Encoding.UTF8.GetString(bytes, 0, end).Split('\n'))
                                ParseLine(line.TrimEnd('\r'));
                            pos += end + 1;
                        }
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            Thread.Sleep(500);
        }
    }

    static void ResetState()
    {
        lock (StateGate)
        {
            Location = Jurisdiction = Notice = null;
            LocationAt = JurisdictionAt = NoticeAt = ArmisticeAt = 0;
            Armistice = Monitored = -1;
            Ship = ShipOwner = null;
            ShipAt = PilotSeatLeftAt = 0;
            OnBoard = -1;
            Events.Clear();
            Prompt = null;
            PendNotice = null;
            SessionStart = 0;
            StatMissions = StatQuantum = StatInjuries = 0;
            StatEarned = StatSpent = 0;
        }
    }

    static void ParseLine(string line)
    {
        if (PendNotice != null)
        {
            string rest = TimeRx.Replace(line, "").Trim();
            int q = rest.IndexOf('"');
            if (q < 0 && ++PendLines < 5) { PendNotice += "\n" + rest; return; }
            string full = PendNotice;
            PendNotice = null;
            if (q >= 0) { lock (StateGate) HandleNotice(full + "\n" + rest.Substring(0, q), rest.Substring(q), PendAt); return; }
        }
        var done = line.Contains("], Action: ") ? NoticeEndRx.Match(line) : null;
        if (done != null && done.Success)
        {
            lock (StateGate) if (Prompt != null && Prompt.Id == done.Groups[1].Value) Prompt = null;
            return;
        }
        bool isNotice = line.Contains("Added notification");
        bool seatLeft = line.Contains("ClearDriver");
        bool shop = line.Contains("SendShopBuyRequest");
        bool quantum = line.Contains("OnQuantumDriveArrived");
        bool started = line.Contains("Log started on");
        if (!isNotice && !seatLeft && !shop && !quantum && !started && !line.Contains("requested inventory")) return;

        long at = 0;
        var tm = TimeRx.Match(line);
        DateTime dt;
        if (tm.Success && DateTime.TryParse(tm.Groups[1].Value, null, System.Globalization.DateTimeStyles.AdjustToUniversal, out dt))
            at = (long)(dt - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;

        lock (StateGate)
        {
            // Le jeu n'écrit rien quand on s'assoit, seulement quand on quitte le siège pilote.
            if (seatLeft) { PilotSeatLeftAt = at; return; }
            if (started) { SessionStart = at; return; }
            if (shop)
            {
                var sm = ShopRx.Match(line);
                if (sm.Success)
                {
                    long price = ParseAmount(sm.Groups[2].Value);
                    StatSpent += price;
                    AddEvent(at, "achat", "Achat : " + price.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("fr-FR")) + " aUEC");
                }
                return;
            }
            if (quantum)
            {
                // Le jeu note les arrivées de tous les vaisseaux proches : on ne garde que le sien.
                var qm = QuantumRx.Match(line);
                string key = OnBoard == 1 ? ShipKey(Ship) : null;
                if (qm.Success && key != null && ("_" + qm.Groups[1].Value.ToLowerInvariant() + "_").Contains(key + "_"))
                {
                    StatQuantum++;
                    AddEvent(at, "quantique", "Arrivée en quantique");
                }
                return;
            }

            var lm = LocationRx.Match(line);
            if (lm.Success) { Location = lm.Groups[1].Value; LocationAt = at; return; }

            const string mark = "Added notification \"";
            int from = line.IndexOf(mark);
            if (from < 0) return;
            from += mark.Length;
            int close = line.IndexOf('"', from);
            if (close < 0) { PendNotice = line.Substring(from); PendAt = at; PendLines = 0; return; }
            HandleNotice(line.Substring(from, close - from), line.Substring(close), at);
        }
    }

    // Notification complète du jeu (une ou plusieurs lignes) ; tail : la suite de la ligne, qui porte son numéro.
    static void HandleNotice(string raw, string tail, long at)
    {
        var parts = new List<string>();
        foreach (string part in TagRx.Replace(raw, "").Split('\n'))
        {
            string t = Regex.Replace(part, @"~mission\([^)]*\)", "…").Trim().Trim(':').Trim();
            if (t.Length > 0) parts.Add(t);
        }
        if (parts.Count == 0) return;
        string text = string.Join(" — ", parts.ToArray());
        Notice = text; NoticeAt = at;
        string low = text.ToLowerInvariant();
        bool shared = low.StartsWith("contract shared") || low.StartsWith("contrat partagé");
        if (shared || (parts.Count > 1 && low.EndsWith("?")))
        {
            var id = NoticeIdRx.Match(tail);
            if (id.Success) Prompt = new Ask { Id = id.Groups[1].Value, At = at, Who = shared ? "" : parts[0], Text = shared ? text : parts[parts.Count - 1],
                Kind = shared ? "contrat" : low.Contains("party") || low.Contains("groupe") ? "groupe" : low.Contains("friend") || low.Contains(" ami") ? "ami" : "autre" };
        }
        string kind = NoticeKind(low);
        if (kind != null)
        {
            AddEvent(at, kind, text);
            if (low.StartsWith("mission terminée") || low.StartsWith("mission complete") || low.StartsWith("contract complete")) StatMissions++;
            if (low.StartsWith("blessure") || low.Contains("injury")) StatInjuries++;
            if (kind == "argent")
            {
                var rm = RewardRx.Match(text);
                if (rm.Success) StatEarned += ParseAmount(rm.Groups[1].Value);
            }
        }

        var cm = ChannelRx.Match(text);
        if (cm.Success)
        {
            string verb = cm.Groups[1].Value.ToLowerInvariant();
            bool joined = verb == "rejoint" || verb == "joined";
            // On ignore la sortie d'un autre vaisseau que celui où l'on est (changement d'équipage).
            if (joined || Ship == null || Ship == cm.Groups[2].Value)
            {
                Ship = cm.Groups[2].Value;
                ShipOwner = cm.Groups[3].Value;
                OnBoard = joined ? 1 : 0;
                ShipAt = at;
            }
            return;
        }

        string lower = text.ToLowerInvariant();
        bool leaving = lower.StartsWith("départ") || lower.StartsWith("sortie") || lower.Contains("leaving") || lower.Contains("exit");
        if (lower.Contains("armistice")) { Armistice = leaving ? 0 : 1; ArmisticeAt = at; }
        else if (lower.Contains("surveill") || lower.Contains("monitored")) Monitored = leaving ? 0 : 1;
        else if (lower.Contains("juridiction") || lower.Contains("jurisdiction"))
        {
            var jm = JurisdictionRx.Match(text);
            if (jm.Success) { Jurisdiction = jm.Groups[1].Value; JurisdictionAt = at; }
        }
    }

    static string StateJson()
    {
        lock (StateGate)
        {
            return "{\"tele\":" + (TeleJson == null ? "null" : "{\"at\":" + TeleAt + ",\"data\":" + TeleJson + ",\"events\":[" + string.Join(",", TeleEvents) + "]}")
                + ",\"teleOn\":" + (TelePort > 0 ? "true" : "false") + ",\"teleRefused\":" + (TeleRefused ? "true" : "false") + ",\"trig\":" + TrigCount()
                + ",\"log\":" + (LogPath != null ? "true" : "false")
                + ",\"channel\":" + Json(Channel) + ",\"gameVersion\":" + Json(GameVersion)
                + ",\"location\":" + Json(Location) + ",\"locationAt\":" + LocationAt
                + ",\"jurisdiction\":" + Json(Jurisdiction) + ",\"jurisdictionAt\":" + JurisdictionAt
                + ",\"armistice\":" + (Armistice < 0 ? "null" : Armistice == 1 ? "true" : "false") + ",\"armisticeAt\":" + ArmisticeAt
                + ",\"monitored\":" + (Monitored < 0 ? "null" : Monitored == 1 ? "true" : "false")
                + ",\"notice\":" + Json(Notice) + ",\"noticeAt\":" + NoticeAt
                + ",\"onBoard\":" + (OnBoard < 0 ? "null" : OnBoard == 1 ? "true" : "false")
                + ",\"ship\":" + Json(Ship) + ",\"shipOwner\":" + Json(ShipOwner) + ",\"shipAt\":" + ShipAt
                + ",\"pilotSeatLeftAt\":" + PilotSeatLeftAt
                + ",\"events\":" + EventsJson()
                + ",\"journalRev\":" + JournalRev + ",\"prompt\":" + PromptJson()
                + ",\"stats\":{\"sessionStart\":" + SessionStart + ",\"missions\":" + StatMissions + ",\"quantum\":" + StatQuantum
                + ",\"injuries\":" + StatInjuries + ",\"earned\":" + StatEarned + ",\"spent\":" + StatSpent + "}"
                + ",\"now\":" + (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds
                + "}";
        }
    }

    static string EventsJson()
    {
        var sb = new StringBuilder("[");
        for (int i = 0; i < Events.Count; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append("{\"at\":").Append(Events[i].At).Append(",\"kind\":").Append(Json(Events[i].Kind)).Append(",\"text\":").Append(Json(Events[i].Text)).Append('}');
        }
        return sb.Append(']').ToString();
    }

    static string Json(string s)
    {
        if (s == null) return "null";
        var sb = new StringBuilder("\"");
        foreach (char ch in s)
        {
            if (ch == '"' || ch == '\\') sb.Append('\\').Append(ch);
            else if (ch < ' ') sb.Append("\\u").Append(((int)ch).ToString("x4"));
            else sb.Append(ch);
        }
        return sb.Append('"').ToString();
    }

    // --- Télémétrie du jeu (gRPC local de Star Citizen, facultative) ---------------------------------
    // Le jeu expose 127.0.0.1:2942 quand la variable d'environnement GRPC_CLIENT_SERVER_ENABLED=true est posée
    // (LIVE 4.10.x). Client minimal sans dépendance : HTTP/2 en clair, un seul appel en LECTURE SEULE
    // (TelemetryStream). Le seul appel qui agit sur le jeu est TrigSend, sur appui d'un bouton du panneau.
    public static int TelePort = 0;           // perso\config.json "telemetrie" : 2942 pour l'activer (activer-telemetrie.ps1) ; 0 = désactivée (défaut)
    static string TelePass = "";              // mot de passe du jeu (5.0+), jamais journalisé ni renvoyé à la tablette
    static volatile TcpClient TeleTcp;        // connexion en cours, coupée quand le mot de passe change
    static readonly AutoResetEvent TeleWake = new AutoResetEvent(false);
    static volatile string[] TrigNames;       // actions que le jeu accepte de déclencher, null hors connexion
    static readonly object TrigGate = new object();
    static volatile bool TeleRefused;         // le jeu a fermé l'appel sans rien envoyer (mot de passe absent ou faux)
    static string TeleJson;                   // dernier état décodé (objet JSON)
    static long TeleAt;                       // heure de réception (ms depuis 1970)
    static readonly List<string> TeleEvents = new List<string>();   // derniers événements { "type": n, "at": ms }
    const string TeleMethod = "/sc.game.telemetry.v1.GameTelemetryService/TelemetryStream";

    // Schéma des messages (sc_telemetry_v1.proto) : "numéro nom genre [type]" ; genres : m message, s texte,
    // b booléen, e énumération (nombre), u entier, i entier signé 32 bits, l entier 64 bits, f flottant, d double ; préfixe r = répété.
    static readonly Dictionary<string, string> TeleSchema = new Dictionary<string, string> {
        { "Resp", "3 vehicle m Vehicle;4 weapons m Weapons;6 actor m Actor;9 game m Game" },
        { "Vehicle", "2 state m VState" },
        { "VState", "1 name s;2 class_name s;3 manufacturer s;4 type e;5 lights_enabled b;6 doors m Doors;7 annunciators m Ann;8 flight m Flight;9 power m Power;10 shields m Shields;11 health f;12 master_mode m Master;13 quantum_travel m QTravel" },
        // Ajouts de la 5.0
        { "QTravel", "1 state e;2 spool_ratio f;3 calibration_ratio f;4 destination m Place;5 eta_seconds f;6 remaining_distance_m d" },
        { "Place", "1 id s;2 display_name s" },
        { "Location", "1 hierarchy rm Place;2 jurisdiction m Place;3 armistice_zone b" },
        { "Contract", "1 revision u;2 details m CDetails" },
        { "CDetails", "2 title s;3 giver_name s;4 current_objective m Objective;5 objectives_completed u;6 objectives_total u;7 ends_at_unix_ms l" },
        { "Objective", "1 text s" },
        { "Game", "1 state e;2 menu_open b;3 game_mode s;5 debug m GDebug" },
        { "GDebug", "1 fps f;2 frame_time_ms f;3 main_thread_ms f;4 render_thread_ms f;5 gpu_ms f;6 vram m Vram;7 network m Net;8 server m Srv" },
        { "Vram", "1 used_mb u;2 budget_mb u" },
        { "Net", "1 ping_ms f;2 packet_loss_percent f;3 bits_per_second_in u;4 bits_per_second_out u" },
        { "Srv", "1 fps f;2 min_frame_time_ms f;3 max_frame_time_ms f;4 hitch_count u" },
        { "Doors", "1 open_state e;2 lock_state e" },
        { "Ann", "1 pwr e;2 wpn e;3 thr e;4 shld e;5 cool e;6 qdrv e;7 radr e;8 prox e;9 hit e;10 misl e" },
        { "Flight", "1 state m FState;2 settings m FSet;3 instruments m Instr" },
        { "FState", "1 is_landed b;2 gear e;3 vtol e;4 transformation e" },
        { "Av", "1 enabled b;2 active b" },
        { "FSet", "1 ifcs_coupled m Av;2 ifcs_esp m Av;3 ifcs_gravity_compensation m Av;4 ifcs_g_safe m Av;5 ifcs_cruise_mode m Av;6 ifcs_spacebreak_enables_boost b;7 ifcs_speed_limiter m Av;8 ifcs_proximity_assist m Av;9 ifcs_proximity_assist_landing m Av;10 ifcs_stability m Av;11 ifcs_core m Av;12 advanced_hud_enabled_scm b;13 advanced_hud_enabled_nav b;14 advanced_hud_labels b;15 course_prediction b;16 ifcs_wind_compensation m Av;17 ifcs_g_safe_disabled_by_boost b;18 ifcs_command_behaviour m Av;19 flight_light_amplification b" },
        { "Instr", "1 speed f;2 hydrogen_fuel f;3 quantum_fuel f;4 g_meter m Gauge;5 boost m Boost;6 altitude f;7 radar_altitude f;8 vertical_speed_indicator f;9 atmospheric_density f;10 heading f" },
        { "Gauge", "1 current f;2 max f" },
        { "Boost", "1 engaged b;2 output f;3 reserves f;4 critical b" },
        { "Power", "1 powerplants b;2 engines b;3 weapons b;4 coolers b;5 life_support b;6 gravity_generators b;7 sensors b;8 shield_generators b;9 shield_emitters b" },
        { "Shields", "1 level f;2 faces rf" },
        { "Master", "1 mode e;2 spooled b" },
        { "Weapons", "1 settings m WSet;2 preset_index u;3 preset_name s;4 weapons rm Weapon;5 countermeasures rm CM" },
        { "WSet", "1 fallback_convergence_distance b;2 magnified_ui b;3 precision_lines b;4 staggered_fire b;5 use_lag_pips b;6 use_single_pips b;7 use_fading_pips b;8 gimbals_locked b" },
        { "Weapon", "1 name s;2 is_powered b;3 ready_to_fire b;4 contained_in_preset b" },
        { "CM", "1 type e;2 amount u" },
        { "Events", "1 events rm Event" },
        { "Event", "1 type e" },
        { "Actor", "1 vitals m Vitals;2 state m AState;3 environment m Env" },
        { "Vitals", "1 health m Gauge;2 oxygen m Gauge;3 hunger m Gauge;4 thirst m Gauge;5 body_temperature m Gauge;7 heart_rate f;8 gravity f;9 pressure f;10 intoxication_level i" },
        { "AState", "1 locomotion e;2 crew_role e;3 seat_name s;4 uec_balance u;5 operator_mode e;6 location m Location;7 tracked_contract m Contract;8 crime_stat u" },
        { "Env", "1 external_temperature f;2 ambient_radiation_rate f;3 breathable_atmosphere b" },
    };

    class TeleField { public string Name, Kind, Type; public bool Rep; }
    static readonly Dictionary<string, Dictionary<int, TeleField>> TeleTypes = TeleCompile();

    static Dictionary<string, Dictionary<int, TeleField>> TeleCompile()
    {
        var all = new Dictionary<string, Dictionary<int, TeleField>>();
        foreach (var kv in TeleSchema)
        {
            var map = new Dictionary<int, TeleField>();
            foreach (string spec in kv.Value.Split(';'))
            {
                string[] p = spec.Split(' ');
                var f = new TeleField { Name = p[1], Kind = p[2], Type = p.Length > 3 ? p[3] : null };
                if (f.Kind.StartsWith("r")) { f.Rep = true; f.Kind = f.Kind.Substring(1); }
                map[int.Parse(p[0])] = f;
            }
            all[kv.Key] = map;
        }
        return all;
    }

    static ulong TeleVarint(byte[] b, ref int i)
    {
        ulong v = 0;
        for (int s = 0; s < 64; s += 7)
        {
            byte c = b[i++];
            v |= (ulong)(c & 0x7F) << s;
            if (c < 0x80) return v;
        }
        throw new InvalidDataException("varint trop long");
    }

    static string TeleNum(float f)
    {
        if (float.IsNaN(f) || float.IsInfinity(f)) return "null";
        return f.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
    }

    // Décode un message protobuf selon le schéma et l'écrit en JSON. Les champs inconnus sont sautés.
    static void TeleDecode(byte[] b, int start, int end, string type, StringBuilder sb)
    {
        Dictionary<int, TeleField> map;
        TeleTypes.TryGetValue(type, out map);
        var single = new List<KeyValuePair<string, string>>();
        var lists = new Dictionary<string, List<string>>();
        int i = start;
        while (i < end)
        {
            ulong key = TeleVarint(b, ref i);
            int num = (int)(key >> 3), wire = (int)(key & 7);
            TeleField f = null;
            if (map != null) map.TryGetValue(num, out f);
            string val = null;
            if (wire == 0)
            {
                ulong v = TeleVarint(b, ref i);
                if (f != null) val = f.Kind == "b" ? (v != 0 ? "true" : "false") : f.Kind == "i" ? ((int)(long)v).ToString() : f.Kind == "l" ? ((long)v).ToString() : v.ToString();
            }
            else if (wire == 5)
            {
                if (f != null) val = TeleNum(BitConverter.ToSingle(b, i));
                i += 4;
            }
            else if (wire == 1)
            {
                if (f != null && f.Kind == "d")
                {
                    double d = BitConverter.ToDouble(b, i);
                    val = double.IsNaN(d) || double.IsInfinity(d) ? "null" : d.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
                }
                i += 8;
            }
            else if (wire == 2)
            {
                int n = (int)TeleVarint(b, ref i);
                if (f != null)
                {
                    if (f.Kind == "s") val = Json(Encoding.UTF8.GetString(b, i, n));
                    else if (f.Kind == "m") { var sub = new StringBuilder(); TeleDecode(b, i, i + n, f.Type, sub); val = sub.ToString(); }
                    else if (f.Kind == "f")   // flottants répétés « packed »
                    {
                        List<string> l;
                        if (!lists.TryGetValue(f.Name, out l)) lists[f.Name] = l = new List<string>();
                        for (int k = i; k + 4 <= i + n; k += 4) l.Add(TeleNum(BitConverter.ToSingle(b, k)));
                    }
                }
                i += n;
            }
            else throw new InvalidDataException("type de champ " + wire);
            if (f == null || val == null) continue;
            if (f.Rep)
            {
                List<string> l;
                if (!lists.TryGetValue(f.Name, out l)) lists[f.Name] = l = new List<string>();
                l.Add(val);
            }
            else single.Add(new KeyValuePair<string, string>(f.Name, val));
        }
        if (i != end) throw new InvalidDataException("message tronque");
        // Contrat suivi : le détail n'arrive qu'au changement, ensuite le jeu ne répète que le numéro de révision.
        if (type == "Contract")
        {
            string rev = "0", details = null;
            foreach (var kv in single) { if (kv.Key == "revision") rev = kv.Value; else if (kv.Key == "details") details = kv.Value; }
            if (details != null) { ContractRev = rev; ContractDetails = details; }
            else if (ContractDetails != null && rev == ContractRev) single.Add(new KeyValuePair<string, string>("details", ContractDetails));
        }
        sb.Append('{');
        bool first = true;
        foreach (var kv in single) { if (!first) sb.Append(','); first = false; sb.Append('"').Append(kv.Key).Append("\":").Append(kv.Value); }
        foreach (var kv in lists) { if (!first) sb.Append(','); first = false; sb.Append('"').Append(kv.Key).Append("\":[").Append(string.Join(",", kv.Value)).Append(']'); }
        sb.Append('}');
    }

    static string ContractRev, ContractDetails;   // dernier détail reçu pendant cette connexion

    static void TeleMessage(byte[] b, int start, int len)
    {
        var sb = new StringBuilder();
        TeleDecode(b, start, start + len, "Resp", sb);
        long now = (long)(DateTime.UtcNow - new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalMilliseconds;
        // Les événements (apparition, mort, siège…) n'arrivent qu'une fois : ils sont gardés à part.
        var ev = new List<string>();
        int i = start, end = start + len;
        while (i < end)
        {
            ulong key = TeleVarint(b, ref i);
            int wire = (int)(key & 7);
            if (wire == 0) { TeleVarint(b, ref i); continue; }
            if (wire == 5) { i += 4; continue; }
            if (wire == 1) { i += 8; continue; }
            int n = (int)TeleVarint(b, ref i);
            if ((key >> 3) == 5)
                for (int k = i; k < i + n; )
                {
                    ulong k2 = TeleVarint(b, ref k);
                    int n2 = (int)TeleVarint(b, ref k);
                    if ((k2 >> 3) == 1) { var e = new StringBuilder(); TeleDecode(b, k, k + n2, "Event", e); ev.Add(e.ToString().TrimEnd('}') + ",\"at\":" + now + "}"); }
                    k += n2;
                }
            i += n;
        }
        lock (StateGate)
        {
            TeleJson = sb.ToString();
            TeleAt = now;
            foreach (string e in ev)
            {
                if (e.Contains("\"type\":2,")) AddEvent(now, "sante", "Mort");
                else if (e.Contains("\"type\":5,")) AddEvent(now, "sante", "Réapparition");
                else if (e.Contains("\"type\":6,")) AddEvent(now, "sante", "À terre");
            }
            foreach (string e in ev) { TeleEvents.Add(e); if (TeleEvents.Count > 20) TeleEvents.RemoveAt(0); }
        }
    }

    static void TeleFrame(Stream s, int type, int flags, int stream, byte[] payload)
    {
        var f = new byte[9 + payload.Length];
        f[0] = (byte)(payload.Length >> 16); f[1] = (byte)(payload.Length >> 8); f[2] = (byte)payload.Length;
        f[3] = (byte)type; f[4] = (byte)flags;
        f[5] = (byte)(stream >> 24); f[6] = (byte)(stream >> 16); f[7] = (byte)(stream >> 8); f[8] = (byte)stream;
        Buffer.BlockCopy(payload, 0, f, 9, payload.Length);
        s.Write(f, 0, f.Length);
    }

    static byte[] TeleU32(uint v) { return new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v }; }

    static void TeleReadFull(Stream s, byte[] b, int len)
    {
        for (int done = 0; done < len; )
        {
            int r = s.Read(b, done, len - done);
            if (r <= 0) throw new EndOfStreamException();
            done += r;
        }
    }

    // perso\telemetrie.key : mot de passe chiffré par Windows pour ce compte (DPAPI), au format de
    // ConvertFrom-SecureString (hexadécimal). Relu à chaque connexion : un changement vaut sans relancer.
    static string TeleKeyFile { get { return Path.Combine(Path.Combine(Root, "perso"), "telemetrie.key"); } }

    static byte[] TeleDpapi(string method, byte[] data)
    {
        var asm = System.Reflection.Assembly.Load("System.Security, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b03f5f7f11d50a3a");
        var scope = Enum.ToObject(asm.GetType("System.Security.Cryptography.DataProtectionScope"), 0);   // CurrentUser
        return (byte[])asm.GetType("System.Security.Cryptography.ProtectedData").GetMethod(method).Invoke(null, new object[] { data, null, scope });
    }

    static void TeleLoadPass()
    {
        try
        {
            if (!File.Exists(TeleKeyFile)) { TelePass = ""; return; }
            string hex = File.ReadAllText(TeleKeyFile).Trim();
            var blob = new byte[hex.Length / 2];
            for (int i = 0; i < blob.Length; i++) blob[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            TelePass = Encoding.Unicode.GetString(TeleDpapi("Unprotect", blob));
        }
        catch (Exception) { TelePass = ""; }
    }

    // Saisie depuis le panneau (POST, dans le corps) : enregistre puis se reconnecte aussitôt.
    static void TeleSetPass(Stream s, byte[] body)
    {
        string pass = Encoding.UTF8.GetString(body ?? new byte[0]).Trim();
        if (!Regex.IsMatch(pass, @"^[\x20-\x7E]{1,1000}$")) { Reply(s, 400, "mot de passe vide ou caracteres non acceptes"); return; }
        try
        {
            string hex = BitConverter.ToString(TeleDpapi("Protect", Encoding.Unicode.GetBytes(pass))).Replace("-", "").ToLowerInvariant();
            File.WriteAllText(TeleKeyFile, hex);
        }
        catch (Exception) { Reply(s, 500, "mot de passe non enregistre"); return; }
        Log("telemetrie : mot de passe du jeu mis a jour");
        TeleRefused = false;
        TeleJson = null;
        var tcp = TeleTcp;
        if (tcp != null) try { tcp.Close(); } catch (Exception) { }
        TeleWake.Set();
        Reply(s, 200, "ok");
    }

    // Début d'une connexion HTTP/2 et appel gRPC : réglages, en-têtes, message.
    static byte[] TeleHello(string method, byte[] payload)
    {
        var hello = new MemoryStream();
        byte[] preface = Encoding.ASCII.GetBytes("PRI * HTTP/2.0\r\n\r\nSM\r\n\r\n");
        hello.Write(preface, 0, preface.Length);
        TeleFrame(hello, 4, 0, 0, new byte[] { 0, 2, 0, 0, 0, 0, 0, 4, 0x7F, 0xFF, 0xFF, 0xFF });   // pas de push, grande fenêtre
        TeleFrame(hello, 8, 0, 0, TeleU32(0x7FFF0000));                                             // fenêtre de connexion
        // En-têtes HPACK sans compression : POST, http, chemin, hôte, application/grpc, te: trailers.
        var h = new MemoryStream();
        Action<byte[]> put = x => h.Write(x, 0, x.Length);
        Action<string> str = x => { byte[] t = Encoding.ASCII.GetBytes(x); h.WriteByte((byte)t.Length); put(t); };
        h.WriteByte(0x83); h.WriteByte(0x86);
        h.WriteByte(0x04); str(method);
        h.WriteByte(0x01); str("127.0.0.1:" + TelePort);
        h.WriteByte(0x0F); h.WriteByte(0x10); str("application/grpc");
        h.WriteByte(0x00); str("te"); str("trailers");
        if (!string.IsNullOrEmpty(TelePass))
        {
            // authorization (index statique 23), marqué « jamais indexé » ; longueur en entier HPACK sur 7 bits.
            byte[] auth = Encoding.ASCII.GetBytes("Bearer " + TelePass);
            h.WriteByte(0x1F); h.WriteByte(0x08);
            if (auth.Length < 127) h.WriteByte((byte)auth.Length);
            else
            {
                h.WriteByte(127);
                int n = auth.Length - 127;
                while (n >= 128) { h.WriteByte((byte)(n % 128 + 128)); n /= 128; }
                h.WriteByte((byte)n);
            }
            put(auth);
        }
        TeleFrame(hello, 1, 4, 1, h.ToArray());
        // Message gRPC : non compressé, longueur sur 4 octets, contenu ; fin du flux montant.
        var msg = new byte[5 + payload.Length];
        Buffer.BlockCopy(TeleU32((uint)payload.Length), 0, msg, 1, 4);
        Buffer.BlockCopy(payload, 0, msg, 5, payload.Length);
        TeleFrame(hello, 0, 1, 1, msg);
        return hello.ToArray();
    }

    // Appel gRPC simple (une question, une réponse). null : pas de réponse ou refus du jeu.
    static byte[] TeleCall(string method, byte[] payload, int timeoutMs)
    {
        using (var tcp = new TcpClient())
        {
            var ar = tcp.BeginConnect(IPAddress.Loopback, TelePort, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(1000) || !tcp.Connected) return null;
            tcp.EndConnect(ar);
            tcp.NoDelay = true;
            var s = tcp.GetStream();
            s.ReadTimeout = timeoutMs;
            byte[] first = TeleHello(method, payload);
            s.Write(first, 0, first.Length);
            var data = new MemoryStream();
            var head = new byte[9];
            while (true)
            {
                TeleReadFull(s, head, 9);
                int len = (head[0] << 16) | (head[1] << 8) | head[2], type = head[3], flags = head[4];
                int stream = ((head[5] & 0x7F) << 24) | (head[6] << 16) | (head[7] << 8) | head[8];
                if (len > (1 << 24)) throw new InvalidDataException("trame trop grande");
                var p = new byte[len];
                TeleReadFull(s, p, len);
                if (type == 0 && stream == 1)
                {
                    bool padded = (flags & 0x8) != 0;
                    data.Write(p, padded ? 1 : 0, len - (padded ? p[0] + 1 : 0));
                }
                else if (type == 3 || type == 7) return null;
                else if (type == 4 && (flags & 1) == 0) TeleFrame(s, 4, 1, 0, new byte[0]);
                else if (type == 6 && (flags & 1) == 0) TeleFrame(s, 6, 1, 0, p);
                if (stream == 1 && (type == 0 || type == 1) && (flags & 1) != 0) break;
            }
            byte[] all = data.ToArray();
            if (all.Length < 5 || all[0] != 0) return null;
            int n = (all[1] << 24) | (all[2] << 16) | (all[3] << 8) | all[4];
            if (n < 0 || n > all.Length - 5) return null;
            var r = new byte[n];
            Buffer.BlockCopy(all, 5, r, 0, n);
            return r;
        }
    }

    static ulong TeleVar(byte[] b, ref int i)
    {
        ulong v = 0;
        for (int shift = 0; ; shift += 7) { byte c = b[i++]; v |= (ulong)(c & 0x7F) << shift; if (c < 128) return v; }
    }

    static int TrigCount() { var t = TrigNames; return t == null ? 0 : t.Length; }

    static readonly string[] TrigStatus = { "inconnu", "ok", "action_inconnue", "indisponible", "trop_rapide", "echec", "maintien_refuse", "filtree" };

    // Appel direct d'une action du jeu (TriggerGameAction), sans touche. Seulement un nom de la liste donnée par le jeu,
    // et une seule action par appui : aucune répétition ni enchaînement automatique.
    static void TrigSend(Stream s, Dictionary<string, string> q)
    {
        string name; q.TryGetValue("n", out name);
        var known = TrigNames;
        string result;
        if (known == null || name == null || Array.IndexOf(known, name) < 0) result = "action_inconnue";
        else if (DryRun && TelePort == 2942) result = "ok";   // simulation : rien n'est envoyé au vrai jeu
        else
        {
            byte[] n = Encoding.UTF8.GetBytes(name);
            var m = new MemoryStream();
            m.WriteByte(0x0A); m.WriteByte((byte)n.Length); m.Write(n, 0, n.Length);   // action_name ; noms du jeu < 128 octets
            byte[] r = null;
            try { lock (TrigGate) r = n.Length < 128 ? TeleCall("/sc.game.telemetry.v1.GameTelemetryService/TriggerGameAction", m.ToArray(), 1500) : null; }
            catch (Exception) { }
            if (r == null) result = "sans_reponse";
            else
            {
                int status = 0;
                try
                {
                    for (int i = 0; i < r.Length; )
                    {
                        int key = (int)TeleVar(r, ref i);
                        if ((key & 7) == 0) { int v = (int)TeleVar(r, ref i); if (key >> 3 == 1) status = v; }
                        else if ((key & 7) == 2) { int l = (int)TeleVar(r, ref i); i += l; }
                        else break;
                    }
                }
                catch (Exception) { }
                result = status > 0 && status < TrigStatus.Length ? TrigStatus[status] : "inconnu";
            }
        }
        Log("action directe " + Regex.Replace(name ?? "", @"[^\w]", "") + " : " + result);
        Reply(s, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"r\":" + Json(result) + "}"));
    }

    // Actions que le jeu accepte de déclencher (ListTriggerableActions, lecture seule) : perso\actions-jeu.json.
    static void TeleListActions()
    {
        try
        {
            byte[] r = TeleCall("/sc.game.telemetry.v1.GameTelemetryService/ListTriggerableActions", new byte[0], 5000);
            if (r == null) { Log("actions du jeu : liste refusee (option Telemetry Trigger Actions sur Oui ?)"); return; }
            var rows = new List<string>();
            var names = new List<string>();
            for (int i = 0; i < r.Length; )
            {
                int key = (int)TeleVar(r, ref i);
                if ((key & 7) != 2) { if ((key & 7) == 0) { TeleVar(r, ref i); continue; } throw new InvalidDataException("champ inattendu"); }
                int end = (int)TeleVar(r, ref i); end += i;
                if (key >> 3 != 1) { i = end; continue; }
                string name = "", cat = ""; bool hold = false;
                while (i < end)
                {
                    int k = (int)TeleVar(r, ref i);
                    if ((k & 7) == 0) { ulong v = TeleVar(r, ref i); if (k >> 3 == 3) hold = v != 0; }
                    else if ((k & 7) == 2)
                    {
                        int n = (int)TeleVar(r, ref i);
                        string t = Encoding.UTF8.GetString(r, i, n); i += n;
                        if (k >> 3 == 1) name = t; else if (k >> 3 == 2) cat = t;
                    }
                    else throw new InvalidDataException("champ inattendu");
                }
                i = end;
                if (!hold) names.Add(name);   // actions à maintenir : le jeu veut une durée fixe, le clavier reste meilleur
                rows.Add("{\"name\":" + Json(name) + ",\"category\":" + Json(cat) + ",\"hold\":" + (hold ? "true" : "false") + "}");
            }
            File.WriteAllText(Path.Combine(Path.Combine(Root, "perso"), "actions-jeu.json"), "[\n" + string.Join(",\n", rows.ToArray()) + "\n]", new UTF8Encoding(false));
            TrigNames = names.ToArray();
            Log("actions du jeu : " + rows.Count + " declenchables (perso/actions-jeu.json)");
        }
        catch (Exception e) { Log("actions du jeu : liste illisible (" + e.Message + ")"); }
    }

    // Une session : connexion, appel TelemetryStream, lecture jusqu'à la fin du flux ou la coupure.
    static bool TeleSession()
    {
        using (var tcp = new TcpClient())
        {
            var ar = tcp.BeginConnect(IPAddress.Loopback, TelePort, null, null);
            if (!ar.AsyncWaitHandle.WaitOne(1000) || !tcp.Connected) { TeleRefused = false; return false; }
            tcp.EndConnect(ar);
            tcp.NoDelay = true;
            TeleLoadPass();
            ContractRev = ContractDetails = null;
            TeleTcp = tcp;
            var s = tcp.GetStream();
            s.ReadTimeout = 30000;

            byte[] first = TeleHello(TeleMethod, new byte[0]);
            s.Write(first, 0, first.Length);

            var buf = new MemoryStream();
            var head = new byte[9];
            long unacked = 0;
            bool announced = false;
            while (true)
            {
                TeleReadFull(s, head, 9);
                int len = (head[0] << 16) | (head[1] << 8) | head[2], type = head[3], flags = head[4];
                int stream = ((head[5] & 0x7F) << 24) | (head[6] << 16) | (head[7] << 8) | head[8];
                if (len > (1 << 24)) throw new InvalidDataException("trame trop grande");
                var p = new byte[len];
                TeleReadFull(s, p, len);
                if (type == 0 && stream == 1)                     // DATA
                {
                    int pad = (flags & 0x8) != 0 ? p[0] + 1 : 0;
                    buf.Write(p, (flags & 0x8) != 0 ? 1 : 0, len - pad);
                    byte[] all = buf.GetBuffer();
                    int pos = 0, have = (int)buf.Length;
                    while (have - pos >= 5)
                    {
                        int mlen = (all[pos + 1] << 24) | (all[pos + 2] << 16) | (all[pos + 3] << 8) | all[pos + 4];
                        if (have - pos - 5 < mlen) break;
                        if (all[pos] == 0)
                        {
                            try { TeleMessage(all, pos + 5, mlen); }
                            catch (Exception e) { Log("telemetrie : message illisible (" + e.Message + ")"); }
                            if (!announced) { announced = true; TeleRefused = false; Log("telemetrie : donnees du jeu recues"); ThreadPool.QueueUserWorkItem(_ => TeleListActions()); }
                        }
                        pos += 5 + mlen;
                    }
                    var rest = new MemoryStream();
                    rest.Write(all, pos, have - pos);
                    buf = rest;
                    unacked += len;
                    if (unacked > (1 << 20))
                    {
                        TeleFrame(s, 8, 0, 0, TeleU32((uint)unacked));
                        TeleFrame(s, 8, 0, 1, TeleU32((uint)unacked));
                        unacked = 0;
                    }
                    if ((flags & 1) != 0) return true;
                }
                else if (type == 1 && stream == 1 && (flags & 1) != 0)                // en-têtes de fin
                {
                    if (!announced)
                    {
                        if (!TeleRefused) Log("telemetrie : refusee par le jeu, mot de passe " + (string.IsNullOrEmpty(TelePass) ? "absent" : "errone ?") + " (panneau : menu Options)");
                        TeleRefused = true;
                        return false;
                    }
                    return true;
                }
                else if (type == 3 || type == 7) return true;                          // RST_STREAM, GOAWAY
                else if (type == 4 && (flags & 1) == 0) TeleFrame(s, 4, 1, 0, new byte[0]);   // SETTINGS → accusé
                else if (type == 6 && (flags & 1) == 0) TeleFrame(s, 6, 1, 0, p);             // PING → réponse
            }
        }
    }

    static void TeleLoop()
    {
        bool connected = false;
        while (true)
        {
            if (TelePort > 0)
            {
                try
                {
                    if (TeleSession()) connected = true;
                }
                catch (Exception) { }
                TrigNames = null;
                if (connected)
                {
                    connected = false;
                    Log("telemetrie : flux du jeu ferme, nouvel essai dans 3 s");
                }
            }
            TeleWake.WaitOne(TeleRefused ? 15000 : 3000);
        }
    }

    // --- HTTP ----------------------------------------------------------------

    public static void Start(string root, int port, string token, bool dryRun, bool localOnly, string logPath)
    {
        Root = root; Token = token; DryRun = dryRun;
        // Plusieurs Game.log possibles, séparés par des points-virgules (un par canal installé).
        var list = new List<string>();
        foreach (var p in (logPath ?? "").Split(';')) if (p.Trim().Length > 0 && !list.Contains(p.Trim())) list.Add(p.Trim());
        LogCandidates = list.ToArray();
        LogPath = PickLog();
        if (LogPath != null)
        {
            var follow = new Thread(FollowLog);
            follow.IsBackground = true;
            follow.Start();
        }
        Listen(port, localOnly, null);

        // Raccourcis par défaut relus dans Data.p4k si le jeu a changé, sans retarder le démarrage.
        var shortcuts = new Thread(RefreshShortcuts);
        shortcuts.IsBackground = true;
        shortcuts.Priority = ThreadPriority.BelowNormal;
        shortcuts.Start();

        var watchdog = new Thread(() =>
        {
            while (true)
            {
                Thread.Sleep(500);
                bool stale;
                lock (Gate) stale = Held.Count > 0 && (DateTime.UtcNow - LastSeen).TotalMilliseconds > WatchdogMs;
                if (stale) ReleaseAll("tablette injoignable");
            }
        });
        watchdog.IsBackground = true;
        watchdog.Start();

        var tele = new Thread(TeleLoop);
        tele.IsBackground = true;
        tele.Start();
    }

    // Seconde adresse en HTTPS : le navigateur n'autorise le maintien de l'écran que sur une adresse sécurisée.
    public static void StartHttps(string pfxPath, string password, int port, bool localOnly)
    {
        Listen(port, localOnly, new X509Certificate2(pfxPath, password));
    }

    static void Listen(int port, bool localOnly, X509Certificate2 cert)
    {
        var listener = new TcpListener(localOnly ? IPAddress.Loopback : IPAddress.Any, port);
        listener.Start();
        var accept = new Thread(() =>
        {
            while (true)
            {
                TcpClient c;
                try { c = listener.AcceptTcpClient(); } catch { return; }
                var worker = new Thread(() => Handle(c, cert));
                worker.IsBackground = true;
                worker.Start();
            }
        });
        accept.IsBackground = true;
        accept.Start();
    }

    static void Handle(TcpClient c, X509Certificate2 cert)
    {
        try
        {
            c.NoDelay = true;
            c.ReceiveTimeout = 60000;
            using (c)
            using (Stream s = OpenStream(c, cert))
            {
                var input = new BufferedStream(s);
                while (true)
                {
                    string line = ReadLine(input);
                    if (line == null) return;
                    if (line.Length == 0) continue;
                    var parts = line.Split(' ');
                    if (parts.Length < 2) return;

                    int length = 0;
                    string h;
                    while ((h = ReadLine(input)) != null && h.Length > 0)
                    {
                        int i = h.IndexOf(':');
                        if (i > 0 && h.Substring(0, i).Trim().ToLowerInvariant() == "content-length")
                            int.TryParse(h.Substring(i + 1).Trim(), out length);
                    }
                    if (h == null) return;
                    // Corps limité à 2 Mo (actionmaps.xml en fait quelques dizaines de Ko).
                    if (length > 2 * 1024 * 1024) { Reply(s, 413, "trop gros"); return; }
                    var body = new byte[length];
                    for (int i = 0; i < length; i++) { int b = input.ReadByte(); if (b < 0) return; body[i] = (byte)b; }

                    // Les réponses partent directement sur le socket, la lecture reste bufferisée.
                    Route(s, parts[0], parts[1], body);
                }
            }
        }
        catch (IOException) { }
        catch (SocketException) { }
        catch (ObjectDisposedException) { }
        catch (AuthenticationException) { }
    }

    static Stream OpenStream(TcpClient c, X509Certificate2 cert)
    {
        if (cert == null) return c.GetStream();
        var ssl = new SslStream(c.GetStream());
        ssl.AuthenticateAsServer(cert, false, SslProtocols.Tls12, false);
        return ssl;
    }

    static string ReadLine(Stream s)
    {
        var sb = new StringBuilder();
        while (true)
        {
            int b = s.ReadByte();
            if (b < 0 || sb.Length > 8192) return null;
            if (b == '\n') return sb.ToString();
            if (b != '\r') sb.Append((char)b);
        }
    }

    static void Route(Stream s, string method, string target, byte[] body)
    {
        string path = target, query = "";
        int qi = target.IndexOf('?');
        if (qi >= 0) { path = target.Substring(0, qi); query = target.Substring(qi + 1); }
        var q = ParseQuery(query);

        if (method == "GET")
        {
            if (path == "/" || path == "/index.html") SendFile(s, "panel.html", "text/html; charset=utf-8");
            else if (path == "/layout.json") SendFile(s, "layout.json", "application/json; charset=utf-8");
            // Raccourcis par défaut du jeu (lus dans Data.p4k, voir GameShortcuts) et réglages perso du joueur, relus à chaque demande.
            else if (path == "/raccourcis-jeu.json") SendOptional(s, ShortcutsFile(), "application/json; charset=utf-8");
            else if (path == "/actionmaps.xml") SendOptional(s, UserActionMaps(), "application/xml; charset=utf-8");
            else if (path == "/profil-sc-panel.xml") SendOptional(s, ProfileFile(), "application/xml; charset=utf-8");
            // Pages et boutons propres à cette installation, conservés lors des mises à jour.
            else if (path == "/perso-layout.json") SendOptional(s, Path.Combine(Root, "perso", "layout.json"), "application/json; charset=utf-8");
            else if (path == "/version.txt") SendOptional(s, Path.Combine(Root, "version.txt"), "text/plain; charset=utf-8");
            // Autorité locale (certificat public, sans secret) à installer sur la tablette pour la webapp, et son empreinte.
            else if (path == "/autorite.cer" || path == "/autorite.crt") SendOptional(s, Path.Combine(Root, "perso", "autorite.cer"), "application/x-x509-ca-cert");
            else if (path == "/autorite.txt") SendAuthorityPrint(s);
            // Webapp : manifest donné seulement avec le jeton (il le contient dans start_url), service worker, icônes.
            else if (path == "/manifest.webmanifest") SendManifest(s, q);
            else if (path == "/sw.js") SendFile(s, "sw.js", "text/javascript; charset=utf-8");
            else if (path.StartsWith("/icones/") && System.Text.RegularExpressions.Regex.IsMatch(path, @"^/icones/[a-z0-9-]+\.png$"))
                SendOptional(s, Path.Combine(Root, "icones", path.Substring(8)), "image/png");
            // Police des grands titres (Exo 2, licence OFL dans fonts/), servie en local.
            else if (path.StartsWith("/fonts/") && System.Text.RegularExpressions.Regex.IsMatch(path, @"^/fonts/[a-z0-9-]+\.ttf$"))
                SendOptional(s, Path.Combine(Root, "fonts", path.Substring(7)), "font/ttf");
            else Reply(s, 404, "introuvable");
            return;
        }
        if (method != "POST" || !path.StartsWith("/api/")) { Reply(s, 405, "methode non autorisee"); return; }

        string tok;
        if (!q.TryGetValue("t", out tok) || tok != Token) { Reply(s, 403, "jeton invalide"); return; }
        lock (Gate) LastSeen = DateTime.UtcNow;

        if (path == "/api/beat") { Reply(s, 200, "ok"); return; }
        // La tablette interroge l'état chaque seconde, ce qui sert aussi de battement.
        if (path == "/api/state") { Reply(s, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(StateJson())); return; }
        if (path == "/api/journal") { Reply(s, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(JournalJson())); return; }
        if (path == "/api/action") { TrigSend(s, q); return; }
        if (path == "/api/actions")
        {
            var t = TrigNames ?? new string[0];
            Reply(s, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("[" + string.Join(",", Array.ConvertAll<string, string>(t, Json)) + "]"));
            return;
        }
        if (path == "/api/telemetrie/pass") { TeleSetPass(s, body); return; }
        if (path == "/api/release") { ReleaseAll("demande de la tablette"); Reply(s, 200, "ok"); return; }
        if (path == "/api/binds/write") { WriteBinds(s, q, body); return; }
        if (path == "/api/binds/restore") { RestoreBinds(s); return; }
        if (path == "/api/binds/live-copy") { LiveCopy(s); return; }
        if (path == "/api/binds/loaded") { ProfileLoads(s, q); return; }
        if (path != "/api/key") { Reply(s, 404, "introuvable"); return; }

        string action, combo, error;
        q.TryGetValue("a", out action);
        q.TryGetValue("k", out combo);
        if (action == "console")
        {
            // Seules les commandes de chargement de profil sont acceptées : pp_rebindkeys <nom de profil>.
            string cmd;
            q.TryGetValue("s", out cmd);
            cmd = (cmd ?? "").Trim();
            if (!System.Text.RegularExpressions.Regex.IsMatch(cmd, @"^pp_rebindkeys [A-Za-z0-9_\-]{1,40}$"))
            { Reply(s, 400, "commande refusee"); return; }
            var ct = new Thread(() => RunConsole(cmd));
            ct.IsBackground = true;
            ct.Start();
            Reply(s, 200, "ok");
            return;
        }
        if (action == "chat")
        {
            // 1 à 120 caractères, sans caractère de contrôle : rien d'autre qu'un message ne peut partir.
            string msg;
            q.TryGetValue("s", out msg);
            msg = (msg ?? "").Trim();
            bool ok = msg.Length > 0 && msg.Length <= 120;
            foreach (char c in msg) if (char.IsControl(c)) ok = false;
            if (!ok) { Reply(s, 400, "message refuse (1 a 120 caracteres)"); return; }
            Log("message rapide : " + msg);
            var mt = new Thread(() => RunChat(msg));
            mt.IsBackground = true;
            mt.Start();
            Reply(s, 200, "ok");
            return;
        }
        if (action == "wheel")
        {
            // n crans de molette (-10..10), avec des touches tenues facultatives (ex. lalt).
            string nText;
            int n = 1;
            if (q.TryGetValue("n", out nText)) int.TryParse(nText, out n);
            n = Math.Max(-10, Math.Min(10, n));
            string[] mods = null;
            if (!string.IsNullOrEmpty(combo))
            {
                mods = ParseCombo(combo, out error);
                if (mods == null) { Reply(s, 400, error); return; }
            }
            if (n != 0)
            {
                string held = mods == null ? null : string.Join("+", mods);
                var wt = new Thread(() =>
                {
                    if (mods != null) Down(held, mods);
                    SendWheel(n);
                    if (mods != null) Up(held, mods);
                });
                wt.IsBackground = true;
                wt.Start();
            }
            Reply(s, 200, "ok");
            return;
        }
        var keys = ParseCombo(combo ?? "", out error);
        if (keys == null) { Reply(s, 400, error); return; }
        combo = string.Join("+", keys);

        if (action == "down") Down(combo, keys);
        else if (action == "up") Up(combo, keys);
        else if (action == "press")
        {
            // Appui d'une durée fixe déclenché par un simple tapotement (mode "long").
            string msText;
            int ms = 500;
            if (q.TryGetValue("ms", out msText)) int.TryParse(msText, out ms);
            ms = Math.Max(MinHoldMs, Math.Min(ms, 10000));
            // Un appui bref doit tomber quand la couche F4 est déjà active : délais réglables dans layout.json.
            int lead = QueryMs(q, "lead", LayerLeadMs, 3000);
            int tail = QueryMs(q, "tail", LayerTailMs, 1000);
            var t = new Thread(() => { Down(combo, keys, lead); Thread.Sleep(ms); Up(combo, keys, tail); });
            t.IsBackground = true;
            t.Start();
        }
        else if (action == "double")
        {
            // Double frappe : deux appuis courts séparés d'un vrai relâchement, pour que le jeu les compte.
            var t = new Thread(() =>
            {
                Down(combo, keys); Up(combo, keys);
                Thread.Sleep(80);
                Down(combo, keys); Up(combo, keys);
            });
            t.IsBackground = true;
            t.Start();
        }
        else { Reply(s, 400, "action inconnue"); return; }
        Reply(s, 200, "ok");
    }

    static int QueryMs(Dictionary<string, string> q, string name, int fallback, int max)
    {
        string text;
        int value;
        if (!q.TryGetValue(name, out text) || !int.TryParse(text, out value)) return fallback;
        return Math.Max(0, Math.Min(value, max));
    }

    static Dictionary<string, string> ParseQuery(string query)
    {
        var q = new Dictionary<string, string>();
        foreach (var part in query.Split('&'))
        {
            if (part.Length == 0) continue;
            int i = part.IndexOf('=');
            string k = i < 0 ? part : part.Substring(0, i);
            string v = i < 0 ? "" : part.Substring(i + 1);
            q[Uri.UnescapeDataString(k.Replace('+', ' '))] = Uri.UnescapeDataString(v.Replace('+', ' '));
        }
        return q;
    }

    static void SendFile(Stream s, string name, string type)
    {
        byte[] body;
        try { body = File.ReadAllBytes(Path.Combine(Root, name)); }
        catch (Exception e) { Reply(s, 500, name + " illisible : " + e.Message); return; }
        Reply(s, 200, type, body);
    }

    static void SendManifest(Stream s, Dictionary<string, string> q)
    {
        string tok;
        if (!q.TryGetValue("t", out tok) || tok != Token) { Reply(s, 403, "jeton invalide"); return; }
        string icon = "{{\"src\":\"/icones/{0}.png\",\"sizes\":\"{1}\",\"type\":\"image/png\",\"purpose\":\"{2}\"}}";
        string json = "{\"id\":\"/\",\"name\":\"SC Panel\",\"short_name\":\"SC Panel\",\"description\":\"Panneau tactile pour Star Citizen\",\"lang\":\"fr\","
            + "\"start_url\":\"/?t=" + Uri.EscapeDataString(Token) + "\",\"scope\":\"/\",\"display\":\"fullscreen\",\"display_override\":[\"fullscreen\",\"standalone\"],"
            + "\"orientation\":\"any\",\"background_color\":\"#0a0e13\",\"theme_color\":\"#0a0e13\",\"icons\":["
            + string.Format(icon, "icone-192", "192x192", "any") + "," + string.Format(icon, "icone-512", "512x512", "any") + ","
            + string.Format(icon, "icone-masquable-512", "512x512", "maskable") + "]}";
        Reply(s, 200, "application/manifest+json; charset=utf-8", Encoding.UTF8.GetBytes(json));
    }

    // Empreinte SHA-256 de l'autorité, à comparer avec celle affichée par la tablette avant de lui faire confiance.
    static void SendAuthorityPrint(Stream s)
    {
        string file = Path.Combine(Root, "perso", "autorite.cer");
        if (!File.Exists(file)) { Reply(s, 404, "absent"); return; }
        byte[] hash;
        using (var sha = System.Security.Cryptography.SHA256.Create()) hash = sha.ComputeHash(File.ReadAllBytes(file));
        Reply(s, 200, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(BitConverter.ToString(hash).Replace("-", ":")));
    }

    // Fichier facultatif : absent, le panneau se rabat sur les touches écrites dans layout.json.
    static void SendOptional(Stream s, string file, string type)
    {
        if (file == null || !File.Exists(file)) { Reply(s, 404, "absent"); return; }
        byte[] body;
        try
        {
            using (var f = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                body = new byte[f.Length];
                int done = 0;
                while (done < body.Length) { int n = f.Read(body, done, body.Length - done); if (n <= 0) break; done += n; }
            }
        }
        catch (Exception e) { Reply(s, 500, "illisible : " + e.Message); return; }
        Reply(s, 200, type, body);
    }

    // Raccourcis du canal suivi (raccourcis-jeu-PTU.json...), sinon ceux du LIVE.
    static string ShortcutsFile()
    {
        string ch;
        lock (StateGate) ch = Channel;
        if (ch != null)
        {
            string own = Path.Combine(Root, "raccourcis-jeu-" + ch + ".json");
            if (File.Exists(own)) return own;
        }
        return Path.Combine(Root, "raccourcis-jeu.json");
    }

    // Régénère raccourcis-jeu*.json pour chaque canal installé dont le fichier manque ou date d'avant
    // la dernière mise à jour du jeu. En cas d'échec, le fichier existant (celui de l'archive) reste servi.
    static void RefreshShortcuts()
    {
        var dirs = new List<string>();
        foreach (var log in LogCandidates)
        {
            try
            {
                string dir = Path.GetDirectoryName(log);
                if (File.Exists(Path.Combine(dir, "Data.p4k")) && !dirs.Contains(dir)) dirs.Add(dir);
            }
            catch (Exception) { }
        }
        foreach (var dir in dirs)
        {
            string ch = Path.GetFileName(dir).ToUpperInvariant();
            try
            {
                string why = GameShortcuts.WhyStale(Root, dir);
                if (why == null) continue;
                Log("raccourcis " + ch + " : lecture de Data.p4k (" + why + ")...");
                Log("raccourcis " + ch + " a jour : " + GameShortcuts.Extract(Root, dir));
            }
            catch (Exception e)
            {
                Log("ECHEC raccourcis " + ch + " : " + e.Message + " (le fichier existant reste utilise)");
            }
        }
    }

    // Réglages de touches du joueur, à côté du Game.log : LIVE\user\client\0\Profiles\default\actionmaps.xml
    static string UserActionMaps()
    {
        if (LogPath == null) return null;
        string real = Path.Combine(Path.GetDirectoryName(LogPath), "user", "client", "0", "Profiles", "default", "actionmaps.xml");
        if (!DryRun) return real;
        // Simulation : on travaille sur une copie dans perso, le vrai fichier du jeu n'est jamais touché.
        string copy = Path.Combine(Root, "perso", "actionmaps-simulation.xml");
        try { if (!File.Exists(copy) && File.Exists(real)) File.Copy(real, copy); } catch { }
        return copy;
    }

    // --- Ecriture des raccourcis dans le jeu -----------------------------------
    // Le panneau fusionne lui-même ses touches dans actionmaps.xml et envoie le fichier complet.
    // Jeu fermé : sauvegarde datée, puis écriture d'actionmaps.xml. Dans tous les cas : profil SC-Panel.xml.

    // Simulation : sauvegardes à part, pour qu'un « Restaurer » en vrai ne remette jamais une copie de test.
    static string BackupDir() { return Path.Combine(Root, "perso", DryRun ? "sauvegardes-simulation" : "sauvegardes"); }

    static bool GameRunning()
    {
        try { return System.Diagnostics.Process.GetProcessesByName("StarCitizen").Length > 0; }
        catch { return false; }
    }

    // Profil de contrôle importable (controls\mappings\SC-Panel.xml) : depuis le PTU 5.0, le jeu peut ignorer
    // actionmaps.xml et remettre ses anciennes touches. Le profil se charge jeu lancé, par la console :
    // pp_rebindkeys SC-Panel (voie officielle, comme les profils SCK3). Simulation : copie dans perso.
    static string ProfileFile() { return ProfileFile("SC-Panel"); }
    static string ProfileFile(string name)
    {
        if (LogPath == null) return null;
        if (DryRun) return Path.Combine(Root, "perso", name + "-simulation.xml");
        return Path.Combine(Path.GetDirectoryName(LogPath), "user", "client", "0", "controls", "mappings", name + ".xml");
    }

    // Depuis la 5.0 (vérifié sur le PTU le 8 déc. 2026), le jeu n'applique plus actionmaps.xml au démarrage :
    // il recharge ses touches ailleurs et écrase le fichier. On n'y écrit donc plus, seul le profil compte.
    static bool ProfileOnly()
    {
        string v;
        lock (StateGate) { v = GameVersion; }
        int major;
        return v != null && int.TryParse(v.Split('.')[0], out major) && major >= 5;
    }

    // Fichier de touches du LIVE (lu seulement, jamais modifié), pour en faire un profil chargeable ailleurs.
    static string LiveActionMaps()
    {
        if (LogPath == null) return null;
        string channelDir = Path.GetDirectoryName(LogPath);
        return Path.Combine(Path.GetDirectoryName(channelDir), "LIVE", "user", "client", "0", "Profiles", "default", "actionmaps.xml");
    }

    static void LiveCopy(Stream s)
    {
        string src = LiveActionMaps();
        if (src == null || !File.Exists(src)) { Reply(s, 404, "actionmaps.xml du LIVE introuvable"); return; }
        try
        {
            string text = File.ReadAllText(src, Encoding.UTF8);
            if (text.IndexOf("<ActionMaps", StringComparison.Ordinal) < 0) { Reply(s, 400, "actionmaps.xml du LIVE illisible"); return; }
            string dst = ProfileFile("SC-Panel-LIVE");
            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            File.WriteAllBytes(dst, new UTF8Encoding(false).GetBytes(ToProfile(text, "SC-Panel-LIVE", "Copie des touches du LIVE (SC Panel)")));
            int count = System.Text.RegularExpressions.Regex.Matches(text, "<rebind ").Count;
            string channel;
            lock (StateGate) { channel = Channel; }
            Log("copie des touches du LIVE : profil SC-Panel-LIVE (" + count + " assignations) pour " + (channel ?? "?"));
            Reply(s, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(
                "{\"ok\":true,\"profil\":" + Json(dst) + ",\"assignations\":" + count + ",\"canal\":" + Json(channel)
                + ",\"source\":" + Json(src) + ",\"simulation\":" + (DryRun ? "true" : "false") + "}"));
        }
        catch (Exception e) { Reply(s, 500, "copie impossible : " + e.Message); }
    }

    // Nombre de chargements d'un profil vus dans le Game.log (« .../Mappings/<nom>.xml loaded »), pour confirmer.
    static void ProfileLoads(Stream s, Dictionary<string, string> q)
    {
        string name;
        q.TryGetValue("nom", out name);
        if (name == null || !System.Text.RegularExpressions.Regex.IsMatch(name, @"^[A-Za-z0-9_\-]{1,40}$")) { Reply(s, 400, "nom invalide"); return; }
        int n = 0;
        try
        {
            if (LogPath != null)
                using (var f = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var r = new StreamReader(f))
                {
                    string needle = "/" + name + ".xml loaded", line;
                    while ((line = r.ReadLine()) != null) if (line.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0) n++;
                }
        }
        catch { }
        Reply(s, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"chargements\":" + n + "}"));
    }

    // actionmaps.xml (<ActionMaps><ActionProfiles ...>…</ActionProfiles></ActionMaps>) -> format profil.
    static string ToProfile(string text) { return ToProfile(text, "SC-Panel", "Touches de SC Panel et reglages du joueur"); }
    static string ToProfile(string text, string name, string description)
    {
        string inner;
        int p = text.IndexOf("<ActionProfiles", StringComparison.Ordinal);
        int e = text.LastIndexOf("</ActionProfiles>", StringComparison.Ordinal);
        if (p >= 0 && e > p) { int g = text.IndexOf('>', p); inner = text.Substring(g + 1, e - g - 1); }
        else
        {
            int a = text.IndexOf('>', text.IndexOf("<ActionMaps", StringComparison.Ordinal));
            inner = text.Substring(a + 1, text.LastIndexOf("</ActionMaps>", StringComparison.Ordinal) - a - 1);
        }
        return "<ActionMaps version=\"1\" optionsVersion=\"2\" rebindVersion=\"2\" profileName=\"" + name + "\">\n"
            + " <CustomisationUIHeader label=\"" + name + "\" description=\"" + description + "\" image=\"\">\n"
            + "  <devices>\n   <keyboard instance=\"1\"/>\n   <mouse instance=\"1\"/>\n  </devices>\n </CustomisationUIHeader>\n"
            + inner.Trim('\r', '\n') + "\n</ActionMaps>\n";
    }

    static void WriteBinds(Stream s, Dictionary<string, string> q, byte[] body)
    {
        string file = UserActionMaps();
        if (file == null) { Reply(s, 404, "Game.log introuvable : dossier du jeu inconnu"); return; }
        string text = Encoding.UTF8.GetString(body ?? new byte[0]);
        if (text.IndexOf("<ActionMaps", StringComparison.Ordinal) < 0 || text.IndexOf("</ActionMaps>", StringComparison.Ordinal) < 0)
        { Reply(s, 400, "contenu invalide"); return; }
        // Jeu lancé : il réécrirait actionmaps.xml en quittant, on n'écrit donc que le profil, à charger en jeu.
        bool running = GameRunning();
        bool profileOnly = ProfileOnly();
        try
        {
            string backup = null;
            if (!running && !profileOnly)
            {
                if (File.Exists(file))
                {
                    // Le fichier a changé depuis l'aperçu (jeu relancé entre-temps...) : on ne l'écrase pas.
                    string size;
                    long expected;
                    if (q.TryGetValue("taille", out size) && long.TryParse(size, out expected) && new FileInfo(file).Length != expected)
                    { Reply(s, 409, "actionmaps.xml a change depuis l'apercu : recharge la page et recommence"); return; }
                    Directory.CreateDirectory(BackupDir());
                    backup = Path.Combine(BackupDir(), "actionmaps-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".xml");
                    File.Copy(file, backup, true);
                    var old = new DirectoryInfo(BackupDir()).GetFiles("actionmaps-*.xml");
                    Array.Sort(old, (a, b) => string.CompareOrdinal(b.Name, a.Name));
                    for (int i = 20; i < old.Length; i++) old[i].Delete();
                }
                else Directory.CreateDirectory(Path.GetDirectoryName(file));
                string tmp = file + ".sc-panel.tmp";
                File.WriteAllBytes(tmp, new UTF8Encoding(false).GetBytes(text));
                if (File.Exists(file)) File.Delete(file);
                File.Move(tmp, file);
            }
            string profile = ProfileFile(), profileError = null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(profile));
                File.WriteAllBytes(profile, new UTF8Encoding(false).GetBytes(ToProfile(text)));
            }
            catch (Exception pe) { profileError = pe.Message; profile = null; }
            string channel, gameVersion;
            lock (StateGate) { channel = Channel; gameVersion = GameVersion; }
            Log((running ? "jeu lance : profil SC-Panel ecrit " : profileOnly ? "version 5 : profil SC-Panel ecrit (actionmaps.xml ignore par le jeu) " : "raccourcis ecrits dans actionmaps.xml et le profil SC-Panel ") + (channel ?? "")
                + (DryRun ? " (copie de simulation)" : "") + (backup != null ? " (sauvegarde " + Path.GetFileName(backup) + ")" : ""));
            // Canal et fichiers visés, pour que le panneau dise où il a écrit (LIVE ou PTU...) et quoi faire en jeu.
            Reply(s, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(
                "{\"ok\":true,\"sauvegarde\":" + Json(backup != null ? Path.GetFileName(backup) : null)
                + ",\"canal\":" + Json(channel) + ",\"version\":" + Json(gameVersion)
                + ",\"fichier\":" + Json(running || profileOnly ? null : file) + ",\"profilSeulement\":" + (profileOnly ? "true" : "false") + ",\"profil\":" + Json(profile) + ",\"erreurProfil\":" + Json(profileError)
                + ",\"jeuLance\":" + (running ? "true" : "false") + ",\"simulation\":" + (DryRun ? "true" : "false") + "}"));
        }
        catch (Exception e) { Reply(s, 500, "ecriture impossible : " + e.Message); }
    }

    static void RestoreBinds(Stream s)
    {
        string file = UserActionMaps();
        if (file == null) { Reply(s, 404, "Game.log introuvable : dossier du jeu inconnu"); return; }
        if (GameRunning()) { Reply(s, 409, "Star Citizen est lance : ferme le jeu, puis recommence"); return; }
        if (!Directory.Exists(BackupDir())) { Reply(s, 404, "aucune sauvegarde"); return; }
        var all = new DirectoryInfo(BackupDir()).GetFiles("actionmaps-*.xml");
        if (all.Length == 0) { Reply(s, 404, "aucune sauvegarde"); return; }
        Array.Sort(all, (a, b) => string.CompareOrdinal(b.Name, a.Name));
        try
        {
            File.Copy(all[0].FullName, file, true);
            Log("actionmaps.xml restaure depuis " + all[0].Name);
            Reply(s, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"ok\":true,\"sauvegarde\":" + Json(all[0].Name) + "}"));
        }
        catch (Exception e) { Reply(s, 500, "restauration impossible : " + e.Message); }
    }

    static void Reply(Stream s, int code, string text)
    {
        Reply(s, code, "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(text));
    }

    static void Reply(Stream s, int code, string type, byte[] body)
    {
        string head = "HTTP/1.1 " + code + " " + (code == 200 ? "OK" : "Error") + "\r\n"
            + "Content-Type: " + type + "\r\n"
            + "Content-Length: " + body.Length + "\r\n"
            + "Cache-Control: no-store\r\n\r\n";
        var hb = Encoding.ASCII.GetBytes(head);
        var all = new byte[hb.Length + body.Length];
        Buffer.BlockCopy(hb, 0, all, 0, hb.Length);
        Buffer.BlockCopy(body, 0, all, hb.Length, body.Length);
        s.Write(all, 0, all.Length);
        s.Flush();
    }

    static readonly object LogGate = new object();
    // --- Console : couleurs ANSI (Windows 10+) et journal des touches mis en forme ------------------
    [DllImport("kernel32.dll")] static extern IntPtr GetStdHandle(int nStdHandle);
    [DllImport("kernel32.dll")] static extern bool GetConsoleMode(IntPtr h, out uint mode);
    [DllImport("kernel32.dll")] static extern bool SetConsoleMode(IntPtr h, uint mode);
    static bool Ansi;

    // Active les séquences de couleur et l'UTF-8 ; renvoie false sur une vieille console (affichage sobre).
    public static bool EnableAnsi()
    {
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            IntPtr h = GetStdHandle(-11);
            uint mode;
            if (!GetConsoleMode(h, out mode)) return false;
            Ansi = SetConsoleMode(h, mode | 0x0004);
        }
        catch (Exception) { Ansi = false; }
        return Ansi;
    }

    static string Rgb(int r, int g, int b) { return "\u001b[38;2;" + r + ";" + g + ";" + b + "m"; }
    const string Reset = "\u001b[0m";

    static string Paint(string msg)
    {
        string m = msg.Trim();
        if (m.StartsWith("appui")) return Rgb(60, 200, 245) + "▲ " + Rgb(215, 227, 238) + m.Substring(5).Trim().ToUpperInvariant();
        if (m.StartsWith("relache")) return Rgb(90, 110, 130) + "▽ " + m.Substring(7).Trim().ToUpperInvariant();
        if (m.StartsWith("touche")) return Rgb(70, 85, 100) + "· " + m;
        if (m.StartsWith("ECHEC")) return Rgb(242, 86, 75) + "✖ " + m;
        if (m.StartsWith("tout relache")) return Rgb(245, 181, 60) + "■ " + m;
        return Rgb(215, 227, 238) + m;
    }

    // Suspend le journal pendant que l'écran redessine son en-tête (même fil pour prendre et rendre).
    public static void HoldLog(bool hold)
    {
        if (hold) System.Threading.Monitor.Enter(LogGate);
        else System.Threading.Monitor.Exit(LogGate);
    }

    static void Log(string msg)
    {
        lock (LogGate)
        {
            string time = DateTime.Now.ToString("HH:mm:ss");
            if (!Ansi) { Console.WriteLine(time + "  " + (DryRun ? "[simulation] " : "") + msg); return; }
            Console.WriteLine("  " + Rgb(70, 85, 100) + time + " " + Rgb(60, 200, 245) + "│ " + (DryRun ? Rgb(180, 140, 255) + "SIM " : "") + Paint(msg) + Reset);
        }
    }
}

// --- Raccourcis par défaut du jeu, lus dans Data.p4k ----------------------------------------------
// Data.p4k est une archive ZIP64 dont les fichiers sont compressés en zstd (méthode 100). On en lit
// deux : defaultProfile.xml (XML binaire CryXmlB) et global.ini (textes français, anglais en secours).
// Résultat : raccourcis-jeu.json (LIVE) ou raccourcis-jeu-<CANAL>.json, au même format que
// l'ancien outils/extraire-raccourcis.js (JSON.stringify(..., null, 1)). Lecture seule.
public static class GameShortcuts
{
    // Fichier JSON d'un canal : raccourcis-jeu.json pour le LIVE, raccourcis-jeu-PTU.json sinon.
    public static string Target(string root, string gameDir)
    {
        string ch = Channel(gameDir);
        return Path.Combine(root, ch == "LIVE" ? "raccourcis-jeu.json" : "raccourcis-jeu-" + ch + ".json");
    }

    static string Channel(string gameDir)
    {
        return Path.GetFileName(Path.GetFullPath(gameDir).TrimEnd('\\', '/')).ToUpperInvariant();
    }

    // Raison de régénérer le JSON du canal, ou null s'il est à jour : absent, plus ancien que le jeu,
    // sans libellés (archive publique) ou d'une autre version du jeu.
    public static string WhyStale(string root, string gameDir)
    {
        string dest = Target(root, gameDir);
        if (!File.Exists(dest)) return "absent";
        DateTime t = File.GetLastWriteTimeUtc(dest);
        foreach (string f in new[] { "Data.p4k", "build_manifest.id" })
        {
            string p = Path.Combine(gameDir, f);
            if (File.Exists(p) && File.GetLastWriteTimeUtc(p) > t) return "jeu mis a jour";
        }
        string head;
        using (var r = new StreamReader(dest, Encoding.UTF8))
        {
            var b = new char[4096];
            head = new string(b, 0, r.ReadBlock(b, 0, b.Length));
        }
        if (Regex.IsMatch(head, @"""public""\s*:\s*true")) return "sans libelles";
        string build = Build(gameDir);
        var m = Regex.Match(head, @"""jeu""\s*:\s*""((?:[^""\\]|\\.)*)""");
        if (build != null && build.Length > 0 && m.Success && m.Groups[1].Value != build) return "autre version";
        return null;
    }

    // Lit Data.p4k et écrit le JSON du canal. Renvoie le résumé affiché dans la console.
    public static string Extract(string root, string gameDir)
    {
        string p4k = Path.Combine(gameDir, "Data.p4k");
        if (!File.Exists(p4k)) throw new FileNotFoundException("Data.p4k introuvable dans " + gameDir);
        byte[] profile, fr, en;
        using (var fs = new FileStream(p4k, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16))
        {
            var entries = FindEntries(fs);
            profile = ReadEntry(fs, entries, "profile");
            fr = ReadEntry(fs, entries, "fr");
            en = ReadEntry(fs, entries, "en");
        }
        if (profile == null) throw new InvalidDataException("defaultProfile.xml absent de Data.p4k");
        string channel = Channel(gameDir);
        var actions = new JsMap();
        var json = BuildJson(profile, ReadIni(fr), ReadIni(en), Build(gameDir), channel, actions);
        string dest = Target(root, gameDir);
        WriteAtomic(dest, json);
        // Sans LIVE installé, le fichier générique sert de secours au panneau.
        string generic = Path.Combine(root, "raccourcis-jeu.json");
        if (dest != generic && !File.Exists(generic)) WriteAtomic(generic, json);
        int bound = 0;
        foreach (object a in actions.Values) if (((List<string>)((JsMap)a)["keys"]).Count > 0) bound++;
        return actions.Count + " actions, dont " + bound + " avec une touche clavier ou souris";
    }

    static void WriteAtomic(string dest, string text)
    {
        string tmp = dest + ".tmp";
        File.WriteAllText(tmp, text, new UTF8Encoding(false));
        if (File.Exists(dest)) File.Replace(tmp, dest, null);
        else File.Move(tmp, dest);
    }

    // Branche du jeu notée par le lanceur : build_manifest.id -> Data.Branch ("sc-alpha-4.10.0").
    // null si le fichier n'a pas de branche (la clé "jeu" est alors omise, comme le faisait Node).
    static string Build(string gameDir)
    {
        string text;
        try { text = File.ReadAllText(Path.Combine(gameDir, "build_manifest.id"), Encoding.UTF8); }
        catch (Exception) { return ""; }
        var m = Regex.Match(text, @"""Branch""\s*:\s*""((?:[^""\\]|\\.)*)""");
        if (!m.Success) return text.Trim().StartsWith("{") ? null : "";
        return Regex.Unescape(m.Groups[1].Value);
    }

    // --- Archive p4k -------------------------------------------------------------------------------
    class Entry { public int Method; public long CSize, USize, Offset; }

    static readonly string[][] Wanted = {
        new[] { "data\\libs\\config\\defaultprofile.xml", "profile" },
        new[] { "data\\localization\\french_(france)\\global.ini", "fr" },
        new[] { "data\\localization\\english\\global.ini", "en" },
    };

    static uint U32(byte[] b, int i) { return BitConverter.ToUInt32(b, i); }
    static ushort U16(byte[] b, int i) { return BitConverter.ToUInt16(b, i); }
    static long U64(byte[] b, int i) { return (long)BitConverter.ToUInt64(b, i); }

    static byte[] ReadAt(FileStream fs, long pos, int len)
    {
        var b = new byte[len];
        fs.Position = pos;
        for (int done = 0; done < len; )
        {
            int r = fs.Read(b, done, len - done);
            if (r <= 0) throw new EndOfStreamException("Data.p4k tronque");
            done += r;
        }
        return b;
    }

    static Dictionary<string, Entry> FindEntries(FileStream fs)
    {
        long size = fs.Length;
        int tailLen = (int)Math.Min(65536, size);
        byte[] tail = ReadAt(fs, size - tailLen, tailLen);
        int loc = -1;
        for (int i = tail.Length - 20; i >= 0; i--) if (U32(tail, i) == 0x07064b50) { loc = i; break; }
        if (loc < 0) throw new InvalidDataException("Data.p4k : fin d'archive ZIP64 introuvable");
        byte[] eocd = ReadAt(fs, U64(tail, loc + 8), 56);
        long count = U64(eocd, 32), cdSize = U64(eocd, 40), cdPos = U64(eocd, 48), cdEnd = cdPos + cdSize;

        // Répertoire central lu par morceaux : il pèse plusieurs centaines de Mo.
        var found = new Dictionary<string, Entry>();
        var buf = new byte[(16 << 20) + 3 * 65536 + 64];
        int have = 0, p = 0;
        long pos = cdPos;
        fs.Position = pos;
        for (long n = 0; n < count; n++)
        {
            for (int pass = 0; pass < 2; pass++)
            {
                int need = pass == 0 ? 46 : 46 + U16(buf, p + 28) + U16(buf, p + 30) + U16(buf, p + 32);
                if (have - p >= need) continue;
                Buffer.BlockCopy(buf, p, buf, 0, have - p);
                have -= p; p = 0;
                while (have < need)
                {
                    int r = fs.Read(buf, have, (int)Math.Min(buf.Length - have, Math.Max(0, cdEnd - pos)));
                    if (r <= 0) throw new InvalidDataException("Data.p4k : repertoire central tronque");
                    have += r; pos += r;
                }
            }
            if (U32(buf, p) != 0x02014b50) throw new InvalidDataException("Data.p4k : repertoire central illisible");
            int nlen = U16(buf, p + 28), xlen = U16(buf, p + 30), clen = U16(buf, p + 32);
            foreach (var w in Wanted)
            {
                if (w[0].Length != nlen || !SameName(buf, p + 46, w[0])) continue;
                var e = new Entry { Method = U16(buf, p + 10), CSize = U32(buf, p + 20), USize = U32(buf, p + 24), Offset = U32(buf, p + 42) };
                for (int x = p + 46 + nlen, end = x + xlen; x + 4 <= end; )
                {
                    int id = U16(buf, x), len = U16(buf, x + 2);
                    if (id == 0x0001)
                    {
                        int q = x + 4;
                        if (e.USize == 0xffffffffL) { e.USize = U64(buf, q); q += 8; }
                        if (e.CSize == 0xffffffffL) { e.CSize = U64(buf, q); q += 8; }
                        if (e.Offset == 0xffffffffL) e.Offset = U64(buf, q);
                    }
                    x += 4 + len;
                }
                found[w[1]] = e;
            }
            p += 46 + nlen + xlen + clen;
        }
        return found;
    }

    static bool SameName(byte[] b, int at, string lower)
    {
        for (int i = 0; i < lower.Length; i++)
        {
            int c = b[at + i];
            if (c >= 'A' && c <= 'Z') c += 32;
            if (c != lower[i]) return false;
        }
        return true;
    }

    static byte[] ReadEntry(FileStream fs, Dictionary<string, Entry> entries, string key)
    {
        Entry e;
        if (!entries.TryGetValue(key, out e)) return null;
        byte[] h = ReadAt(fs, e.Offset, 30);
        byte[] data = ReadAt(fs, e.Offset + 30 + U16(h, 26) + U16(h, 28), (int)e.CSize);
        if (e.Method == 100) return Zstd.Decompress(data, (int)Math.Min(e.USize, int.MaxValue));
        if (e.Method == 8)
        {
            using (var z = new System.IO.Compression.DeflateStream(new MemoryStream(data), System.IO.Compression.CompressionMode.Decompress))
            using (var ms = new MemoryStream())
            {
                z.CopyTo(ms);
                return ms.ToArray();
            }
        }
        return data;
    }

    // --- Textes du jeu (global.ini) ----------------------------------------------------------------
    static Dictionary<string, string> ReadIni(byte[] data)
    {
        var o = new Dictionary<string, string>();
        if (data == null) return o;
        string text = new UTF8Encoding(false, false).GetString(data);
        if (text.Length > 0 && text[0] == '﻿') text = text.Substring(1);
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.EndsWith("\r") ? raw.Substring(0, raw.Length - 1) : raw;
            int i = line.IndexOf('=');
            if (i <= 0) continue;
            string k = line.Substring(0, i);
            if (k.EndsWith(",P")) k = k.Substring(0, k.Length - 2);
            o[k] = line.Substring(i + 1);
        }
        return o;
    }

    // --- CryXmlB (XML binaire du moteur) ------------------------------------------------------------
    class Node { public string Tag; public JsMap Attrs; public int ChildCount, FirstChild; public List<Node> Children = new List<Node>(); }

    static Node ParseCryXml(byte[] b)
    {
        if (b.Length < 44 || Encoding.ASCII.GetString(b, 0, 7) != "CryXmlB") throw new InvalidDataException("format inattendu pour defaultProfile.xml");
        int nodePos = (int)U32(b, 12), nodeCount = (int)U32(b, 16), attrPos = (int)U32(b, 20), childPos = (int)U32(b, 28), strPos = (int)U32(b, 36);
        var utf8 = new UTF8Encoding(false, false);
        var cache = new Dictionary<int, string>();
        Func<uint, string> str = o =>
        {
            string s;
            if (cache.TryGetValue((int)o, out s)) return s;
            int start = strPos + (int)o, end = Array.IndexOf(b, (byte)0, start);
            if (end < 0) end = b.Length;
            s = utf8.GetString(b, start, end - start);
            cache[(int)o] = s;
            return s;
        };
        var nodes = new Node[nodeCount];
        for (int i = 0; i < nodeCount; i++)
        {
            int o = nodePos + i * 28;
            var attrs = new JsMap();
            int ac = U16(b, o + 8), first = (int)U32(b, o + 16);
            for (int a = 0; a < ac; a++) attrs[str(U32(b, attrPos + (first + a) * 8))] = str(U32(b, attrPos + (first + a) * 8 + 4));
            nodes[i] = new Node { Tag = str(U32(b, o)), Attrs = attrs, ChildCount = U16(b, o + 10), FirstChild = (int)U32(b, o + 20) };
        }
        foreach (var n in nodes)
            for (int c = 0; c < n.ChildCount; c++) n.Children.Add(nodes[U32(b, childPos + (n.FirstChild + c) * 4)]);
        return nodes[0];
    }

    // --- Noms de touches : Star Citizen -> panneau --------------------------------------------------
    static readonly string[] Mods = { "lalt", "ralt", "lctrl", "rctrl", "lshift", "rshift" };
    static readonly Dictionary<string, string> Alias = new Dictionary<string, string> {
        { "np_add", "npplus" }, { "np_subtract", "npminus" }, { "np_multiply", "npmultiply" }, { "np_divide", "npdivide" },
        { "np_period", "npperiod" }, { "np_enter", "npenter" }, { "print", "printscreen" }, { "pgdown", "pgdn" },
        { "escape", "esc" }, { "capslock", "capslock" } };
    static readonly Regex DevicePrefix = new Regex("^(kb|mo)[0-9]+_");
    static readonly Regex NumPad = new Regex("^np_([0-9])$");

    static string ToPanel(string input)
    {
        if (string.IsNullOrEmpty(input)) return null;
        string s = DevicePrefix.Replace(input.Trim().ToLowerInvariant(), "", 1);
        if (s.Length == 0) return null;
        var mods = new List<string>();
        var rest = new List<string>();
        foreach (string x in s.Split('+'))
        {
            string a;
            string k = Alias.TryGetValue(x, out a) ? a : NumPad.Replace(x, "np$1");
            if (Array.IndexOf(Mods, k) >= 0) mods.Add(k); else rest.Add(k);
        }
        mods.Sort(string.CompareOrdinal);
        mods.AddRange(rest);
        return string.Join("+", mods);
    }

    // --- Construction -------------------------------------------------------------------------------
    static string Attr(Node n, string name) { object v; return n.Attrs.TryGetValue(name, out v) ? (string)v : null; }

    static string BuildJson(byte[] profileData, Dictionary<string, string> fr, Dictionary<string, string> en, string build, string channel, JsMap actions)
    {
        Node profile = ParseCryXml(profileData);
        // Libellé français ; à défaut l'anglais, que le menu du jeu affiche alors.
        Func<string, string> label = k =>
        {
            if (k == null || !k.StartsWith("@")) return "";
            string v;
            if (fr.TryGetValue(k.Substring(1), out v) && v.Length > 0) return v;
            if (en.TryGetValue(k.Substring(1), out v) && v.Length > 0) return v;
            return "";
        };
        Func<string, bool> isEnglish = k =>
        {
            if (k == null || !k.StartsWith("@")) return false;
            string v;
            if (fr.TryGetValue(k.Substring(1), out v) && v.Length > 0) return false;
            return en.TryGetValue(k.Substring(1), out v) && v.Length > 0;
        };
        var modes = new JsMap();
        foreach (var node in profile.Children)
        {
            if (node.Tag == "ActivationModes") foreach (var m in node.Children) modes[Attr(m, "name") ?? "undefined"] = m.Attrs;
            if (node.Tag != "actionmap") continue;
            string map = Attr(node, "name") ?? "undefined";
            foreach (var a in node.Children)
            {
                if (a.Tag != "action") continue;
                var keys = new List<string>();
                Action<string> add = k => { if (k != null && !keys.Contains(k)) keys.Add(k); };
                foreach (string dev in new[] { "keyboard", "mouse" })
                {
                    add(ToPanel(Attr(a, dev)));
                    foreach (var c in a.Children)
                    {
                        if (c.Tag != dev) continue;
                        add(ToPanel(Attr(c, "input")));
                        foreach (var d in c.Children) add(ToPanel(Attr(d, "input")));
                    }
                }
                var act = new JsMap();
                act["keys"] = keys;
                act["mode"] = Attr(a, "activationMode") ?? "";
                string l = label(Attr(a, "UILabel"));
                act["label"] = l.Length > 0 ? l : label(Attr(a, "UIDescription"));
                act["group"] = label(Attr(node, "UILabel"));
                // Sans UILabel, l'action n'apparaît pas dans le menu des touches du jeu, mais elle fonctionne.
                if (string.IsNullOrEmpty(Attr(a, "UILabel"))) act["hidden"] = true;
                else if (isEnglish(Attr(a, "UILabel"))) act["en"] = true;
                actions[map + "/" + (Attr(a, "name") ?? "undefined")] = act;
            }
        }
        var o = new JsMap();
        o["source"] = "Data.p4k";
        if (build != null) o["jeu"] = build;
        o["extrait"] = DateTime.UtcNow.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        o["activationModes"] = modes;
        o["actions"] = actions;
        o["canal"] = channel;
        var sb = new StringBuilder(1 << 18);
        WriteJson(sb, o, "");
        return sb.ToString();
    }

    // Objet JavaScript : ordre d'insertion, une clé redéfinie garde sa place, les clés entières passent devant.
    public class JsMap : Dictionary<string, object>
    {
        public readonly List<string> Order = new List<string>();
        public new object this[string k]
        {
            get { return base[k]; }
            set { if (!ContainsKey(k)) Order.Add(k); base[k] = value; }
        }
        public new IEnumerable<object> Values { get { foreach (var k in Order) yield return base[k]; } }
        public List<string> JsOrder()
        {
            var ints = new List<string>();
            var rest = new List<string>();
            foreach (var k in Order) (IsIndex(k) ? ints : rest).Add(k);
            ints.Sort((x, y) => uint.Parse(x).CompareTo(uint.Parse(y)));
            ints.AddRange(rest);
            return ints;
        }
        static bool IsIndex(string k)
        {
            if (k.Length == 0 || k.Length > 10 || (k[0] == '0' && k.Length > 1)) return false;
            foreach (char c in k) if (c < '0' || c > '9') return false;
            return ulong.Parse(k) < 4294967295UL;
        }
    }

    // Même mise en forme que JSON.stringify(valeur, null, 1).
    static void WriteJson(StringBuilder sb, object v, string indent)
    {
        string inner = indent + " ";
        if (v is string) { WriteString(sb, (string)v); return; }
        if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
        var list = v as List<string>;
        if (list != null)
        {
            if (list.Count == 0) { sb.Append("[]"); return; }
            sb.Append("[\n");
            for (int i = 0; i < list.Count; i++)
            {
                sb.Append(inner); WriteString(sb, list[i]);
                sb.Append(i < list.Count - 1 ? ",\n" : "\n");
            }
            sb.Append(indent).Append(']');
            return;
        }
        var map = (JsMap)v;
        if (map.Count == 0) { sb.Append("{}"); return; }
        sb.Append("{\n");
        var keys = map.JsOrder();
        for (int i = 0; i < keys.Count; i++)
        {
            sb.Append(inner); WriteString(sb, keys[i]); sb.Append(": ");
            WriteJson(sb, map[keys[i]], inner);
            sb.Append(i < keys.Count - 1 ? ",\n" : "\n");
        }
        sb.Append(indent).Append('}');
    }

    static void WriteString(StringBuilder sb, string s)
    {
        sb.Append('"');
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\f': sb.Append("\\f"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    bool lone = char.IsSurrogate(c) && !(char.IsHighSurrogate(c) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
                        && !(char.IsLowSurrogate(c) && i > 0 && char.IsHighSurrogate(s[i - 1]));
                    if (c < 0x20 || lone) sb.Append("\\u").Append(((int)c).ToString("x4"));
                    else sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
    }
}

// --- Décompression zstd (RFC 8878) -----------------------------------------------------------------
// Écrite ici faute de bibliothèque zstd dans .NET Framework. Décode tout en mémoire, sans dictionnaire.
sealed class Zstd
{
    sealed class Fse { public byte[] Sym; public byte[] Bits; public int[] Base; public int Log; }

    static readonly short[] LLDefault = { 4, 3, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 1, 1, 1, 2, 2, 2, 2, 2, 2, 2, 2, 2, 3, 2, 1, 1, 1, 1, 1, -1, -1, -1, -1 };
    static readonly short[] MLDefault = { 1, 4, 3, 2, 2, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, -1, -1, -1, -1, -1, -1, -1 };
    static readonly short[] OFDefault = { 1, 1, 1, 1, 1, 1, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, -1, -1, -1, -1, -1 };
    static readonly int[] LLBase = { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 18, 20, 22, 24, 28, 32, 40, 48, 64, 128, 256, 512, 1024, 2048, 4096, 8192, 16384, 32768, 65536 };
    static readonly int[] LLBits = { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 3, 3, 4, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 };
    static readonly int[] MLBase = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 37, 39, 41, 43, 47, 51, 59, 67, 83, 99, 131, 259, 515, 1027, 2051, 4099, 8195, 16387, 32771, 65539 };
    static readonly int[] MLBits = { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 3, 3, 4, 4, 5, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 };
    static readonly Fse LLTable = Build(LLDefault, 6), MLTable = Build(MLDefault, 6), OFTable = Build(OFDefault, 5);

    static Exception Bad(string what) { return new InvalidDataException("zstd : " + what); }

    static int HighBit(int x) { int n = -1; while (x != 0) { x >>= 1; n++; } return n; }

    static Fse Build(short[] norm, int log)
    {
        int size = 1 << log, high = size - 1;
        var next = new int[norm.Length];
        var sym = new byte[size];
        for (int s = 0; s < norm.Length; s++)
        {
            if (norm[s] == -1) { sym[high--] = (byte)s; next[s] = 1; }
            else next[s] = norm[s];
        }
        int step = (size >> 1) + (size >> 3) + 3, mask = size - 1, pos = 0;
        for (int s = 0; s < norm.Length; s++)
            for (int i = 0; i < norm[s]; i++)
            {
                sym[pos] = (byte)s;
                do pos = (pos + step) & mask; while (pos > high);
            }
        if (pos != 0) throw Bad("table FSE invalide");
        var t = new Fse { Sym = sym, Bits = new byte[size], Base = new int[size], Log = log };
        for (int u = 0; u < size; u++)
        {
            int n = next[sym[u]]++;
            int bits = log - HighBit(n);
            t.Bits[u] = (byte)bits;
            t.Base[u] = (n << bits) - size;
        }
        return t;
    }

    // État du décodage d'une trame.
    byte[] src;            // données compressées, suivies de 8 octets nuls (lectures 64 bits sans débordement)
    int ip;
    byte[] dst;
    int op;
    readonly int[] rep = new int[3];
    byte[] hufSym, hufBits;
    int hufLog;
    Fse ll, of, ml;
    readonly byte[] lit = new byte[(1 << 17) + 64];
    int litLen;

    // Flux de bits lu à rebours (Huffman, FSE) : rPos = nombre de bits restant à lire.
    int rStart, rPos;

    static ulong LE64(byte[] b, int i) { return BitConverter.ToUInt64(b, i); }

    void Back(int start, int len)
    {
        if (len <= 0) throw Bad("flux vide");
        int last = src[start + len - 1];
        if (last == 0) throw Bad("flux sans marqueur de fin");
        rStart = start;
        rPos = (len - 1) * 8 + HighBit(last);
    }

    uint Peek(int n)
    {
        int s = rPos - n;
        ulong v;
        if (s >= 0) v = LE64(src, rStart + (s >> 3)) >> (s & 7);
        else v = rPos <= 0 ? 0 : LE64(src, rStart) << -s;
        return (uint)(v & ((1UL << n) - 1));
    }

    uint Read(int n) { uint v = Peek(n); rPos -= n; return v; }

    uint PeekF(int bp, int n) { return (uint)((LE64(src, ip + (bp >> 3)) >> (bp & 7)) & ((1UL << n) - 1)); }

    // Probabilités normalisées d'une table FSE (lues dans l'ordre normal des bits).
    short[] ReadCounts(int maxSym, int maxLog, out int log)
    {
        var norm = new short[maxSym + 1];
        int bp = 0;
        log = (int)PeekF(bp, 4) + 5; bp += 4;
        if (log > maxLog) throw Bad("precision FSE trop grande");
        int remaining = (1 << log) + 1, threshold = 1 << log, bits = log + 1, s = 0;
        bool prev0 = false;
        while (remaining > 1 && s <= maxSym)
        {
            if (prev0)
            {
                int n0 = s;
                while (true) { int r = (int)PeekF(bp, 2); bp += 2; n0 += r; if (r != 3) break; }
                if (n0 > maxSym) throw Bad("symbole FSE hors limites");
                while (s < n0) norm[s++] = 0;
            }
            int max = (2 * threshold - 1) - remaining, count;
            int low = (int)PeekF(bp, bits - 1);
            if (low < max) { count = low; bp += bits - 1; }
            else
            {
                count = (int)PeekF(bp, bits);
                if (count >= threshold) count -= max;
                bp += bits;
            }
            count--;
            remaining -= count < 0 ? -count : count;
            norm[s++] = (short)count;
            prev0 = count == 0;
            while (remaining < threshold) { bits--; threshold >>= 1; }
        }
        if (remaining != 1) throw Bad("probabilites FSE invalides");
        ip += (bp + 7) >> 3;
        return norm;
    }

    void ReadHuffman()
    {
        int header = src[ip++];
        var w = new byte[257];
        int nw = 0;
        if (header >= 128)
        {
            nw = header - 127;
            for (int i = 0; i < nw; i++) { int b = src[ip + (i >> 1)]; w[i] = (byte)((i & 1) == 0 ? b >> 4 : b & 15); }
            ip += (nw + 1) >> 1;
        }
        else
        {
            int end = ip + header, log;
            var t = Build(ReadCounts(255, 6, out log), log);
            Back(ip, end - ip);
            int s1 = (int)Read(log), s2 = (int)Read(log);
            while (true)
            {
                if (nw > 253) throw Bad("trop de poids Huffman");
                w[nw++] = t.Sym[s1]; s1 = t.Base[s1] + (int)Read(t.Bits[s1]);
                if (rPos < 0) { w[nw++] = t.Sym[s2]; break; }
                w[nw++] = t.Sym[s2]; s2 = t.Base[s2] + (int)Read(t.Bits[s2]);
                if (rPos < 0) { w[nw++] = t.Sym[s1]; break; }
            }
            ip = end;
        }
        int sum = 0;
        for (int i = 0; i < nw; i++) if (w[i] > 0) sum += 1 << (w[i] - 1);
        if (sum == 0) throw Bad("poids Huffman nuls");
        int maxBits = HighBit(sum) + 1, rest = (1 << maxBits) - sum;
        if (maxBits > 11 || (rest & (rest - 1)) != 0) throw Bad("arbre Huffman invalide");
        w[nw++] = (byte)(HighBit(rest) + 1);
        var start = new int[maxBits + 2];
        var rank = new int[maxBits + 2];
        for (int i = 0; i < nw; i++) rank[w[i]]++;
        for (int k = 1, next = 0; k <= maxBits; k++) { start[k] = next; next += rank[k] << (k - 1); }
        hufLog = maxBits;
        hufSym = new byte[1 << maxBits];
        hufBits = new byte[1 << maxBits];
        for (int s = 0; s < nw; s++)
        {
            int k = w[s];
            if (k == 0) continue;
            int len = 1 << (k - 1), at = start[k];
            for (int j = 0; j < len; j++) { hufSym[at + j] = (byte)s; hufBits[at + j] = (byte)(maxBits + 1 - k); }
            start[k] += len;
        }
    }

    void HuffmanStream(int start, int len, int at, int count)
    {
        Back(start, len);
        int log = hufLog;
        byte[] sym = hufSym, bits = hufBits;
        for (int i = 0; i < count; i++)
        {
            int v = (int)Peek(log);
            lit[at + i] = sym[v];
            rPos -= bits[v];
        }
        if (rPos != 0) throw Bad("flux Huffman mal termine");
    }

    void Literals()
    {
        int b0 = src[ip], type = b0 & 3, sf = (b0 >> 2) & 3;
        if (type < 2)
        {
            int size;
            if ((sf & 1) == 0) { size = b0 >> 3; ip += 1; }
            else if (sf == 1) { size = (b0 >> 4) + (src[ip + 1] << 4); ip += 2; }
            else { size = (b0 >> 4) + (src[ip + 1] << 4) + (src[ip + 2] << 12); ip += 3; }
            if (size > 1 << 17) throw Bad("litteraux trop longs");
            if (type == 0) { Buffer.BlockCopy(src, ip, lit, 0, size); ip += size; }
            else { byte v = src[ip++]; for (int i = 0; i < size; i++) lit[i] = v; }
            litLen = size;
            return;
        }
        long h = 0;
        int hlen = sf < 2 ? 3 : sf + 2;
        for (int i = 0; i < hlen; i++) h |= (long)src[ip + i] << (8 * i);
        ip += hlen;
        int bits = sf < 2 ? 10 : sf == 2 ? 14 : 18;
        int regen = (int)((h >> 4) & ((1 << bits) - 1)), comp = (int)((h >> (4 + bits)) & ((1 << bits) - 1));
        if (regen > 1 << 17) throw Bad("litteraux trop longs");
        int end = ip + comp;
        if (type == 2) ReadHuffman();
        else if (hufSym == null) throw Bad("table Huffman absente");
        if (sf == 0) HuffmanStream(ip, end - ip, 0, regen);
        else
        {
            int s1 = src[ip] | src[ip + 1] << 8, s2 = src[ip + 2] | src[ip + 3] << 8, s3 = src[ip + 4] | src[ip + 5] << 8;
            int p = ip + 6, s4 = end - p - s1 - s2 - s3, q = (regen + 3) / 4;
            if (s4 <= 0) throw Bad("flux Huffman invalides");
            HuffmanStream(p, s1, 0, q); p += s1;
            HuffmanStream(p, s2, q, q); p += s2;
            HuffmanStream(p, s3, 2 * q, q); p += s3;
            HuffmanStream(p, s4, 3 * q, regen - 3 * q);
        }
        ip = end;
        litLen = regen;
    }

    Fse Table(int mode, int maxSym, int maxLog, Fse predefined, Fse previous)
    {
        if (mode == 0) return predefined;
        if (mode == 1)
        {
            byte s = src[ip++];
            return new Fse { Sym = new[] { s }, Bits = new byte[1], Base = new int[1], Log = 0 };
        }
        if (mode == 2) { int log; var norm = ReadCounts(maxSym, maxLog, out log); return Build(norm, log); }
        if (previous == null) throw Bad("table a reprendre absente");
        return previous;
    }

    void Room(int n)
    {
        if (op + n <= dst.Length) return;
        var bigger = new byte[Math.Max(dst.Length * 2, op + n)];
        Buffer.BlockCopy(dst, 0, bigger, 0, op);
        dst = bigger;
    }

    void Sequences(int end)
    {
        int b0 = src[ip++], count;
        if (b0 < 128) count = b0;
        else if (b0 < 255) count = ((b0 - 128) << 8) + src[ip++];
        else { count = src[ip] + (src[ip + 1] << 8) + 0x7F00; ip += 2; }
        int litPos = 0;
        if (count > 0)
        {
            int modes = src[ip++];
            ll = Table(modes >> 6, 35, 9, LLTable, ll);
            of = Table((modes >> 4) & 3, 31, 8, OFTable, of);
            ml = Table((modes >> 2) & 3, 52, 9, MLTable, ml);
            Back(ip, end - ip);
            int ls = (int)Read(ll.Log), os = (int)Read(of.Log), ms = (int)Read(ml.Log);
            for (int i = 0; i < count; i++)
            {
                int oc = of.Sym[os], mc = ml.Sym[ms], lc = ll.Sym[ls];
                if (oc > 31 || mc > 52 || lc > 35) throw Bad("code de sequence invalide");
                long ofv = (1L << oc) + Read(oc);
                int mlen = MLBase[mc] + (int)Read(MLBits[mc]);
                int llen = LLBase[lc] + (int)Read(LLBits[lc]);
                int offset;
                if (ofv > 3)
                {
                    offset = (int)(ofv - 3);
                    rep[2] = rep[1]; rep[1] = rep[0]; rep[0] = offset;
                }
                else
                {
                    int idx = (int)ofv - 1 + (llen == 0 ? 1 : 0);
                    if (idx == 0) offset = rep[0];
                    else
                    {
                        offset = idx == 3 ? rep[0] - 1 : rep[idx];
                        if (idx != 1) rep[2] = rep[1];
                        rep[1] = rep[0]; rep[0] = offset;
                    }
                }
                if (i < count - 1)
                {
                    ls = ll.Base[ls] + (int)Read(ll.Bits[ls]);
                    ms = ml.Base[ms] + (int)Read(ml.Bits[ms]);
                    os = of.Base[os] + (int)Read(of.Bits[os]);
                }
                if (litPos + llen > litLen) throw Bad("litteraux epuises");
                Room(llen + mlen);
                Buffer.BlockCopy(lit, litPos, dst, op, llen);
                op += llen; litPos += llen;
                if (offset <= 0 || offset > op) throw Bad("distance invalide");
                int from = op - offset;
                if (offset >= mlen) { Buffer.BlockCopy(dst, from, dst, op, mlen); op += mlen; }
                else for (int k = 0; k < mlen; k++) dst[op++] = dst[from++];
            }
            if (rPos != 0) throw Bad("flux de sequences mal termine");
        }
        int left = litLen - litPos;
        Room(left);
        Buffer.BlockCopy(lit, litPos, dst, op, left);
        op += left;
    }

    public static byte[] Decompress(byte[] data, int sizeHint)
    {
        var z = new Zstd();
        z.src = new byte[data.Length + 8];
        Buffer.BlockCopy(data, 0, z.src, 0, data.Length);
        z.dst = new byte[Math.Max(sizeHint, 1024)];
        z.Run(data.Length);
        if (z.op == z.dst.Length) return z.dst;
        var o = new byte[z.op];
        Buffer.BlockCopy(z.dst, 0, o, 0, z.op);
        return o;
    }

    void Run(int len)
    {
        while (ip + 4 <= len)
        {
            uint magic = BitConverter.ToUInt32(src, ip);
            if ((magic & 0xFFFFFFF0) == 0x184D2A50) { ip += 8 + (int)BitConverter.ToUInt32(src, ip + 4); continue; }
            if (magic != 0xFD2FB528) throw Bad("trame inconnue");
            ip += 4;
            int fhd = src[ip++];
            int fcsFlag = fhd >> 6, did = fhd & 3;
            bool single = (fhd & 0x20) != 0, checksum = (fhd & 4) != 0;
            if ((fhd & 8) != 0) throw Bad("en-tete invalide");
            if (!single) ip++;
            if (did != 0) throw Bad("dictionnaire non pris en charge");
            int fcsSize = fcsFlag == 0 ? (single ? 1 : 0) : 1 << fcsFlag;
            long fcs = 0;
            for (int i = 0; i < fcsSize; i++) fcs |= (long)src[ip + i] << (8 * i);
            if (fcsSize == 2) fcs += 256;
            ip += fcsSize;
            if (fcsSize > 0 && fcs < int.MaxValue) Room((int)fcs);
            rep[0] = 1; rep[1] = 4; rep[2] = 8;
            hufSym = null; ll = of = ml = null;
            while (true)
            {
                if (ip + 3 > len) throw Bad("bloc tronque");
                int bh = src[ip] | src[ip + 1] << 8 | src[ip + 2] << 16;
                ip += 3;
                bool last = (bh & 1) != 0;
                int type = (bh >> 1) & 3, size = bh >> 3;
                if (type == 0)
                {
                    if (ip + size > len) throw Bad("bloc tronque");
                    Room(size); Buffer.BlockCopy(src, ip, dst, op, size); op += size; ip += size;
                }
                else if (type == 1)
                {
                    Room(size); byte v = src[ip++];
                    for (int i = 0; i < size; i++) dst[op++] = v;
                }
                else if (type == 2)
                {
                    int end = ip + size;
                    if (end > len) throw Bad("bloc tronque");
                    Literals();
                    Sequences(end);
                    ip = end;
                }
                else throw Bad("type de bloc reserve");
                if (last) break;
            }
            if (checksum) ip += 4;
        }
    }
}
