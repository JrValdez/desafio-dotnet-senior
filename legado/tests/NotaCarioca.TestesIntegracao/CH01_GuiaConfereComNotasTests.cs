using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NotaCarioca.Dados;
using NotaCarioca.Servicos;
using Oracle.ManagedDataAccess.Client;

namespace NotaCarioca.TestesIntegracao
{
    /// <summary>
    /// CH-01 — "A guia nao bate com as notas": a soma do ISS das notas difere da guia em centavos.
    /// Decisao (Opcao A): a guia e a soma do VALOR_ISS gravado nas notas (documento fiscal);
    /// o calculo da aplicacao passa a seguir a mesma regra do Oracle (decimal, meio para cima).
    /// </summary>
    [TestClass]
    public class CH01_GuiaConfereComNotasTests
    {
        private static DateTime CompetenciaAtual
        {
            get { return new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); }
        }

        private static decimal ValorGuia(Cenario c)
        {
            return Convert.ToDecimal(OracleHelper.ExecuteScalar(
                "SELECT VALOR_ISS FROM GUIAS WHERE PRESTADOR_ID = :p AND COMPETENCIA = :c",
                OracleHelper.P("p", c.PrestadorId),
                OracleHelper.P("c", OracleDbType.Date, CompetenciaAtual)));
        }

        private static decimal SomaIssDasNotas(Cenario c)
        {
            return Convert.ToDecimal(OracleHelper.ExecuteScalar(
                "SELECT NVL(SUM(VALOR_ISS), 0) FROM NFSE WHERE PRESTADOR_ID = :p AND COMPETENCIA = :c " +
                "   AND SITUACAO = 'N' AND ISS_RETIDO = 'N'",
                OracleHelper.P("p", c.PrestadorId),
                OracleHelper.P("c", OracleDbType.Date, CompetenciaAtual)));
        }

        private static Cenario EmitirNotas(params decimal[] valores)
        {
            Cenario c = Cenario.NovoPrestador();
            List<RpsTeste> rps = new List<RpsTeste>();
            for (int i = 0; i < valores.Length; i++)
                rps.Add(new RpsTeste { Numero = i + 1, ValorServicos = valores[i] });   // item 01.03, 3%
            c.Enviar(rps);
            new ProcessadorLoteRps().ProcessarPendentes();
            return c;
        }

        // Caso da ouvidoria (nota 19 do prestador 10000001): 1.234,50 x 3% = 37,035.
        [TestMethod]
        public void NotaEmitidaComMeioCentavo_IssDaNotaIgualAoDaGuia()
        {
            Cenario c = EmitirNotas(1234.50m, 375.50m, 1000.00m);   // 37,035 + 11,265 + 30,00

            Assert.AreEqual(78.31m, SomaIssDasNotas(c), "ISS gravado nas notas (37,04 + 11,27 + 30,00)");
            Assert.AreEqual(SomaIssDasNotas(c), ValorGuia(c), "guia = soma do ISS das notas");
        }

        // Notas ja emitidas com o ISS antigo (documento fiscal nao muda): a guia cobra o que esta nelas.
        [TestMethod]
        public void NotaHistoricaComIssDivergente_GuiaSomaOValorGravadoNaNota()
        {
            Cenario c = EmitirNotas(1234.50m, 1000.00m);

            // simula a nota gravada pelo calculo antigo (Double + arredondamento bancario)
            OracleHelper.ExecuteNonQuery(
                "UPDATE NFSE SET VALOR_ISS = 37.03 WHERE PRESTADOR_ID = :p AND NUMERO = 1",
                OracleHelper.P("p", c.PrestadorId));
            OracleHelper.ExecuteNonQuery(
                "BEGIN PKG_GUIA.recalcular_guia(:p, :c); END;",
                OracleHelper.P("p", c.PrestadorId),
                OracleHelper.P("c", OracleDbType.Date, CompetenciaAtual));

            Assert.AreEqual(67.03m, ValorGuia(c), "guia = 37,03 (gravado na nota) + 30,00");
        }
    }
}
