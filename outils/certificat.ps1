# Certificat HTTPS du panneau, signe par une autorite locale propre a ce PC.
#
# Pourquoi : pour installer le panneau comme une application (webapp), la tablette doit faire
# confiance au certificat. On installe une fois l'autorite sur la tablette ; ensuite le certificat
# du panneau peut etre refait (changement d'IP, expiration) sans rien refaire sur la tablette.
#
# Securite : l'autorite est limitee aux adresses du reseau local (10.x, 172.16-31.x, 192.168.x,
# 100.64-127.x pour Tailscale, 127.x). Meme si sa cle etait volee, elle ne pourrait pas servir a
# imiter un vrai site internet. Sa cle est chiffree pour l'utilisateur Windows (DPAPI) : copiee
# sur un autre PC ou un autre compte, elle est illisible.
#
# Fichiers dans perso :
#   autorite.key  cle de l'autorite (chiffree, ne jamais partager)
#   autorite.cer  certificat public de l'autorite (a installer sur la tablette, sans secret)
#   cert.pfx      certificat du panneau, refait automatiquement si besoin

Add-Type -AssemblyName System.Security
$X509 = 'System.Security.Cryptography.X509Certificates'
$LeafSubject = 'O=SC Panel'

# Encodage DER minimal (etiquette, longueur, contenu).
function ConvertTo-Der([byte]$tag, [byte[]]$content) {
    $n = $content.Length
    if ($n -lt 128) { $len = [byte[]]@($n) }
    elseif ($n -lt 256) { $len = [byte[]]@(0x81, $n) }
    else { $len = [byte[]]@(0x82, [byte]($n -shr 8), [byte]($n -band 0xFF)) }
    return [byte[]](@($tag) + $len + $content)
}

# Extension NameConstraints : adresses IPv4 privees et un nom DNS volontairement inutilisable.
function New-LocalNameConstraints {
    $nets = @(
        @(10, 0, 0, 0, 255, 0, 0, 0),
        @(172, 16, 0, 0, 255, 240, 0, 0),
        @(192, 168, 0, 0, 255, 255, 0, 0),
        @(100, 64, 0, 0, 255, 192, 0, 0),
        @(127, 0, 0, 0, 255, 0, 0, 0))
    $subtrees = [byte[]]@()
    foreach ($n in $nets) { $subtrees += ConvertTo-Der 0x30 (ConvertTo-Der 0x87 ([byte[]]$n)) }
    # Sans sous-arbre DNS, les noms DNS ne seraient pas limites du tout : on n'en autorise qu'un, en .invalid.
    $subtrees += ConvertTo-Der 0x30 (ConvertTo-Der 0x82 ([Text.Encoding]::ASCII.GetBytes('sc-panel.invalid')))
    $der = ConvertTo-Der 0x30 (ConvertTo-Der 0xA0 $subtrees)
    return New-Object "$X509.X509Extension" ('2.5.29.30', $der, $true)
}

function New-ScPanelAuthority([string]$perso) {
    $rsa = [System.Security.Cryptography.RSA]::Create(3072)
    $name = 'CN=SC Panel - autorite locale ' + (Get-Date -Format 'yyyy-MM-dd') + ', O=SC Panel'
    $req = New-Object "$X509.CertificateRequest" ($name, $rsa,
        [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $req.CertificateExtensions.Add((New-Object "$X509.X509BasicConstraintsExtension" ($true, $true, 0, $true)))
    $req.CertificateExtensions.Add((New-Object "$X509.X509KeyUsageExtension" (
        [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]'KeyCertSign, CrlSign', $true)))
    $req.CertificateExtensions.Add((New-Object "$X509.X509SubjectKeyIdentifierExtension" ($req.PublicKey, $false)))
    $req.CertificateExtensions.Add((New-LocalNameConstraints))
    $ca = $req.CreateSelfSigned((Get-Date).AddDays(-1), (Get-Date).AddYears(10))
    $pfx = $ca.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx)
    $enc = [System.Security.Cryptography.ProtectedData]::Protect($pfx, $null, 'CurrentUser')
    [IO.File]::WriteAllBytes((Join-Path $perso 'autorite.key'), $enc)
    [IO.File]::WriteAllBytes((Join-Path $perso 'autorite.cer'), $ca.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Cert))
}

