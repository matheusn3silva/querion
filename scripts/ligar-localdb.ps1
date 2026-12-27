# Liga o LocalDB da máquina do GitHub Actions e confere se ligou. Não use no seu computador: muda a configuração do SQL Server.
# Uso: ./scripts/ligar-localdb.ps1
$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Este script só roda no GitHub Actions.' }

# Algumas máquinas do GitHub têm disco com setor de 8 KB, e o SQL Server só liga com até 4 KB (erro 575).
# A opção -T1800 faz ele gravar em blocos de 4 KB. A correção da Microsoft é outra, mas exige reiniciar o Windows:
# https://learn.microsoft.com/troubleshoot/sql/database-engine/database-file-operations/troubleshoot-os-4kb-disk-sector-size
$versoes = @(Get-ChildItem 'HKLM:\SOFTWARE\Microsoft\Microsoft SQL Server' | Where-Object PSChildName -like '*.LOCALDB')
if (-not $versoes) { throw 'O LocalDB não está instalado nesta máquina.' }
foreach ($versao in $versoes) {
    $parametros = "$($versao.PSPath)\MSSQLServer\Parameters"
    if (-not (Test-Path $parametros)) { New-Item $parametros | Out-Null }
    New-ItemProperty $parametros -Name SQLArg0 -Value '-T1800' | Out-Null
}
fsutil fsinfo sectorinfo $env:SystemDrive | Select-String PhysicalBytesPerSectorForAtomicity

# O comando termina com sucesso mesmo quando a instância não liga. Só a situação dela diz a verdade.
$instancia = 'MSSQLLocalDB'
sqllocaldb start $instancia
$situacao = sqllocaldb info $instancia
$situacao
if ($situacao -match '^State:\s+Running') { exit 0 }

Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'SQLLocalDB*' } -MaxEvents 3 -ErrorAction SilentlyContinue |
    Format-List TimeCreated, Message
Get-Content "$env:LOCALAPPDATA\Microsoft\Microsoft SQL Server Local DB\Instances\$instancia\error.log" -Tail 40 -ErrorAction SilentlyContinue
throw 'O LocalDB não ligou.'
