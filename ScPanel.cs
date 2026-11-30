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
    static readonly Regex NoticeRx = new Regex("Added notification \"([^\"]*)");
    static readonly Regex ChannelRx = new Regex(@"(rejoint|quitt\S*|joined|left)\s+(?:canal|channel)\s+'(.+?) : (.+)'", RegexOptions.IgnoreCase);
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
        Events.Add(new Ev { At = at, Kind = kind, Text = text });
        if (Events.Count > MaxEvents) Events.RemoveAt(0);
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
        if (lower.StartsWith("nouvelle mission") || lower.StartsWith("mission terminée") || lower.StartsWith("objectif terminé")
            || lower.StartsWith("contrat partagé") || lower.StartsWith("contract accepted") || lower.StartsWith("mission disponible")
            || lower.StartsWith("objectif clos") || lower.Contains("échou") || lower.StartsWith("mission complete") || lower.StartsWith("new mission"))
            return "mission";
        if (lower.Contains("auec") || lower.StartsWith("transaction valid")) return "argent";
        if (lower.Contains("membre") || lower.Contains("chef d'équipe") || lower.StartsWith("groupe") || lower.Contains(" groupe")
            || lower.Contains("expulsé") || lower.StartsWith("vous avez créé") || lower.Contains("party")) return "groupe";
        if (lower.StartsWith("blessure") || lower.Contains("services d'urgence") || lower.StartsWith("lit médicalisé") || lower.Contains("injury")) return "sante";
        if (lower.Contains("voyage quanti") || lower.Contains("voyage quantum") || lower.Contains("quantum travel")) return "quantique";
        if (lower.Contains("propriété privée") || lower.Contains("zone réglementée") || lower.Contains("restricted area")) return "zone";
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
            SessionStart = 0;
            StatMissions = StatQuantum = StatInjuries = 0;
            StatEarned = StatSpent = 0;
        }
    }

    static void ParseLine(string line)
    {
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

            var nm = NoticeRx.Match(line);
            if (!nm.Success) return;
            string text = TagRx.Replace(nm.Groups[1].Value, "").Trim().TrimEnd(':').Trim();
            if (text.Length == 0) return;
            Notice = text; NoticeAt = at;
            string low = text.ToLowerInvariant();
            string kind = NoticeKind(low);
            if (kind != null)
            {
                AddEvent(at, kind, text);
                if (low.StartsWith("mission terminée") || low.StartsWith("mission complete")) StatMissions++;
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
    }

    static string StateJson()
    {
        lock (StateGate)
        {
            return "{\"log\":" + (LogPath != null ? "true" : "false")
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
            // Raccourcis par défaut du jeu (outils/extraire-raccourcis.js) et réglages perso du joueur, relus à chaque demande.
            else if (path == "/raccourcis-jeu.json") SendOptional(s, ShortcutsFile(), "application/json; charset=utf-8");
            else if (path == "/actionmaps.xml") SendOptional(s, UserActionMaps(), "application/xml; charset=utf-8");
            // Pages et boutons propres à cette installation, conservés lors des mises à jour.
            else if (path == "/perso-layout.json") SendOptional(s, Path.Combine(Root, "perso", "layout.json"), "application/json; charset=utf-8");
            else if (path == "/version.txt") SendOptional(s, Path.Combine(Root, "version.txt"), "text/plain; charset=utf-8");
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
        if (path == "/api/release") { ReleaseAll("demande de la tablette"); Reply(s, 200, "ok"); return; }
        if (path == "/api/binds/write") { WriteBinds(s, q, body); return; }
        if (path == "/api/binds/restore") { RestoreBinds(s); return; }
        if (path != "/api/key") { Reply(s, 404, "introuvable"); return; }

        string action, combo, error;
        q.TryGetValue("a", out action);
        q.TryGetValue("k", out combo);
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
    // Ici : jeu fermé obligatoire (il réécrit ce fichier en quittant), fichier inchangé depuis
    // l'aperçu, sauvegarde datée dans perso\sauvegardes, puis écriture.

    static string BackupDir() { return Path.Combine(Root, "perso", "sauvegardes"); }

    static bool GameRunning()
    {
        try { return System.Diagnostics.Process.GetProcessesByName("StarCitizen").Length > 0; }
        catch { return false; }
    }

    static void WriteBinds(Stream s, Dictionary<string, string> q, byte[] body)
    {
        string file = UserActionMaps();
        if (file == null) { Reply(s, 404, "Game.log introuvable : dossier du jeu inconnu"); return; }
        if (GameRunning()) { Reply(s, 409, "Star Citizen est lance : ferme le jeu, puis recommence (il reecrit ce fichier en quittant)"); return; }
        string text = Encoding.UTF8.GetString(body ?? new byte[0]);
        if (text.IndexOf("<ActionMaps", StringComparison.Ordinal) < 0 || text.IndexOf("</ActionMaps>", StringComparison.Ordinal) < 0)
        { Reply(s, 400, "contenu invalide"); return; }
        try
        {
            string backup = null;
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
            Log("raccourcis ecrits dans actionmaps.xml" + (backup != null ? " (sauvegarde " + Path.GetFileName(backup) + ")" : ""));
            Reply(s, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(
                "{\"ok\":true,\"sauvegarde\":" + Json(backup != null ? Path.GetFileName(backup) : null) + "}"));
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
