<#
.SYNOPSIS
    StratejiSearche için yeni sürüm çıkarır: sürümü artırır, derler, Velopack ile paketler
    ve güncelleme klasörüne yayınlar. Kurulu programlar bir sonraki açılışta bu sürümü görür.

.EXAMPLE
    .\release.ps1                              # 1.0.3 -> 1.0.4
    .\release.ps1 -Notes "Yeni RSI botu eklendi"
    .\release.ps1 -Bump minor                  # 1.0.4 -> 1.1.0
    .\release.ps1 -Version 2.0.0
#>
param(
    [string]$Version,
    [ValidateSet('patch', 'minor', 'major')][string]$Bump = 'patch',
    [string]$Notes = '',
    # Güncellemelerin yayınlandığı klasör (programın baktığı yer). Varsayılan: %USERPROFILE%\StratejiSearche-Surumler
    [string]$Feed = (Join-Path $env:USERPROFILE 'StratejiSearche-Surumler'),
    # Sürüm değişikliğini git'e commit edip etiketlemesin
    [switch]$NoGit
)

$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$proj = Join-Path $root 'StratejiSearche\StratejiSearche.csproj'
$publishDir = Join-Path $root 'publish'

# vpk aracı yoksa kur
if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) {
    Write-Host 'vpk (Velopack) aracı kuruluyor...' -ForegroundColor Yellow
    dotnet tool install -g vpk
    $env:PATH += ";$env:USERPROFILE\.dotnet\tools"
}

# 1) Sürümü belirle ve csproj'a yaz
$xml = Get-Content $proj -Raw -Encoding UTF8
if ($xml -notmatch '<Version>([^<]+)</Version>') { throw 'csproj içinde <Version> bulunamadı.' }
$current = [version]$Matches[1]
if (-not $Version) {
    $Version = switch ($Bump) {
        'major' { "$($current.Major + 1).0.0" }
        'minor' { "$($current.Major).$($current.Minor + 1).0" }
        default { "$($current.Major).$($current.Minor).$($current.Build + 1)" }
    }
}
Write-Host "Sürüm: $current -> $Version" -ForegroundColor Cyan
$xml = $xml -replace '<Version>[^<]+</Version>', "<Version>$Version</Version>"
[IO.File]::WriteAllText($proj, $xml, (New-Object Text.UTF8Encoding $true))

# 2) Testler
Write-Host 'Testler çalışıyor...' -ForegroundColor Cyan
dotnet test (Join-Path $root 'StratejiSearche.Tests\StratejiSearche.Tests.csproj') -c Release --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Testler başarısız, sürüm çıkarılmadı.' }

# 3) Derle (tek başına çalışır: bilgisayarda .NET kurulu olması gerekmez)
if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
dotnet publish $proj -c Release -r win-x64 --self-contained true -p:Version=$Version -o $publishDir --nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'Derleme başarısız.' }

# 4) Velopack ile paketle (önceki sürümler aynı klasörde olduğu için küçük fark paketleri de üretilir)
New-Item -ItemType Directory -Force $Feed | Out-Null
$packArgs = @('pack', '--packId', 'StratejiSearche', '--packVersion', $Version,
    '--packDir', $publishDir, '--runtime', 'win-x64', '--mainExe', 'StratejiSearche.exe',
    '--packTitle', 'StratejiSearche', '--packAuthors', 'StratejiSearche', '--outputDir', $Feed)
if ($Notes) {
    $notesFile = Join-Path $env:TEMP "StratejiSearche-notes-$Version.md"
    Set-Content $notesFile $Notes -Encoding UTF8
    $packArgs += @('--releaseNotes', $notesFile)
}
vpk @packArgs
if ($LASTEXITCODE -ne 0) { throw 'Paketleme başarısız.' }

# 5) Git: sürümü kaydet ve etiketle (push yapılmaz)
if (-not $NoGit) {
    git -C $root add $proj
    git -C $root commit -m "Sürüm $Version" | Out-Null
    git -C $root tag "v$Version"
}

Write-Host ''
Write-Host "Sürüm $Version hazır." -ForegroundColor Green
Write-Host "  Kurulum dosyası : $(Join-Path $Feed 'StratejiSearche-win-Setup.exe')"
Write-Host "  Güncelleme yeri : $Feed"
Write-Host 'Kurulu program bir sonraki açılışta güncellemeyi önerecek.'
