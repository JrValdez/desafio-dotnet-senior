using System;
using System.Collections.Generic;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NotaCarioca.Dados;
using NotaCarioca.Servicos;
using Oracle.ManagedDataAccess.Client;

namespace NotaCarioca.TestesIntegracao
{
    /// <summary>
    /// CH-05 — "Cancelei a nota e a guia continua cobrando".
    /// O contribuinte cancela dentro do prazo, a nota aparece cancelada, mas a guia da competencia
    /// continua cobrando o valor dela; "se corrige sozinha" quando outra nota e emitida.
    /// </summary>
    [TestClass]
    public class CH05_CancelamentoGuiaTests
    {
        private static DateTime CompetenciaAtual
        {
            get { return new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); }
        }

        /// <summary>Prestador com 3 notas emitidas pelo fluxo real (lote + processamento) na competencia atual.</summary>
        private static Cenario PrestadorComTresNotas()
        {
            Cenario c = Cenario.NovoPrestador();
            List<RpsTeste> rps = new List<RpsTeste>
            {
                new RpsTeste { Numero = 1, ValorServicos = 1000.00m },   // ISS 30,00 (item 01.03, 3%)
                new RpsTeste { Numero = 2, ValorServicos = 2000.00m },   // ISS 60,00
                new RpsTeste { Numero = 3, ValorServicos = 4000.00m },   // ISS 120,00
            };
            c.Enviar(rps);
            new ProcessadorLoteRps().ProcessarPendentes();
            Assert.AreEqual(210.00m, ValorGuia(c), "pre-condicao: guia = 30 + 60 + 120");
            return c;
        }

        private static decimal ValorGuia(Cenario c)
        {
            return Convert.ToDecimal(OracleHelper.ExecuteScalar(
                "SELECT VALOR_ISS FROM GUIAS WHERE PRESTADOR_ID = :p AND COMPETENCIA = :c",
                OracleHelper.P("p", c.PrestadorId),
                OracleHelper.P("c", OracleDbType.Date, CompetenciaAtual)));
        }

        private static string Cancelar(Cenario c, long numero)
        {
            return new CancelamentoNfseServico().Cancelar(
                "<CancelarNfseEnvio><Pedido><InfPedidoCancelamento><IdentificacaoNfse>" +
                "<Numero>" + numero + "</Numero><Cnpj>99000000000000</Cnpj>" +
                "<InscricaoMunicipal>" + c.InscricaoMunicipal + "</InscricaoMunicipal></IdentificacaoNfse>" +
                "<CodigoCancelamento>1</CodigoCancelamento></InfPedidoCancelamento></Pedido></CancelarNfseEnvio>");
        }

        // Sintoma do chamado: cancelamento pelo web service (CancelarNfse -> PKG_NFSE.cancelar_nfse).
        [TestMethod]
        public void CancelarNfse_GuiaDeixaDeCobrarANotaImediatamente()
        {
            Cenario c = PrestadorComTresNotas();

            string resposta = Cancelar(c, 2);
            Assert.IsNotNull(XDocument.Parse(resposta).Root.Element("Cancelamento"), "cancelamento recusado: " + resposta);

            Assert.AreEqual(150.00m, ValorGuia(c), "guia deveria ser 30 + 120 logo apos cancelar a nota 2 (ISS 60)");
        }

        // Motivo de a trigger existir (2019): cancelamento administrativo em massa, varias notas num
        // unico UPDATE, fora do PKG_NFSE.
        [TestMethod]
        public void CancelamentoAdministrativoEmMassa_GuiaRefleteTodasAsNotasCanceladas()
        {
            Cenario c = PrestadorComTresNotas();

            OracleHelper.ExecuteNonQuery(
                "UPDATE NFSE SET SITUACAO = 'C', DT_CANCELAMENTO = SYSDATE, " +
                "       MOTIVO_CANCELAMENTO = 'Cancelamento administrativo (teste CH-05)' " +
                " WHERE PRESTADOR_ID = :p AND NUMERO IN (1, 3)",
                OracleHelper.P("p", c.PrestadorId));

            Assert.AreEqual(60.00m, ValorGuia(c), "guia deveria ficar so com a nota 2 (ISS 60)");
        }

        // Protecao: cancelamento desfeito (ROLLBACK) nao pode alterar a guia.
        [TestMethod]
        public void CancelamentoDesfeitoComRollback_GuiaNaoMuda()
        {
            Cenario c = PrestadorComTresNotas();

            using (OracleConnection conn = Cenario.Conexao())
            using (OracleTransaction tx = conn.BeginTransaction())
            {
                OracleHelper.ExecuteNonQuery(conn, tx,
                    "UPDATE NFSE SET SITUACAO = 'C', DT_CANCELAMENTO = SYSDATE WHERE PRESTADOR_ID = :p AND NUMERO = 1",
                    OracleHelper.P("p", c.PrestadorId));
                tx.Rollback();
            }

            Assert.AreEqual(210.00m, ValorGuia(c));
        }

        // Caracteriza o "se corrige sozinha": a proxima emissao recalcula a guia e acerta o valor.
        [TestMethod]
        public void AposCancelar_ProximaEmissaoRecalculaAGuia()
        {
            Cenario c = PrestadorComTresNotas();
            Cancelar(c, 2);

            c.Enviar(new List<RpsTeste> { new RpsTeste { Numero = 4, ValorServicos = 100.00m } });   // ISS 3,00
            new ProcessadorLoteRps().ProcessarPendentes();

            Assert.AreEqual(153.00m, ValorGuia(c));
        }
    }
}
