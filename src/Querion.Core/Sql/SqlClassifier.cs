using System;
using System.Collections.Generic;

namespace Querion.Core.Sql;

internal enum SqlStatementKind
{
    /// <summary>Só lê dados.</summary>
    Select,

    /// <summary>INSERT, UPDATE, DELETE ou MERGE.</summary>
    DataChange,

    /// <summary>Procedure ou comando enviado a outro servidor. O efeito não dá para prever.</summary>
    Execute,

    /// <summary>Muda a estrutura, as permissões ou o servidor.</summary>
    Structure,

    /// <summary>Só mexe em tabela temporária (#nome) ou variável de tabela desta conexão.</summary>
    Temporary,

    /// <summary>BEGIN TRAN, COMMIT, ROLLBACK ou SAVE TRAN.</summary>
    Transaction,

    /// <summary>DECLARE, USE ou SET NOCOUNT. Prepara os comandos seguintes e não altera dados.</summary>
    Setup,

    /// <summary>Não reconhecido. Trate como perigoso.</summary>
    Unknown,
}

internal sealed class SqlStatement(
    SqlStatementKind kind, string command, int position, bool missingWhere = false, string? name = null, string? database = null,
    int namePosition = -1, bool hidesRows = false)
{
    public SqlStatementKind Kind { get; } = kind;

    /// <summary>Comando que definiu o tipo, para mostrar ao usuário.</summary>
    public string Command { get; } = command;

    /// <summary>Posição desse comando no texto do lote.</summary>
    public int Position { get; } = position;

    /// <summary>UPDATE ou DELETE que pode atingir a tabela inteira.</summary>
    public bool MissingWhere { get; } = missingWhere;

    /// <summary>
    /// Tabela alterada, só para mostrar, nome da transação ou do ponto salvo, banco ou esquema que passa a valer, ou valor do
    /// SET NOCOUNT.
    /// </summary>
    public string? Name { get; } = name;

    /// <summary>Posição do valor do SET NOCOUNT no texto do lote, ou -1.</summary>
    public int NamePosition { get; } = namePosition;

    /// <summary>Banco escrito no nome da tabela, como em Vendas.dbo.Pedidos, ou nulo. No Oracle, o esquema.</summary>
    public string? Database { get; } = database;

    /// <summary>O servidor não conta as linhas desta alteração, porque ela está dentro de outro comando.</summary>
    public bool HidesRows { get; } = hidesRows;
}

/// <summary>
/// Diz o que cada comando de um lote faz. Evita acidentes, não ataques: na dúvida, responde
/// <see cref="SqlStatementKind.Unknown"/>.
/// </summary>
/// <remarks>
/// Funciona porque as palavras abaixo são reservadas: sem colchetes, o SQL Server não as aceita
/// como nome de tabela ou coluna. Se aparecem soltas no script, são comando.
/// </remarks>
internal sealed class SqlClassifier
{
    private static readonly HashSet<string> ChangeCommands = Words("INSERT UPDATE DELETE MERGE");

    private static readonly HashSet<string> RemoteCommands = Words("OPENQUERY OPENROWSET OPENDATASOURCE");

    private static readonly HashSet<string> StructureCommands = Words(
        "ALTER BACKUP CREATE DBCC DENY DISABLE DROP ENABLE GRANT KILL RECONFIGURE RESTORE REVOKE SHUTDOWN TRUNCATE");

    /// <summary>Palavras que iniciam um comando mesmo sem ponto e vírgula antes.</summary>
    private static readonly HashSet<string> CommandStarts = Words(
        "ALTER BACKUP BEGIN BREAK BULK CHECKPOINT CLOSE COMMIT CONTINUE CREATE DBCC DEALLOCATE DECLARE DELETE DENY " +
        "DROP DUMP EXEC EXECUTE FETCH GOTO GRANT IF INSERT KILL LOAD MERGE OPEN PRINT RAISERROR READTEXT RECONFIGURE " +
        "RESTORE RETURN REVERT REVOKE ROLLBACK SAVE SELECT SET SETUSER SHUTDOWN TRUNCATE UPDATE UPDATETEXT USE " +
        "WAITFOR WHILE WRITETEXT");

