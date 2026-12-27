# Confere o .exe gerado: arquivo único, tamanho, propriedades e abertura da janela.
# Uso: ./scripts/verificar-exe.ps1 -Pasta src/Querion.SqlServer/bin/Release/net462
param(
    [Parameter(Mandatory)][string]$Pasta,
    [string]$Versao
)

$ErrorActionPreference = 'Stop'

# Não é uma meta: é um alarme para algo grande que entrou no .exe por engano.
$tamanhoMaximo = 5MB

$arquivos = @(Get-ChildItem -LiteralPath $Pasta -Recurse -File)
if ($arquivos.Count -ne 1 -or $arquivos[0].Extension -ne '.exe') {
    throw "A saída deve ter só um .exe. Encontrado: $($arquivos.Name -join ', ')"
}

$exe = $arquivos[0]
if ($exe.Length -gt $tamanhoMaximo) {
    throw "$($exe.Name) tem $($exe.Length) bytes. O máximo é $tamanhoMaximo."
}

$info = $exe.VersionInfo
if ($info.ProductName -ne 'Querion') {
    throw "Nome do produto inesperado: '$($info.ProductName)'"
}
if ($Versao -and $info.ProductVersion -ne $Versao) {
    throw "Versão inesperada: '$($info.ProductVersion)'. O esperado era '$Versao'."
}

$processo = Start-Process -FilePath $exe.FullName -PassThru
try {
    $limite = (Get-Date).AddSeconds(15)
    while ($processo.MainWindowHandle -eq 0 -and -not $processo.HasExited -and (Get-Date) -lt $limite) {
        Start-Sleep -Milliseconds 100
        $processo.Refresh()
    }
    if ($processo.HasExited) { throw 'O programa fechou antes de abrir a janela.' }
    if ($processo.MainWindowTitle -ne $info.FileDescription) {
        throw "A janela principal não abriu. Título encontrado: '$($processo.MainWindowTitle)'"
    }

    [void]$processo.CloseMainWindow()
    if (-not $processo.WaitForExit(5000)) { throw 'A janela não fechou em 5 segundos.' }
}
finally {
    if (-not $processo.HasExited) { $processo.Kill() }
}

Write-Host "OK: $($exe.Name) $($info.ProductVersion), $($exe.Length) bytes, a janela abriu e fechou."
