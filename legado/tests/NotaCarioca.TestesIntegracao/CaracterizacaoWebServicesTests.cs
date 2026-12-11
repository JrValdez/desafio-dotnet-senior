using Microsoft.VisualStudio.TestTools.UnitTesting;
using NotaCarioca.Servicos;

namespace NotaCarioca.TestesIntegracao
{
    /// <summary>
    /// Testes de caracterizacao: as respostas gravadas em tools/exemplos sao o que os ERPs
    /// integrados recebem hoje. Qualquer correcao precisa manter essas respostas byte a byte
    /// (a menos que a mudanca seja intencional e documentada no chamado).
    /// Usa apenas o seed base (prestadores 1..30), que e deterministico.
    /// </summary>
    [TestClass]
    public class CaracterizacaoWebServicesTests
    {
        private static readonly ConsultaNfseServico Consulta = new ConsultaNfseServico();
        private static readonly CancelamentoNfseServico Cancelamento = new CancelamentoNfseServico();

        private static void AssertIgual(string arquivoResposta, string obtido, params string[] mascarar)
        {
            Assert.AreEqual(
                Exemplos.Canonico(Exemplos.Resposta(arquivoResposta), mascarar),
                Exemplos.Canonico(obtido, mascarar),
                "Resposta diferente da gravada em tools/exemplos/" + arquivoResposta);
        }

        // ---- consultas de lote ----

        [TestMethod]
        public void ConsultarSituacaoLoteRps_LoteProcessado()
        {
            AssertIgual("02-consultar-situacao-lote-rps.resposta.xml",
                Consulta.ConsultarSituacaoLoteRps(Exemplos.Pedido("02-consultar-situacao-lote-rps.xml")));
        }

        [TestMethod]
        public void ConsultarLoteRps_LoteProcessadoComNotas()
        {
            AssertIgual("03-consultar-lote-rps.resposta.xml",
                Consulta.ConsultarLoteRps(Exemplos.Pedido("03-consultar-lote-rps.xml")));
        }

        [TestMethod]
        public void ConsultarLoteRps_LoteComErros_DevolveMensagensPorRps()
        {
            AssertIgual("03b-consultar-lote-rps-com-erros.resposta.xml",
                Consulta.ConsultarLoteRps(Exemplos.Pedido("03b-consultar-lote-rps-com-erros.xml")));
        }

        [TestMethod]
        public void ConsultarLoteRps_LoteEmProcessamento_E071()
        {
            AssertIgual("03c-consultar-lote-rps-em-processamento.resposta.xml",
                Consulta.ConsultarLoteRps(Exemplos.Pedido("03c-consultar-lote-rps-em-processamento.xml")));
        }

        // ---- ConsultarNfse (prestador) ----

        [TestMethod]
        public void ConsultarNfse_MesInteiro()
        {
            AssertIgual("04-consultar-nfse.resposta.xml",
                Consulta.ConsultarNfse(Exemplos.Pedido("04-consultar-nfse.xml")));
        }

        [TestMethod]
        public void ConsultarNfse_PeriodoCurto_DataFinalExclusiva()
        {
            AssertIgual("04b-consultar-nfse-periodo-curto.resposta.xml",
                Consulta.ConsultarNfse(Exemplos.Pedido("04b-consultar-nfse-periodo-curto.xml")));
        }

        [TestMethod]
        public void ConsultarNfse_PeriodoCurtoMaisUmDia()
        {
            AssertIgual("04c-consultar-nfse-periodo-curto-mais-um-dia.resposta.xml",
                Consulta.ConsultarNfse(Exemplos.Pedido("04c-consultar-nfse-periodo-curto-mais-um-dia.xml")));
        }

        [TestMethod]
        public void ConsultarNfse_PaginaSemResultado_E040()
        {
            AssertIgual("04d-consultar-nfse-sem-resultado.resposta.xml",
                Consulta.ConsultarNfse(Exemplos.Pedido("04d-consultar-nfse-sem-resultado.xml")));
        }