    /// <summary>Outras palavras reservadas que não fazem parte de um SELECT.</summary>
    private static readonly HashSet<string> OutsideSelect = Words(
        "ADD AUTHORIZATION CASCADE CHECK CLUSTERED COLUMN COMPUTE CONSTRAINT CURSOR DATABASE DEFAULT DISK DISTRIBUTED " +
        "ERRLVL EXIT FILE FILLFACTOR FOREIGN FUNCTION IDENTITY_INSERT LINENO NOCHECK NONCLUSTERED OFFSETS PRIMARY PROC " +
        "PROCEDURE REFERENCES REPLICATION RESTRICT RULE SCHEMA SECURITYAUDIT STATISTICS TABLE TRAN TRANSACTION TRIGGER " +
        "UNIQUE VIEW");

    /// <summary>
    /// Fazem parte de comandos que não começam com palavra reservada, como END CONVERSATION. Soltas depois de um
    /// DECLARE, são suspeitas.
    /// </summary>
    private static readonly HashSet<string> LooseStarts = Words("ADD CONVERSATION DISABLE ENABLE GET MOVE RECEIVE SEND THROW TRIGGER");

    private readonly string sql;
    private readonly List<SqlToken> tokens;
    private readonly List<SqlStatement> statements = [];

    private SqlClassifier(string sql)
    {
        this.sql = sql;
        var all = SqlLexer.Tokenize(sql);
        tokens = all.FindAll(token => token.IsDoubtful || token.Kind is not (SqlTokenKind.Whitespace or SqlTokenKind.Comment));
    }

    public static IReadOnlyList<SqlStatement> Classify(string sql)
    {
        var classifier = new SqlClassifier(sql);
        var next = 0;
        while (next < classifier.tokens.Count)
        {
            next = classifier.IsSymbol(next, ';') ? next + 1 : classifier.ReadStatement(next);
        }

        return classifier.statements;
    }

