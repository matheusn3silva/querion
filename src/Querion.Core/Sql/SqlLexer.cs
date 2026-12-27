using System.Collections.Generic;

namespace Querion.Core.Sql;

/// <summary>
/// Separa um script T-SQL em comentários, textos, nomes, palavras e símbolos.
/// Não valida a sintaxe: isso é trabalho do servidor.
/// </summary>
internal static class SqlLexer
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
        var next = start + 1 < sql.Length ? sql[start + 1] : '\0';

        if (char.IsWhiteSpace(current)) return ReadWhitespace(sql, start);
        if (current == '-' && next == '-') return ReadLineComment(sql, start);
        if (current == '/' && next == '*') return ReadBlockComment(sql, start);
        if (current == '\'') return ReadQuoted(sql, start, start + 1, '\'', SqlTokenKind.Text);
        if (current is 'N' or 'n' && next == '\'') return ReadQuoted(sql, start, start + 2, '\'', SqlTokenKind.Text);
        if (current == '[') return ReadQuoted(sql, start, start + 1, ']', SqlTokenKind.QuotedName);
        if (current == '"') return ReadQuoted(sql, start, start + 1, '"', SqlTokenKind.QuotedName);
        if (IsDigit(current) || (current == '.' && IsDigit(next))) return ReadNumber(sql, start);
        if (IsWordStart(current)) return ReadWord(sql, start);

        return new SqlToken(SqlTokenKind.Symbol, start, 1);
    }

    private static SqlToken ReadWhitespace(string sql, int start)
    {
        var end = start + 1;
        while (end < sql.Length && char.IsWhiteSpace(sql[end])) end++;
        return new SqlToken(SqlTokenKind.Whitespace, start, end - start);
    }

    private static SqlToken ReadLineComment(string sql, int start)
    {
        var end = start + 2;
        while (end < sql.Length && sql[end] is not ('\n' or '\r')) end++;

        // Um \r sozinho é raro. Se o servidor não o tratar como fim de linha, o que vem depois
        // ainda seria comentário para ele, mas não para nós.
        var loneCarriageReturn = end < sql.Length && sql[end] == '\r' && (end + 1 == sql.Length || sql[end + 1] != '\n');
        return new SqlToken(SqlTokenKind.Comment, start, end - start, loneCarriageReturn);
    }

    /// <summary>No SQL Server, um comentário de bloco pode conter outro.</summary>
    private static SqlToken ReadBlockComment(string sql, int start)
    {
        var depth = 1;
        var end = start + 2;
        while (end < sql.Length && depth > 0)
        {
            var next = end + 1 < sql.Length ? sql[end + 1] : '\0';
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

    private static SqlToken ReadQuoted(string sql, int start, int contentStart, char quote, SqlTokenKind kind)
    {
        var end = contentStart;
        while (end < sql.Length)
        {
            if (sql[end] != quote)
            {
                end++;
            }
            else if (end + 1 < sql.Length && sql[end + 1] == quote)
            {
                end += 2;
            }
            else
            {
                return new SqlToken(kind, start, end + 1 - start);
            }
        }

        return new SqlToken(kind, start, sql.Length - start, isDoubtful: true);
    }

    private static SqlToken ReadNumber(string sql, int start)
    {
        var end = start;
        if (sql[start] == '0' && start + 1 < sql.Length && sql[start + 1] is 'x' or 'X')
        {
            end += 2;
            while (end < sql.Length && IsHexDigit(sql[end])) end++;
        }
        else
        {
            while (end < sql.Length && (IsDigit(sql[end]) || sql[end] == '.')) end++;
            if (end < sql.Length && sql[end] is 'e' or 'E')
            {
                var exponent = end + 1;
                if (exponent < sql.Length && sql[exponent] is '+' or '-') exponent++;
                if (exponent < sql.Length && IsDigit(sql[exponent]))
                {
                    end = exponent;
                    while (end < sql.Length && IsDigit(sql[end])) end++;
                }
            }
        }

        var gluedToWord = end < sql.Length && IsWordStart(sql[end]);
        return new SqlToken(SqlTokenKind.Number, start, end - start, gluedToWord);
    }

    private static SqlToken ReadWord(string sql, int start)
    {
        var end = start + 1;
        while (end < sql.Length && (IsWordStart(sql[end]) || IsDigit(sql[end]) || sql[end] == '$')) end++;
        return new SqlToken(SqlTokenKind.Word, start, end - start);
    }

    private static bool IsWordStart(char value) => char.IsLetter(value) || value is '_' or '@' or '#';

    private static bool IsDigit(char value) => value is >= '0' and <= '9';

    private static bool IsHexDigit(char value) => IsDigit(value) || value is (>= 'a' and <= 'f') or (>= 'A' and <= 'F');
}
