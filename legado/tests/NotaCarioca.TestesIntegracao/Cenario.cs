using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using NotaCarioca.Dados;
using NotaCarioca.Servicos;
using Oracle.ManagedDataAccess.Client;

namespace NotaCarioca.TestesIntegracao
{
    /// <summary>Um RPS a ser enviado num lote de teste.</summary>
    public class RpsTeste
    {
        public long Numero;
        public string Serie = "A1";
        public decimal ValorServicos = 1000.00m;
        public decimal ValorDeducoes = 0m;
        public bool IssRetido;
        public string Item = "01.03";
        public string TomadorCnpj = "11444777000161";
        public DateTime DataEmissao = DateTime.Today;
    }

    /// <summary>
    /// Prestador isolado por teste (numeracao, guias e RPS proprios), para que os testes nao
    /// dependam da ordem de execucao nem dos dados do seed.
    /// </summary>
    public class Cenario
    {
        public long PrestadorId { get; private set; }
        public string InscricaoMunicipal { get; private set; }

        private long _numeroLote;

        public static Cenario NovoPrestador(string regime = "N")
        {
            Cenario c = new Cenario();
            c.PrestadorId = Convert.ToInt64(OracleHelper.ExecuteScalar("SELECT SEQ_CONTRIBUINTES.NEXTVAL FROM DUAL"));
            c.InscricaoMunicipal = "9" + (c.PrestadorId % 10000000).ToString("D7");
            OracleHelper.ExecuteNonQuery(
                "INSERT INTO CONTRIBUINTES (ID, INSCRICAO_MUNICIPAL, DOCUMENTO, RAZAO_SOCIAL, REGIME, ATIVO) " +
                "VALUES (:id, :im, :doc, :razao, :regime, 'S')",
                OracleHelper.P("id", c.PrestadorId),
                OracleHelper.P("im", c.InscricaoMunicipal),
                OracleHelper.P("doc", "99" + c.PrestadorId.ToString("D12")),
                OracleHelper.P("razao", "PRESTADOR TESTE " + c.PrestadorId),
                OracleHelper.P("regime", regime));
            return c;
        }

        public static List<RpsTeste> Rps(long primeiro, int quantidade, string serie = "A1")
        {
            List<RpsTeste> l = new List<RpsTeste>();
            for (int i = 0; i < quantidade; i++)
                l.Add(new RpsTeste { Numero = primeiro + i, Serie = serie, ValorServicos = 1000m + i });
            return l;
        }

        public string MontarLote(IList<RpsTeste> rps)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            StringBuilder sb = new StringBuilder();
            sb.Append("<EnviarLoteRpsEnvio><LoteRps Id=\"lote\">");
            sb.Append("<NumeroLote>").Append(++_numeroLote).Append("</NumeroLote>");
            sb.Append("<Prestador><Cnpj>99000000000000</Cnpj><InscricaoMunicipal>").Append(InscricaoMunicipal)
              .Append("</InscricaoMunicipal></Prestador>");
            sb.Append("<QuantidadeRps>").Append(rps.Count).Append("</QuantidadeRps><ListaRps>");
            foreach (RpsTeste r in rps)
            {
                sb.Append("<Rps><InfRps><IdentificacaoRps><Numero>").Append(r.Numero).Append("</Numero>");
                if (r.Serie != null) sb.Append("<Serie>").Append(r.Serie).Append("</Serie>");
                sb.Append("<Tipo>1</Tipo></IdentificacaoRps>");
                sb.Append("<DataEmissao>").Append(r.DataEmissao.ToString("yyyy-MM-dd'T'HH:mm:ss", inv)).Append("</DataEmissao>");
                sb.Append("<Servico><Valores><ValorServicos>").Append(r.ValorServicos.ToString("0.00", inv))
                  .Append("</ValorServicos><ValorDeducoes>").Append(r.ValorDeducoes.ToString("0.00", inv))
                  .Append("</ValorDeducoes><IssRetido>").Append(r.IssRetido ? "1" : "2").Append("</IssRetido></Valores>");
                sb.Append("<ItemListaServico>").Append(r.Item).Append("</ItemListaServico>");
                sb.Append("<Discriminacao>Servico de teste RPS ").Append(r.Numero).Append("</Discriminacao></Servico>");
                sb.Append("<Tomador><IdentificacaoTomador><CpfCnpj><Cnpj>").Append(r.TomadorCnpj)
                  .Append("</Cnpj></CpfCnpj></IdentificacaoTomador><RazaoSocial>TOMADOR TESTE</RazaoSocial></Tomador>");
                sb.Append("</InfRps></Rps>");
            }
            sb.Append("</ListaRps></LoteRps></EnviarLoteRpsEnvio>");
            return sb.ToString();
        }

