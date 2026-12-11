using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NotaCarioca.Dados;
using NotaCarioca.Servicos;
using Oracle.ManagedDataAccess.Client;

namespace NotaCarioca.TestesIntegracao
{
    /// <summary>
    /// CH-02 — "ORA-00001 e nota em duplicidade no fechamento do mes".
    /// Sintomas: ORA-00001 no log, um RPS gerando duas NFS-e, retorno do lote "faltando RPS",
    /// e so com lote grande / muitos lotes ao mesmo tempo.
    /// Cada teste reproduz uma causa isolada, sempre contra Oracle real.
    /// </summary>
    [TestClass]
    public class CH02_ProcessamentoConcorrenteTests
    {
        private static void AssertNumeracaoSemLacunas(Cenario c, int esperado)
        {
            List<long> numeros = c.NumerosNfse();
            List<long> sequencia = Enumerable.Range(1, esperado).Select(i => (long)i).ToList();
            CollectionAssert.AreEqual(sequencia, numeros,
                "Numeracao do prestador deveria ser 1.." + esperado + " sem lacunas/duplicidade. Obtido: " +
                (numeros.Count > 30 ? numeros.Count + " numeros, ultimos: " + string.Join(",", numeros.Skip(numeros.Count - 10)) : string.Join(",", numeros)));
        }

        private static string Erros(string protocolo)
        {
            DataRow l = Cenario.Lote(protocolo);
            return l["ERROS"] == DBNull.Value ? "" : Convert.ToString(l["ERROS"]);
        }

        /// <summary>Executa ProcessarPendentes em N "ticks" simultaneos, como o Timer de 2 s faz quando um tick demora.</summary>
        private static void TicksSimultaneos(int ticks)
        {
            using (Barrier largada = new Barrier(ticks))
            {
                Task[] t = new Task[ticks];
                for (int i = 0; i < ticks; i++)
                {
                    t[i] = Task.Factory.StartNew(() =>
                    {
                        largada.SignalAndWait();
                        new ProcessadorLoteRps().ProcessarPendentes();
                    }, TaskCreationOptions.LongRunning);
                }
                Task.WaitAll(t);
            }
        }

        // ------------------------------------------------------------------------------------
        // Causa 1: dois lotes do MESMO prestador processados em paralelo (uma thread por lote).
        // PKG_NFSE.gerar_nfse calcula MAX(NUMERO)+1 sem nenhuma serializacao: as duas threads
        // leem o mesmo MAX e uma delas leva ORA-00001 em UK_NFSE_NUMERO -> RPS volta E999.
        // ------------------------------------------------------------------------------------
        [TestMethod]
        public void DoisLotesDoMesmoPrestadorEmParalelo_TodosOsRpsViramNfseComNumeracaoContinua()
        {
            Cenario c = Cenario.NovoPrestador();
            string lote1 = c.Enviar(Cenario.Rps(1, 300));
            string lote2 = c.Enviar(Cenario.Rps(1001, 300));

            new ProcessadorLoteRps().ProcessarPendentes();

            Assert.AreEqual("", Erros(lote1), "Lote 1 nao deveria ter erros");
            Assert.AreEqual("", Erros(lote2), "Lote 2 nao deveria ter erros");
            Assert.AreEqual(4, Convert.ToInt32(Cenario.Lote(lote1)["SITUACAO"]));
            Assert.AreEqual(4, Convert.ToInt32(Cenario.Lote(lote2)["SITUACAO"]));
            AssertNumeracaoSemLacunas(c, 600);
        }

        // ------------------------------------------------------------------------------------
        // Causa 2: o mesmo lote processado duas vezes ao mesmo tempo. O Timer do AgendadorLotes
        // nao espera o tick anterior; ObterPendentes le SITUACAO = 1 e o lote so passa para 2
        // depois de ler o XML (CLOB) — com lote grande essa janela cresce. Os dois ticks
        // processam os mesmos RPS: Existe() -> Inserir() sem constraint unica deixa o RPS
        // virar duas NFS-e, e o retorno do lote passa a acusar E060 para RPS que viraram nota.
        // ------------------------------------------------------------------------------------
        [TestMethod]
        public void MesmoLotePegoPorDoisTicks_CadaRpsViraUmaUnicaNfse()
        {
            Cenario c = Cenario.NovoPrestador();
            string lote = c.Enviar(Cenario.Rps(1, 400));

            TicksSimultaneos(2);

            CollectionAssert.AreEqual(new List<string>(), c.RpsComMaisDeUmaNfse(), "RPS com mais de uma NFS-e");
            Assert.AreEqual("", Erros(lote), "Retorno do lote acusa erro para RPS que viraram NFS-e");
            AssertNumeracaoSemLacunas(c, 400);
        }

