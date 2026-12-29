using System;
using System.Data.SqlClient;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Querion.SqlServer.Tests;

/// <summary>SQL Server de verdade, que existe no GitHub Actions.</summary>
internal static class LocalDb
{
    public const string Server = @"(localdb)\MSSQLLocalDB";

    public static bool IsInstalled
    {
        get
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Microsoft SQL Server Local DB\Installed Versions");
            return key is not null;
        }
    }

    public static void Require()
    {
        if (IsInstalled) return;

        // No GitHub, a falta do LocalDB não pode passar despercebida.
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true") Assert.Fail("O LocalDB não está instalado.");
        Assert.Inconclusive("O LocalDB não está instalado neste computador.");
    }

    public static SqlConnection Open()
    {
        var connection = new SqlConnection($"Data Source={Server};Integrated Security=true;Pooling=false");
        connection.Open();
        return connection;
    }

    /// <summary>Executa por fora do programa, em outra conexão.</summary>
    public static object? Execute(string sql)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return command.ExecuteScalar();
    }
}
