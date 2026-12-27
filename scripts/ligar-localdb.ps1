# Liga o LocalDB da máquina do GitHub Actions e confere se ligou. Não use no seu computador: apaga a instância padrão.
# Uso: ./scripts/ligar-localdb.ps1
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Este script só roda no GitHub Actions.' }

# Às vezes a instância não pode ser criada, e o comando termina com sucesso mesmo assim. Só a situação dela diz a verdade.
$instancia = 'MSSQLLocalDB'
foreach ($tentativa in 1..4) {
    sqllocaldb start $instancia
    $situacao = sqllocaldb info $instancia
    if ($situacao -match '^State:\s+Running') {
        $situacao
        exit 0
    }

    "::warning::O LocalDB não ligou na tentativa $tentativa."
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'SQLLocalDB*' } -MaxEvents 3 -ErrorAction SilentlyContinue |
        Format-List TimeCreated, Message
    sqllocaldb stop $instancia -k
    sqllocaldb delete $instancia
    Start-Sleep 5
}

throw 'O LocalDB não ligou.'
