# Nota Carioca: semana de sustentação

Entrega do desafio técnico de Engenharia de Software Sênior (.NET / Oracle).
O enunciado original está em **[docs/DESAFIO.md](docs/DESAFIO.md)**.

**Resultado:** os 5 chamados resolvidos com causa raiz provada, a evolução do CNPJ alfanumérico, a
revisão do PR-118, 5 migrations aplicáveis com o sistema no ar (com rollback), testes de integração
contra Oracle real, CI em `net48` + `net8.0`, um runbook do plantão e outros problemas encontrados
fora da fila.

## Índice

| Documento | Conteúdo |
|---|---|
| [revisao/REVIEW-PR-118.md](revisao/REVIEW-PR-118.md) | Revisão do PR-118: **request changes**, com o que bloqueia e por quê |
| [docs/chamados/CH-01.md](docs/chamados/CH-01.md) … [CH-05.md](docs/chamados/CH-05.md) | Um documento por chamado, para o próximo plantonista |
| [docs/CNPJ-ALFANUMERICO.md](docs/CNPJ-ALFANUMERICO.md) | Evolução do CNPJ alfanumérico |
| [docs/RUNBOOK.md](docs/RUNBOOK.md) | Runbook do plantão, **por sintoma** |
| [docs/OUTROS-PROBLEMAS.md](docs/OUTROS-PROBLEMAS.md) | Problemas fora da fila, com evidência e grau de certeza |
| `db/migrations/` | `V001`–`V005` + rollbacks |
| `db/relatorios/`, `db/correcoes/` | Relatórios de impacto nos dados (somente leitura) e scripts de correção (simulam por padrão) |

## Como rodar

**Ambiente completo** (Oracle 23ai Free com ~2 milhões de notas + web services):
```bash
docker compose up -d --build     # a primeira subida carrega a base e aplica db/migrations/V*.sql
curl http://localhost:8080/health
just lote 1000                   # gera e envia um lote de 1.000 RPS
```

**Testes** (unitários + integração contra Oracle real via Testcontainers; só precisam do Docker):
```bash
# Linux / macOS
dotnet test legado/NotaCarioca.sln -f net8.0

# Windows: roda o SDK .NET 8 num container (contorna o Controle de Aplicativo do Windows,
# que bloqueia DLLs não assinadas, e a falta do runtime 8)
bash tools/testar.sh
bash tools/testar.sh --filter "FullyQualifiedName~CH02"     # um chamado
```
O container de teste sobe um Oracle limpo e aplica `db/01..05` + `db/migrations` com o **mesmo** `db/init.sh` do compose. Assim, cada execução também testa as migrations.

**CI** (`.github/workflows/ci.yml`):
- job Linux: build `net48` + `net8.0` e a suíte completa, com integração contra Oracle;
- job Windows: suíte unitária em **.NET Framework 4.8 de verdade**, o runtime de produção.

**Hoje:** 47 testes unitários (1 ignorado) e 46 de integração, todos passando. Um deles, `Medicao_ProcessamentoLoteTests`, é uma medição: imprime o custo por RPS do processamento de lote (tempo, idas e voltas, commits), sem assert de tempo.

## Como ler o histórico: commits vermelhos de propósito

Cada chamado tem **dois tempos** no histórico:
1. `test(CH-0X): ... (falhando)`: só o teste que reproduz o bug, contra o código antigo. **O CI fica vermelho nesse commit, de propósito**: é a prova de que o teste detecta o problema.
2. `fix(CH-0X): ...`: a correção. O CI volta a ficar verde.

Para ver com os próprios olhos:
```bash
git checkout 1221486 && bash tools/testar.sh --filter "FullyQualifiedName~CH04"   # vermelho
git checkout cafab96 && bash tools/testar.sh --filter "FullyQualifiedName~CH04"   # verde
```