function Get-ScPanelAuthority([string]$perso) {
    $keyFile = Join-Path $perso 'autorite.key'
    if (-not (Test-Path $keyFile)) { New-ScPanelAuthority $perso }
    $pfx = [System.Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($keyFile), $null, 'CurrentUser')
    $flags = [System.Security.Cryptography.X509Certificates.X509KeyStorageFlags]'Exportable, EphemeralKeySet'
    return [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($pfx, '', $flags)
}

# Vrai si cert.pfx est signe par l'autorite, couvre toutes les IP et n'expire pas dans les 30 jours.
function Test-ScPanelCert([string]$certFile, [string]$certPass, $ca, [string[]]$ips) {
    if (-not (Test-Path $certFile)) { return $false }
    try { $c = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($certFile, $certPass) } catch { return $false }
    if ($c.Issuer -ne $ca.Subject -or $c.Subject -ne $LeafSubject -or $c.NotAfter -lt (Get-Date).AddDays(30)) { return $false }
    $san = $c.Extensions | Where-Object { $_.Oid.Value -eq '2.5.29.17' }
    if (-not $san) { return $false }
    $text = $san.Format($false)
    foreach ($ip in $ips) { if ($text -notmatch ('(^|[=:,\s])' + [regex]::Escape($ip) + '($|[,\s])')) { return $false } }
    return $true
}

# Renvoie le chemin de cert.pfx, refait si besoin. Les IP hors reseau local sont ignorees
# (l'autorite ne peut pas les signer).
function Update-ScPanelCert([string]$perso, [string]$certPass, [string[]]$ips) {
    $certFile = Join-Path $perso 'cert.pfx'
    $local = @('127.0.0.1') + @($ips | Where-Object { $_ -match '^(10\.|192\.168\.|127\.|172\.(1[6-9]|2\d|3[01])\.|100\.(6[4-9]|[7-9]\d|1[01]\d|12[0-7])\.)' }) | Select-Object -Unique
    $ca = Get-ScPanelAuthority $perso
    if (Test-ScPanelCert $certFile $certPass $ca $local) { return $certFile }
    $rsa = [System.Security.Cryptography.RSA]::Create(2048)
    # Pas de CN : Windows le compare a la limite DNS de l'autorite et refuserait le certificat.
    $req = New-Object "$X509.CertificateRequest" ($LeafSubject, $rsa,
        [System.Security.Cryptography.HashAlgorithmName]::SHA256, [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
    $req.CertificateExtensions.Add((New-Object "$X509.X509BasicConstraintsExtension" ($false, $false, 0, $true)))
    $req.CertificateExtensions.Add((New-Object "$X509.X509KeyUsageExtension" (
        [System.Security.Cryptography.X509Certificates.X509KeyUsageFlags]'DigitalSignature, KeyEncipherment', $true)))
    $eku = New-Object System.Security.Cryptography.OidCollection
    [void]$eku.Add((New-Object System.Security.Cryptography.Oid '1.3.6.1.5.5.7.3.1'))
    $req.CertificateExtensions.Add((New-Object "$X509.X509EnhancedKeyUsageExtension" ($eku, $false)))
    $names = New-Object "$X509.SubjectAlternativeNameBuilder"
    foreach ($ip in $local) { $names.AddIpAddress([System.Net.IPAddress]::Parse($ip)) }
    $req.CertificateExtensions.Add($names.Build())
    $serial = New-Object byte[] 16
    [System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($serial)
    $serial[0] = $serial[0] -band 0x7F
    # Moins de 398 jours : limite acceptee par Chrome, Safari et Android.
    $notAfter = (Get-Date).AddDays(397)
    if ($notAfter -gt $ca.NotAfter) { $notAfter = $ca.NotAfter.AddDays(-1) }
    $leaf = $req.Create($ca, (Get-Date).AddDays(-1), $notAfter, $serial)
    $leaf = [System.Security.Cryptography.X509Certificates.RSACertificateExtensions]::CopyWithPrivateKey($leaf, $rsa)
    [IO.File]::WriteAllBytes($certFile, $leaf.Export([System.Security.Cryptography.X509Certificates.X509ContentType]::Pfx, $certPass))
    return $certFile
}