        // ------------------------------------------------------------------------------------
        // Causa 3: _resultados e static e compartilhada por todos os lotes; cada lote faz Clear()
        // no inicio. Com dois lotes em paralelo (prestadores diferentes, sem nenhuma disputa de
        // numeracao), um lote apaga/mistura os resultados do outro: o retorno "vem faltando RPS"
        // ou traz erro de RPS que nao e dele.
        // ------------------------------------------------------------------------------------
        [TestMethod]
        public void LotesDePrestadoresDiferentesEmParalelo_CadaRetornoTemSoOsProprioErros()
        {
            Cenario a = Cenario.NovoPrestador();
            Cenario b = Cenario.NovoPrestador();

            // lote A: 300 RPS, os de numero multiplo de 50 com valor zerado (E062)
            List<RpsTeste> rpsA = Cenario.Rps(1, 300);
            foreach (RpsTeste r in rpsA.Where(x => x.Numero % 50 == 0)) r.ValorServicos = 0m;
            // lote B: 300 RPS validos, numeracao de RPS diferente para identificar a origem
            List<RpsTeste> rpsB = Cenario.Rps(5001, 300);

            string loteA = a.Enviar(rpsA);
            string loteB = b.Enviar(rpsB);

            new ProcessadorLoteRps().ProcessarPendentes();

            List<long> errosA = XDocument.Parse(Erros(loteA)).Descendants("Numero").Select(n => long.Parse(n.Value)).OrderBy(n => n).ToList();
            CollectionAssert.AreEqual(new List<long> { 50, 100, 150, 200, 250, 300 }, errosA,
                "Retorno do lote A deveria listar exatamente os 6 RPS invalidos dele");
            Assert.AreEqual("", Erros(loteB), "Lote B (todo valido) nao deveria herdar erros do lote A");
            Assert.AreEqual(4, Convert.ToInt32(Cenario.Lote(loteB)["SITUACAO"]));
            Assert.AreEqual(294, a.ContarNfse());
            Assert.AreEqual(300, b.ContarNfse());
        }

        // ------------------------------------------------------------------------------------
        // Causa 4: RPS sem serie. O leitor grava Serie = "" que no Oracle vira NULL; a checagem
        // "SERIE = :serie" nunca e verdadeira para NULL, entao o reenvio gera outra NFS-e em vez de E060.
        // ------------------------------------------------------------------------------------
        [TestMethod]
        public void ReenvioDeRpsSemSerie_DevolveE060ENaoGeraOutraNfse()
        {
            Cenario c = Cenario.NovoPrestador();
            List<RpsTeste> rps = Cenario.Rps(1, 3, serie: null);

            c.Enviar(rps);
            new ProcessadorLoteRps().ProcessarPendentes();
            Assert.AreEqual(3, c.ContarNfse());

            string reenvio = c.Enviar(rps);
            new ProcessadorLoteRps().ProcessarPendentes();

            Assert.AreEqual(3, c.ContarNfse(), "Reenvio de RPS ja convertido gerou nova NFS-e");
            StringAssert.Contains(Erros(reenvio), "<Codigo>E060</Codigo>");
            Assert.AreEqual(3, XDocument.Parse(Erros(reenvio)).Descendants("MensagemRetorno").Count());
        }

        // ------------------------------------------------------------------------------------
        // Causa 6: lote interrompido volta para a fila. Quando ProcessarLote lanca excecao (ex.: o
        // ORA-00001 da guia acima), o lote volta para SITUACAO 1 e e reprocessado do zero; os RPS
        // que ja viraram NFS-e na primeira passada agora "ja existem" e o retorno acusa E060 para
        // notas que sao do proprio lote.
        // ------------------------------------------------------------------------------------
        [TestMethod]
        public void LoteReprocessadoAposInterrupcao_RetornoNaoAcusaE060DosRpsDoProprioLote()
        {
            Cenario c = Cenario.NovoPrestador();
            string lote = c.Enviar(Cenario.Rps(1, 5));
            new ProcessadorLoteRps().ProcessarPendentes();
            Assert.AreEqual(5, c.ContarNfse());

            // simula a interrupcao: e exatamente o que o catch de ProcessarPendentes faz
            new LoteRepositorio().AtualizarSituacao(lote, 1);
            new ProcessadorLoteRps().ProcessarPendentes();

            Assert.AreEqual("", Erros(lote), "Reprocessamento acusou erro em RPS do proprio lote");
            Assert.AreEqual(4, Convert.ToInt32(Cenario.Lote(lote)["SITUACAO"]));
            Assert.AreEqual(5, XDocument.Parse(c.ConsultarLote(lote)).Descendants("CompNfse").Count());
            AssertNumeracaoSemLacunas(c, 5);
        }