| Etapa | Teste (vermelho) | Correção |
|---|---|---|
| Preparação: integração, caracterização, CI | — | `7e8e7a2`, `e47b4e1`, `63a5e9b` |
| Revisão do PR-118 | — | `35bcfda` |
| CH-02 | `c2d7c37`, `9daa4dd` | `4b136ba` |
| CH-05 | `08e005d` | `ba2b9a6` |
| CH-01 | `3ec2571` | `df63cc3` |
| CH-03 | `38caf1d` | `92f7edc` |
| CH-04 | `1221486` | `cafab96` |
| CNPJ alfanumérico | `6b206e2` | `c83797d`, `a060a6e` |

## Em que ordem ataquei a fila e por quê

**0. Antes de corrigir, proteger.** Montei a suíte de integração contra Oracle real e os **testes de caracterização** (`CaracterizacaoWebServicesTests`), que comparam as respostas dos web services com os exemplos de `tools/exemplos/`. Assim, qualquer correção que mudasse o que os ERPs recebem quebraria um teste.

**1. Revisão do PR-118 primeiro.** Era o que estava mais perto de produção: um PR aberto com "correção" para parte da fila. A revisão mostrou que ele **violava duas regras fiscais** (numeração sem lacunas por prestador e o valor do ISS) e não resolvia os sintomas, em alguns casos só os escondia. Barrar isso evita um incidente novo antes de resolver os antigos.

**2. Depois, pela gravidade do dano:**

| Ordem | Chamado | Por que nessa posição |
|---|---|---|
| 1º | **CH-02**: ORA-00001 e NFS-e duplicada | **Corrompe documento fiscal**: nota duplicada e numeração em risco. Além disso, a correção (reprocessar um lote sem duplicar) é base para a retomada do CH-03 |
| 2º | **CH-05**: cancelamento não atualiza a guia | **Cobrança indevida** ao contribuinte. Veio antes do CH-01 porque o script de correção do CH-02 e o recálculo das guias do CH-01 dependem de o cancelamento atualizar a guia corretamente |
| 3º | **CH-01**: guia diverge por centavos | Cobrança errada, mas de centavos. A fiscalização pediu três respostas (onde está o erro, desde quando, quantos afetados), entregues em relatório unificado com o CH-05 |
| 4º | **CH-03**: lote grande derruba o processamento | Disponibilidade: o pool recicla e afeta todos. Não corrompe dado, porque depois do CH-02 reprocessar é seguro |
| 5º | **CH-04**: consulta com timeout | Desempenho. Durante a investigação apareceram também dois defeitos de correção (tomador vendo nota de outro e `ORA-01722` para todos) |
| 6º | **CNPJ alfanumérico** | Evolução com prazo regulatório. Depende do CH-04 (bind do documento como texto) |

## O que foi feito em cada um (resumo)

| | Causa raiz | Correção | Evidência |
|---|---|---|---|
| **CH-02** | Numeração `MAX(NUMERO)+1` sem trava; RPS sem constraint única (verifica e depois insere); mesmo lote em dois ticks do agendador; lista `static` de resultados compartilhada entre lotes; série vazia virando `NULL`; `MERGE` concorrente da guia | `NUMERACAO_NFSE` com `SELECT ... FOR UPDATE`; `UNIQUE ... ENABLE NOVALIDATE` (sem varrer a tabela); reivindicação atômica do lote; estado por lote | Teste concorrente reproduz `ORA-00001` e a nota duplicada; V001 aplicada em 0,6 s na base de 2 milhões |
| **CH-05** | Trigger com `PRAGMA AUTONOMOUS_TRANSACTION`: recalcula a guia numa transação que não enxerga o cancelamento | Compound trigger: recalcula no `AFTER STATEMENT`, na mesma transação (V002) | Guia de 210 → 150 no teste; prova de que só tirar o `PRAGMA` dá `ORA-04091` |
| **CH-01** | ISS calculado em `Double` com arredondamento bancário no .NET, e a guia recalculando com o `ROUND` do Oracle | `Decimal` + `AwayFromZero`; a guia soma o ISS **gravado** nas notas (V003) | 8 notas, 3 contribuintes, R$ 0,08, de 13/08 a 07/10/2026 |
| **CH-03** | `string +=` em laço (custo quadrático no LOH); CLOB lido com `ExecuteScalar`; lote preso em "processando" para sempre | `StringBuilder`; `OracleClob`; fila de lotes grandes; batimento e retomada automática (V004) | Pico de +1,3 GB → +250 MB; 50 mil RPS recusados: 530 GB alocados e 89 s → 1,1 GB e 4,4 s |
| **CH-04** | Bind `Int64` numa coluna `VARCHAR2` (`TO_NUMBER` na coluna anula o índice); hint `FULL` de 2018; `TRUNC` na data | Bind texto, sem hint, faixa de datas | Plano real: 162 mil → 1.800 buffers. O teste de plano usa estatísticas de produção |
| **CNPJ** | Validador só numérico; `RPS.TOMADOR_CNPJ NUMBER`; `Convert.ToInt64` no XML | DV com ASCII − 48 (um algoritmo para os dois formatos); `RPS.TOMADOR_DOCUMENTO` (V005); saída numérica idêntica | Exemplo oficial `12.ABC.345/01DE-35`; caracterização inalterada |

