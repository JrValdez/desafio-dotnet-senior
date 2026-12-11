using System;
using System.Collections.Generic;
using System.Data;
using System.Text;
using System.Threading;
using System.Xml;
using NotaCarioca.Dados;
using NotaCarioca.Dominio;
using NotaCarioca.Servicos.Modelos;
using Oracle.ManagedDataAccess.Client;

namespace NotaCarioca.Servicos
{
    public class ProcessadorLoteRps
    {
        // Constraint unica do RPS (db/migrations/V001): violacao = RPS ja informado por outro lote
        // gravado ao mesmo tempo.
        private const string ConstraintRpsUnico = "UK_RPS_PREST_SERIE_NUM";

        private LoteRepositorio _lotes = new LoteRepositorio();
        private RpsRepositorio _rps = new RpsRepositorio();
        private NfseRepositorio _nfse = new NfseRepositorio();
        private GuiaRepositorio _guias = new GuiaRepositorio();
        private ContribuinteRepositorio _contribuintes = new ContribuinteRepositorio();

        // CH-03: lote com QTD_RPS >= limiar e "grande": no maximo um por vez em cada processo (o
        // lote inteiro fica em memoria: XML + DOM). Os demais continuam em paralelo, sem limite.
        private static readonly SemaphoreSlim FilaLotesGrandes = new SemaphoreSlim(1, 1);
        // CH-03: intervalo do batimento enquanto o lote e processado (bem abaixo de _minutosPreso).
        private static readonly TimeSpan IntervaloBatimento = TimeSpan.FromSeconds(60);

        private readonly int _limiarLoteGrande = Config("NFSE_LOTE_GRANDE_RPS", 10000);
        private readonly int _minutosPreso = Config("NFSE_LOTE_PRESO_MINUTOS", 10);
        private readonly int _horasIdadeMaxima = Config("NFSE_LOTE_PRESO_IDADE_MAX_HORAS", 24);

        private static int Config(string variavel, int padrao)
        {
            int v;
            string s = Environment.GetEnvironmentVariable(variavel);
            return s != null && int.TryParse(s, out v) && v > 0 ? v : padrao;
        }

        // processa os lotes pendentes em paralelo, um thread por lote (vazao no fechamento do mes)
        public void ProcessarPendentes()
        {
            List<LotePendente> pendentes = _lotes.ObterPendentes(_minutosPreso, _horasIdadeMaxima);
            if (pendentes.Count == 0) return;

            List<Thread> threads = new List<Thread>();
            foreach (LotePendente pendente in pendentes)
            {
                string protocolo = pendente.Protocolo;
                bool grande = pendente.QuantidadeRps >= _limiarLoteGrande;
                // fila dos grandes ocupada neste processo: o lote fica pendente (nao e reivindicado,
                // outro servidor pode pega-lo) e volta no proximo ciclo do agendador
                if (grande && !FilaLotesGrandes.Wait(0)) continue;

                Thread th = new Thread(delegate ()
                {
                    try
                    {
                        ProcessarLote(protocolo);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("[{0:HH:mm:ss}] falha no lote {1}: {2}", DateTime.Now, protocolo, ex.Message);
                        try { _lotes.AtualizarSituacao(protocolo, 1); } catch (Exception) { }
                    }
                    finally
                    {
                        if (grande) FilaLotesGrandes.Release();
                    }
                });
                th.Start();
                threads.Add(th);
            }
            foreach (Thread th in threads)
            {
                th.Join();
            }
        }

        private void ProcessarLote(string protocolo)
        {
            // CH-02: antes, o lote so passava para 2 depois de ler o XML; outro tick que lesse a
            // lista de pendentes nessa janela processava o mesmo lote em paralelo.
            // CH-03: tambem retoma lote preso (processo morto), com a mesma condicao de ObterPendentes.
            if (!_lotes.Reivindicar(protocolo, _minutosPreso, _horasIdadeMaxima)) return;

            DateTime inicio = DateTime.Now;
            string xml = _lotes.ObterXml(protocolo);

            XmlDocument doc = new XmlDocument();
            doc.LoadXml(xml);
            LoteLido lote = LeitorLoteRps.Ler(doc);

            DataTable info = _lotes.ObterProcessamento(protocolo);
            long prestadorId = Convert.ToInt64(info.Rows[0]["PRESTADOR_ID"]);
            string regime = Convert.ToString(info.Rows[0]["REGIME"]);

            Console.WriteLine("[{0:HH:mm:ss}] processando lote {1} ({2} RPS)", DateTime.Now, protocolo, lote.Rps.Count);

            // CH-02: era uma lista static compartilhada por todos os lotes (com Clear() no inicio de
            // cada um): um lote apagava/misturava o retorno do outro.
            List<ResultadoRps> resultados = new List<ResultadoRps>();
            HashSet<string> rpsDesteProcessamento = new HashSet<string>();

            Dictionary<string, decimal> itens = new Dictionary<string, decimal>();
            foreach (DataRow r in _contribuintes.ListarItensServico().Rows)
            {
                itens[Convert.ToString(r["CODIGO"])] = Convert.ToDecimal(r["ALIQUOTA"]);
            }

            HashSet<DateTime> competencias = new HashSet<DateTime>();
            using (OracleConnection conn = OracleHelper.AbrirConexao())
            {
                DateTime ultimoBatimento = DateTime.UtcNow;
                foreach (RpsLote rps in lote.Rps)
                {
                    if (DateTime.UtcNow - ultimoBatimento >= IntervaloBatimento)
                    {
                        _lotes.RegistrarBatimento(protocolo);
                        ultimoBatimento = DateTime.UtcNow;
                    }
                    ResultadoRps res = ProcessarRps(conn, rps, prestadorId, regime, protocolo, itens, rpsDesteProcessamento);
                    if (res.Sucesso) competencias.Add(Competencia.PrimeiroDia(rps.DataEmissao));
                    resultados.Add(res);
                }
            }

            // guia recalculada uma vez por competencia ao final do lote
            foreach (DateTime comp in competencias)
            {
                _guias.Recalcular(prestadorId, comp);
            }

            // CH-03: era "erros += ..." - cada RPS recusado copiava a string inteira acumulada (custo
            // quadratico: 50 mil recusados = 530 GB alocados no Large Object Heap).
            StringBuilder erros = new StringBuilder();
            int qtdErros = 0;
            for (int i = 0; i < resultados.Count; i++)
            {
                ResultadoRps r = resultados[i];
                if (!r.Sucesso)
                {
                    erros.Append(XmlNfseBuilder.MensagemRps(r));
                    qtdErros++;
                }
            }

            if (qtdErros > 0)
            {
                erros.Insert(0, "<ListaMensagemRetorno>").Append("</ListaMensagemRetorno>");
                _lotes.SalvarErros(protocolo, erros.ToString());
                _lotes.AtualizarSituacao(protocolo, 3);
            }
            else
            {
                // reprocessamento sem erros nao pode carregar os erros de uma passada anterior
                _lotes.SalvarErros(protocolo, null);
                _lotes.AtualizarSituacao(protocolo, 4);
            }
            Console.WriteLine("[{0:HH:mm:ss}] lote {1} concluido em {2:0.0}s: {3} resultados, {4} com erro",
                DateTime.Now, protocolo, (DateTime.Now - inicio).TotalSeconds, resultados.Count, qtdErros);
        }

