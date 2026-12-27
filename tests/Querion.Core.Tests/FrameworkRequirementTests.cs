using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Querion.Core.Tests;

[TestClass]
public sealed class FrameworkRequirementTests
{
    [TestMethod]
    [DataRow(394802, DisplayName = "4.6.2 no Windows 10 1607 e no Server 2016")]
    [DataRow(394806, DisplayName = "4.6.2 nos outros Windows")]
    [DataRow(533320, DisplayName = "4.8.1 no Windows 11")]
    public void Aceita_4_6_2_ou_mais_nova(int release) =>
        Assert.IsTrue(FrameworkRequirement.IsMet(release));

    [TestMethod]
    [DataRow(394271, DisplayName = "4.6.1")]
    [DataRow(378675, DisplayName = "4.5.1 no Server 2012 R2")]
    public void Recusa_versao_antiga(int release) =>
        Assert.IsFalse(FrameworkRequirement.IsMet(release));

    [TestMethod]
    public void Recusa_quando_o_registro_nao_tem_o_valor() =>
        Assert.IsFalse(FrameworkRequirement.IsMet(null));
}
