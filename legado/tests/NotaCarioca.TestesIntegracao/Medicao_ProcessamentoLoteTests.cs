using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NotaCarioca.Dados;
using NotaCarioca.Servicos;

namespace NotaCarioca.TestesIntegracao
{
    /// <summary>
    /// Medicao reproduzivel do custo por RPS no processamento de lote: tempo, idas e voltas ao
    /// banco, commits e espera de commit (V$SYSSTAT do container dedicado). Nao tem assert de
    /// tempo (instavel em CI): imprime os numeros para comparar antes/depois de uma mudanca.
    ///   bash tools/testar.sh --filter "FullyQualifiedName~Medicao"
    /// </summary>
    [TestClass]
    public class Medicao_ProcessamentoLoteTests
    {
        private const int QuantidadeRps = 2000;

        private static readonly string[] Estatisticas =
        {
            "SQL*Net roundtrips to/from client", "user calls", "execute count", "user commits",
            "redo synch time (usec)", "parse count (total)", "session logical reads"
        };

        private static Dictionary<string, long> LerEstatisticas()
        {
            Dictionary<string, long> d = new Dictionary<string, long>();
            DataTable dt = OracleHelper.ExecuteDataTable(
                "SELECT NAME, VALUE FROM V$SYSSTAT WHERE NAME IN ('" + string.Join("','", Estatisticas) + "')");
            foreach (DataRow r in dt.Rows)
                d[Convert.ToString(r["NAME"])] = Convert.ToInt64(r["VALUE"]);
            return d;
        }

        [TestMethod]
        public void LoteDe2000Rps_CustoPorRps()
        {
            if (!AmbienteOracle.PlanoDeExecucaoDisponivel)
                Assert.Inconclusive("sem acesso as visoes V$ (SELECT_CATALOG_ROLE)");

            new ProcessadorLoteRps().ProcessarPendentes();   // aquece pool e cursores; esvazia a fila

            Cenario c = Cenario.NovoPrestador();
            c.Enviar(Cenario.Rps(1, QuantidadeRps));

            Dictionary<string, long> antes = LerEstatisticas();
            Stopwatch sw = Stopwatch.StartNew();
            new ProcessadorLoteRps().ProcessarPendentes();
            sw.Stop();
            Dictionary<string, long> depois = LerEstatisticas();

            Assert.AreEqual(QuantidadeRps, c.ContarNfse(), "o lote de medicao deveria gerar todas as notas");

            Console.WriteLine("MEDICAO lote de {0} RPS: {1} ms ({2:0.00} ms por RPS)",
                QuantidadeRps, sw.ElapsedMilliseconds, sw.ElapsedMilliseconds / (double)QuantidadeRps);
            foreach (string nome in Estatisticas)
            {
                long delta = depois[nome] - antes[nome];
                Console.WriteLine("MEDICAO {0}: {1} ({2:0.00} por RPS)", nome, delta, delta / (double)QuantidadeRps);
            }
        }
    }
}
