using System;
using System.Collections.Generic;
using System.Data;
using System.Text;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NotaCarioca.Dados;
using NotaCarioca.Servicos;

namespace NotaCarioca.TestesIntegracao
{
    /// <summary>
    /// CH-04 — "Consulta de servicos tomados com timeout": ConsultarNfseServicoTomado esta entre as
    /// consultas que mais consomem banco no pico; alguem ja tentou aumentar o timeout.
    /// </summary>
    [TestClass]
    public class CH04_ConsultaServicoTomadoTests
    {
        private static readonly Random Sorteio = new Random();

        // ---------- documentos validos ----------

        private static string Dv(string corpo, int[] pesos)
        {
            int soma = 0;
            for (int i = 0; i < pesos.Length; i++) soma += (corpo[i] - '0') * pesos[i];
            int r = soma % 11;
            return (r < 2 ? 0 : 11 - r).ToString();
        }

        private static string Cnpj(string base12)
        {
            string d1 = Dv(base12, new[] { 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 });
            string d2 = Dv(base12 + d1, new[] { 6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2 });
            return base12 + d1 + d2;
        }

        private static string Cpf(string base9)
        {
            string d1 = Dv(base9, new[] { 10, 9, 8, 7, 6, 5, 4, 3, 2 });
            string d2 = Dv(base9 + d1, new[] { 11, 10, 9, 8, 7, 6, 5, 4, 3, 2 });
            return base9 + d1 + d2;
        }

        private static string CnpjNovo()
        {
            lock (Sorteio) return Cnpj("8" + Sorteio.Next(0, 99999999).ToString("D8") + "0001".Substring(1));
        }

        private static string Consultar(string documento, string tipo = "Cnpj")
        {
            DateTime ini = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            return new ConsultaNfseServico().ConsultarNfseServicoTomado(
                "<ConsultarNfseServicoTomadoEnvio><Consulente><CpfCnpj><" + tipo + ">" + documento + "</" + tipo +
                "></CpfCnpj></Consulente><PeriodoEmissao><DataInicial>" + ini.ToString("yyyy-MM-dd") +
                "</DataInicial><DataFinal>" + ini.AddMonths(1).AddDays(-1).ToString("yyyy-MM-dd") +
                "</DataFinal></PeriodoEmissao><Pagina>1</Pagina></ConsultarNfseServicoTomadoEnvio>");
        }

        private static int QuantidadeDeNotas(string resposta)
        {
            int n = 0, i = 0;
            while ((i = resposta.IndexOf("<CompNfse>", i, StringComparison.Ordinal)) >= 0) { n++; i++; }
            return n;
        }

        private static void EmitirParaTomador(string tomador, int quantidade)
        {
            Cenario c = Cenario.NovoPrestador();
            List<RpsTeste> rps = Cenario.Rps(1, quantidade);
            foreach (RpsTeste r in rps) r.TomadorCnpj = tomador;
            c.Enviar(rps);
            new ProcessadorLoteRps().ProcessarPendentes();
        }

        // ---------- testes ----------

        // Estatisticas de volume de producao na NFSE (o banco de teste tem centenas de notas, e
        // nele ler a tabela inteira E mais barato: o otimizador acerta em nao usar o indice).
        // Tecnica de DBA para reproduzir o plano de producao numa base pequena.
        private const string EstatisticasDeProducao =
            "BEGIN " +
            " DBMS_STATS.SET_TABLE_STATS(USER, 'NFSE', numrows => 300000000, numblks => 24000000, avgrlen => 300, no_invalidate => FALSE); " +
            " DBMS_STATS.SET_COLUMN_STATS(USER, 'NFSE', 'TOMADOR_DOCUMENTO', distcnt => 20000000, density => 1/20000000, nullcnt => 0, no_invalidate => FALSE); " +
            " DBMS_STATS.SET_INDEX_STATS(USER, 'IX_NFSE_TOMADOR_DT', numrows => 300000000, numlblks => 1500000, numdist => 280000000, " +
            "                            clstfct => 250000000, indlevel => 3, no_invalidate => FALSE); " +
            "END;";

        private const string EstatisticasReais =
            "BEGIN DBMS_STATS.GATHER_TABLE_STATS(USER, 'NFSE', cascade => TRUE, no_invalidate => FALSE); END;";

        // A consulta precisa usar o indice IX_NFSE_TOMADOR_DT (TOMADOR_DOCUMENTO, DT_EMISSAO).
        // Plano REAL do cursor executado pela aplicacao (DBMS_XPLAN.DISPLAY_CURSOR), com as
        // estatisticas de uma NFSE de producao (300 milhoes de notas).
        [TestMethod]
        public void ConsultaPorTomador_UsaOIndiceDoTomadorSemConverterAColuna()
        {
            if (!AmbienteOracle.PlanoDeExecucaoDisponivel)
                Assert.Inconclusive("sem acesso a V$SQL neste banco");

            string tomador = CnpjNovo();
            EmitirParaTomador(tomador, 3);

            OracleHelper.ExecuteNonQuery(EstatisticasDeProducao);
            try
            {
                Assert.AreEqual(3, QuantidadeDeNotas(Consultar(tomador)));
                ConferirPlano();
            }
            finally
            {
                OracleHelper.ExecuteNonQuery(EstatisticasReais);
            }
        }

