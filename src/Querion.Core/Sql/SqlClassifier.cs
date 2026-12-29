using System;
using System.Collections.Generic;
using System.Linq;

namespace Querion.Core.Sql;

internal enum SqlStatementKind
{
    /// <summary>Só lê dados.</summary>
    Select,

    /// <summary>INSERT, UPDATE, DELETE ou MERGE.</summary>
    DataChange,

    /// <summary>Procedure ou comando enviado a outro servidor. O efeito não dá para prever.</summary>
    Execute,

    /// <summary>Muda a estrutura ou as permissões, e o servidor consegue desfazer enquanto não for confirmado.</summary>
    Structure,

    /// <summary>Vale assim que termina, sem como desfazer: um banco inteiro, um backup ou, no Oracle, qualquer estrutura.</summary>
    Permanent,

    /// <summary>O programa nunca executa.</summary>
    Forbidden,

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

    /// <summary>Apaga dados, e não só código ou regras: DROP TABLE, TRUNCATE e semelhantes.</summary>
    public bool Destroys { get; set; }

    /// <summary>Atinge o servidor, e não o banco da aba.</summary>
    public bool IsServerWide { get; set; }

    /// <summary>Cria algo que só dura enquanto a conexão durar, com um nome que poderia ser de uma tabela de verdade.</summary>
    public bool IsTemporary { get; set; }

    /// <summary>Código que o servidor aceita mesmo com erros, ou nulo. Só no Oracle.</summary>
    public CodeReference? Code { get; set; }
}

/// <summary>Uma procedure, trigger ou outro código que um comando cria ou compila.</summary>
/// <param name="type">Como "PACKAGE BODY".</param>
/// <param name="position">Onde o servidor começa a contar as linhas, no texto do lote, ou -1 se o código não está nele.</param>
internal sealed class CodeReference(string type, string? schema, string name, int position)
{
    public string Type { get; } = type;

    public string? Schema { get; } = schema;

    public string Name { get; } = name;

    public int Position { get; } = position;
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

    private static readonly HashSet<string> StructureCommands = Words("ALTER CREATE DENY DISABLE DROP ENABLE GRANT REVOKE TRUNCATE");

    /// <summary>O servidor recusa estes dentro de uma transação, ou o efeito deles não volta com ela.</summary>
    private static readonly HashSet<string> PermanentCommands = Words("BACKUP DBCC KILL RECONFIGURE RESTORE");

    /// <summary>Procedures do SQL Server que mudam o servidor e que ele não aceita dentro de uma transação.</summary>
    private static readonly HashSet<string> ServerProcedures = Words(
        "SP_ADDLINKEDSERVER SP_ADDLINKEDSRVLOGIN SP_ATTACH_DB SP_ATTACH_SINGLE_FILE_DB SP_CONFIGURE SP_DETACH_DB SP_DROPLINKEDSRVLOGIN " +
        "SP_DROPSERVER SP_RENAMEDB SP_SERVEROPTION");

    private static readonly HashSet<string> ReadingDbcc = Words("HELP INPUTBUFFER OPENTRAN SHOW_STATISTICS SHOWCONTIG TRACESTATUS USEROPTIONS");

    private static readonly HashSet<string> ReadingRestore = Words("FILELISTONLY HEADERONLY LABELONLY VERIFYONLY");

    /// <summary>
    /// Ajustes que o SSMS escreve antes de cada procedure. Ligados, são o padrão desta conexão, então não mudam nada.
    /// </summary>
    private static readonly HashSet<string> UsualSettings = Words(
        "ANSI_NULLS ANSI_PADDING ANSI_WARNINGS CONCAT_NULL_YIELDS_NULL QUOTED_IDENTIFIER");

    /// <summary>O que um CREATE, ALTER ou DROP atinge.</summary>
    private static readonly HashSet<string> Items = Words(
        "AGGREGATE ASSEMBLY AUTHORIZATION CATALOG CERTIFICATE CONFIGURATION CREDENTIAL DATABASE DEFAULT ENDPOINT FUNCTION GROUP INDEX KEY " +
        "LOGIN PROC PROCEDURE QUEUE ROLE RULE SCHEMA SCHEME SEQUENCE SERVICE SESSION SPECIFICATION STATISTICS SYNONYM TABLE TRIGGER TYPE " +
        "USER VIEW");

