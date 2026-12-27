using System;
using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Querion.Core.Execution;

namespace Querion.Core.Tests.Execution;

[TestClass]
public sealed class CellTextTests
{
    [TestInitialize]
    public void UsaPortugues() => CultureInfo.CurrentCulture = new CultureInfo("pt-BR");

    [TestMethod]
    public void Formata_como_no_Brasil()
    {
        Assert.AreEqual("350,00", CellText.Format(350.00m, "decimal"));
        Assert.AreEqual("26/12/2026", CellText.Format(new DateTime(2026, 12, 26), "date"));
        Assert.AreEqual("26/12/2026 00:00:00", CellText.Format(new DateTime(2026, 12, 26), "datetime"));
        Assert.AreEqual("26/12/2026 08:30:15,25", CellText.Format(new DateTime(2026, 12, 26, 8, 30, 15, 250), "datetime"));
    }

    [TestMethod]
    public void Decimais_ficam_junto_dos_segundos()
    {
        var date = new DateTime(2026, 12, 26, 20, 30, 15, 250);
        Assert.AreEqual("26/12/2026 20:30:15,25 -03:00", CellText.Format(new DateTimeOffset(date, TimeSpan.FromHours(-3)), "datetimeoffset"));

        CultureInfo.CurrentCulture = new CultureInfo("en-US");
        var text = CellText.Format(date, "datetime");
        StringAssert.StartsWith(text, "12/26/2026 8:30:15.25");
        StringAssert.EndsWith(text, "PM");
    }

    [TestMethod]
    public void Encurta_e_deixa_em_uma_linha()
    {
        Assert.AreEqual("a  b", CellText.Format("a\r\nb", "varchar"));
        Assert.AreEqual(501, CellText.Format(new string('x', 10_000), "varchar").Length);
        Assert.AreEqual("0x00FF", CellText.Format(new byte[] { 0, 255 }, "varbinary"));
        Assert.AreEqual(2 + 64 + 1, CellText.Format(new byte[1000], "varbinary").Length);
    }
}