    /// <summary>Lê um comando e devolve a posição do seguinte.</summary>
    private int ReadStatement(int first)
    {
        var commandIndex = FindCommand(first);
        var command = WordAt(commandIndex);
        var kind = KindOf(commandIndex, command);
        var shown = command.Length > 0 ? command : TextAt(commandIndex);
        var shownAt = commandIndex;
        var depth = 0;
        var hasWhere = false;
        var hasNestedChange = false;
        var remote = -1;
        var insertHasSource = false;
        var updateHasSet = false;

        void MarkUnknown(int index)
        {
            if (kind == SqlStatementKind.Unknown) return;
            kind = SqlStatementKind.Unknown;
            shown = TextAt(index);
            shownAt = index;
        }

        var i = first;
        for (; i < tokens.Count; i++)
        {
            if (tokens[i].IsDoubtful || IsSymbol(i, '{')) MarkUnknown(i);

            if (IsSymbol(i, '('))
            {
                depth++;
                continue;
            }

            if (IsSymbol(i, ')'))
            {
                if (depth == 0) MarkUnknown(i);
                else depth--;
                continue;
            }

            if (depth == 0 && IsSymbol(i, ';'))
            {
                i++;
                break;
            }

            var word = WordAt(i);
            if (word.Length == 0 || i == commandIndex) continue;

            if (RemoteCommands.Contains(word))
            {
                remote = i;
                continue;
            }

            if (word == "WHERE" && depth == 0) hasWhere = true;

            if (word == "NEXT" && WordAt(i + 1) == "VALUE" && WordAt(i + 2) == "FOR") MarkUnknown(i);

            if (IsJoinHint(i, word) || IsPaging(i, word) || IsQueryHint(i, word, depth)) continue;

            // Antes do comando só existe a lista do WITH, que só pode ter SELECT.
            var insideSelect = i < commandIndex || kind == SqlStatementKind.Select || (command == "SELECT" && kind == SqlStatementKind.Temporary);

            if (word == "SELECT")
            {
                if (depth > 0 || IsSetOperation(i)) continue;
                if (command == "INSERT" && !insertHasSource)
                {
                    insertHasSource = true;
                    continue;
                }
            }

            if (command == "MERGE" && depth == 0)
            {
                if (ChangeCommands.Contains(word) && WordAt(i - 1) == "THEN") continue;
                if (word == "SET" && WordAt(i - 1) == "UPDATE") continue;
            }

            if (command == "UPDATE" && depth == 0)
            {
                if (word == "SET" && !updateHasSet)
                {
                    updateHasSet = true;
                    continue;
                }

                if (word == "STATISTICS" && i == commandIndex + 1) MarkUnknown(commandIndex);
            }

            if (command == "SELECT" && word == "INTO" && depth == 0 && kind == SqlStatementKind.Select)
            {
                kind = IsTemporaryName(i + 1) ? SqlStatementKind.Temporary : SqlStatementKind.Structure;
                shown = "SELECT INTO";
                shownAt = i;
                continue;
            }

            // DROP TABLE IF EXISTS.
            if (command == "DROP" && word == "IF" && WordAt(i + 1) == "EXISTS") continue;

            if (CommandStarts.Contains(word))
            {
                if (depth == 0 && i > commandIndex) break;
                if (insideSelect || kind == SqlStatementKind.Setup) MarkUnknown(i);
                else if (ChangeCommands.Contains(word)) hasNestedChange = true;
            }
            else if (insideSelect && (OutsideSelect.Contains(word) || word == "INTO"))
            {
                MarkUnknown(i);
            }
            else if (kind == SqlStatementKind.Setup && depth == 0 && LooseStarts.Contains(word))
            {
                MarkUnknown(i);
            }
        }

        if (depth > 0) MarkUnknown(commandIndex);

        // USE e SET NOCOUNT têm tamanho fixo. Qualquer coisa a mais é outro comando.
        var end = i > 0 && IsSymbol(i - 1, ';') ? i - 1 : i;
        if (command == "USE" && !(end == commandIndex + 2 && IsName(commandIndex + 1))) MarkUnknown(commandIndex);
        if (command == "SET" && end != commandIndex + 3) MarkUnknown(commandIndex);

        string? name = null;
        string? database = null;
        var namePosition = -1;
        var target = -1;
        switch (kind)
        {
            case SqlStatementKind.DataChange:
                target = FindTarget(commandIndex);
                if (target >= 0)
                {
                    var table = FindTable(target, i);
                    name = NameAt(LastPart(table));
                    database = FindDatabase(table);
                }

                if (first == commandIndex && !hasNestedChange && OnlyChangesTemporary(target, i)) kind = SqlStatementKind.Temporary;
                break;
            case SqlStatementKind.Structure when command != "SELECT":
                if (!hasNestedChange && IsTemporaryStructure(command, commandIndex, i)) kind = SqlStatementKind.Temporary;
                if (command is "ALTER" or "CREATE" or "DROP" or "TRUNCATE" && WordAt(commandIndex + 1).Length > 0)
                {
                    shown = $"{command} {WordAt(commandIndex + 1)}";
                }

                break;
            case SqlStatementKind.Setup when command == "USE":
                name = NameAt(commandIndex + 1);
                break;
            case SqlStatementKind.Setup when command == "SET":
                shown = "SET NOCOUNT";
                name = WordAt(commandIndex + 2);
                namePosition = tokens[commandIndex + 2].Start;
                break;
            case SqlStatementKind.Transaction:
                shown = command is "BEGIN" or "SAVE" ? command + " TRAN" : command;
                var nameIndex = commandIndex + (WordAt(commandIndex + 1) is "TRAN" or "TRANSACTION" or "WORK" ? 2 : 1);
                if (nameIndex < i && IsName(nameIndex) && WordAt(nameIndex) is not ("WITH" or "END" or "ELSE")) name = NameAt(nameIndex);
                break;
        }

        var missingWhere = kind == SqlStatementKind.DataChange
            && (hasNestedChange || (command is "UPDATE" or "DELETE" && !hasWhere));
        statements.Add(new SqlStatement(kind, shown, tokens[shownAt].Start, missingWhere, name, database, namePosition));

        if (remote >= 0)
        {
            statements.Add(new SqlStatement(SqlStatementKind.Execute, WordAt(remote), tokens[remote].Start));
        }

        return i;
    }

    /// <summary>
    /// Acha a palavra que define o comando: depois dos parênteses em "(SELECT ...)" e depois da
    /// lista em "WITH x AS (...) DELETE ...".
    /// </summary>
    private int FindCommand(int first)
    {
        var start = first;
        while (IsSymbol(start, '(')) start++;
        if (start > first) return WordAt(start) == "SELECT" ? start : first;
        if (WordAt(first) != "WITH") return first;

        var depth = 0;
        for (var i = first + 1; i < tokens.Count; i++)
        {
            if (IsSymbol(i, '(')) depth++;
            else if (IsSymbol(i, ')')) depth--;
            else if (depth == 0 && IsSymbol(i, ';')) break;
            else if (depth == 0 && CommandStarts.Contains(WordAt(i))) return i;
        }

        return first;
    }