    /// <summary>O texto deles vai até o fim do lote, e os comandos de dentro só rodam quando alguém os chamar.</summary>
    private static readonly HashSet<string> CodeItems = Words("FUNCTION PROC PROCEDURE TRIGGER VIEW");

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
        if (kind == SqlStatementKind.Structure && first == commandIndex && IsCode(commandIndex, command)) return ReadCode(commandIndex);

        var item = kind is SqlStatementKind.Structure or SqlStatementKind.Permanent ? FindItem(commandIndex) : -1;
        var hasPermissionTarget = false;
        var alterHasSet = false;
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

            if (command is "GRANT" or "DENY" or "REVOKE" && depth == 0 && !hasPermissionTarget)
            {
                // Em "GRANT SELECT, DELETE ON t TO u", são nomes de permissões.
                hasPermissionTarget = word is "ON" or "TO" or "FROM";
                continue;
            }

            if (word == "GRANT" && command == "GRANT" && WordAt(i - 1) == "WITH" && WordAt(i + 1) == "OPTION") continue;

            if (kind is SqlStatementKind.Structure or SqlStatementKind.Permanent && command != "SELECT" && depth == 0
                && IsStructurePart(i, word, command, item, ref alterHasSet))
            {
                continue;
            }

            // Antes do comando só existe a lista do WITH, que só pode ter SELECT.
            var insideSelect = i < commandIndex
                || (command == "SELECT" && kind is SqlStatementKind.Select or SqlStatementKind.Temporary or SqlStatementKind.Structure);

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

            if (command == "UPDATE" && kind == SqlStatementKind.DataChange && depth == 0 && word == "SET" && !updateHasSet)
            {
                updateHasSet = true;
                continue;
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
            else if (kind == SqlStatementKind.Permanent && depth == 0 && command != "ALTER" && word is "DISABLE" or "ENABLE" or "RECEIVE" or "SEND")
            {
                MarkUnknown(i);
            }
        }

        if (depth > 0) MarkUnknown(commandIndex);

        // USE e SET com ON ou OFF têm tamanho fixo. Qualquer coisa a mais é outro comando.
        var end = i > 0 && IsSymbol(i - 1, ';') ? i - 1 : i;
        if (command == "USE" && !(end == commandIndex + 2 && IsName(commandIndex + 1))) MarkUnknown(commandIndex);
        if (command == "SET" && end != commandIndex + 3 && !IsAssignment(commandIndex)) MarkUnknown(commandIndex);

        string? name = null;
        string? database = null;
        var namePosition = -1;
        var target = -1;
        var destroys = false;
        var isServerWide = false;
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
            case SqlStatementKind.Structure when command == "SELECT":
                target = FindInto(commandIndex, i);
                name = target < 0 ? null : FullNameAt(target);
                database = target < 0 ? null : FindDatabase(target);
                break;
            case SqlStatementKind.Structure or SqlStatementKind.Permanent:
                if (kind == SqlStatementKind.Structure && !hasNestedChange && IsTemporaryStructure(command, commandIndex, i)) kind = SqlStatementKind.Temporary;
                if (item > commandIndex) shown = JoinWords(commandIndex, item);
                else if (command is "EXEC" or "EXECUTE") shown = $"{command} {NameAt(LastPart(commandIndex + 1))}";
                else if (command is not ("GRANT" or "DENY" or "REVOKE" or "KILL") && WordAt(commandIndex + 1).Length > 0) shown = JoinWords(commandIndex, commandIndex + 1);

