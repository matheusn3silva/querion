using System;
using System.Collections.Generic;
using System.Linq;

namespace Querion.Oracle.Protocol;

/// <summary>
/// O que o programa diz ao servidor que sabe fazer. O servidor só usa o que os dois lados conhecem.
/// </summary>
internal static class OraCapabilities
{
    /// <summary>Tamanho de pacote pedido ao servidor.</summary>
    public const int PacketSize = 8192;

    /// <summary>
    /// Formato das mensagens do Oracle 18. Um servidor mais novo responde neste formato, e os campos que só ele teria
    /// não aparecem. Um mais antigo usa o dele.
    /// </summary>
    public const byte Newest = 11;

    public const byte Version12 = 7;
    public const byte Version12R2 = 8;
    public const byte Version12R2Extended = 9;

    /// <summary>Texto em UTF-8, de qualquer servidor. É ele que converte.</summary>
    public const int Utf8 = 873;

    public const int VersionIndex = 7;

    private const int EndOfCallIndex = 15;
    private const int SequenceIndex = 16;
    private const int WideTypesIndex = 27;
    private const int PiecesIndex = 37;

    /// <summary>Tipos de dado que o programa e o servidor trocam sem conversão. Cada par é um intervalo.</summary>
    private static readonly int[] SameTypes =
    [
        1, 2, 8, 8, 12, 12, 23, 33, 10, 11, 40, 41, 117, 117, 120, 120, 290, 294, 298, 313, 315, 323, 327, 329, 331, 331, 333, 346, 348, 349,
        354, 355, 359, 359, 363, 363, 380, 391, 393, 401, 404, 407, 413, 427, 429, 433, 449, 450, 454, 463, 466, 486, 490, 496, 498, 502,
        509, 510, 513, 514, 516, 543, 560, 560, 563, 565, 572, 576, 578, 585,
    ];

    /// <summary>
    /// Os que só existem do Oracle 12 em diante. Entre eles está o formato do fim de cada resposta: sem o 612, um servidor
    /// novo responde como o 11, com campos a menos.
    /// </summary>
    private static readonly int[] TypesOf12 = [590, 605, 611, 616, 622, 632, 636, 638];

    private static readonly int[] TypesOf12R2 = [639, 640];

    /// <summary>Tipos trocados por outro: o tipo, o equivalente e a representação.</summary>
    private static readonly int[] ConvertedTypes =
    [
        3, 2, 10, 4, 2, 10, 5, 1, 1, 6, 2, 10, 7, 2, 10, 9, 1, 1, 15, 1, 1, 39, 39, 1, 68, 2, 10, 91, 2, 10, 94, 1, 1, 95, 23, 1, 96, 96, 1,
        97, 96, 1, 100, 100, 1, 101, 101, 1, 102, 102, 1, 104, 11, 1, 106, 106, 1, 108, 109, 1, 109, 109, 1, 110, 111, 1, 111, 111, 1,
        112, 112, 1, 113, 113, 1, 114, 114, 1, 115, 115, 1, 116, 102, 1, 146, 146, 1, 152, 2, 10, 153, 2, 10, 154, 2, 10, 155, 1, 1,
        156, 12, 10, 172, 2, 10, 178, 178, 1, 179, 179, 1, 180, 180, 1, 181, 181, 1, 182, 182, 1, 183, 183, 1, 184, 12, 10, 185, 185, 1,
        186, 186, 1, 187, 187, 1, 188, 188, 1, 189, 189, 1, 190, 190, 1, 195, 112, 1, 196, 113, 1, 197, 114, 1, 208, 208, 1, 231, 231, 1,
        232, 231, 1, 233, 233, 1, 241, 109, 1,
    ];

    /// <summary>Recursos do programa, já limitados à versão do servidor.</summary>
    public static byte[] Compile(byte version)
    {
        var result = new byte[45];
        result[0] = 6;                          // SQL
        result[4] = 0x02 | 0x08 | 0x20 | 0x40 | 0x80; // login por desafio, com nome e senha longos
        result[VersionIndex] = version;
        result[8] = 1;                          // o servidor converte os tipos das colunas
        result[EndOfCallIndex] = 0x01 | 0x08 | 0x20;  // situação da transação no fim de cada resposta
        result[SequenceIndex] = 0x10 | 0x80;    // número de sequência no fim de cada resposta
        result[17] = 3;
        result[18] = 7;
        result[19] = 3;
        result[21] = 1;
        result[23] = 0x01 | 0x02 | 0x08 | 0x40 | 0x80; // CLOB e BLOB
        result[26] = 0x04;
        result[WideTypesIndex] = 1;             // tipo de dado em dois bytes
        result[34] = 7;
        result[PiecesIndex] = 0x20;             // textos grandes em pedaços de 32 KB
        result[42] = 0x01;
        return result;
    }

    public static byte[] Runtime() => [2, 0, 0, 0, 0, 0, 0x01 | 0x04];

    /// <summary>O servidor informa a situação da transação no fim de cada resposta.</summary>
    public static bool SendsStatus(byte[] server) => Has(server, EndOfCallIndex, 0x01);

    /// <summary>O número só vem porque o programa também disse que o conhece.</summary>
    public static bool SendsSequence(byte[] server) => Has(server, SequenceIndex, 0x01);

    public static bool HasLongPieces(byte[] server) => Has(server, PiecesIndex, 0x20);

    /// <summary>Cada tipo, o equivalente e a representação.</summary>
    /// <param name="version">Formato das mensagens combinado com o servidor.</param>
    public static IEnumerable<TypePair> Types(byte version)
    {
        IEnumerable<int> ranges = SameTypes;
        if (version >= Version12) ranges = ranges.Concat(TypesOf12);
        if (version >= Version12R2) ranges = ranges.Concat(TypesOf12R2);
        var limits = ranges.ToArray();
        for (var i = 0; i < limits.Length; i += 2)
        {
            for (var type = limits[i]; type <= limits[i + 1]; type++) yield return new TypePair(type, type, type is 2 or 12 or 27 ? 10 : 1);
        }

        for (var i = 0; i < ConvertedTypes.Length; i += 3) yield return new TypePair(ConvertedTypes[i], ConvertedTypes[i + 1], ConvertedTypes[i + 2]);
    }

    internal readonly struct TypePair(int type, int converted, int representation)
    {
        public int Type { get; } = type;

        public int Converted { get; } = converted;

        public int Representation { get; } = representation;
    }

    private static bool Has(byte[] server, int index, byte flag) => server.Length > index && (server[index] & flag) != 0;
}
