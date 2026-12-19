# Lance le serveur du panneau tactile Star Citizen.
#   .\sc-panel.ps1           envoie vraiment les touches au jeu
#   .\sc-panel.ps1 -DryRun   simulation : affiche les touches sans les envoyer
#   .\sc-panel.ps1 -Local    n'ecoute que sur ce PC (tests, pas d'acces tablette)
#   .\sc-panel.ps1 -GameLog 'D:\Jeux\StarCitizen\LIVE\Game.log'   si le journal n'est pas trouve
param(
    [int]$Port = 8765,
    [switch]$DryRun,
    [switch]$Local,
    [string]$GameLog
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

# Dossier perso : tout ce qui est propre a cette installation. Les mises a jour n'y touchent jamais.
$perso = Join-Path $root 'perso'
if (-not (Test-Path $perso)) { New-Item -ItemType Directory $perso | Out-Null }
foreach ($f in 'token.txt', 'cert.pfx') {
    $old = Join-Path $root $f
    if ((Test-Path $old) -and -not (Test-Path (Join-Path $perso $f))) { Move-Item $old $perso }
}
$readme = Join-Path $perso 'LISEZMOI.txt'
if (-not (Test-Path $readme)) {
    Set-Content -Path $readme -Encoding Ascii -Value @(
        'Dossier perso de SC Panel : il est conserve lors des mises a jour.',
        '',
        'token.txt    ton jeton (le favori de ta tablette en depend)',
        'cert.pfx     ton certificat HTTPS (garde l''ecran du telephone allume)',
        'layout.json  facultatif : tes pages et boutons a toi (voir README, "Dossier perso")',
        'config.json  facultatif : emplacement du jeu s''il n''est pas trouve tout seul, par exemple',
        '             { "jeu": "D:/Jeux/StarCitizen" }   (barres / ou doublees \\)'
    )
}
$version = 'dev'
$versionFile = Join-Path $root 'version.txt'
if (Test-Path $versionFile) { $version = (Get-Content $versionFile -Raw).Trim() }

# Jeton conserve entre deux lancements pour que le favori de la tablette reste valable.
$tokenFile = Join-Path $perso 'token.txt'
if (Test-Path $tokenFile) {
    $token = (Get-Content $tokenFile -Raw).Trim()
} else {
    $token = [guid]::NewGuid().ToString('N').Substring(0, 8)
    Set-Content -Path $tokenFile -Value $token -Encoding Ascii
}

# Journal du jeu : un Game.log par canal installe (LIVE, PTU, EPTU, HOTFIX, TECH-PREVIEW).
# Le serveur suit celui qui a ete ecrit le plus recemment, et bascule si on change de canal.
# Sources, par ordre de priorite : -GameLog, perso\config.json ("jeu"), puis recherche automatique
# (emplacements courants sur chaque disque, et dossiers notes par le lanceur RSI).
$channels = 'LIVE', 'PTU', 'EPTU', 'HOTFIX', 'TECH-PREVIEW'
$configWarning = $null
function Resolve-GamePath([string]$p) {
    # Accepte un Game.log, un dossier de canal (LIVE...) ou le dossier StarCitizen qui les contient.
    $p = $p.Trim().Replace('/', '\')
    if (-not $p) { return @() }
    if ($p.ToLower().EndsWith('.log')) { if (Test-Path (Split-Path $p)) { return @($p) } else { return @() } }
    if (Test-Path (Join-Path $p 'Data.p4k')) { return @(Join-Path $p 'Game.log') }
    return @($channels | ForEach-Object { Join-Path $p $_ } | Where-Object { Test-Path (Join-Path $_ 'Data.p4k') } |
        ForEach-Object { Join-Path $_ 'Game.log' })
}
$logList = @()
$configFile = Join-Path $perso 'config.json'
if ($GameLog) { $logList = @($GameLog) }
elseif (Test-Path $configFile) {
    try {
        $config = Get-Content $configFile -Raw -Encoding UTF8 | ConvertFrom-Json
        foreach ($p in @($config.jeu)) { if ($p) { $logList += Resolve-GamePath ([string]$p) } }
        if ($config.jeu -and $logList.Count -eq 0) { $configWarning = 'perso\config.json : jeu introuvable a ' + (@($config.jeu) -join ', ') }
    } catch { $configWarning = 'perso\config.json illisible : ' + $_.Exception.Message }
}
if ($logList.Count -eq 0 -and -not $GameLog) {
    $dirs = @()
    foreach ($drive in Get-PSDrive -PSProvider FileSystem) {
        foreach ($tail in 'Program Files\Roberts Space Industries\StarCitizen', 'Roberts Space Industries\StarCitizen', 'StarCitizen') {
            foreach ($ch in $channels) { $dirs += Join-Path (Join-Path $drive.Root $tail) $ch }
        }
    }
    $launcherLog = Join-Path $env:APPDATA 'rsilauncher\logs\log.log'
    if (Test-Path $launcherLog) {
        try {
            $text = Get-Content $launcherLog -Raw -ErrorAction Stop
            foreach ($m in [regex]::Matches($text, '([A-Za-z]:\\\\[^",]*?\\\\StarCitizen\\\\(LIVE|PTU|EPTU|HOTFIX|TECH-PREVIEW))')) {
                $dirs += $m.Groups[1].Value.Replace('\\', '\')
            }
        } catch { }
    }
    $logList = @($dirs | Where-Object { Test-Path (Join-Path $_ 'Data.p4k') } |
        ForEach-Object { (Resolve-Path $_).Path } | Sort-Object -Unique | ForEach-Object { Join-Path $_ 'Game.log' })
}
$GameLog = $logList -join ';'
$logLabel = ($logList | ForEach-Object { Split-Path (Split-Path $_) -Leaf }) -join ', '
if ($logList.Count -gt 1) { $logLabel += ' (suit le plus recent)' }
elseif ($logList.Count -eq 1) { $logLabel = $logList[0] }

Add-Type -TypeDefinition (Get-Content (Join-Path $root 'ScPanel.cs') -Raw -Encoding UTF8)
# Telemetrie du jeu (facultative, desactivee par defaut) : "telemetrie" dans perso\config.json,
# 2942 (ou true) pour l'activer, 0 pour la couper. Voir activer-telemetrie.ps1 et le README.
if (Test-Path $configFile) {
    try {
        $v = (Get-Content $configFile -Raw -Encoding UTF8 | ConvertFrom-Json).telemetrie
        if ($v -is [bool]) { $v = if ($v) { 2942 } else { 0 } }
        if ($null -ne $v) { [ScPanel]::TelePort = [int]$v }
    } catch { }
}
# Le journal du serveur attend que l'ecran d'accueil soit affiche (voir HoldLog plus bas) : la lecture
# des raccourcis du jeu, lancee en arriere-plan par Start, ecrirait sinon au milieu.
[ScPanel]::HoldLog($true)
try {
    [ScPanel]::Start($root, $Port, $token, $DryRun.IsPresent, $Local.IsPresent, [string]$GameLog)
} catch {
    $inner = $_.Exception
    while ($inner.InnerException) { $inner = $inner.InnerException }
    if ($inner -is [System.Net.Sockets.SocketException]) {
        Write-Host ''
        Write-Host ("  SC Panel tourne deja sur ce PC (port " + $Port + " occupe).") -ForegroundColor Yellow
        Write-Host '  Utilise la fenetre deja ouverte (regarde dans la barre des taches),'
        Write-Host '  ou ferme-la avant de relancer Lancer.bat.'
        Write-Host ''
        exit 1
    }
    throw
}

if ($Local) {
    $ips = @('127.0.0.1')
} else {
    $ips = @(Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Where-Object { $_.IPAddress -notmatch '^(127\.|169\.254\.)' } |
        ForEach-Object { $_.IPAddress })
}

# Adresse HTTPS sur le port suivant, avec un certificat cree ici : le navigateur n'autorise le
# maintien de l'ecran qu'en HTTPS. Si elle echoue, l'adresse HTTP continue de fonctionner.
$httpsPort = $Port + 1
$certFile = Join-Path $perso 'cert.pfx'
$certPass = 'sc-panel'
$httpsError = $null
try {
    # Certificat signe par l'autorite locale de ce PC (outils\certificat.ps1), refait si l'IP change.
    . (Join-Path $root 'outils\certificat.ps1')
    $certFile = Update-ScPanelCert $perso $certPass $ips
    # Debut de l'empreinte SHA-256 de l'autorite : la page d'installation affiche la meme.
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $caPrint = (($sha.ComputeHash([IO.File]::ReadAllBytes((Join-Path $perso 'autorite.cer'))) | Select-Object -First 8 | ForEach-Object { $_.ToString('X2') }) -join ':') + '...'
    [ScPanel]::StartHttps($certFile, $certPass, $httpsPort, $Local.IsPresent)
} catch {
    $httpsError = $_.Exception.Message
}

$Host.UI.RawUI.WindowTitle = 'SC Panel'
if ([ScPanel]::EnableAnsi()) {
    # --- Ecran d'accueil en couleur. Ce fichier reste en ASCII pur (PowerShell 5.1) :
    # les caracteres speciaux sont fabriques a partir de leur code.
    $E = [char]27
    $R = "$E[0m"
    function Rgb([int]$r, [int]$g, [int]$b) { "$E[38;2;$r;$g;${b}m" }
    function Mix($a, $b, [double]$t) { @([int]($a[0] + ($b[0] - $a[0]) * $t), [int]($a[1] + ($b[1] - $a[1]) * $t), [int]($a[2] + ($b[2] - $a[2]) * $t)) }
    $c1 = @(60, 200, 245); $c2 = @(170, 120, 255); $dim = Rgb 70 85 100; $txt = Rgb 215 227 238; $acc = Rgb 60 200 245
    $glyph = @{ '#' = [char]0x2588; '>' = [char]0x2557; '=' = [char]0x2550; '<' = [char]0x2554; ')' = [char]0x255D; '|' = [char]0x2551; '(' = [char]0x255A }

    # Lettres "SC PANEL" (police ANSI Shadow) : # bloc plein, les autres signes dessinent l'ombre.
    $S = '#######>', '##<====)', '#######>', '(====##|', '#######|', '(======)'
    $C = ' ######>', '##<====)', '##|     ', '##|     ', '(######>', ' (=====)'
    $P = '######> ', '##<==##>', '######<)', '##<===) ', '##|     ', '(=)     '
    $A = ' #####> ', '##<==##>', '#######|', '##<==##|', '##|  ##|', '(=)  (=)'
    $N = '###>   ##>', '####>  ##|', '##<##> ##|', '##|(##>##|', '##| (####|', '(=)  (===)'
    $EE = '#######>', '##<====)', '#####>  ', '##<==)  ', '#######>', '(======)'
    $L = '##>     ', '##|     ', '##|     ', '##|     ', '#######>', '(======)'
    $rows = 0..5 | ForEach-Object { $S[$_] + $C[$_] + '    ' + $P[$_] + $A[$_] + $N[$_] + $EE[$_] + $L[$_] }
    $width = ($rows | Measure-Object -Property Length -Maximum).Maximum

    # Champ d'etoiles : quelques points pales, au hasard.
    $rnd = New-Object System.Random
    function Stars {
        $line = ''
        for ($i = 0; $i -lt $width + 4; $i++) {
            $p = $rnd.Next(100)
            if ($p -lt 3) { $line += (Rgb 200 230 255) + [char]0x2726 }
            elseif ($p -lt 9) { $line += (Rgb 90 110 140) + [char]0x00B7 }
            elseif ($p -lt 11) { $line += (Rgb 120 150 190) + '.' }
            else { $line += ' ' }
        }
        $line + $R
    }

    # Etoiles tirees une fois, pour que l'en-tete reste identique quand on le redessine.
    $starsTop = Stars; $starsBottom = Stars

    # En-tete fixe : le logo et le cadre restent en haut, seul le journal des touches defile dessous.
    function Show-Header([bool]$animate) {
        [Console]::Write("$E[r$E[2J$E[3J$E[H")
        Write-Host ''
        Write-Host ('  ' + $starsTop)
        foreach ($row in $rows) {
            $out = '    '
            for ($i = 0; $i -lt $row.Length; $i++) {
                $ch = [string]$row[$i]
                if ($ch -eq ' ') { $out += ' '; continue }
                $col = Mix $c1 $c2 ($i / [double]$width)
                if ($ch -ne '#') { $col = @([int]($col[0] * .45), [int]($col[1] * .45), [int]($col[2] * .55)) }
                $out += (Rgb $col[0] $col[1] $col[2]) + $glyph[$ch]
            }
            Write-Host ($out + $R)
        }
        Write-Host ('  ' + $starsBottom)

        # Sous-titre tape lettre par lettre.
        $sub = 'PANNEAU DE BORD TACTILE  //  STAR CITIZEN'
        $pad = ' ' * [Math]::Max(0, [int](($width + 4 - $sub.Length) / 2))
        [Console]::Write('  ' + $pad + $acc)
        foreach ($ch in $sub.ToCharArray()) { [Console]::Write($ch); if ($animate) { Start-Sleep -Milliseconds 12 } }
        Write-Host $R
        Write-Host ''
    
        # Cadre d'informations aux coins arrondis.
        $inner = $width + 2
        $h = [string][char]0x2500; $v = [string][char]0x2502
        function Frame([string]$label, [string]$value, [string]$color) {
            $text = ' ' + $label.PadRight(9) + ' ' + $value
            if ($text.Length -gt $inner) { $text = $text.Substring(0, $inner - 3) + '...' }
            $fill = ' ' * ($inner - $text.Length)
            $labelPart = ' ' + $label.PadRight(9) + ' '
            Write-Host ('  ' + $acc + $v + $dim + $labelPart + $color + $text.Substring($labelPart.Length) + $fill + $acc + $v + $R)
        }
        $diamond = [char]0x25C6
        Write-Host ('  ' + $acc + [char]0x256D + $h + ' ' + $txt + 'SYSTEMES ' + $acc + ($h * ($inner - 11)) + [char]0x256E + $R)
        if ($DryRun) { Frame 'STATUT' "$diamond SIMULATION : aucune touche envoyee" (Rgb 245 181 60) }
        else { Frame 'STATUT' "$diamond EN LIGNE" (Rgb 69 223 138) }
        if ($GameLog) { Frame 'JOURNAL' $logLabel $txt } else { Frame 'JOURNAL' 'introuvable : renseigne persoconfig.json' (Rgb 245 181 60) }
        if ($configWarning) { Frame 'CONFIG' $configWarning (Rgb 245 181 60) }
        foreach ($ip in $ips) { Frame 'PANNEAU' "http://${ip}:$Port/?t=$token" (Rgb 69 223 138) }
        if ($httpsError) { Frame 'HTTPS' "indisponible : $httpsError" (Rgb 245 181 60) }
        else { foreach ($ip in $ips) { Frame 'ECRAN ON' "https://${ip}:$httpsPort/?t=$token" (Rgb 69 223 138) } }
        if ($caPrint) { Frame 'AUTORITE' $caPrint $txt }
        Frame 'JETON' $token $txt
        Frame 'VERSION' $version $txt
        Write-Host ('  ' + $acc + [char]0x2570 + ($h * $inner) + [char]0x256F + $R)
        Write-Host ('  ' + $dim + 'Ctrl+C pour arreter  ' + [char]0x00B7 + '  ECRAN ON : adresse qui garde l''ecran du telephone allume' + $R)
        Write-Host ''
        Write-Host ('  ' + $acc + ($h * 3) + ' ' + $txt + 'JOURNAL DES TOUCHES ' + $acc + ($h * ($inner - 22)) + $R)
    }
    function Set-LogRegion {
        $script:logTop = [Console]::CursorTop - [Console]::WindowTop + 1
        $height = [Console]::WindowHeight
        # Fenetre trop basse : on laisse tout defiler normalement.
        if ($height -gt $script:logTop + 2) { [Console]::Write("$E[$($script:logTop);$($height)r$E[$($script:logTop);1H") }
    }
    # Sequence de demarrage facon diagnostic de vaisseau (~1,5 s), avant l'en-tete habituel.
    # Une touche la passe ; SC_PANEL_NO_ANIM=1 la desactive.
    function Paint-Row([string]$row, [double]$k) {
        $out = '    '
        for ($i = 0; $i -lt $row.Length; $i++) {
            $ch = [string]$row[$i]
            if ($ch -eq ' ') { $out += ' '; continue }
            $col = Mix $c1 $c2 ($i / [double]$width)
            if ($ch -ne '#') { $col = @(($col[0] * .45), ($col[1] * .45), ($col[2] * .55)) }
            $out += (Rgb ([int]($col[0] * $k)) ([int]($col[1] * $k)) ([int]($col[2] * $k))) + $glyph[$ch]
        }
        $out + $R
    }
    function Show-Boot {
        if ($env:SC_PANEL_NO_ANIM) { return }
        $script:bootSkip = $false
        function Pause-Boot([int]$ms) {
            if ($script:bootSkip) { return }
            try {
                if ([Console]::KeyAvailable) {
                    while ([Console]::KeyAvailable) { [void][Console]::ReadKey($true) }
                    $script:bootSkip = $true; return
                }
            } catch { }
            Start-Sleep -Milliseconds $ms
        }
        $ok = Rgb 69 223 138; $warn = Rgb 245 181 60
        $seg = [string][char]0x25A0; $dot = [string][char]0x00B7
        try {
            [Console]::Write("$E[?25l$E[2J$E[3J$E[H")
            Write-Host ''
            Write-Host ''
            # Logo : chaque ligne s'allume en sourdine puis en pleine couleur (balayage de haut en bas).
            foreach ($row in $rows) {
                [Console]::Write((Paint-Row $row .3))
                Pause-Boot 25
                [Console]::Write("`r" + (Paint-Row $row 1) + "`n")
            }
            Write-Host ''
            # Controles reels du serveur.
            $checks = @(
                @('ALIMENTATION', 'OK', $ok),
                @('SERVEUR', "PORT $Port", $ok),
                @('ECRAN ON', $(if ($httpsError) { 'INDISPONIBLE' } else { "PORT $httpsPort" }), $(if ($httpsError) { $warn } else { $ok })),
                @('JOURNAL DU JEU', $(if ($GameLog) { $logLabel } else { 'INTROUVABLE' }), $(if ($GameLog) { $txt } else { $warn })),
                @('ENVOI DES TOUCHES', $(if ($DryRun) { 'SIMULATION' } else { 'ACTIF' }), $(if ($DryRun) { $warn } else { $ok })),
                @('VERSION', $version, $txt)
            )
            foreach ($c in $checks) {
                [Console]::Write('    ' + $txt + $c[0].PadRight(18))
                Pause-Boot 20
                [Console]::Write($dim + ($dot * 16) + ' ')
                Pause-Boot 35
                [Console]::Write($c[2] + $c[1] + $R + "`n")
            }
            Write-Host ''
            # Barre segmentee qui se remplit.
            [Console]::Write('    ' + $dim + (($seg + ' ') * 24).TrimEnd() + $R + "`r    " + $acc)
            for ($i = 0; $i -lt 24; $i++) { [Console]::Write($seg + ' '); Pause-Boot 15 }
            [Console]::Write($R + "`n`n")
            # Voyant final qui clignote deux fois.
            $ready = 'SYSTEMES EN LIGNE'
            for ($i = 0; $i -lt 2; $i++) {
                [Console]::Write("`r    " + $acc + $ready + $R)
                Pause-Boot 160
                [Console]::Write("`r    " + (' ' * $ready.Length))
                Pause-Boot 90
            }
            [Console]::Write("`r    " + $acc + $ready + $R)
            Pause-Boot 300
        } catch {
        } finally {
            [Console]::Write("$E[?25h")
        }
    }
    Show-Boot
    Show-Header $true
    Set-LogRegion
    $ansi = $true
} else {
    Write-Host ''
    Write-Host "  Panneau Star Citizen pret (version $version)." -ForegroundColor Cyan
    if ($DryRun) { Write-Host '  MODE SIMULATION : aucune touche ne sera envoyee.' -ForegroundColor Yellow }
    if ($GameLog) { Write-Host "  Journal du jeu : $logLabel" }
    else { Write-Host '  Jeu introuvable : indique son dossier dans persoconfig.json, ex. { "jeu": "D:/Jeux/StarCitizen" }' -ForegroundColor Yellow }
    if ($configWarning) { Write-Host "  $configWarning" -ForegroundColor Yellow }
    Write-Host '  Ouvre une de ces adresses sur la tablette (meme reseau) :'
    foreach ($ip in $ips) { Write-Host "    http://${ip}:$Port/?t=$token" -ForegroundColor Green }
    if ($httpsError) {
        Write-Host "  HTTPS indisponible : $httpsError" -ForegroundColor Yellow
    } else {
        Write-Host '  Pour garder l''ecran allume (accepte l''avertissement de certificat) :'
        foreach ($ip in $ips) { Write-Host "    https://${ip}:$httpsPort/?t=$token" -ForegroundColor Green }
        if ($caPrint) { Write-Host "  Autorite SC Panel (pour installer l'appli, menu Options) : $caPrint" }
    }
    Write-Host '  Ctrl+C pour arreter.'
    Write-Host ''
}
[ScPanel]::HoldLog($false)

# Ctrl+C lu comme une touche : arret propre, sans la question "Terminer le programme de commandes ?" de Windows.
$ctrlC = $false
try { [Console]::TreatControlCAsInput = $true; $ctrlC = $true } catch { }
try {
    $size = [string][Console]::WindowWidth + 'x' + [Console]::WindowHeight
    $stop = $false
    while (-not $stop) {
        Start-Sleep -Milliseconds 500
        while ($ctrlC -and [Console]::KeyAvailable) {
            $k = [Console]::ReadKey($true)
            if ($k.Key -eq 'C' -and ($k.Modifiers -band [ConsoleModifiers]::Control)) { $stop = $true }
        }
        if ($stop) { break }
        if (-not $ansi) { continue }
        # Fenetre redimensionnee : on redessine l'en-tete et la zone du journal.
        $now = [string][Console]::WindowWidth + 'x' + [Console]::WindowHeight
        if ($now -ne $size) {
            $size = $now
            [ScPanel]::HoldLog($true)
            try { Show-Header $false; Set-LogRegion } finally { [ScPanel]::HoldLog($false) }
        }
    }
} finally {
    if ($ansi) { [Console]::Write("$E[r") }
    if ($ctrlC) { try { [Console]::TreatControlCAsInput = $false } catch { } }
    [ScPanel]::ReleaseAll('arret du serveur')
}
exit 0