    private SqlStatementKind KindOf(int index, string command) => command switch
    {
        "COMMIT" or "ROLLBACK" => SqlStatementKind.Transaction,
        "BEGIN" or "SAVE" when WordAt(index + 1) is "TRAN" or "TRANSACTION" => SqlStatementKind.Transaction,
        "SELECT" => SqlStatementKind.Select,
        "EXEC" or "EXECUTE" => SqlStatementKind.Execute,
        "DECLARE" or "USE" => SqlStatementKind.Setup,
        "SET" when WordAt(index + 1) == "NOCOUNT" && WordAt(index + 2) is "ON" or "OFF" => SqlStatementKind.Setup,
        _ when ChangeCommands.Contains(command) => SqlStatementKind.DataChange,
        _ when StructureCommands.Contains(command) => SqlStatementKind.Structure,
        _ => SqlStatementKind.Unknown,
    };

    /// <summary>INNER MERGE JOIN e OPTION (MERGE JOIN) escolhem o algoritmo, não alteram dados.</summary>
    private bool IsJoinHint(int index, string word) => word == "MERGE" && WordAt(index + 1) is "JOIN" or "UNION";

    /// <summary>OFFSET 10 ROWS FETCH NEXT 10 ROWS ONLY.</summary>
    private bool IsPaging(int index, string word) => word == "FETCH" && WordAt(index - 1) is "ROW" or "ROWS";

    /// <summary>OPTION (USE HINT (...)).</summary>
    private bool IsQueryHint(int index, string word, int depth) =>
        word == "USE" && depth > 0 && WordAt(index + 1) is "HINT" or "PLAN";

    private bool IsSetOperation(int index)
    {
        var previous = WordAt(index - 1);
        if (previous == "ALL") previous = WordAt(index - 2);
        return previous is "UNION" or "EXCEPT" or "INTERSECT";
    }

    /// <summary>Posição do nome da tabela de um INSERT, UPDATE, DELETE ou MERGE, ou -1.</summary>
    private int FindTarget(int commandIndex)
    {
        var i = commandIndex + 1;
        if (WordAt(i) == "TOP")
        {
            i++;
            if (IsSymbol(i, '('))
            {
                for (var depth = 0; i < tokens.Count; i++)
                {
                    if (IsSymbol(i, '(')) depth++;
                    else if (IsSymbol(i, ')') && --depth == 0) break;
                }
            }

            i++;
            if (WordAt(i) == "PERCENT") i++;
        }

        if (WordAt(i) is "INTO" or "FROM") i++;
        return IsName(i) ? i : -1;
    }

    /// <summary>
    /// Posição do nome para mostrar ao usuário. Em "UPDATE p ... FROM Pedidos p", é a de Pedidos.
    /// </summary>
    private int FindTable(int target, int end)
    {
        var name = NameAt(LastPart(target));
        for (var i = target + 1; i < end; i++)
        {
            if (!IsName(i) || !(WordAt(i - 1) is "FROM" or "JOIN" or "APPLY" || IsSymbol(i - 1, ','))) continue;

            var table = LastPart(i);
            var alias = WordAt(table + 1) == "AS" ? table + 2 : table + 1;
            if (alias < end && IsName(alias) && SameName(NameAt(alias), name)) return i;
        }

        return target;
    }

    /// <summary>O banco em "banco.esquema.tabela" ou "banco..tabela", com o servidor na frente quando há quatro partes.</summary>
    private string? FindDatabase(int start)
    {
        var dots = new List<int>();
        for (var i = start; i < LastPart(start); i++)
        {
            if (IsSymbol(i, '.')) dots.Add(i);
        }

        return dots.Count switch
        {
            2 => NameAt(start),
            3 => IsName(dots[0] + 1) ? $"{NameAt(start)}.{NameAt(dots[0] + 1)}" : NameAt(start),
            _ => null,
        };
    }

