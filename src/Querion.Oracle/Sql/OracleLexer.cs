using System;
using System.Collections.Generic;
using Querion.Core.Sql;

namespace Querion.Oracle.Sql;

/// <summary>Separa um script do Oracle em comentários, textos, nomes, palavras e símbolos.</summary>
internal static class OracleLexer
{
    public static List<SqlToken> Tokenize(string sql)
    {
        var tokens = new List<SqlToken>();
        var position = 0;
        while (position < sql.Length)
        {
            var token = ReadToken(sql, position);
            tokens.Add(token);
            position = token.End;
        }

        return tokens;
    }

    /// <summary>O conteúdo de um texto, sem as aspas.</summary>
    public static string ReadText(string sql, SqlToken token)
    {
        var quote = sql.IndexOf('\'', token.Start);
        var isCustom = quote > token.Start && sql[quote - 1] is 'q' or 'Q';
        var border = isCustom ? 2 : 1;
        var content = sql.Substring(quote + border, Math.Max(0, token.End - quote - (2 * border)));
        return isCustom ? content : content.Replace("''", "'");
    }

    private static SqlToken ReadToken(string sql, int start)
    {
        var current = sql[start];
        var next = At(sql, start + 1);
        if (IsSpace(current)) return ReadSpace(sql, start);
        if (current == '-' && next == '-') return ReadLineComment(sql, start);
        if (current == '/' && next == '*')
        {
            // Um comentário não contém outro: o primeiro */ encerra.
            var close = sql.IndexOf("*/", start + 2, StringComparison.Ordinal);
            return new SqlToken(SqlTokenKind.Comment, start, (close < 0 ? sql.Length : close + 2) - start, isDoubtful: close < 0);
        }

        switch (current)
        {
            case '\'':
                return ReadQuoted(sql, start, start + 1, '\'', SqlTokenKind.Text);
            case '"':
                return ReadQuoted(sql, start, start + 1, '"', SqlTokenKind.QuotedName);
            case 'N' or 'n' when next == '\'':
                return ReadQuoted(sql, start, start + 2, '\'', SqlTokenKind.Text);
            case 'Q' or 'q' when next == '\'':
                return ReadCustomQuoted(sql, start, start + 2);
            case 'N' or 'n' when next is 'Q' or 'q' && At(sql, start + 2) == '\'':
                return ReadCustomQuoted(sql, start, start + 3);
        }

        if (IsDigit(current) || (current == '.' && IsDigit(next))) return ReadNumber(sql, start);
        if (IsWordStart(current)) return ReadWord(sql, start);

        // Um caractere nulo encerraria o comando no meio.
        return new SqlToken(SqlTokenKind.Symbol, start, 1, isDoubtful: current == '\0');
    }

    private static SqlToken ReadSpace(string sql, int start)
    {
        var end = start + 1;
        while (end < sql.Length && IsSpace(sql[end])) end++;
        return new SqlToken(SqlTokenKind.Whitespace, start, end - start);
    }

    /// <summary>
    /// Vai até a quebra de linha. Um \r sozinho é duvidoso: a tela mostra outra linha, mas o servidor pode continuar no
    /// comentário e ignorar um WHERE que vem depois.
    /// </summary>
    private static SqlToken ReadLineComment(string sql, int start)
    {
        var end = start;
        while (end < sql.Length && sql[end] is not ('\n' or '\r')) end++;
        return new SqlToken(SqlTokenKind.Comment, start, end - start, isDoubtful: At(sql, end) == '\r' && At(sql, end + 1) != '\n');
    }

    /// <summary>Aspas em dobro continuam o texto. A barra invertida é um caractere comum.</summary>
    private static SqlToken ReadQuoted(string sql, int start, int contentStart, char quote, SqlTokenKind kind)
    {
        for (var end = contentStart; end < sql.Length; end++)
        {
            if (sql[end] != quote) continue;
            if (At(sql, end + 1) != quote) return new SqlToken(kind, start, end + 1 - start);
            end++;
        }

        return new SqlToken(kind, start, sql.Length - start, isDoubtful: true);
    }

    /// <summary>Texto como q'[it's]', em que quem escreve escolhe o que encerra.</summary>
    private static SqlToken ReadCustomQuoted(string sql, int start, int contentStart)
    {
        var open = At(sql, contentStart);
        var close = open switch
        {
            '[' => ']',
            '{' => '}',
            '(' => ')',
            '<' => '>',
            _ => open,
        };
        var end = open is '\0' or ' ' or '\t' or '\r' or '\n' ? -1 : sql.IndexOf(close + "'", contentStart + 1, StringComparison.Ordinal);
        return end < 0
            ? new SqlToken(SqlTokenKind.Text, start, sql.Length - start, isDoubtful: true)
            : new SqlToken(SqlTokenKind.Text, start, end + 2 - start);
    }

    private static SqlToken ReadNumber(string sql, int start)
    {
        var end = start;
        while (IsDigit(At(sql, end)) || (At(sql, end) == '.' && At(sql, end + 1) != '.')) end++;
        if (At(sql, end) is 'e' or 'E')
        {
            var exponent = end + 1;
            if (At(sql, exponent) is '+' or '-') exponent++;
            if (IsDigit(At(sql, exponent)))
            {
                end = exponent;
                while (IsDigit(At(sql, end))) end++;
            }
        }

        return new SqlToken(SqlTokenKind.Number, start, Math.Max(1, end - start));
    }

    private static SqlToken ReadWord(string sql, int start)
    {
        var end = start + 1;
        while (IsWordStart(At(sql, end)) || IsDigit(At(sql, end)) || At(sql, end) is '_' or '$' or '#') end++;
        return new SqlToken(SqlTokenKind.Word, start, end - start);
    }

    /// <summary>O caractere na posição, ou nulo depois do fim.</summary>
    private static char At(string sql, int index) => index < sql.Length ? sql[index] : '\0';

    /// <summary>Só estes. Um espaço especial, como o que vem de uma página da web, dá erro no servidor.</summary>
    private static bool IsSpace(char value) => value is ' ' or '\t' or '\n' or '\r' or '\f' or '\v';

    private static bool IsWordStart(char value) => value is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or >= '\u0080';

    private static bool IsDigit(char value) => value is >= '0' and <= '9';
}
