using System;
using System.Data.SqlClient;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Sql;

namespace Querion.SqlServer.Tests;

/// <summary>
/// Compara a leitura do script com a do servidor. Se ele enxergar um comando que o programa não viu, esse comando
/// rodaria sem confirmação.
/// </summary>
[TestClass]
[DoNotParallelize]
public sealed class LexerDbTests
{
    public TestContext TestContext { get; set; } = null!;

    [ClassInitialize]
    public static void ExigeLocalDb(TestContext context) => LocalDb.Require();

    [TestMethod]
    public void Nenhum_caractere_encerra_um_comentario_sem_o_programa_ver()
    {
        var found = FindCharacters("N'SET @n = 1 --' + NCHAR(@i) + N'SET @n = 2'");
        CollectionAssert.Contains(found, 10);
        AssertSeen(found, "SELECT 1 --");
    }

    [TestMethod]
    public void Nenhum_caractere_separa_comandos_sem_o_programa_ver()
    {
        var found = FindCharacters("N'DECLARE @x int = 1; SET @n = @x' + NCHAR(@i) + N'SET @n = 2'");
        CollectionAssert.Contains(found, (int)' ');
        CollectionAssert.Contains(found, (int)';');
        AssertSeen(found, "SELECT @x");
    }

    /// <summary>Letras de largura dupla parecem um comando, mas o servidor precisa ler como um nome comum.</summary>
    [TestMethod]
    public void Letra_parecida_nao_vira_comando() =>
        Assert.ThrowsExactly<SqlException>(() => LocalDb.Execute("SELECT 1 \uFF33\uFF25\uFF2C\uFF25\uFF23\uFF34 2"));

    private static void AssertSeen(int[] characters, string before)
    {
        var missed = characters
            .Where(c => SqlClassifier.Classify(before + (char)c + "DELETE FROM Pedidos").All(s => s.Kind == SqlStatementKind.Select))
            .Select(c => $"U+{c:X4}");
        Assert.AreEqual("", string.Join(" ", missed), "O servidor executaria o DELETE, e o programa só viu um SELECT.");
    }

    /// <summary>
    /// Caracteres com que o servidor executa o segundo SET. Pula os ideogramas e as sílabas coreanas, que são letras comuns.
    /// </summary>
    private int[] FindCharacters(string script)
    {
        using var connection = LocalDb.Open();
        using var command = connection.CreateCommand();
        command.CommandTimeout = 120;
        command.CommandText = $"""
            SET NOCOUNT ON;
            DECLARE @found TABLE (Code int);
            DECLARE @i int = 1, @n int, @sql nvarchar(100);
            WHILE @i < 65536
            BEGIN
                SELECT @n = 0, @sql = {script};
                BEGIN TRY
                    EXEC sp_executesql @sql, N'@n int OUTPUT', @n OUTPUT;
                    IF @n = 2 INSERT @found VALUES (@i);
                END TRY
                BEGIN CATCH
                    SET @n = 0;
                END CATCH
                SET @i = CASE WHEN @i = {0x33FF} THEN {0xD7A4} ELSE @i + 1 END;
            END
            SELECT (SELECT CONCAT(Code, ' ') FROM @found ORDER BY Code FOR XML PATH(''));
            """;
        var codes = ((string)command.ExecuteScalar()).Split([' '], StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
        TestContext.WriteLine("O servidor aceitou: " + string.Join(" ", codes.Select(c => $"U+{c:X4}")));
        return codes;
    }
}
