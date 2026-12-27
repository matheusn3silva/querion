# Liga um Oracle de verdade no Windows do GitHub Actions, dentro do WSL, com senha só deste teste. Não use no seu computador.
# Uso: ./scripts/ligar-oracle.ps1
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Este script só roda no GitHub Actions.' }

$linux = 'Ubuntu-24.04'
$imagem = 'docker.io/gvenzl/oracle-free:23-slim-faststart'
$registro = Join-Path $env:RUNNER_TEMP 'oracle.txt'
$env:WSL_UTF8 = '1'

wsl --install --distribution $linux --no-launch --web-download
if ($LASTEXITCODE) { throw 'O Linux não foi instalado.' }
wsl -d $linux -u root -- sh -c 'apt-get update -qq && apt-get install -y -qq podman > /dev/null && podman --version'
if ($LASTEXITCODE) { throw 'O podman não foi instalado.' }

$senha = 'x' + [guid]::NewGuid().ToString('N').Substring(0, 24)
"::add-mask::$senha"

# A senha passa pelo ambiente, para não ficar na linha de comando.
$env:ORACLE_PASSWORD = $senha
$env:WSLENV = 'ORACLE_PASSWORD'

# Sem esperar o processo: enquanto ele existir, o Windows não desliga o Linux.
Start-Process wsl "-d $linux -u root -- podman run --rm --name oracle --network host -e ORACLE_PASSWORD $imagem" `
    -WindowStyle Hidden -RedirectStandardOutput $registro -RedirectStandardError "$registro.erros"
for ($i = 0; $i -lt 200; $i++) {
    wsl -d $linux -u root -- sh -c 'podman exec oracle healthcheck.sh > /dev/null 2>&1'
    if ($LASTEXITCODE -eq 0) {
        # O servidor só dura até o fim do passo, então as variáveis valem para os próximos comandos dele.
        $env:QUERION_ORACLE = '127.0.0.1:1521/FREEPDB1'
        $env:QUERION_ORACLE_SENHA = $senha
        Write-Host "O Oracle ligou depois de $($i * 2) segundos."
        return
    }
    Start-Sleep 2
}

Get-Content $registro, "$registro.erros" -Tail 25
throw 'O Oracle não ligou a tempo.'