        // ------------------------------------------------------------------------------------
        // Contrato: um lote que traz o MESMO RPS duas vezes continua recebendo E060 na repeticao.
        // ------------------------------------------------------------------------------------
        [TestMethod]
        public void RpsRepetidoDentroDoMesmoLote_SegundaOcorrenciaE060()
        {
            Cenario c = Cenario.NovoPrestador();
            List<RpsTeste> rps = Cenario.Rps(1, 3);
            rps.Add(new RpsTeste { Numero = 2 });
            string lote = c.Enviar(rps);
            new ProcessadorLoteRps().ProcessarPendentes();

            List<XElement> msgs = XDocument.Parse(Erros(lote)).Descendants("MensagemRetorno").ToList();
            Assert.AreEqual(1, msgs.Count);
            Assert.AreEqual("E060", msgs[0].Element("Codigo").Value);
            Assert.AreEqual("2", msgs[0].Descendants("Numero").First().Value);
            AssertNumeracaoSemLacunas(c, 3);
        }

        // ------------------------------------------------------------------------------------
        // Contrato que precisa continuar valendo: reenvio de RPS com serie -> E060 por RPS,
        // sem nova nota, e o lote fica com SITUACAO 3 (processado com erro).
        // ------------------------------------------------------------------------------------
        [TestMethod]
        public void ReenvioDeRpsComSerie_DevolveE060PorRps()
        {
            Cenario c = Cenario.NovoPrestador();
            List<RpsTeste> rps = Cenario.Rps(1, 2);
            c.Enviar(rps);
            new ProcessadorLoteRps().ProcessarPendentes();

            rps.Add(new RpsTeste { Numero = 3 });
            string reenvio = c.Enviar(rps);
            new ProcessadorLoteRps().ProcessarPendentes();

            Assert.AreEqual(3, Convert.ToInt32(Cenario.Lote(reenvio)["SITUACAO"]));
            List<XElement> msgs = XDocument.Parse(Erros(reenvio)).Descendants("MensagemRetorno").ToList();
            Assert.AreEqual(2, msgs.Count);
            Assert.IsTrue(msgs.All(m => m.Element("Codigo").Value == "E060"));
            AssertNumeracaoSemLacunas(c, 3);
        }

        // ------------------------------------------------------------------------------------
        // Causa 5: ORA-00001 tambem nasce na guia. PKG_GUIA.recalcular_guia faz MERGE; duas
        // sessoes recalculando a guia de uma competencia que ainda nao existe tentam as duas o
        // INSERT: a segunda espera a primeira e, quando ela confirma, viola UK_GUIAS_PREST_COMP.
        // No processador isso acontece fora do try por RPS: o lote inteiro cai, volta para
        // SITUACAO 1 e e reprocessado (todos os RPS viram E060 no retorno).
        // ------------------------------------------------------------------------------------
        [TestMethod]
        public void RecalculoConcorrenteDeGuiaNova_NaoGeraOra00001()
        {
            Cenario c = Cenario.NovoPrestador();
            DateTime competencia = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

            using (OracleConnection s1 = Cenario.Conexao())
            using (OracleTransaction t1 = s1.BeginTransaction())
            {
                ChamarRecalculo(s1, t1, c.PrestadorId, competencia);   // INSERT pendente, sem commit

                Task<Exception> s2 = Task.Run(() =>
                {
                    try
                    {
                        using (OracleConnection conn = Cenario.Conexao())
                        using (OracleTransaction t2 = conn.BeginTransaction())
                        {
                            ChamarRecalculo(conn, t2, c.PrestadorId, competencia);   // bloqueia na chave unica
                            t2.Commit();
                        }
                        return (Exception)null;
                    }
                    catch (Exception ex) { return ex; }
                });

                Thread.Sleep(1500);         // garante que a sessao 2 ja esta esperando o lock
                Assert.IsFalse(s2.IsCompleted, "a sessao 2 deveria estar bloqueada esperando a sessao 1");
                t1.Commit();

                Exception erro = s2.Result;
                Assert.IsNull(erro, "Recalculo concorrente falhou: " + (erro == null ? "" : erro.Message));
            }

            Assert.AreEqual(1, Convert.ToInt32(OracleHelper.ExecuteScalar(
                "SELECT COUNT(*) FROM GUIAS WHERE PRESTADOR_ID = :p", OracleHelper.P("p", c.PrestadorId))));
        }

        private static void ChamarRecalculo(OracleConnection conn, OracleTransaction tx, long prestadorId, DateTime competencia)
        {
            using (OracleCommand cmd = OracleHelper.CriarProcedure(conn, tx, "PKG_GUIA.RECALCULAR_GUIA"))
            {
                cmd.Parameters.Add(OracleHelper.P("p_prestador_id", OracleDbType.Int64, prestadorId));
                cmd.Parameters.Add(OracleHelper.P("p_competencia", OracleDbType.Date, competencia));
                cmd.ExecuteNonQuery();
            }
        }
    }
}