                target = FindStructureName(commandIndex, item);
                name = target < 0 ? null : string.Join(", ", ListNames(target, i, isList: command == "DROP"));
                database = target < 0 || kind == SqlStatementKind.Permanent ? null : FindDatabase(target);
                isServerWide = kind == SqlStatementKind.Permanent && command != "DBCC";
                destroys = kind != SqlStatementKind.Temporary && Destroys(command, commandIndex, item, i);
                break;
            case SqlStatementKind.Setup when command == "USE":
                name = NameAt(commandIndex + 1);
                break;
            case SqlStatementKind.Setup when command == "SET" && !IsAssignment(commandIndex):
                shown = $"SET {WordAt(commandIndex + 1)}";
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
        statements.Add(new SqlStatement(kind, shown, tokens[shownAt].Start, missingWhere, name, database, namePosition)
        {
            Destroys = destroys,
            IsServerWide = isServerWide,
        });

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
        "EXEC" or "EXECUTE" => IsServerProcedure(index + 1) ? SqlStatementKind.Permanent : SqlStatementKind.Execute,
        "DECLARE" or "USE" => SqlStatementKind.Setup,
        "SET" when WordAt(index + 1) == "NOCOUNT" && WordAt(index + 2) is "ON" or "OFF" => SqlStatementKind.Setup,
        "SET" when UsualSettings.Contains(WordAt(index + 1)) && WordAt(index + 2) == "ON" => SqlStatementKind.Setup,
        "SET" when IsAssignment(index) => SqlStatementKind.Setup,
        "SHUTDOWN" => SqlStatementKind.Forbidden,
        "UPDATE" when WordAt(index + 1) == "STATISTICS" => SqlStatementKind.Structure,
        "DBCC" when ReadingDbcc.Contains(WordAt(index + 1)) => SqlStatementKind.Select,
        "RESTORE" when ReadingRestore.Contains(WordAt(index + 1)) => SqlStatementKind.Select,
        "ALTER" or "CREATE" or "DROP" when IsWholeDatabase(index + 1) => SqlStatementKind.Permanent,
        _ when PermanentCommands.Contains(command) => SqlStatementKind.Permanent,
        _ when ChangeCommands.Contains(command) => SqlStatementKind.DataChange,
        _ when StructureCommands.Contains(command) => SqlStatementKind.Structure,
        _ => SqlStatementKind.Unknown,
    };

    /// <summary>
    /// Um banco inteiro, um catálogo de texto ou uma configuração do servidor, que ele não aceita em transação.
    /// "DATABASE SCOPED CREDENTIAL" e semelhantes são itens de dentro do banco.
    /// </summary>
    private bool IsWholeDatabase(int index) =>
        WordAt(index) is "FULLTEXT" or "AVAILABILITY"
        || (WordAt(index) == "RESOURCE" && WordAt(index + 1) == "GOVERNOR")
        || (WordAt(index) == "DATABASE" && WordAt(index + 2) is not ("CONFIGURATION" or "CREDENTIAL" or "KEY" or "SPECIFICATION"));

    /// <summary>"SET @x = 1" só guarda um valor. "SET @x.modify(...)" fica de fora.</summary>
    private bool IsAssignment(int index) =>
        IsName(index + 1) && sql[tokens[index + 1].Start] == '@' && (IsSymbol(index + 2, '=') || IsSymbol(index + 3, '='));

    private bool IsServerProcedure(int index) => IsName(index) && ServerProcedures.Contains(NameAt(LastPart(index)).ToUpperInvariant());

    /// <summary>Posição do que o comando cria, muda ou apaga, como a palavra TABLE, ou -1.</summary>
    private int FindItem(int commandIndex)
    {
        const int maximumWords = 5;
        if (WordAt(commandIndex) is not ("ALTER" or "CREATE" or "DROP" or "TRUNCATE")) return -1;
        for (var i = commandIndex + 1; i <= commandIndex + maximumWords && WordAt(i).Length > 0; i++)
        {
            // Em "DATABASE SCOPED CREDENTIAL", o item é o último.
            if (WordAt(i) == "DATABASE" && !IsWholeDatabase(i)) continue;
            if (Items.Contains(WordAt(i))) return i;
        }

        return -1;
    }

    private bool IsCode(int commandIndex, string command) =>
        command is "ALTER" or "CREATE" && CodeItems.Contains(WordAt(commandIndex + (IsOrAlter(commandIndex) ? 3 : 1)));

    private bool IsOrAlter(int commandIndex) => WordAt(commandIndex + 1) == "OR" && WordAt(commandIndex + 2) == "ALTER";

    /// <summary>
    /// Uma procedure, view, function ou trigger ocupa o lote inteiro: o servidor recusa o lote se houver outro comando
    /// antes ou depois.
    /// </summary>
    private int ReadCode(int commandIndex)
    {
        var item = commandIndex + (IsOrAlter(commandIndex) ? 3 : 1);
        var doubtful = tokens.FindIndex(commandIndex, token => token.IsDoubtful);
        var isNamed = IsName(item + 1);
        statements.Add(doubtful >= 0
            ? new SqlStatement(SqlStatementKind.Unknown, TextAt(doubtful), tokens[doubtful].Start)
            : new SqlStatement(
                SqlStatementKind.Structure,
                JoinWords(commandIndex, item),
                tokens[commandIndex].Start,
                name: isNamed ? FullNameAt(item + 1) : null,
                database: isNamed ? FindDatabase(item + 1) : null));
        return tokens.Count;
    }

    /// <summary>
    /// Diz se a palavra faz parte do comando de estrutura, embora em outro lugar ela comece um comando.
    /// </summary>
    private bool IsStructurePart(int index, string word, string command, int item, ref bool alterHasSet)
    {
        var previous = WordAt(index - 1);
        switch (word)
        {
            // REFERENCES t (Id) ON DELETE CASCADE ON UPDATE SET NULL.
            case "DELETE" or "UPDATE":
                return previous == "ON";
            case "SET" when previous is "DELETE" or "UPDATE" && WordAt(index - 2) == "ON":
            case "SET" when IsSymbol(index + 1, '('):
                return true;
            case "SET" when command == "ALTER" && WordAt(item) is "DATABASE" or "CONFIGURATION" && !alterHasSet:
                return alterHasSet = true;
            case "ROLLBACK":
                return command == "ALTER" && WordAt(item) == "DATABASE" && previous == "WITH";
            case "ALTER":
                return command == "ALTER" && WordAt(index + 1) == "COLUMN";
            case "DROP":
                return command == "ALTER" && WordAt(item) != "DATABASE" && !Items.Contains(WordAt(index + 1));
            case "MERGE":
                return WordAt(index + 1) == "RANGE";
            case "RECONFIGURE":
                return previous == "GOVERNOR";
            default:
                return false;
        }
    }

    /// <summary>Apaga dados: a tabela, o banco, as linhas ou uma coluna. RESTORE troca o banco inteiro.</summary>
    private bool Destroys(string command, int commandIndex, int item, int end)
    {
        if (command == "TRUNCATE") return true;
        if (command == "DROP") return WordAt(item) is "TABLE" or "DATABASE";
        if (command == "RESTORE") return WordAt(commandIndex + 1) == "DATABASE";
        if (command != "ALTER" || WordAt(item) != "TABLE") return false;

        // ALTER TABLE t DROP COLUMN c.
        var hasDrop = false;
        for (var i = item + 1; i < end; i++)
        {
            hasDrop |= WordAt(i) == "DROP";
            if (hasDrop && WordAt(i) == "COLUMN") return true;
        }

        return false;
    }

    /// <summary>Posição do nome da tabela, do banco ou de outro item, ou -1.</summary>
    private int FindStructureName(int commandIndex, int item)
    {
        var i = commandIndex + 1;
        if (item > commandIndex) i = item + 1;
        else if (WordAt(commandIndex) is "BACKUP" or "RESTORE" && WordAt(i) is "DATABASE" or "LOG") i++;
        else if (WordAt(commandIndex) == "UPDATE") i++;
        else return -1;
        if (WordAt(i) == "IF") i += WordAt(i + 1) == "NOT" ? 3 : 2;
        return IsName(i) && WordAt(i) is not ("ON" or "FOR" or "FROM" or "TO" or "ADD" or "AS") ? i : -1;
    }

    /// <summary>Os nomes em "DROP TABLE a, b".</summary>
    private IEnumerable<string> ListNames(int index, int end, bool isList)
    {
        yield return FullNameAt(index);
        if (!isList) yield break;
        for (var i = LastPart(index) + 1; i < end && IsSymbol(i, ',') && IsName(i + 1); i = LastPart(i + 1) + 1) yield return FullNameAt(i + 1);
    }

    private string JoinWords(int first, int last) => string.Join(" ", Enumerable.Range(first, last - first + 1).Select(WordAt));

    /// <summary>O nome com o esquema e o banco, se foram escritos, sem colchetes.</summary>
    private string FullNameAt(int index)
    {
        var last = LastPart(index);
        return string.Join(".", Enumerable.Range(index, last - index + 1).Where(i => !IsSymbol(i, '.')).Select(NameAt));
    }

    /// <summary>Posição do nome em SELECT ... INTO nome, ou -1.</summary>
    private int FindInto(int commandIndex, int end)
    {
        var depth = 0;
        for (var i = commandIndex; i < end; i++)
        {
            if (IsSymbol(i, '(')) depth++;
            else if (IsSymbol(i, ')')) depth--;
            else if (depth == 0 && WordAt(i) == "INTO") return IsName(i + 1) ? i + 1 : -1;
        }

        return -1;
    }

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