        private static void ConferirPlano()
        {

            DataTable cursor = OracleHelper.ExecuteDataTable(
                "SELECT SQL_ID, CHILD_NUMBER FROM V$SQL " +
                " WHERE PARSING_SCHEMA_NAME = 'NFSE_OWNER' AND SQL_TEXT LIKE '%TOMADOR_DOCUMENTO = :doc%ROWNUM <= :limite%' " +
                "   AND SQL_TEXT NOT LIKE '%V$SQL%' ORDER BY LAST_ACTIVE_TIME DESC FETCH FIRST 1 ROW ONLY");
            Assert.AreEqual(1, cursor.Rows.Count, "cursor da consulta nao encontrado em V$SQL");

            StringBuilder plano = new StringBuilder();
            foreach (DataRow r in OracleHelper.ExecuteDataTable(
                "SELECT PLAN_TABLE_OUTPUT FROM TABLE(DBMS_XPLAN.DISPLAY_CURSOR(:id, :filho, 'BASIC +PREDICATE'))",
                OracleHelper.P("id", Convert.ToString(cursor.Rows[0]["SQL_ID"])),
                OracleHelper.P("filho", Convert.ToInt32(cursor.Rows[0]["CHILD_NUMBER"]))).Rows)
                plano.AppendLine(Convert.ToString(r[0]));
            string p = plano.ToString();

            StringAssert.Contains(p, "IX_NFSE_TOMADOR_DT", "plano deveria usar o indice do tomador:\n" + p);
            Assert.IsFalse(p.Contains("TO_NUMBER"), "a coluna nao pode ser convertida (anula o indice):\n" + p);
            Assert.IsFalse(p.Contains("TABLE ACCESS FULL| NFSE") || p.Contains("TABLE ACCESS FULL | NFSE"),
                "varredura completa da NFSE:\n" + p);
        }

        // Comparar como NUMERO faz CPF 0xxxxxxxxxx e CNPJ 000xxxxxxxxxxx (mesmo valor numerico)
        // serem o "mesmo tomador": um ve as notas do outro.
        [TestMethod]
        public void CpfECnpjComOMesmoValorNumerico_NaoVeemAsNotasUmDoOutro()
        {
            string cpf = null, cnpj = null;
            lock (Sorteio)
            {
                while (cnpj == null)
                {
                    string c = Cpf("0" + Sorteio.Next(10000000, 99999999).ToString("D8"));
                    string k = Cnpj("000" + c.Substring(0, 9));
                    if (k.Substring(3) == c) { cpf = c; cnpj = k; }
                }
            }
            EmitirParaTomador(cnpj, 2);

            Assert.AreEqual(2, QuantidadeDeNotas(Consultar(cnpj)), "o proprio CNPJ ve as notas");
            string resposta = Consultar(cpf, "Cpf");
            Assert.AreEqual(0, QuantidadeDeNotas(resposta),
                "CPF " + cpf + " recebeu notas do CNPJ " + cnpj + ":\n" + resposta);
            StringAssert.Contains(resposta, "E040");
        }

        // Um unico documento nao numerico gravado (ex.: CNPJ alfanumerico) derrubava a consulta de
        // TODOS os tomadores: TO_NUMBER(coluna) aplicado na varredura -> ORA-01722.
        [TestMethod]
        public void DocumentoNaoNumericoNaBase_NaoDerrubaAConsultaDosOutros()
        {
            string tomador = CnpjNovo();
            EmitirParaTomador(tomador, 1);
            Cenario outro = Cenario.NovoPrestador();
            outro.Enviar(Cenario.Rps(1, 1));
            new ProcessadorLoteRps().ProcessarPendentes();
            OracleHelper.ExecuteNonQuery(
                "UPDATE NFSE SET TOMADOR_DOCUMENTO = '12ABC345000195' WHERE PRESTADOR_ID = :p",
                OracleHelper.P("p", outro.PrestadorId));
            try
            {
                string resposta = Consultar(tomador);
                Assert.AreEqual(1, QuantidadeDeNotas(resposta), resposta);
            }
            finally
            {
                OracleHelper.ExecuteNonQuery(
                    "UPDATE NFSE SET TOMADOR_DOCUMENTO = '11444777000161' WHERE PRESTADOR_ID = :p",
                    OracleHelper.P("p", outro.PrestadorId));
            }
        }
    }
}