        /// <summary>Recepciona o lote pelo servico real e devolve o protocolo.</summary>
        public string Enviar(IList<RpsTeste> rps)
        {
            string resposta = new RecepcaoLoteServico().Recepcionar(MontarLote(rps));
            XElement prot = XDocument.Parse(resposta).Root.Element("Protocolo");
            if (prot == null) throw new InvalidOperationException("Lote recusado: " + resposta);
            return prot.Value;
        }

        public string ConsultarLote(string protocolo)
        {
            return new ConsultaNfseServico().ConsultarLoteRps(
                "<ConsultarLoteRpsEnvio><Prestador><InscricaoMunicipal>" + InscricaoMunicipal +
                "</InscricaoMunicipal></Prestador><Protocolo>" + protocolo + "</Protocolo></ConsultarLoteRpsEnvio>");
        }

        // ---------- leituras diretas no banco ----------

        public List<long> NumerosNfse()
        {
            List<long> l = new List<long>();
            foreach (DataRow r in OracleHelper.ExecuteDataTable(
                "SELECT NUMERO FROM NFSE WHERE PRESTADOR_ID = :p ORDER BY NUMERO", OracleHelper.P("p", PrestadorId)).Rows)
                l.Add(Convert.ToInt64(r["NUMERO"]));
            return l;
        }

        /// <summary>RPS (serie/numero) que viraram mais de uma NFS-e.</summary>
        public List<string> RpsComMaisDeUmaNfse()
        {
            List<string> l = new List<string>();
            foreach (DataRow r in OracleHelper.ExecuteDataTable(
                "SELECT NVL(r.SERIE, '(sem serie)') || '/' || r.NUMERO AS RPS, COUNT(*) AS QTD " +
                "  FROM RPS r JOIN NFSE n ON n.RPS_ID = r.ID " +
                " WHERE r.PRESTADOR_ID = :p GROUP BY r.SERIE, r.NUMERO HAVING COUNT(*) > 1",
                OracleHelper.P("p", PrestadorId)).Rows)
                l.Add(Convert.ToString(r["RPS"]) + " (" + r["QTD"] + " notas)");
            foreach (DataRow r in OracleHelper.ExecuteDataTable(
                "SELECT NVL(SERIE, '(sem serie)') || '/' || NUMERO AS RPS, COUNT(*) AS QTD FROM RPS " +
                " WHERE PRESTADOR_ID = :p GROUP BY SERIE, NUMERO HAVING COUNT(*) > 1",
                OracleHelper.P("p", PrestadorId)).Rows)
                l.Add(Convert.ToString(r["RPS"]) + " (" + r["QTD"] + " registros de RPS)");
            return l;
        }

        public int ContarNfse()
        {
            return Convert.ToInt32(OracleHelper.ExecuteScalar(
                "SELECT COUNT(*) FROM NFSE WHERE PRESTADOR_ID = :p", OracleHelper.P("p", PrestadorId)));
        }

        public static DataRow Lote(string protocolo)
        {
            return new LoteRepositorio().Obter(protocolo).Rows[0];
        }

        public static OracleConnection Conexao()
        {
            return OracleHelper.AbrirConexao();
        }
    }
}
