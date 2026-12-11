using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NotaCarioca.Dados;
using NotaCarioca.Servicos;

namespace NotaCarioca.TestesIntegracao
{
    /// <summary>
    /// Evolucao: CNPJ alfanumerico (IN RFB 2.229/2024) em todo o fluxo - recepcao e processamento
    /// de lotes, consultas e cancelamento - sem que os clientes com CNPJ numerico percebam diferenca.
    /// </summary>
    [TestClass]
    public class CnpjAlfanumericoFluxoTests
    {
        private const string TomadorAlfa = "12ABC34501DE35";          // exemplo oficial da Receita
        private const string TomadorAlfaComoEnviado = "12.abc.345/01de-35";
        private const string PrestadorAlfa = "PRESTALFA00157";

        private static string Periodo()
        {
            DateTime ini = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            return "<PeriodoEmissao><DataInicial>" + ini.ToString("yyyy-MM-dd") + "</DataInicial><DataFinal>" +
                   ini.AddMonths(1).AddDays(-1).ToString("yyyy-MM-dd") + "</DataFinal></PeriodoEmissao>";
        }

        private static Cenario EmitirParaTomador(string tomador, int quantidade = 1)
        {
            Cenario c = Cenario.NovoPrestador();
            List<RpsTeste> rps = Cenario.Rps(1, quantidade);
            foreach (RpsTeste r in rps) r.TomadorCnpj = tomador;
            c.Enviar(rps);
            new ProcessadorLoteRps().ProcessarPendentes();
            return c;
        }

        private static string Protocolo(Cenario c)
        {
            return Convert.ToString(OracleHelper.ExecuteScalar(
                "SELECT MAX(PROTOCOLO) FROM LOTES_RPS WHERE PRESTADOR_ID = :p", OracleHelper.P("p", c.PrestadorId)));
        }

        // Recepcao + processamento: tomador alfanumerico (enviado com mascara e minusculas) vira NFS-e
        // com o documento oficial (maiusculas, sem mascara).
        [TestMethod]
        public void TomadorAlfanumerico_LoteProcessadoENotaEmitida()
        {
            Cenario c = EmitirParaTomador(TomadorAlfaComoEnviado);

            string protocolo = Protocolo(c);
            Assert.AreEqual(4, Convert.ToInt32(Cenario.Lote(protocolo)["SITUACAO"]),
                "lote deveria ser processado sem erros: " + c.ConsultarLote(protocolo));
            Assert.AreEqual(TomadorAlfa, Convert.ToString(OracleHelper.ExecuteScalar(
                "SELECT TOMADOR_DOCUMENTO FROM NFSE WHERE PRESTADOR_ID = :p", OracleHelper.P("p", c.PrestadorId))));

            // RPS (V005): documento na coluna texto; TOMADOR_CNPJ (NUMBER) fica nulo
            Assert.AreEqual(TomadorAlfa + "|", Convert.ToString(OracleHelper.ExecuteScalar(
                "SELECT TOMADOR_DOCUMENTO || '|' || TOMADOR_CNPJ FROM RPS WHERE PRESTADOR_ID = :p",
                OracleHelper.P("p", c.PrestadorId))));
        }

        // Numerico: RPS continua com TOMADOR_CNPJ/TOMADOR_CPF preenchidos (quem le essas colunas nao muda)
        [TestMethod]
        public void TomadorNumerico_RpsContinuaComColunasNumericas()
        {
            Cenario c = EmitirParaTomador("01.234.567/0001-95");

            Assert.AreEqual("01234567000195|1234567000195|", Convert.ToString(OracleHelper.ExecuteScalar(
                "SELECT TOMADOR_DOCUMENTO || '|' || TOMADOR_CNPJ || '|' || TOMADOR_CPF FROM RPS WHERE PRESTADOR_ID = :p",
                OracleHelper.P("p", c.PrestadorId))));
        }

        // Consultas devolvem o documento alfanumerico como gravado (sem quebrar a montagem do XML).
        [TestMethod]
        public void TomadorAlfanumerico_AparecemNasConsultas()
        {
            Cenario c = EmitirParaTomador(TomadorAlfaComoEnviado);
            string esperado = "<Cnpj>" + TomadorAlfa + "</Cnpj>";

            StringAssert.Contains(c.ConsultarLote(Protocolo(c)), esperado, "ConsultarLoteRps");

            string tomados = new ConsultaNfseServico().ConsultarNfseServicoTomado(
                "<ConsultarNfseServicoTomadoEnvio><Consulente><CpfCnpj><Cnpj>" + TomadorAlfaComoEnviado +
                "</Cnpj></CpfCnpj></Consulente>" + Periodo() + "<Pagina>1</Pagina></ConsultarNfseServicoTomadoEnvio>");
            StringAssert.Contains(tomados, esperado, "ConsultarNfseServicoTomado");

            string doPrestador = new ConsultaNfseServico().ConsultarNfse(
                "<ConsultarNfseEnvio><Prestador><Cnpj>99000000000000</Cnpj><InscricaoMunicipal>" + c.InscricaoMunicipal +
                "</InscricaoMunicipal></Prestador>" + Periodo() + "<Tomador><CpfCnpj><Cnpj>" + TomadorAlfa +
                "</Cnpj></CpfCnpj></Tomador><Pagina>1</Pagina></ConsultarNfseEnvio>");
            StringAssert.Contains(doPrestador, esperado, "ConsultarNfse filtrando pelo tomador");
        }

        // Prestador com CNPJ alfanumerico: emite, aparece nas notas e cancela.
        [TestMethod]
        public void PrestadorAlfanumerico_EmiteConsultaECancela()
        {
            Cenario c = Cenario.NovoPrestador();
            OracleHelper.ExecuteNonQuery("UPDATE CONTRIBUINTES SET DOCUMENTO = :d WHERE ID = :p",
                OracleHelper.P("d", PrestadorAlfa), OracleHelper.P("p", c.PrestadorId));
            string protocolo = c.Enviar(Cenario.Rps(1, 1));
            new ProcessadorLoteRps().ProcessarPendentes();

            StringAssert.Contains(c.ConsultarLote(protocolo), "<Cnpj>" + PrestadorAlfa + "</Cnpj>");

            string cancelamento = new CancelamentoNfseServico().Cancelar(
                "<CancelarNfseEnvio><Pedido><InfPedidoCancelamento><IdentificacaoNfse><Numero>1</Numero>" +
                "<Cnpj>" + PrestadorAlfa + "</Cnpj><InscricaoMunicipal>" + c.InscricaoMunicipal + "</InscricaoMunicipal>" +
                "</IdentificacaoNfse><CodigoCancelamento>1</CodigoCancelamento></InfPedidoCancelamento></Pedido></CancelarNfseEnvio>");
            StringAssert.Contains(cancelamento, "<Cancelamento>", cancelamento);
        }

        // Decisao: caractere fora do padrao (nem letra, nem digito, nem espaco . / , -) invalida o
        // documento. Antes era ignorado: '11444777000161#' passava como CNPJ valido.
        [TestMethod]
        public void DocumentoComCaractereForaDoPadrao_RpsRecusadoComE020()
        {
            Cenario c = EmitirParaTomador("11444777000161#");

            StringAssert.Contains(c.ConsultarLote(Protocolo(c)), "E020");
            Assert.AreEqual(0, c.ContarNfse());
        }
    }
}
