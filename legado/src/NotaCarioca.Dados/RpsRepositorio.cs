using System;
using System.Data;
using NotaCarioca.Dominio;
using Oracle.ManagedDataAccess.Client;

namespace NotaCarioca.Dados
{
    public class RpsRepositorio
    {
        public bool Existe(OracleConnection conn, OracleTransaction tx, long prestadorId, string serie, long numero)
        {
            string protocolo;
            long nfseNumero;
            return Localizar(conn, tx, prestadorId, serie, numero, out protocolo, out nfseNumero);
        }

        // Procura o RPS (prestador + serie + numero) ja gravado; devolve o protocolo do lote que o
        // trouxe e o numero da NFS-e gerada (0 se nao houver).
        // Serie vazia e gravada como NULL pelo Oracle: "SERIE = :serie" nunca casa com NULL (CH-02),
        // por isso o filtro muda conforme a serie, mantendo o acesso pelo indice
        // (PRESTADOR_ID, SERIE, NUMERO) nos dois casos.
        public bool Localizar(OracleConnection conn, OracleTransaction tx, long prestadorId, string serie, long numero,
                              out string protocolo, out long nfseNumero)
        {
            protocolo = null;
            nfseNumero = 0;
            bool semSerie = string.IsNullOrEmpty(serie);
            string sql = "SELECT r.PROTOCOLO, n.NUMERO AS NFSE_NUMERO FROM RPS r LEFT JOIN NFSE n ON n.ID = r.NFSE_ID " +
                         "WHERE r.PRESTADOR_ID = :prest AND r.NUMERO = :num AND " +
                         (semSerie ? "r.SERIE IS NULL" : "r.SERIE = :serie");
            DataTable dt = semSerie
                ? OracleHelper.ExecuteDataTable(conn, tx, sql, OracleHelper.P("prest", prestadorId), OracleHelper.P("num", numero))
                : OracleHelper.ExecuteDataTable(conn, tx, sql, OracleHelper.P("prest", prestadorId), OracleHelper.P("num", numero),
                                                OracleHelper.P("serie", serie));
            if (dt.Rows.Count == 0) return false;
            protocolo = Convert.ToString(dt.Rows[0]["PROTOCOLO"]);
            nfseNumero = OracleHelper.ToLong(dt.Rows[0]["NFSE_NUMERO"]);
            return true;
        }

        public long Inserir(OracleConnection conn, OracleTransaction tx, long prestadorId, long numero, string serie, int tipo,
                            DateTime dtEmissao, string protocolo, string tomadorDoc, string tomadorRazao)
        {
            // CNPJ alfanumerico: TOMADOR_DOCUMENTO (texto) para todos; TOMADOR_CNPJ/CPF (NUMBER)
            // continuam preenchidos so para documentos numericos.
            string documento = ValidadorDocumento.Normalizar(tomadorDoc);
            object cnpj = DBNull.Value;
            object cpf = DBNull.Value;
            if (ValidadorDocumento.EhNumerico(documento))
            {
                if (documento.Length == 14)
                    cnpj = ValidadorDocumento.ParaNumero(documento);
                else if (documento.Length == 11)
                    cpf = ValidadorDocumento.ParaNumero(documento);
            }

            string sql = "INSERT INTO RPS (ID, PRESTADOR_ID, NUMERO, SERIE, TIPO, DT_EMISSAO, PROTOCOLO, " +
                         "TOMADOR_CNPJ, TOMADOR_CPF, TOMADOR_DOCUMENTO, TOMADOR_RAZAO) " +
                         "VALUES (SEQ_RPS.NEXTVAL, :prest, :num, :serie, :tipo, :dt, :prot, :cnpj, :cpf, :doc, :razao) " +
                         "RETURNING ID INTO :id";
            // ID gerado no proprio INSERT (RETURNING): uma ida e volta ao banco a menos por RPS
            // do que o antigo "SELECT SEQ_RPS.NEXTVAL FROM DUAL" antes do INSERT.
            OracleParameter oId = new OracleParameter("id", OracleDbType.Int64);
            oId.Direction = ParameterDirection.Output;
            OracleHelper.ExecuteNonQuery(conn, tx, sql,
                oId,
                OracleHelper.P("prest", prestadorId),
                OracleHelper.P("num", numero),
                OracleHelper.P("serie", serie),
                OracleHelper.P("tipo", tipo),
                OracleHelper.P("dt", OracleDbType.Date, dtEmissao),
                OracleHelper.P("prot", protocolo),
                OracleHelper.P("cnpj", OracleDbType.Int64, cnpj),
                OracleHelper.P("cpf", OracleDbType.Int64, cpf),
                OracleHelper.P("doc", OracleDbType.Varchar2, documento.Length == 0 ? (object)DBNull.Value : documento),
                OracleHelper.P("razao", tomadorRazao));
            return Convert.ToInt64(oId.Value.ToString());
        }
    }
}
