# Liga o PostgreSQL que já vem na máquina do GitHub Actions, com dados e senha só deste teste. Não use no seu computador.
# Uso: ./scripts/ligar-postgres.ps1
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Este script só roda no GitHub Actions.' }

# Abaixo de 49152: dali para cima, o Windows reserva faixas ao acaso.
$porta = 15433
$pasta = Join-Path $env:RUNNER_TEMP 'postgres'
$dados = Join-Path $pasta 'dados'
$registro = Join-Path $pasta 'registro.txt'
[void](New-Item -ItemType Directory -Force $pasta)

$senha = [guid]::NewGuid().ToString('N')
"::add-mask::$senha"
$arquivoSenha = Join-Path $pasta 'senha.txt'
Set-Content $arquivoSenha $senha -NoNewline
& "$env:PGBIN\initdb.exe" -D $dados -U postgres -E UTF8 --locale=C --auth=md5 "--pwfile=$arquivoSenha"
if ($LASTEXITCODE) { throw 'O initdb falhou.' }
Remove-Item $arquivoSenha

# Certificado criado pelo próprio servidor, como nos clientes.
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj '/CN=servidor-exemplo' -keyout "$dados\server.key" -out "$dados\server.crt" 2>$null
if ($LASTEXITCODE) { throw 'O openssl falhou.' }
Add-Content "$dados\postgresql.conf" "`nssl = on`nport = $porta`nlisten_addresses = '127.0.0.1'`nfsync = off"

# Sem esperar o processo: o servidor herda a saída do pg_ctl, e o passo nunca terminaria.
Start-Process "$env:PGBIN\pg_ctl.exe" "start -D `"$dados`" -l `"$registro`"" -WindowStyle Hidden
for ($i = 0; $i -lt 60; $i++) {
    & "$env:PGBIN\pg_isready.exe" -h 127.0.0.1 -p $porta
    if ($LASTEXITCODE -eq 0) {
        "QUERION_POSTGRES=127.0.0.1:$porta" >> $env:GITHUB_ENV
        "QUERION_POSTGRES_SENHA=$senha" >> $env:GITHUB_ENV
        & "$env:PGBIN\postgres.exe" --version
        exit 0
    }
    Start-Sleep 1
}

Get-Content $registro -Tail 25
throw 'O PostgreSQL não ligou em um minuto.'
