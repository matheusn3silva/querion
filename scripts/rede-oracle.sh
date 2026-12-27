#!/usr/bin/env bash
# Muda a criptografia do Oracle de teste no GitHub Actions. Não use no seu computador.
# Uso: ./scripts/rede-oracle.sh exigida|recusada|atualizada|tcps|carteira
set -euo pipefail
if [ "${GITHUB_ACTIONS:-}" != true ]; then echo 'Este script só roda no GitHub Actions.' >&2; exit 1; fi

modo=$1
versao=23.26.4.0.0
hash=d84b0dbb6880b1eef71f9271ce245b76e4d1df36baa72daf10f1bf1d490c8ae4
no_oracle() { docker exec -i oracle bash -c "$1"; }

# Do 18 em diante, a configuração fica fora da pasta do programa.
pasta=$(no_oracle 'casa=$ORACLE_HOME; [ -x $casa/bin/orabasehome ] && casa=$($casa/bin/orabasehome); mkdir -p $casa/network/admin; echo $casa/network/admin')
no_oracle "cd $pasta; touch sqlnet.ora; [ -f sqlnet.antes ] || cat sqlnet.ora > sqlnet.antes"

case $modo in
    exigida | recusada)
        nivel=$([ "$modo" = exigida ] && echo REQUIRED || echo REJECTED)
        no_oracle "cd $pasta; { cat sqlnet.antes; cat; } > sqlnet.ora" <<FIM
SQLNET.ENCRYPTION_SERVER = $nivel
SQLNET.CRYPTO_CHECKSUM_SERVER = $nivel
FIM
        ;;
    atualizada)
        # Depois da correção de 2021, o servidor pode recusar quem usa o formato antigo.
        no_oracle "cd $pasta; { cat sqlnet.antes; cat; } > sqlnet.ora" <<FIM
SQLNET.ENCRYPTION_SERVER = REQUIRED
SQLNET.CRYPTO_CHECKSUM_SERVER = REQUIRED
SQLNET.ALLOW_WEAK_CRYPTO_CLIENTS = FALSE
FIM
        ;;
    tcps | carteira)
        # A ferramenta de certificados da Oracle, porque as imagens de teste não trazem o Java dela.
        if [ ! -d "$RUNNER_TEMP/carteira" ]; then
            curl -sSf --retry 6 -o "$RUNNER_TEMP/oraclepki.jar" "https://repo1.maven.org/maven2/com/oracle/database/security/oraclepki/$versao/oraclepki-$versao.jar"
            echo "$hash  $RUNNER_TEMP/oraclepki.jar" | sha256sum --check --quiet
            pki() { java -cp "$RUNNER_TEMP/oraclepki.jar" oracle.security.pki.textui.OraclePKITextUI "$@"; }
            pki wallet create -wallet "$RUNNER_TEMP/carteira" -pwd So-Para-Teste-1 -auto_login
            pki wallet add -wallet "$RUNNER_TEMP/carteira" -pwd So-Para-Teste-1 -dn CN=servidor-exemplo -keysize 2048 -self_signed -validity 30 -sign_alg sha256
            docker cp "$RUNNER_TEMP/carteira" oracle:/tmp/carteira
            docker exec -u 0 oracle chown -R oracle /tmp/carteira
        fi

        exige=$([ "$modo" = carteira ] && echo TRUE || echo FALSE)
        seguranca="WALLET_LOCATION = (SOURCE = (METHOD = FILE)(METHOD_DATA = (DIRECTORY = /tmp/carteira)))
SSL_CLIENT_AUTHENTICATION = $exige"
        no_oracle "cd $pasta; { cat sqlnet.antes; cat; } > sqlnet.ora" <<<"$seguranca"
        no_oracle "cat > $pasta/listener.ora" <<FIM
LISTENER = (DESCRIPTION_LIST =
  (DESCRIPTION = (ADDRESS = (PROTOCOL = TCP)(HOST = 0.0.0.0)(PORT = 1521)))
  (DESCRIPTION = (ADDRESS = (PROTOCOL = TCPS)(HOST = 0.0.0.0)(PORT = 2484))))
$seguranca
FIM
        no_oracle 'lsnrctl stop; lsnrctl start; echo "ALTER SYSTEM REGISTER;" | sqlplus -s / as sysdba'

        # O banco leva um instante para se apresentar ao ouvinte.
        for _ in $(seq 1 30); do
            if no_oracle 'lsnrctl status' | grep -qi "service \"$SERVICO\""; then exit 0; fi
            sleep 1
        done
        no_oracle 'lsnrctl status'
        exit 1
        ;;
    *)
        echo "Modo desconhecido: $modo" >&2
        exit 1
        ;;
esac
