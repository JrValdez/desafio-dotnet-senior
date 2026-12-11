using System;
using System.Collections.Generic;
using System.Data;
using Oracle.ManagedDataAccess.Client;
using Oracle.ManagedDataAccess.Types;

namespace NotaCarioca.Dados
{
    public class LoteRepositorio
    {
        public string Inserir(long prestadorId, long numeroLote, int qtdRps, string xmlLote)
        {
            using (OracleConnection conn = OracleHelper.AbrirConexao())
            {
                long seq = Convert.ToInt64(OracleHelper.ExecuteScalar(conn, null, "SELECT SEQ_PROTOCOLO.NEXTVAL FROM DUAL"));
                string protocolo = "NC" + DateTime.Now.ToString("yyyyMM") + seq.ToString("D8");

                string sql = "INSERT INTO LOTES_RPS (PROTOCOLO, PRESTADOR_ID, NUMERO_LOTE, QTD_RPS, SITUACAO, XML_LOTE, DT_RECEBIMENTO) " +
                             "VALUES (:prot, :prest, :numlote, :qtd, 1, :xml, SYSDATE)";
                OracleHelper.ExecuteNonQuery(conn, null, sql,
                    OracleHelper.P("prot", protocolo),
                    OracleHelper.P("prest", prestadorId),
                    OracleHelper.P("numlote", numeroLote),
                    OracleHelper.P("qtd", qtdRps),
                    OracleHelper.P("xml", OracleDbType.Clob, xmlLote));
                return protocolo;
            }
        }

        public DataTable Obter(string protocolo)
        {
            // CH-03: sem o CLOB ERROS (era lido em toda consulta de situacao e na recepcao); ver ObterErros.
            string sql = "SELECT PROTOCOLO, PRESTADOR_ID, NUMERO_LOTE, QTD_RPS, SITUACAO, DT_RECEBIMENTO, DT_PROCESSAMENTO " +
                         "FROM LOTES_RPS WHERE PROTOCOLO = :prot";
            return OracleHelper.ExecuteDataTable(sql, OracleHelper.P("prot", protocolo));
        }

        // CH-03: lote em 2 cujo processo morreu (reciclagem do pool) volta a ser pego: sem batimento
        // ha mais de minutosPreso e recebido ha menos de horasIdadeMaxima (mais antigos: plantao,
        // db/relatorios/CH03_lotes_presos.sql). A idade conta do recebimento para que um lote que
        // derruba o processo toda vez nao seja retomado para sempre.
        private const string CondicaoRetomavel =
            "(SITUACAO = 1 OR (SITUACAO = 2" +
            " AND NVL(DT_ATUALIZACAO, DT_RECEBIMENTO) < SYSDATE - :preso / 1440" +
            " AND DT_RECEBIMENTO >= SYSDATE - :idade / 24))";

        public List<LotePendente> ObterPendentes(int minutosPreso, int horasIdadeMaxima)
        {
            List<LotePendente> lista = new List<LotePendente>();
            DataTable dt = OracleHelper.ExecuteDataTable(
                "SELECT PROTOCOLO, NVL(QTD_RPS, 0) AS QTD_RPS FROM LOTES_RPS WHERE " + CondicaoRetomavel +
                " ORDER BY DT_RECEBIMENTO, PROTOCOLO",
                OracleHelper.P("preso", minutosPreso),
                OracleHelper.P("idade", horasIdadeMaxima));
            foreach (DataRow r in dt.Rows)
            {
                lista.Add(new LotePendente(Convert.ToString(r["PROTOCOLO"]), Convert.ToInt32(r["QTD_RPS"])));
            }
            return lista;
        }

        public string ObterXml(string protocolo)
        {
            return LerClob("SELECT XML_LOTE FROM LOTES_RPS WHERE PROTOCOLO = :prot", protocolo);
        }

        public string ObterErros(string protocolo)
        {
            return LerClob("SELECT ERROS FROM LOTES_RPS WHERE PROTOCOLO = :prot", protocolo);
        }

