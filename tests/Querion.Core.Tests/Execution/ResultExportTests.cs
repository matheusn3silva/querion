using System.Globalization;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Execution;

namespace Querion.Core.Tests.Execution;

[TestClass]
public sealed class ResultExportTests
{
    private readonly ResultSet result = new([new("Id", "int"), new("Nome; apelido", "varchar"), new("Valor", "decimal")]);

    [TestInitialize]
    public void Prepara()
    {
        CultureInfo.CurrentCulture = new CultureInfo("pt-BR");
        result.Add([1, "Exemplo \"A\"; Ltda", 1240.5m]);
        result.Add([2, null, null]);
        result.Add([3, "", 0m]);
        result.Add([4, "duas\r\nlinhas", 1m]);
    }

    [TestMethod]
    public void CSV_protege_separador_aspas_e_quebra_de_linha()
    {
        var output = new StringWriter();
        ResultExport.WriteCsv(output, result, ";");
        Assert.AreEqual(
            "Id;\"Nome; apelido\";Valor\r\n" +
            "1;\"Exemplo \"\"A\"\"; Ltda\";1240,5\r\n" +
            "2;;\r\n" +
            "3;\"\";0\r\n" +
            "4;\"duas\r\nlinhas\";1\r\n",
            output.ToString());
    }

    [TestMethod]
    public void Copia_com_e_sem_cabecalho()
    {
        Assert.AreEqual("2\tNULL\r\n3\t", ResultExport.ToTabbedText(result, [1, 2], [0, 1], withHeader: false));
        Assert.AreEqual("Id\tValor\r\n1\t1240,5", ResultExport.ToTabbedText(result, [0], [0, 2], withHeader: true));
        Assert.AreEqual("1\t\r\n\t1", ResultExport.ToTabbedText(result, [0, 3], [0, 2], withHeader: false, (row, column) => row == 0 ? column == 0 : column == 2));
    }

    [TestMethod]
    public void Uma_celula_vai_pura_e_inteira()
    {
        Assert.AreEqual("duas\r\nlinhas", ResultExport.ToTabbedText(result, [3], [1], withHeader: false));

        var large = new ResultSet([new("x", "varchar"), new("y", "varbinary")]);
        large.Add([new string('x', 5000), new byte[100]]);
        Assert.AreEqual(5000, ResultExport.ToTabbedText(large, [0], [0], withHeader: false).Length);
        Assert.AreEqual(202, ResultExport.ToTabbedText(large, [0], [1], withHeader: false).Length);
    }
}