        [TestMethod]
        public void ConsultarNfse_FiltroPorTomadorComZeroAEsquerda()
        {
            AssertIgual("04e-consultar-nfse-por-tomador.resposta.xml",
                Consulta.ConsultarNfse(Exemplos.Pedido("04e-consultar-nfse-por-tomador.xml")));
        }

        // ---- ConsultarNfseServicoTomado ----

        [TestMethod]
        public void ConsultarNfseServicoTomado_TomadorComZeroAEsquerda()
        {
            // A resposta gravada inclui a nota que o exemplo 01 emitiu para o prestador 10000025
            // no dia da gravacao (DT_EMISSAO = SYSDATE). Aqui comparamos so as notas do seed.
            string esperado = Exemplos.SemNotasDoPrestador(
                Exemplos.Resposta("05-consultar-nfse-servico-tomado.resposta.xml"), "10000025");
            string obtido = Exemplos.SemNotasDoPrestador(
                Consulta.ConsultarNfseServicoTomado(Exemplos.Pedido("05-consultar-nfse-servico-tomado.xml")), "10000025");
            Assert.AreEqual(Exemplos.Canonico(esperado), Exemplos.Canonico(obtido));
        }

        // ---- CancelarNfse: regras de negocio ----

        [TestMethod]
        public void CancelarNfse_PrazoExpirado_E052()
        {
            AssertIgual("06c-cancelar-nfse-prazo-expirado.resposta.xml",
                Cancelamento.Cancelar(Exemplos.Pedido("06c-cancelar-nfse-prazo-expirado.xml")));
        }

        [TestMethod]
        public void CancelarNfse_NotaSubstituida_E051()
        {
            AssertIgual("06d-cancelar-nfse-substituida.resposta.xml",
                Cancelamento.Cancelar(Exemplos.Pedido("06d-cancelar-nfse-substituida.xml")));
        }

        [TestMethod]
        public void CancelarNfse_NotaInexistente_E050()
        {
            AssertIgual("06e-cancelar-nfse-inexistente.resposta.xml",
                Cancelamento.Cancelar(Exemplos.Pedido("06e-cancelar-nfse-inexistente.xml")));
        }

        [TestMethod]
        public void CancelarNfse_GuiaPaga_E053()
        {
            AssertIgual("06f-cancelar-nfse-guia-paga.resposta.xml",
                Cancelamento.Cancelar(Exemplos.Pedido("06f-cancelar-nfse-guia-paga.xml")));
        }

        [TestMethod]
        public void CancelarNfse_CancelaERepetirDevolveMesmaConfirmacao()
        {
            string primeira = Cancelamento.Cancelar(Exemplos.Pedido("06-cancelar-nfse.xml"));
            AssertIgual("06-cancelar-nfse.resposta.xml", primeira, "DataHora");

            // cancelar de novo e idempotente: mesma confirmacao, mesma data/hora do primeiro cancelamento
            string repetida = Cancelamento.Cancelar(Exemplos.Pedido("06b-cancelar-nfse-repetido.xml"));
            AssertIgual("06b-cancelar-nfse-repetido.resposta.xml", repetida, "DataHora");
            Assert.AreEqual(primeira, repetida);
        }

        // ---- RecepcionarLoteRps + processamento + ConsultarLoteRps ----

        [TestMethod]
        public void RecepcionarLoteRps_ProcessarEConsultar()
        {
            string recibo = new RecepcaoLoteServico().Recepcionar(Exemplos.Pedido("01-recepcionar-lote-rps.xml"));
            AssertIgual("01-recepcionar-lote-rps.resposta.xml", recibo, "DataRecebimento", "Protocolo");

            string protocolo = System.Xml.Linq.XDocument.Parse(recibo).Root.Element("Protocolo").Value;
            new ProcessadorLoteRps().ProcessarPendentes();

            string pedidoConsulta = Exemplos.Pedido("03-consultar-lote-rps.xml")
                .Replace("NC20261000000001", protocolo)
                .Replace("10000001", "10000025");
            AssertIgual("01b-consultar-lote-rps-recem-enviado.resposta.xml",
                Consulta.ConsultarLoteRps(pedidoConsulta),
                "DataEmissao", "CodigoVerificacao");
        }
    }
}