Cada documento de chamado traz também o **impacto nos dados já gravados** (relatório + script de correção), o **risco** e o **passo a passo de aplicação em produção** (19c, sistema no ar).

**Princípios seguidos em todas as correções:**
- **Correção na camada da causa.** Exemplos: a guia no PL/SQL, o arredondamento no VB.NET, o bind no repositório.
- **Migrations sem lock longo.** Só operações de dicionário (`ADD` de coluna nula, `ENABLE NOVALIDATE`), verificação de objetos inválidos no fim e rollback testado (aplicar, reverter e reaplicar sobre a base de volume).
- **Nota fiscal nunca é alterada.** Correção de dados = recálculo de guia **aberta** ou cancelamento administrativo, sempre com simulação por padrão.
- **Contrato preservado.** Inclusive comportamentos históricos dos quais os clientes dependem, como o documento numérico sem zero à esquerda na resposta.

## O que ficou de fora

- **CH-03, streaming do XML** (ler RPS a RPS com `XmlReader`, em vez do DOM inteiro). A correção escolhida resolve o pico com uma mudança menor. O streaming reduziria ainda mais a memória, mas mexe no leitor inteiro.
- **CH-04, índice com `ID`** para evitar ordenar o período inteiro de um tomador gigante. Medido com índice invisível: o otimizador não o usou nesta base. Fica para quando o monitoramento mostrar tomadores com dezenas de milhares de notas por mês.
- **Problemas fora da fila** ([docs/OUTROS-PROBLEMAS.md](docs/OUTROS-PROBLEMAS.md)): documentados, não corrigidos. Os principais (nota emitida em competência com guia paga e data do RPS sem limite) dependem de regra fiscal.
- **Integração em `net48`:** o runner Windows do GitHub não roda o container Linux do Oracle. Em `net48` roda a suíte unitária; a integração roda em `net8.0`.
- **Scripts de correção de dados** foram validados na base local de volume, não numa cópia de produção.
- **Avisos de dívida técnica:** API obsoleta do Testcontainers e actions em Node 20.

## O que eu faria com mais tempo

1. **Script único de medições** (`tools/medir.sh`): rodar as medições do CH-03 (memória e tempo) e do CH-04 (buffers do plano) no commit vermelho e no verde e imprimir a tabela antes/depois. Hoje cada medição é reproduzível pelos testes e comandos descritos nos documentos (o custo por RPS do lote já tem teste próprio, ver `CH-02.md`, seção Desempenho), mas não num único comando.
2. **Levar à área fiscal** os itens 1 e 2 de `OUTROS-PROBLEMAS.md` (guia complementar ou recusa; janela de datas do RPS) e implementar a decisão.
3. **Observabilidade:** métricas por código de retorno (`E020`, `E060`, `E999`) e por prestador, duração e memória por lote e lotes em `SITUACAO = 2`. Os relatórios de `db/relatorios/` viram alertas agendados.
4. **Streaming do lote** (CH-03) e **SQL Plan Baseline** para as consultas críticas (CH-04).
5. Atualizar o Testcontainers e as actions, e configurar a conexão para falhar na inicialização quando a variável não existir fora de desenvolvimento.
