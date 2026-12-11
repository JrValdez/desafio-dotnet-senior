using Microsoft.VisualStudio.TestTools.UnitTesting;
using NotaCarioca.Dominio;

namespace NotaCarioca.Testes
{
    /// <summary>
    /// CNPJ alfanumerico (IN RFB 2.229/2024): 12 posicoes [0-9A-Z] + 2 digitos verificadores
    /// numericos; DV pelo mesmo modulo 11, com valor do caractere = codigo ASCII - 48.
    /// Decisoes: minusculas aceitas (convertidas); remove espaco, ponto, barra, virgula e hifen;
    /// qualquer outro caractere torna o documento invalido. CPF continua so numerico.
    /// </summary>
    [TestClass]
    public class CnpjAlfanumericoTests
    {
        [DataTestMethod]
        [DataRow("12ABC34501DE35")]          // exemplo oficial da Receita
        [DataRow("12.ABC.345/01DE-35")]      // mascara oficial
        [DataRow("12abc34501de35")]          // minusculas
        [DataRow("12 ABC 345,01DE-35")]      // espaco e virgula
        [DataRow("AB1CD2EF000170")]
        [DataRow("0ZZ12345000196")]
        [DataRow("PRESTALFA00157")]
        public void CnpjAlfanumericoValido(string doc)
        {
            Assert.IsTrue(ValidadorDocumento.ValidarCnpj(doc), doc);
            Assert.IsTrue(ValidadorDocumento.ValidarCpfOuCnpj(doc), doc);
        }

        [DataTestMethod]
        [DataRow("12ABC34501DE36")]          // DV errado
        [DataRow("12ABC34501DEA5")]          // letra na posicao do DV
        [DataRow("12ABC34501DE3")]           // 13 posicoes
        [DataRow("12ABC34501DE35X")]         // 15 posicoes
        [DataRow("12ABC34501DÉ35")]          // letra acentuada
        [DataRow("AAAAAAAAAAAAAA")]          // todos iguais
        public void CnpjAlfanumericoInvalido(string doc)
        {
            Assert.IsFalse(ValidadorDocumento.ValidarCnpj(doc), doc);
            Assert.IsFalse(ValidadorDocumento.ValidarCpfOuCnpj(doc), doc);
        }

        // Numericos: tudo que funciona hoje continua funcionando.
        [DataTestMethod]
        [DataRow("11444777000161")]
        [DataRow("11.444.777/0001-61")]
        [DataRow("01234567000195")]
        [DataRow("529.982.247-25")]          // CPF com mascara
        [DataRow("52998224725")]
        public void DocumentoNumericoContinuaValido(string doc)
        {
            Assert.IsTrue(ValidadorDocumento.ValidarCpfOuCnpj(doc), doc);
        }

        // Decisao: caractere fora de [0-9A-Za-z], espaco, ponto, barra, virgula e hifen invalida o
        // documento (hoje era ignorado em silencio).
        [DataTestMethod]
        [DataRow("11444777000161#")]
        [DataRow("11_444_777_0001_61")]
        [DataRow("(11444777000161)")]
        [DataRow("529982247-25X")]
        public void CaractereForaDoPadrao_DocumentoInvalido(string doc)
        {
            Assert.IsFalse(ValidadorDocumento.ValidarCpfOuCnpj(doc), doc);
        }

        [TestMethod]
        public void CpfComLetra_Invalido()
        {
            Assert.IsFalse(ValidadorDocumento.ValidarCpf("5299822472A"));
            Assert.IsFalse(ValidadorDocumento.ValidarCpfOuCnpj("5299822472A"));
        }
    }
}
