# Instala o SQL Server Express em uma máquina descartável do GitHub Actions. Não use no seu computador.
# Uso: ./scripts/instalar-sqlserver.ps1 -Versao 2025 -SenhaSa <senha>
param(
    [Parameter(Mandatory)][ValidateSet('2022', '2025')][string]$Versao,
    [Parameter(Mandatory)][string]$SenhaSa
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Este script só roda no GitHub Actions.' }

$pasta = Join-Path $env:RUNNER_TEMP "sql$Versao"
[void](New-Item -ItemType Directory -Force $pasta)

function Get-MicrosoftFile([string]$Url, [string]$Destino) {
    Invoke-WebRequest $Url -OutFile $Destino
    $assinatura = Get-AuthenticodeSignature $Destino
    if ($assinatura.Status -ne 'Valid' -or $assinatura.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
        throw "O arquivo $Destino não tem uma assinatura válida da Microsoft."
    }
}

$pacote = Join-Path $pasta 'SQLEXPR_x64_ENU.exe'
if ($Versao -eq '2022') {
    Get-MicrosoftFile 'https://download.microsoft.com/download/3/8/d/38de7036-2433-4207-8eae-06e247e17b25/SQLEXPR_x64_ENU.exe' $pacote
}
else {
    # O 2025 só é oferecido por um programa que baixa o pacote.
    $baixador = Join-Path $pasta 'baixador.exe'
    Get-MicrosoftFile 'https://download.microsoft.com/download/7ab8f535-7eb8-4b16-82eb-eca0fa2d38f3/SQL2025-SSEI-Expr.exe' $baixador
    $saida = Start-Process $baixador "/ACTION=Download /MEDIAPATH=`"$pasta`" /MEDIATYPE=Core /LANGUAGE=en-US /QUIET" -Wait -PassThru
    if ($saida.ExitCode -ne 0) { throw "O download terminou com o código $($saida.ExitCode)." }
    if (-not (Test-Path $pacote)) { throw "Pacote não encontrado. Há: $((Get-ChildItem $pasta).Name -join ', ')" }
}

$extraido = Join-Path $pasta 'media'
[void](Start-Process $pacote "/Q /X:`"$extraido`"" -Wait -PassThru)
$opcoes = @(
    '/Q', '/ACTION=Install', '/IACCEPTSQLSERVERLICENSETERMS', '/FEATURES=SQLENGINE', '/INSTANCENAME=MSSQLSERVER',
    '/SECURITYMODE=SQL', "/SAPWD=`"$SenhaSa`"", '/SQLSVCACCOUNT="NT AUTHORITY\SYSTEM"',
    '/SQLSYSADMINACCOUNTS="BUILTIN\Administrators"', '/TCPENABLED=1', '/UPDATEENABLED=False')
$instalacao = Start-Process (Join-Path $extraido 'setup.exe') $opcoes -Wait -PassThru
if ($instalacao.ExitCode -notin 0, 3010) {
    Get-ChildItem 'C:\Program Files\Microsoft SQL Server\*\Setup Bootstrap\Log\Summary.txt' | Get-Content | Select-Object -First 60
    throw "A instalação terminou com o código $($instalacao.ExitCode)."
}

Get-Service MSSQLSERVER | Format-Table Name, Status
