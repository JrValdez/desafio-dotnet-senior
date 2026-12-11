using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace NotaCarioca.TestesIntegracao
{
    /// <summary>
    /// Le os pedidos/respostas de tools/exemplos (envelopes SOAP gravados do sistema em producao)
    /// e compara respostas de forma estrutural.
    /// </summary>
    public static class Exemplos
    {
        public static string Caminho(string arquivo)
        {
            return Path.Combine(AmbienteOracle.RaizRepositorio, "tools", "exemplos", arquivo);
        }

        /// <summary>Conteudo de inputXML do pedido (o XML que o servico recebe).</summary>
        public static string Pedido(string arquivo)
        {
            return ConteudoDoElemento(File.ReadAllText(Caminho(arquivo), Encoding.UTF8), "inputXML");
        }

        /// <summary>Conteudo de outputXML da resposta gravada.</summary>
        public static string Resposta(string arquivo)
        {
            return ConteudoDoElemento(File.ReadAllText(Caminho(arquivo), Encoding.UTF8), "outputXML");
        }

        private static string ConteudoDoElemento(string envelope, string nome)
        {
            using (XmlReader xr = XmlReader.Create(new StringReader(envelope)))
            {
                while (xr.Read())
                {
                    if (xr.NodeType == XmlNodeType.Element && xr.LocalName == nome)
                        return xr.ReadElementContentAsString();
                }
            }
            throw new InvalidOperationException(nome + " nao encontrado no envelope.");
        }

        /// <summary>
        /// Forma canonica para comparar respostas: sem formatacao e com os elementos listados
        /// (valores que dependem do relogio ou sao aleatorios) trocados por "*".
        /// </summary>
        public static string Canonico(string xml, params string[] mascarar)
        {
            XDocument doc = XDocument.Parse(xml);
            HashSet<string> nomes = new HashSet<string>(mascarar);
            foreach (XElement e in doc.Descendants().Where(x => nomes.Contains(x.Name.LocalName) && !x.HasElements))
                e.Value = "*";
            return doc.ToString(SaveOptions.DisableFormatting);
        }

        /// <summary>Remove os CompNfse cujo prestador tem a inscricao informada.</summary>
        public static string SemNotasDoPrestador(string xml, string inscricaoMunicipal)
        {
            XDocument doc = XDocument.Parse(xml);
            doc.Descendants("CompNfse")
               .Where(c => c.Descendants("InscricaoMunicipal").Any(i => i.Value == inscricaoMunicipal))
               .ToList()
               .ForEach(c => c.Remove());
            return doc.ToString(SaveOptions.DisableFormatting);
        }
    }
}
