using System;
using System.Collections.Generic;
using System.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NotaCarioca.Dados;
using NotaCarioca.Servicos;

namespace NotaCarioca.TestesIntegracao
{
    /// <summary>
    /// CH-03 — "Lote grande derruba o processamento": lote de 50 mil RPS faz a memoria disparar,
    /// o pool recicla e o que estava em processamento recomeca.
    /// Decisoes: StringBuilder nos erros; lotes grandes (QTD_RPS >= limiar) um por vez por
    /// processo; lote preso em "em processamento" e retomado apos X minutos sem batimento.
    /// </summary>
    [TestClass]
    public class CH03_LoteGrandeTests
    {
        private const string VarLimiar = "NFSE_LOTE_GRANDE_RPS";
        private const string VarPreso = "NFSE_LOTE_PRESO_MINUTOS";

        [TestCleanup]
        public void Limpar()
        {
            Environment.SetEnvironmentVariable(VarLimiar, null);
            Environment.SetEnvironmentVariable(VarPreso, null);
        }

        private static int Situacao(string protocolo)
        {
            return Convert.ToInt32(Cenario.Lote(protocolo)["SITUACAO"]);
        }

        // Montar o XML de erro com "erros +=" copia a string inteira a cada RPS recusado: custo
        // quadratico. Medido: 50 mil RPS recusados = 530 GB alocados, 89 s, pico de 1,4 GB.
        [TestMethod]
        public void LoteGrandeComTodosOsRpsRecusados_MemoriaAlocadaProporcionalAoLote()
        {
            Cenario c = Cenario.NovoPrestador();
            List<RpsTeste> rps = Cenario.Rps(1, 20000);
            foreach (RpsTeste r in rps) r.TomadorCnpj = "11444777000162";   // DV invalido -> E020, nada gravado
            string protocolo = c.Enviar(rps);

            long antes = GC.GetTotalAllocatedBytes(true);
            new ProcessadorLoteRps().ProcessarPendentes();
            long alocadoMb = (GC.GetTotalAllocatedBytes(true) - antes) / (1024 * 1024);

            Assert.AreEqual(3, Situacao(protocolo), "lote deve terminar com erros");
            StringAssert.Contains(c.ConsultarLote(protocolo), "<Numero>20000</Numero>", "erro do ultimo RPS no retorno");
            Assert.IsTrue(alocadoMb < 1024,
                "processar 20 mil RPS recusados alocou " + alocadoMb + " MB (XML do lote ~10 MB); esperado < 1 GB");
        }

        // Lotes grandes (QTD_RPS >= limiar): no maximo um por vez em cada processo.
        // Lotes pequenos continuam em paralelo, sem limite.
        [TestMethod]
        public void DoisLotesGrandesPendentes_ProcessaUmPorVezEPequenosSeguem()
        {
            Environment.SetEnvironmentVariable(VarLimiar, "5");
            Cenario a = Cenario.NovoPrestador();
            Cenario b = Cenario.NovoPrestador();
            Cenario p = Cenario.NovoPrestador();
            string grande1 = a.Enviar(Cenario.Rps(1, 6));
            string grande2 = b.Enviar(Cenario.Rps(1, 6));
            string pequeno = p.Enviar(Cenario.Rps(1, 2));

            new ProcessadorLoteRps().ProcessarPendentes();

            Assert.AreEqual(4, Situacao(grande1), "primeiro lote grande processado");
            Assert.AreEqual(1, Situacao(grande2), "segundo lote grande espera o primeiro terminar");
            Assert.AreEqual(4, Situacao(pequeno), "lote pequeno nao espera a fila dos grandes");

            new ProcessadorLoteRps().ProcessarPendentes();
            Assert.AreEqual(4, Situacao(grande2), "segundo lote grande processado no ciclo seguinte");
            Assert.AreEqual(6, b.ContarNfse());
        }