    /// <summary>
    /// Diz se um INSERT, UPDATE, DELETE ou MERGE atinge só uma tabela temporária. Na dúvida, não.
    /// </summary>
    private bool OnlyChangesTemporary(int target, int end)
    {
        if (target < 0 || !(IsTemporaryName(target) || IsTableVariable(target))) return false;

        for (var i = target + 1; i < end; i++)
        {
            // OUTPUT ... INTO pode gravar em outra tabela.
            if (WordAt(i) == "INTO") return false;

            // Em "UPDATE #x ... FROM Pedidos #x", o nome é um apelido da tabela de verdade.
            if (!IsName(i) || !SameName(NameAt(i), NameAt(target)) || IsSymbol(i + 1, '.')) continue;
            if (!(WordAt(i - 1) is "FROM" or "JOIN" || IsSymbol(i - 1, ','))) return false;
        }

        return true;
    }

    /// <summary>Aceita só as formas conhecidas de criar, mudar e apagar tabela temporária.</summary>
    private bool IsTemporaryStructure(string command, int commandIndex, int end)
    {
        var i = commandIndex + 1;
        if (command == "CREATE")
        {
            while (WordAt(i) is "UNIQUE" or "CLUSTERED" or "NONCLUSTERED") i++;
        }

        var item = WordAt(i++);
        if (command == "DROP" && WordAt(i) == "IF") i += 2;
        if (item == "INDEX") return command is "CREATE" or "DROP" && IsName(i) && WordAt(i + 1) == "ON" && IsTemporaryName(i + 2);
        if (item != "TABLE" || !IsTemporaryName(i)) return false;

        switch (command)
        {
            case "CREATE":
            case "TRUNCATE":
                return true;
            case "ALTER":
                return WordAt(i + 1) == "ADD";
            case "DROP":
                i++;
                while (IsSymbol(i, ','))
                {
                    if (!IsTemporaryName(i + 1)) return false;
                    i += 2;
                }

                return i >= end || IsSymbol(i, ';') || WordAt(i) == "END";
            default:
                return false;
        }
    }

    /// <summary>
    /// Um nome como #x, sem banco nem esquema. As globais, ##x, ficam de fora: podem ser de outro programa.
    /// </summary>
    private bool IsTemporaryName(int index)
    {
        if (!IsName(index) || IsSymbol(index + 1, '.')) return false;
        var name = NameAt(index);
        return name.Length > 1 && name[0] == '#' && name[1] != '#';
    }

    private bool IsTableVariable(int index) =>
        tokens[index].Kind == SqlTokenKind.Word && sql[tokens[index].Start] == '@' && !IsSymbol(index + 1, '.');

    private bool IsName(int index) =>
        index >= 0 && index < tokens.Count && !tokens[index].IsDoubtful && tokens[index].Kind is SqlTokenKind.Word or SqlTokenKind.QuotedName;

    /// <summary>Última parte de um nome como banco.esquema.tabela.</summary>
    private int LastPart(int index)
    {
        while (IsSymbol(index + 1, '.'))
        {
            var next = index + 2;
            while (IsSymbol(next, '.')) next++;
            if (!IsName(next)) break;
            index = next;
        }

        return index;
    }

    /// <summary>O nome sem colchetes nem aspas.</summary>
    private string NameAt(int index)
    {
        var token = tokens[index];
        var text = sql.Substring(token.Start, token.Length);
        if (token.Kind != SqlTokenKind.QuotedName) return text;
        var inner = text.Substring(1, text.Length - 2);
        return text[0] == '[' ? inner.Replace("]]", "]") : inner.Replace("\"\"", "\"");
    }

    private static bool SameName(string left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private bool IsSymbol(int index, char symbol) =>
        index < tokens.Count && tokens[index].Kind == SqlTokenKind.Symbol && sql[tokens[index].Start] == symbol;

    /// <summary>A palavra em maiúsculas, ou texto vazio quando não é uma palavra.</summary>
    private string WordAt(int index)
    {
        if (index < 0 || index >= tokens.Count || tokens[index].Kind != SqlTokenKind.Word) return "";

        // O servidor aceita SELECT@@VERSION, então vale o que vem antes desses símbolos.
        var word = TextAt(index);
        var end = word.IndexOfAny(['@', '#', '$'], 1);
        return (end < 0 ? word : word.Substring(0, end)).ToUpperInvariant();
    }

    private string TextAt(int index)
    {
        const int maximum = 30;
        var token = tokens[index];
        return token.Length <= maximum
            ? sql.Substring(token.Start, token.Length)
            : sql.Substring(token.Start, maximum) + "…";
    }

    private static HashSet<string> Words(string words) => new(words.Split(' '), StringComparer.Ordinal);
}
