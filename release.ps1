<#
.SYNOPSIS
    StratejiSearche için yeni sürüm çıkarır: sürümü artırır, test eder, derler, Velopack ile paketler
    ve GitHub Releases'a yükler. Kurulu programlar bir sonraki açılışta bu sürümü görür.

.EXAMPLE
    .\release.ps1 -Notes "Yeni RSI botu eklendi"     # 1.0.3 -> 1.0.4
    .\release.ps1 -Bump minor                         # 1.0.4 -> 1.1.0
    .\release.ps1 -Version 2.0.0
    .\release.ps1 -Local                              # GitHub'a yüklemeden sadece yerel paket üret
#>
param(
    [string]$Version,
    [ValidateSet('patch', 'minor', 'major')][string]$Bump = 'patch',
    [string]$Notes = '',
    [string]$Repo = 'https://github.com/ejderyaKilcigi/StratejiSearche',
    # Paketlerin üretildiği yerel klasör
    [string]$OutDir = (Join-Path $env:USERPROFILE 'StratejiSearche-Surumler'),
    # GitHub'a gönderme/yükleme yapma, git'e commit etme
    [switch]$Local
)

# git/vpk bilgi mesajlarını stderr'e yazar; hata kontrolü $LASTEXITCODE ile yapılır
$ErrorActionPreference = 'Continue'
$root = $PSScriptRoot
$proj = Join-Path $root 'StratejiSearche\StratejiSearche.csproj'
$publishDir = Join-Path $root 'publish'

# vpk aracı yoksa kur
if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) {
    $env:PATH += ";$env:USERPROFILE\.dotnet\tools"
    if (-not (Get-Command vpk -ErrorAction SilentlyContinue)) {
        Write-Host 'vpk (Velopack) aracı kuruluyor...' -ForegroundColor Yellow
        dotnet tool install -g vpk
    }
}

# GitHub erişim anahtarı: GITHUB_TOKEN ortam değişkeni ya da git'in kayıtlı GitHub girişi
$token = $null
if (-not $Local) {
    $token = $env:GITHUB_TOKEN
    if (-not $token) {
        $credFile = [IO.Path]::GetTempFileName()
        [IO.File]::WriteAllText($credFile, "protocol=https`nhost=github.com`n`n")
        $cred = cmd /c "git credential fill < `"$credFile`" 2>nul"
        Remove-Item $credFile
        $token = ($cred | Where-Object { $_ -like 'password=*' }) -replace '^password=', ''
    }
    if (-not $token) { throw 'GitHub girişi bulunamadı. Önce bir kez "git push" yapın ya da GITHUB_TOKEN ayarlayın.' }
    if (git -C $root status --porcelain) { throw 'Kaydedilmemiş değişiklikler var. Önce commit edin, sonra sürüm çıkarın.' }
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

# 4) Önceki sürümü indir (küçük fark paketi üretilebilsin), sonra paketle
New-Item -ItemType Directory -Force $OutDir | Out-Null
if (-not $Local) {
    vpk download github --repoUrl $Repo --token $token --outputDir $OutDir
}
$packArgs = @('pack', '--packId', 'StratejiSearche', '--packVersion', $Version,
    '--packDir', $publishDir, '--runtime', 'win-x64', '--mainExe', 'StratejiSearche.exe',
    '--icon', (Join-Path $root 'StratejiSearche\app.ico'), '--packTitle', 'StratejiSearche', '--packAuthors', 'StratejiSearche', '--outputDir', $OutDir)
if ($Notes) {
    $notesFile = Join-Path $env:TEMP "StratejiSearche-notes-$Version.md"
    Set-Content $notesFile $Notes -Encoding UTF8
    $packArgs += @('--releaseNotes', $notesFile)
}
vpk @packArgs
if ($LASTEXITCODE -ne 0) { throw 'Paketleme başarısız.' }

if ($Local) {
    Write-Host "Yerel paket hazır: $OutDir (GitHub'a yüklenmedi)" -ForegroundColor Green
    return
}

# 5) Git: sürümü kaydet, etiketle, GitHub'a gönder
git -C $root add $proj
git -C $root commit -m "Sürüm $Version" | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'git commit başarısız.' }
git -C $root tag "v$Version"
git -C $root push origin HEAD "v$Version"
if ($LASTEXITCODE -ne 0) { throw 'git push başarısız.' }

# 6) GitHub Releases'a yükle ve yayınla
vpk upload github --repoUrl $Repo --token $token --outputDir $OutDir `
    --publish --releaseName "StratejiSearche $Version" --tag "v$Version"
if ($LASTEXITCODE -ne 0) { throw 'GitHub yüklemesi başarısız.' }

Write-Host ''
Write-Host "Sürüm $Version yayınlandı: $Repo/releases/tag/v$Version" -ForegroundColor Green
Write-Host "Kurulum dosyası: $Repo/releases/latest/download/StratejiSearche-win-Setup.exe"
Write-Host 'Kurulu programlar bir sonraki açılışta güncellemeyi önerecek.'
