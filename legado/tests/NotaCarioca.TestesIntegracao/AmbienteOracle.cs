using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NotaCarioca.Dados;

[assembly: DoNotParallelize]

namespace NotaCarioca.TestesIntegracao
{
    /// <summary>
    /// Sobe um Oracle (mesma imagem do docker-compose) uma vez por execucao da suite e aplica
    /// db/01..05 + db/migrations pelo mesmo db/init.sh usado no ambiente local.
    /// NFSE_TESTE_CONNECTION_STRING aponta para um Oracle ja existente (e pula o container).
    /// </summary>
    [TestClass]
    public static class AmbienteOracle
    {
        private const string Imagem = "gvenzl/oracle-free:23-slim";
        private const string SenhaApp = "nfse_teste_123";

        private static IContainer _oracle;

        public static string RaizRepositorio { get; private set; }

        /// <summary>O usuario da aplicacao pode ler V$SQL (so no container de teste).</summary>
        public static bool PlanoDeExecucaoDisponivel { get; private set; }

        [AssemblyInitialize]
        public static async Task Iniciar(TestContext contexto)
        {
            RaizRepositorio = LocalizarRaiz();

            string externa = Environment.GetEnvironmentVariable("NFSE_TESTE_CONNECTION_STRING");
            if (!string.IsNullOrEmpty(externa))
            {
                OracleHelper.ConnectionString = externa;
                return;
            }

            string db = Path.Combine(RaizRepositorio, "db");
            _oracle = new ContainerBuilder()
                .WithImage(Imagem)
                .WithEnvironment("TZ", "America/Sao_Paulo")
                .WithEnvironment("ORACLE_PASSWORD", "oracle_teste_123")
                .WithEnvironment("APP_USER", "NFSE_OWNER")
                .WithEnvironment("APP_USER_PASSWORD", SenhaApp)
                .WithEnvironment("NFSE_CARGA_VOLUME", "N")
                .WithResourceMapping(new DirectoryInfo(db), "/opt/nfse/db/")
                .WithResourceMapping(File.ReadAllBytes(Path.Combine(db, "init.sh")),
                                     "/container-entrypoint-initdb.d/10_nfse.sh", fileMode: Unix.FileMode755)
                .WithPortBinding(1521, true)
                .WithWaitStrategy(Wait.ForUnixContainer().UntilMessageIsLogged("DATABASE IS READY TO USE!"))
                .Build();

            using (CancellationTokenSource limite = new CancellationTokenSource(TimeSpan.FromMinutes(10)))
            {
                await _oracle.StartAsync(limite.Token);
            }

            // CH-04: so no container de teste - o usuario da aplicacao le o plano de execucao REAL
            // (V$SQL / DBMS_XPLAN.DISPLAY_CURSOR) para provar o uso do indice. Nao vai para db/init.sh.
            await _oracle.ExecAsync(new[] { "bash", "-c",
                "printf 'ALTER SESSION SET CONTAINER = FREEPDB1;\\nGRANT SELECT_CATALOG_ROLE TO NFSE_OWNER;\\nEXIT\\n' | sqlplus -s / as sysdba" });
            PlanoDeExecucaoDisponivel = true;

            OracleHelper.ConnectionString = string.Format(
                "User Id=NFSE_OWNER;Password={0};Data Source={1}:{2}/FREEPDB1;Min Pool Size=2;Connection Timeout=30",
                SenhaApp, _oracle.Hostname, _oracle.GetMappedPublicPort(1521));
        }

        [AssemblyCleanup]
        public static async Task Encerrar()
        {
            if (_oracle != null) await _oracle.DisposeAsync();
        }

        private static string LocalizarRaiz()
        {
            DirectoryInfo d = new DirectoryInfo(AppContext.BaseDirectory);
            while (d != null && !File.Exists(Path.Combine(d.FullName, "db", "01_schema.sql")))
                d = d.Parent;
            if (d == null) throw new InvalidOperationException("Raiz do repositorio (db/01_schema.sql) nao encontrada.");
            return d.FullName;
        }
    }
}
