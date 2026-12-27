using System;
using System.Collections.Generic;
using Querion.Core.Sql;

namespace Querion.Postgres.Sql;

/// <summary>
/// Separa um script do PostgreSQL em comentários, textos, nomes, palavras e símbolos. Segue as regras do leitor do
/// servidor (scan.l), com standard_conforming_strings ligado, que a conexão garante.
/// </summary>
internal static class PostgresLexer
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

    private static SqlToken ReadToken(string sql, int start)
    {
        var current = sql[start];
        var next = At(sql, start + 1);
        if (IsSpace(current)) return ReadSpace(sql, start);
        if (current == '-' && next == '-') return new SqlToken(SqlTokenKind.Comment, start, EndOfLine(sql, start) - start);
        if (current == '/' && next == '*') return ReadBlockComment(sql, start);
        switch (current)
        {
            case '\'':
                return ReadQuoted(sql, start, start + 1, '\'', SqlTokenKind.Text);
            case 'E' or 'e' when next == '\'':
                return ReadEscapedText(sql, start);
            case 'B' or 'b' or 'X' or 'x' or 'N' or 'n' when next == '\'':
                return ReadQuoted(sql, start, start + 2, '\'', SqlTokenKind.Text);
            case 'U' or 'u' when next == '&' && At(sql, start + 2) == '\'':
                return ReadQuoted(sql, start, start + 3, '\'', SqlTokenKind.Text);
            case 'U' or 'u' when next == '&' && At(sql, start + 2) == '"':
                return ReadQuoted(sql, start, start + 3, '"', SqlTokenKind.QuotedName);
            case '"':
                return ReadQuoted(sql, start, start + 1, '"', SqlTokenKind.QuotedName);
            case '$':
                return ReadDollarText(sql, start);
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

    private static int EndOfLine(string sql, int start)
    {
        var end = start;
        while (end < sql.Length && sql[end] is not ('\n' or '\r')) end++;
        return end;
    }

    /// <summary>No PostgreSQL, um comentário de bloco pode conter outro.</summary>
    private static SqlToken ReadBlockComment(string sql, int start)
    {
        var depth = 1;
        var end = start + 2;
        while (end < sql.Length && depth > 0)
        {
            var next = At(sql, end + 1);
            if (sql[end] == '/' && next == '*')
            {
                depth++;
                end += 2;
            }
            else if (sql[end] == '*' && next == '/')
            {
                depth--;
                end += 2;
            }
            else
            {
                end++;
            }
        }

        return new SqlToken(SqlTokenKind.Comment, start, end - start, depth > 0);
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

    /// <summary>
    /// E'...', em que \' não termina o texto. Se o texto continuar em outra linha, com novas aspas, a continuação
    /// segue a mesma regra.
    /// </summary>
    private static SqlToken ReadEscapedText(string sql, int start)
    {
        for (var end = start + 2; end < sql.Length; end++)
        {
            if (sql[end] == '\\')
            {
                end++;
            }
            else if (sql[end] == '\'')
            {
                if (At(sql, end + 1) == '\'')
                {
                    end++;
                }
                else if (FindContinuation(sql, end + 1) is var next && next > 0)
                {
                    end = next;
                }
                else
                {
                    return new SqlToken(SqlTokenKind.Text, start, end + 1 - start);
                }
            }
        }

        return new SqlToken(SqlTokenKind.Text, start, sql.Length - start, isDoubtful: true);
    }

    /// <summary>Posição das aspas que continuam o texto, ou -1. Entre as duas partes precisa haver quebra de linha.</summary>
    private static int FindContinuation(string sql, int start)
    {
        var hasLineBreak = false;
        for (var i = start; i < sql.Length; i++)
        {
            if (sql[i] is '\n' or '\r') hasLineBreak = true;
            else if (sql[i] == '-' && At(sql, i + 1) == '-') i = EndOfLine(sql, i) - 1;
            else if (!IsSpace(sql[i])) return hasLineBreak && sql[i] == '\'' ? i : -1;
        }

        return -1;
    }

    /// <summary>Texto entre $$ ou $nome$, usado em blocos de código. Dentro dele, nada é especial.</summary>
    private static SqlToken ReadDollarText(string sql, int start)
    {
        var end = start + 1;
        while (IsWordStart(At(sql, end)) || (end > start + 1 && IsDigit(At(sql, end)))) end++;
        if (At(sql, end) != '$') return new SqlToken(SqlTokenKind.Symbol, start, 1);

        var mark = sql.Substring(start, end + 1 - start);
        var close = sql.IndexOf(mark, end + 1, StringComparison.Ordinal);
        return close < 0
            ? new SqlToken(SqlTokenKind.Text, start, sql.Length - start, isDoubtful: true)
            : new SqlToken(SqlTokenKind.Text, start, close + mark.Length - start);
    }

    private static SqlToken ReadNumber(string sql, int start)
    {
        var end = start;
        while (IsDigit(At(sql, end)) || At(sql, end) is '.' or '_') end++;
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

        return new SqlToken(SqlTokenKind.Number, start, end - start);
    }

    private static SqlToken ReadWord(string sql, int start)
    {
        var end = start + 1;
        while (IsWordStart(At(sql, end)) || IsDigit(At(sql, end)) || At(sql, end) == '$') end++;
        return new SqlToken(SqlTokenKind.Word, start, end - start);
    }

    /// <summary>O caractere na posição, ou nulo depois do fim.</summary>
    private static char At(string sql, int index) => index < sql.Length ? sql[index] : '\0';

    /// <summary>Só estes. Um espaço especial, como o que vem de uma página da web, é parte de um nome para o servidor.</summary>
    private static bool IsSpace(char value) => value is ' ' or '\t' or '\n' or '\r' or '\f' or '\v';

    private static bool IsWordStart(char value) => value is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or '_' or >= '\u0080';

    private static bool IsDigit(char value) => value is >= '0' and <= '9';
}