        // CH-03: CLOB lido pelo OracleClob. Pelo caminho generico (ExecuteScalar/DataTable com
        // InitialLONGFetchSize = -1) o XML de um lote de 50 mil RPS (26 MB) alocava 1,28 GB;
        // pelo OracleClob, 160 MB - mesmo texto.
        private static string LerClob(string sql, string protocolo)
        {
            using (OracleConnection conn = OracleHelper.AbrirConexao())
            using (OracleCommand cmd = conn.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.BindByName = true;
                cmd.Parameters.Add(OracleHelper.P("prot", protocolo));
                using (OracleDataReader rd = cmd.ExecuteReader())
                {
                    if (!rd.Read() || rd.IsDBNull(0)) return null;
                    using (OracleClob clob = rd.GetOracleClob(0))
                    {
                        return clob.Value;
                    }
                }
            }
        }

        public DataTable ObterProcessamento(string protocolo)
        {
            return OracleHelper.ExecuteDataTable(
                "SELECT l.PRESTADOR_ID, l.NUMERO_LOTE, c.INSCRICAO_MUNICIPAL, c.REGIME " +
                "FROM LOTES_RPS l JOIN CONTRIBUINTES c ON c.ID = l.PRESTADOR_ID WHERE l.PROTOCOLO = :prot",
                OracleHelper.P("prot", protocolo));
        }

        // Passa o lote de 1 (nao processado) para 2 (em processamento) de forma atomica.
        // So quem conseguir a troca processa o lote: dois ticks do agendador, dois processos do
        // pool (web garden) ou dois servidores nunca processam o mesmo lote ao mesmo tempo (CH-02).
        // CH-03: tambem reivindica lote preso retomavel (mesma condicao de ObterPendentes); o
        // UPDATE condicional garante que so um processo o retome. Grava o primeiro batimento.
        public bool Reivindicar(string protocolo, int minutosPreso, int horasIdadeMaxima)
        {
            int linhas = OracleHelper.ExecuteNonQuery(
                "UPDATE LOTES_RPS SET SITUACAO = 2, DT_ATUALIZACAO = SYSDATE WHERE PROTOCOLO = :prot AND " + CondicaoRetomavel,
                OracleHelper.P("prot", protocolo),
                OracleHelper.P("preso", minutosPreso),
                OracleHelper.P("idade", horasIdadeMaxima));
            return linhas == 1;
        }

        // CH-03: "este lote continua vivo" - impede que outro processo o retome enquanto e processado.
        public void RegistrarBatimento(string protocolo)
        {
            OracleHelper.ExecuteNonQuery(
                "UPDATE LOTES_RPS SET DT_ATUALIZACAO = SYSDATE WHERE PROTOCOLO = :prot AND SITUACAO = 2",
                OracleHelper.P("prot", protocolo));
        }

        public void AtualizarSituacao(string protocolo, int situacao)
        {
            string sql = "UPDATE LOTES_RPS SET SITUACAO = :sit, DT_ATUALIZACAO = SYSDATE WHERE PROTOCOLO = :prot";
            if (situacao >= 3)
                sql = "UPDATE LOTES_RPS SET SITUACAO = :sit, DT_PROCESSAMENTO = SYSDATE, DT_ATUALIZACAO = SYSDATE WHERE PROTOCOLO = :prot";
            OracleHelper.ExecuteNonQuery(sql,
                OracleHelper.P("sit", situacao),
                OracleHelper.P("prot", protocolo));
        }

        public void SalvarErros(string protocolo, string xmlErros)
        {
            OracleHelper.ExecuteNonQuery("UPDATE LOTES_RPS SET ERROS = :erros WHERE PROTOCOLO = :prot",
                OracleHelper.P("erros", OracleDbType.Clob, xmlErros),
                OracleHelper.P("prot", protocolo));
        }
    }

    public class LotePendente
    {
        public readonly string Protocolo;
        public readonly int QuantidadeRps;

        public LotePendente(string protocolo, int quantidadeRps)
        {
            Protocolo = protocolo;
            QuantidadeRps = quantidadeRps;
        }
    }
}