        // O pool reciclou no meio do processamento: o lote ficou em 2 ("em processamento") e
        // ninguem mais o pegava. Sem batimento ha mais de X minutos, volta a ser processado.
        [TestMethod]
        public void LotePresoEmProcessamentoSemBatimento_ERetomado()
        {
            Cenario c = Cenario.NovoPrestador();
            string protocolo = c.Enviar(Cenario.Rps(1, 3));
            // estado deixado por um processo morto: reivindicado ha 30 min, nunca terminou
            OracleHelper.ExecuteNonQuery(
                "UPDATE LOTES_RPS SET SITUACAO = 2, DT_RECEBIMENTO = SYSDATE - 30/1440 WHERE PROTOCOLO = :p",
                OracleHelper.P("p", protocolo));

            new ProcessadorLoteRps().ProcessarPendentes();

            Assert.AreEqual(4, Situacao(protocolo), "lote preso deveria ter sido retomado e concluido");
            Assert.AreEqual(3, c.ContarNfse());
        }

        // Protecao: lote em processamento recente (processo vivo, ex.: outro servidor) nao e roubado.
        [TestMethod]
        public void LoteEmProcessamentoRecente_NaoERoubado()
        {
            Cenario c = Cenario.NovoPrestador();
            string protocolo = c.Enviar(Cenario.Rps(1, 3));
            OracleHelper.ExecuteNonQuery("UPDATE LOTES_RPS SET SITUACAO = 2 WHERE PROTOCOLO = :p",
                OracleHelper.P("p", protocolo));

            new ProcessadorLoteRps().ProcessarPendentes();

            Assert.AreEqual(2, Situacao(protocolo));
            Assert.AreEqual(0, c.ContarNfse());
        }

        // Protecao: lote parado mas com batimento recente (processo vivo e lento, ex.: lote grande
        // em outro servidor) nao e roubado, mesmo recebido ha mais de 10 min.
        [TestMethod]
        public void LoteComBatimentoRecente_NaoERoubado()
        {
            Cenario c = Cenario.NovoPrestador();
            string protocolo = c.Enviar(Cenario.Rps(1, 3));
            OracleHelper.ExecuteNonQuery(
                "UPDATE LOTES_RPS SET SITUACAO = 2, DT_RECEBIMENTO = SYSDATE - 30/1440, DT_ATUALIZACAO = SYSDATE - 1/1440 " +
                " WHERE PROTOCOLO = :p", OracleHelper.P("p", protocolo));

            new ProcessadorLoteRps().ProcessarPendentes();

            Assert.AreEqual(2, Situacao(protocolo));
            Assert.AreEqual(0, c.ContarNfse());
        }

        // Decisao: lote recebido ha mais de 24 h nao e retomado sozinho (ex.: lotes presos ha meses
        // antes da correcao, ou lote que derruba o processo toda vez) -> relatorio do plantao.
        [TestMethod]
        public void LotePresoRecebidoHaMaisDe24h_NaoERetomado()
        {
            Cenario c = Cenario.NovoPrestador();
            string protocolo = c.Enviar(Cenario.Rps(1, 3));
            OracleHelper.ExecuteNonQuery(
                "UPDATE LOTES_RPS SET SITUACAO = 2, DT_RECEBIMENTO = SYSDATE - 2 WHERE PROTOCOLO = :p",
                OracleHelper.P("p", protocolo));

            new ProcessadorLoteRps().ProcessarPendentes();

            Assert.AreEqual(2, Situacao(protocolo));
            Assert.AreEqual(0, c.ContarNfse());
        }

        // Protecao: lote retomado (processo morto no meio) nao duplica as NFS-e ja geradas (CH-02).
        [TestMethod]
        public void LotePresoNoMeio_RetomadoSemDuplicarNotas()
        {
            Cenario c = Cenario.NovoPrestador();
            string protocolo = c.Enviar(Cenario.Rps(1, 4));
            new ProcessadorLoteRps().ProcessarPendentes();
            // simula: o processo morreu depois de gerar as notas, antes de concluir o lote
            OracleHelper.ExecuteNonQuery(
                "UPDATE LOTES_RPS SET SITUACAO = 2, DT_PROCESSAMENTO = NULL, DT_ATUALIZACAO = SYSDATE - 15/1440 WHERE PROTOCOLO = :p",
                OracleHelper.P("p", protocolo));

            new ProcessadorLoteRps().ProcessarPendentes();

            Assert.AreEqual(4, Situacao(protocolo));
            Assert.AreEqual(4, c.ContarNfse(), "retomada nao pode gerar NFS-e em duplicidade");
            Assert.AreEqual(0, c.RpsComMaisDeUmaNfse().Count);
        }
    }
}
