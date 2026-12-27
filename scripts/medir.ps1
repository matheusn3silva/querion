# Mede o .exe real: tempo para abrir e memória parado.
# Com -Servidor, também conecta, consulta e mede de novo. Sem -Usuario, entra com a conta do Windows. A senha vem da
# variável de ambiente indicada em -VariavelSenha, para não ficar na linha de comando.
# Uso: ./scripts/medir.ps1 -Exe src/Querion.SqlServer/bin/Release/net462/Querion-SqlServer.exe
param(
    [Parameter(Mandatory)][string]$Exe,
    [string]$Servidor,
    [string]$Usuario,
    [string]$VariavelSenha = 'QUERION_POSTGRES_SENHA',
    [string]$Consulta = 'SELECT TOP 1000 * FROM sys.all_columns',
    [string]$Captura = '13-exe-real',
    [int]$Repeticoes = 5
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -Namespace Querion -Name Janela -UsingNamespace System.Text, System.Collections.Generic -MemberDefinition @'
delegate bool Visitar(IntPtr janela, IntPtr dados);
[DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr pai, Visitar visitar, IntPtr dados);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr janela, StringBuilder texto, int maximo);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr janela, int mensagem, IntPtr tamanho, StringBuilder texto);
[DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr janela, int mensagem, IntPtr zero, string texto);
[DllImport("user32.dll")] public static extern bool PostMessage(IntPtr janela, int mensagem, IntPtr a, IntPtr b);
[DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr janela);
[DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr janela);
[DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr janela, IntPtr imagem, int opcoes);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr janela, out Area area);
public struct Area { public int Esquerda, Cima, Direita, Baixo; }

/// Controles visíveis e habilitados, na ordem da tela, como "classe|texto".
public static List<KeyValuePair<string, IntPtr>> Controles(IntPtr pai) {
    var lista = new List<KeyValuePair<string, IntPtr>>();
    EnumChildWindows(pai, (janela, dados) => {
        if (!IsWindowVisible(janela) || !IsWindowEnabled(janela)) return true;
        var classe = new StringBuilder(200); GetClassName(janela, classe, 200);
        var texto = new StringBuilder(500); SendMessage(janela, 0x000D, (IntPtr)500, texto);
        var partes = classe.ToString().Split('.');
        lista.Add(new KeyValuePair<string, IntPtr>((partes.Length > 1 ? partes[1] : partes[0]) + "|" + texto, janela));
        return true;
    }, IntPtr.Zero);
    return lista;
}
'@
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

function Wait-Controle($janela, [string]$padrao) {
    $limite = (Get-Date).AddSeconds(40)
    while ((Get-Date) -lt $limite) {
        $todos = [Querion.Janela]::Controles($janela)
        foreach ($controle in $todos) { if ($controle.Key -like $padrao) { return $controle.Value } }
        Start-Sleep -Milliseconds 100
    }
    throw "Não encontrei '$padrao' na tela. Controles: $(($todos | ForEach-Object { $_.Key }) -join '; ')"
}

function Save-Captura($processo, [string]$nome) {
    if (-not $env:QUERION_CAPTURAS) { return }
    [void](New-Item -ItemType Directory -Force $env:QUERION_CAPTURAS)
    $area = New-Object Querion.Janela+Area
    [void][Querion.Janela]::GetWindowRect($processo.MainWindowHandle, [ref]$area)
    $imagem = New-Object Drawing.Bitmap ($area.Direita - $area.Esquerda), ($area.Baixo - $area.Cima)
    $desenho = [Drawing.Graphics]::FromImage($imagem)
    $destino = $desenho.GetHdc()
    [void][Querion.Janela]::PrintWindow($processo.MainWindowHandle, $destino, 2)
    $desenho.ReleaseHdc($destino)
    $imagem.Save((Join-Path $env:QUERION_CAPTURAS "$nome.png"))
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
        $janela = $processo.MainWindowHandle
        $nulo = [IntPtr]::Zero
        $definirTexto = 0x000C
        $clicar = 0x00F5
        $tecla = 0x0100
        $letra = 0x0102
        $f5 = [IntPtr]0x74

        [void](Wait-Controle $janela 'EDIT|')
        if ($Usuario) {
            # Sem a escolha do login, os campos vazios são servidor, banco, usuário e senha, nesta ordem.
            $campos = @([Querion.Janela]::Controles($janela) | Where-Object { $_.Key -eq 'EDIT|' } | ForEach-Object { $_.Value })
            [void][Querion.Janela]::SendMessage($campos[2], $definirTexto, $nulo, $Usuario)
            [void][Querion.Janela]::SendMessage($campos[3], $definirTexto, $nulo, [Environment]::GetEnvironmentVariable($VariavelSenha))
        }
        [void][Querion.Janela]::SendMessage((Wait-Controle $janela 'EDIT|'), $definirTexto, $nulo, $Servidor)
        [void][Querion.Janela]::PostMessage((Wait-Controle $janela 'BUTTON|Conectar'), $clicar, $nulo, $nulo)
        $editor = Wait-Controle $janela '*|Comando SQL'
        foreach ($caractere in $Consulta.ToCharArray()) {
            [void][Querion.Janela]::PostMessage($editor, $letra, [IntPtr][int]$caractere, $nulo)
        }
        [void][Querion.Janela]::PostMessage($editor, $tecla, $f5, $nulo)
        Start-Sleep -Seconds 4
        Save-Captura $processo $Captura
        Write-Host "Memória com uma conexão e 1.000 linhas: $(Get-MemoriaMB $processo) MB (meta: 60)"
    }
}
finally {
    Stop-Querion $processo
}
Write-Host "Tamanho: $((Get-Item -LiteralPath $caminho).Length) bytes"
