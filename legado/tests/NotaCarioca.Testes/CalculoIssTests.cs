using Microsoft.VisualStudio.TestTools.UnitTesting;
using NotaCarioca.Dominio;

namespace NotaCarioca.Testes
{
    [TestClass]
    public class CalculoIssTests
    {
        [TestMethod]
        public void Iss_ValorRedondo()
        {
            Assert.AreEqual(50m, CalculoIss.CalcularValorIss(1000m, 0.05m, "N"));
        }

        [TestMethod]
        public void Iss_Mei_Zero()
        {
            Assert.AreEqual(0m, CalculoIss.CalcularValorIss(1000m, 0.05m, "M"));
        }

        [TestMethod]
        public void Iss_DuasCasas()
        {
            Assert.AreEqual(3.01m, CalculoIss.CalcularValorIss(150.30m, 0.02m, "S"));
        }

        [TestMethod]
        public void Base_DescontaDeducoes()
        {
            Assert.AreEqual(900m, CalculoIss.CalcularBase(1000m, 100m));
        }

        // CH-01: as 8 notas divergentes da base (meio centavo na 3a casa). Regra = ROUND do Oracle
        // (meio para longe do zero), a mesma da guia. Double + Math.Round (ToEven) erra todas.
        [DataTestMethod]
        [DataRow("10.50", "0.05", "0.53")]      // 10000013 nota 10 e 10000001 nota 16 (gravado 0,52)
        [DataRow("250.50", "0.05", "12.53")]    // 10000001 nota 17, 10000002 nota 17 (gravado 12,52)
        [DataRow("100.10", "0.05", "5.01")]     // 10000001 nota 18 (gravado 5,00)
        [DataRow("1234.50", "0.03", "37.04")]   // 10000001 nota 19, 10000002 nota 18 (gravado 37,03)
        [DataRow("375.50", "0.03", "11.27")]    // 10000001 nota 20 (gravado 11,26)
        public void CH01_Iss_MeioCentavo_ArredondaParaCimaComoOOracle(string baseCalculo, string aliquota, string esperado)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            Assert.AreEqual(decimal.Parse(esperado, inv),
                            CalculoIss.CalcularValorIss(decimal.Parse(baseCalculo, inv), decimal.Parse(aliquota, inv), "N"));
        }

        // Controle: valores sem meio centavo continuam iguais.
        [DataTestMethod]
        [DataRow("1234.40", "0.03", "37.03")]
        [DataRow("999.99", "0.05", "50.00")]
        [DataRow("0.01", "0.02", "0.00")]
        public void CH01_Iss_SemMeioCentavo_NaoMuda(string baseCalculo, string aliquota, string esperado)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            Assert.AreEqual(decimal.Parse(esperado, inv),
                            CalculoIss.CalcularValorIss(decimal.Parse(baseCalculo, inv), decimal.Parse(aliquota, inv), "N"));
        }
    }
}
