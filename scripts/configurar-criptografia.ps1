# Muda como o SQL Server do GitHub Actions exige criptografia e reinicia o serviço.
# Uso: ./scripts/configurar-criptografia.ps1 -Cenario strict
param([Parameter(Mandatory)][ValidateSet('proprio', 'exigida', 'confiavel', 'strict')][string]$Cenario)

$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -ne 'true') { throw 'Este script só roda no GitHub Actions.' }

$instancia = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Microsoft SQL Server\Instance Names\SQL').MSSQLSERVER
$chave = "HKLM:\SOFTWARE\Microsoft\Microsoft SQL Server\$instancia\MSSQLServer\SuperSocketNetLib"

$certificado = ''
if ($Cenario -in 'confiavel', 'strict') {
    $pessoal = 'Cert:\LocalMachine\My'
    $nome = 'CN=Autoridade de teste do Querion'

    # A máquina do GitHub já tem outro certificado para localhost.
    $servidor = Get-ChildItem $pessoal | Where-Object { $_.Subject -eq 'CN=localhost' -and $_.Issuer -eq $nome } | Select-Object -First 1
    if (-not $servidor) {
        # Uma autoridade só deste teste, em que a máquina passa a confiar, e um certificado emitido por ela.
        $autoridade = New-SelfSignedCertificate -Subject $nome -CertStoreLocation $pessoal -KeyUsage CertSign, CRLSign `
            -TextExtension '2.5.29.19={critical}{text}CA=true'
        $arquivo = Join-Path $env:RUNNER_TEMP 'autoridade.cer'
        [void](Export-Certificate -Cert $autoridade -FilePath $arquivo)
        [void](Import-Certificate -FilePath $arquivo -CertStoreLocation 'Cert:\LocalMachine\Root')
        $servidor = New-SelfSignedCertificate -Subject 'CN=localhost' -DnsName 'localhost' -CertStoreLocation $pessoal -Signer $autoridade `
            -KeySpec KeyExchange -Provider 'Microsoft RSA SChannel Cryptographic Provider' -TextExtension '2.5.29.37={text}1.3.6.1.5.5.7.3.1'
    }

    $certificado = $servidor.Thumbprint.ToLowerInvariant()
}

"Antes: ForceEncryption=$((Get-ItemProperty $chave).ForceEncryption) ForceStrict=$((Get-ItemProperty $chave).ForceStrict)"
Set-ItemProperty $chave Certificate $certificado
Set-ItemProperty $chave ForceEncryption ([int]($Cenario -eq 'exigida')) -Type DWord
Set-ItemProperty $chave ForceStrict ([int]($Cenario -eq 'strict')) -Type DWord
$registro = Join-Path (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Microsoft SQL Server\$instancia\Setup").SQLPath 'Log\ERRORLOG'
try {
    Restart-Service MSSQLSERVER -Force
}
catch {
    Get-Content $registro -Tail 25
    throw
}
for ($i = 0; $i -lt 60 -and -not (Select-String -Path $registro -Pattern 'ready for client connections' -Quiet); $i++) { Start-Sleep 1 }
Get-ItemProperty $chave | Format-List Certificate, ForceEncryption, ForceStrict
Select-String -Path $registro -Pattern 'certificate|encrypt|strict|TDS' | ForEach-Object Line
