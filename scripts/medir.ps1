# Mede o .exe real: tempo para abrir e memória parado.
# Com -Servidor, também conecta com a conta do Windows, consulta e mede de novo.
# Uso: ./scripts/medir.ps1 -Exe src/Querion.SqlServer/bin/Release/net462/Querion-SqlServer.exe
param(
    [Parameter(Mandatory)][string]$Exe,
    [string]$Servidor,
    [int]$Repeticoes = 5
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$caminho = (Resolve-Path -LiteralPath $Exe).Path

function Start-Querion {
    $relogio = [Diagnostics.Stopwatch]::StartNew()
    $processo = [Diagnostics.Process]::Start($caminho)
    while ($processo.MainWindowHandle -eq 0) {
        if ($processo.HasExited -or $relogio.Elapsed.TotalSeconds -gt 30) { throw 'A janela não abriu.' }
        Start-Sleep -Milliseconds 5
        $processo.Refresh()
    }
    [void]$processo.WaitForInputIdle(30000)
    [pscustomobject]@{ Processo = $processo; Milissegundos = $relogio.ElapsedMilliseconds }
}

function Stop-Querion($processo) {
    [void]$processo.CloseMainWindow()
    if (-not $processo.WaitForExit(5000)) { $processo.Kill() }
}

# Memória que é só do programa, a mesma que o Gerenciador de Tarefas mostra.
function Get-MemoriaMB($processo) {
    $dados = Get-CimInstance Win32_PerfFormattedData_PerfProc_Process -Filter "IDProcess = $($processo.Id)"
    [math]::Round($dados.WorkingSetPrivate / 1MB, 1)
}

function Wait-Elemento($raiz, [scriptblock]$filtro, [int]$segundos = 40) {
    $limite = (Get-Date).AddSeconds($segundos)
    $todos = [Windows.Automation.Condition]::TrueCondition
    while ((Get-Date) -lt $limite) {
        foreach ($elemento in $raiz.FindAll('Descendants', $todos)) {
            if (& $filtro $elemento.Current) { return $elemento }
        }
        Start-Sleep -Milliseconds 100
    }
    throw "Não encontrei na tela: $filtro"
}

function Invoke-Botao($elemento) {
    $elemento.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Set-Texto($elemento, [string]$texto) {
    $elemento.GetCurrentPattern([Windows.Automation.ValuePattern]::Pattern).SetValue($texto)
}

# A primeira abertura carrega arquivos do disco e não entra na conta.
$aberto = Start-Querion
Write-Host "Primeira abertura: $($aberto.Milissegundos) ms"
Stop-Querion $aberto.Processo

$tempos = foreach ($i in 1..$Repeticoes) {
    $aberto = Start-Querion
    $aberto.Milissegundos
    if ($i -lt $Repeticoes) { Stop-Querion $aberto.Processo }
}
Write-Host "Aberturas seguintes: $($tempos -join ', ') ms (meta: 1000)"

$processo = $aberto.Processo
try {
    Start-Sleep -Seconds 3
    Write-Host "Memória sem conexão: $(Get-MemoriaMB $processo) MB (meta: 60)"

    if ($Servidor) {
        $janela = [Windows.Automation.AutomationElement]::FromHandle($processo.MainWindowHandle)
        $campo = [Windows.Automation.ControlType]::Edit
        $barra = [Windows.Automation.ControlType]::StatusBar
        Set-Texto (Wait-Elemento $janela { param($e) $e.Name -eq 'Servidor' -and $e.ControlType -eq $campo }) $Servidor
        Invoke-Botao (Wait-Elemento $janela { param($e) $e.Name -eq 'Conectar' })

        $proximo = Wait-Elemento $janela { param($e) $e.Name -in 'Conectar mesmo assim', 'Comando SQL' }
        if ($proximo.Current.Name -eq 'Conectar mesmo assim') {
            Write-Host 'O servidor usa certificado próprio, e o aviso apareceu.'
            Invoke-Botao $proximo
            $proximo = Wait-Elemento $janela { param($e) $e.Name -eq 'Comando SQL' }
        }

        Set-Texto $proximo 'SELECT TOP 1000 a.* FROM sys.all_columns a'
        Invoke-Botao (Wait-Elemento $janela { param($e) $e.Name -like '*Executar' })
        $fim = Wait-Elemento $janela { param($e) $e.Name -match 'linhas? ·' }
        Write-Host "Consulta no .exe real: $($fim.Current.Name)"
        Start-Sleep -Seconds 3
        Write-Host "Memória com uma conexão e 1.000 linhas: $(Get-MemoriaMB $processo) MB (meta: 60)"
    }
}
finally {
    Stop-Querion $processo
}
Write-Host "Tamanho: $((Get-Item -LiteralPath $caminho).Length) bytes (meta: 1048576)"