        private ResultadoRps ProcessarRps(OracleConnection conn, RpsLote rps, long prestadorId, string regime, string protocolo,
                                          Dictionary<string, decimal> itens, HashSet<string> rpsDesteProcessamento)
        {
            ResultadoRps res = NovoResultado(rps);

            if (!ValidadorDocumento.ValidarCpfOuCnpj(rps.TomadorDocumento))
                return Erro(res, CodigosRetorno.E020);
            if (rps.ItemListaServico == null || !itens.ContainsKey(rps.ItemListaServico))
                return Erro(res, CodigosRetorno.E061);
            if (rps.ValorServicos <= 0 || rps.ValorDeducoes < 0 || rps.ValorDeducoes > rps.ValorServicos)
                return Erro(res, CodigosRetorno.E062);

            // o mesmo RPS repetido dentro do lote continua E060 na repeticao (contrato atual)
            bool primeiraOcorrencia = rpsDesteProcessamento.Add((rps.Serie ?? "") + "|" + rps.Numero);

            try
            {
                using (OracleTransaction tx = conn.BeginTransaction())
                {
                    string protocoloExistente;
                    long nfseExistente;
                    if (_rps.Localizar(conn, tx, prestadorId, rps.Serie, rps.Numero, out protocoloExistente, out nfseExistente))
                    {
                        tx.Rollback();
                        // CH-02: lote interrompido e reprocessado. O RPS ja virou NFS-e numa passada
                        // anterior DESTE lote: e sucesso, nao "RPS ja informado".
                        if (primeiraOcorrencia && protocoloExistente == protocolo && nfseExistente > 0)
                        {
                            res.Sucesso = true;
                            res.NfseNumero = nfseExistente;
                            return res;
                        }
                        return Erro(res, CodigosRetorno.E060);
                    }
                    else
                    {
                        long rpsId = _rps.Inserir(conn, tx, prestadorId, rps.Numero, rps.Serie, rps.Tipo, rps.DataEmissao,
                                                  protocolo, rps.TomadorDocumento, rps.TomadorRazaoSocial);

                        decimal aliquota = CalculoIss.AliquotaEfetiva(itens[rps.ItemListaServico], regime);
                        decimal baseCalculo = CalculoIss.CalcularBase(rps.ValorServicos, rps.ValorDeducoes);
                        decimal valorIss = CalculoIss.CalcularValorIss(baseCalculo, aliquota, regime);

                        long nfseId;
                        long numero;
                        string codigo;
                        _nfse.GerarNfse(conn, tx, rpsId, prestadorId, Competencia.PrimeiroDia(rps.DataEmissao),
                                        rps.ItemListaServico, rps.Discriminacao, rps.ValorServicos, rps.ValorDeducoes,
                                        aliquota, valorIss, rps.IssRetido, rps.TomadorDocumento, rps.TomadorRazaoSocial,
                                        out nfseId, out numero, out codigo);
                        tx.Commit();

                        res.Sucesso = true;
                        res.NfseNumero = numero;
                    }
                }
            }
            catch (OracleException ex) when (ex.Number == 1 && ex.Message.Contains(ConstraintRpsUnico))
            {
                // outro lote gravou o mesmo RPS entre a consulta acima e o INSERT: o banco e o arbitro
                return Erro(res, CodigosRetorno.E060);
            }
            catch (OracleException ex)
            {
                res.Sucesso = false;
                res.Codigo = CodigosRetorno.E999;
                res.Mensagem = ex.Message;
            }
            return res;
        }

        private static ResultadoRps NovoResultado(RpsLote rps)
        {
            ResultadoRps res = new ResultadoRps();
            res.Indice = rps.Indice;
            res.NumeroRps = rps.Numero;
            res.Serie = rps.Serie;
            return res;
        }

        private static ResultadoRps Erro(ResultadoRps res, string codigo)
        {
            res.Sucesso = false;
            res.Codigo = codigo;
            res.Mensagem = CodigosRetorno.Mensagem(codigo);
            return res;
        }
    }
}
