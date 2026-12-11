# Outros problemas encontrados (fora da fila)

Encontrados durante o trabalho nos chamados e na varredura final do código. **Nenhum foi corrigido.**
Os dois primeiros dependem de **regra fiscal** que não cabe à sustentação definir sozinha. Cada item
diz o que foi **provado** e o grau de certeza de que é um defeito.

| # | Problema | Comportamento | É defeito? | Casos na base de 2 milhões |
|---|---|---|---|---|
| 1 | Nota emitida em competência com **guia paga**: o ISS dela não é cobrado | Provado com teste | **Quase certo** | 0 |
| 2 | **Data de emissão do RPS sem limite** (passado e futuro) | Provado com teste | Futura: **certo**. Antiga: **depende do prazo legal** | 0 |
| 3 | Cancelamento **ignora o CNPJ** do pedido | Provado com teste | **Observação** | — |
| 4 | Menores: senha de desenvolvimento como padrão; avisos de API obsoleta | Lido no código | Dívida técnica | — |

As reproduções abaixo usam os helpers da suíte de integração (`Cenario`, `ProcessadorLoteRps`).
Foram executadas num teste temporário contra o Oracle do Testcontainers e removidas depois, porque
a decisão foi documentar, não proteger o comportamento atual.

---

## 1. Nota emitida em competência com guia paga: ISS não cobrado

**Reprodução:**
1. Prestador novo emite 1 nota em 12/2026 (ISS R$ 30,00). A guia de 12/2026 é criada com R$ 30,00.
2. A guia é paga (`UPDATE GUIAS SET SITUACAO = 'P'`).
3. O mesmo prestador envia outro RPS com data de 12/2026. O lote é processado **com sucesso** e a nota é emitida (ISS R$ 30,00).

**Resultado:** a soma do ISS das notas normais da competência é R$ 60,00, e a guia paga continua com R$ 30,00. **Não existe guia, aberta ou paga, para os outros R$ 30,00.**

**Causa:** o `PKG_GUIA.recalcular_guia` só atualiza guia aberta:
```sql
WHEN MATCHED THEN UPDATE SET g.VALOR_ISS = s.VALOR ... WHERE g.SITUACAO = 'A'
```
Isso é **correto** para a guia paga, que não pode mudar de valor depois do pagamento. O que falta é tratar a diferença.

**Por que é quase certo que é defeito:** o próprio sistema protege a guia paga no **cancelamento** (`E053`: não se cancela nota de competência com guia paga), mas não na **emissão**. Pelas regras do enunciado, a guia é "a soma do ISS das notas normais e não retidas da competência", e depois de uma emissão assim essa igualdade deixa de valer, sem nenhum aviso.

**Como acontece na prática:** um prestador paga a guia de setembro no dia 2 de outubro e, no dia 3, envia um lote com RPS emitidos em 29/09.

**Medição:** `guias pagas cujo ISS das notas é maior que a guia` = **0** na base local. O mesmo SQL serve de monitoramento em produção:
```sql
SELECT g.PRESTADOR_ID, g.COMPETENCIA, g.VALOR_ISS AS GUIA,
       (SELECT SUM(n.VALOR_ISS) FROM NFSE n
         WHERE n.PRESTADOR_ID = g.PRESTADOR_ID AND n.COMPETENCIA = g.COMPETENCIA
           AND n.SITUACAO = 'N' AND n.ISS_RETIDO = 'N') AS NOTAS
  FROM GUIAS g
 WHERE g.SITUACAO = 'P'
   AND g.VALOR_ISS < (SELECT NVL(SUM(n.VALOR_ISS), 0) FROM NFSE n
                       WHERE n.PRESTADOR_ID = g.PRESTADOR_ID AND n.COMPETENCIA = g.COMPETENCIA
                         AND n.SITUACAO = 'N' AND n.ISS_RETIDO = 'N');
```

**Caminhos possíveis (decisão da área fiscal):**
- **Guia complementar:** uma nova guia aberta com a diferença. Isso muda o modelo, que hoje tem uma guia por prestador e competência (`UNIQUE`).
- **Recusar o RPS** de competência com guia paga, com um código de erro novo. Isso muda o contrato.
- No mínimo, **alertar** com a consulta acima, até a decisão.

---

## 2. Data de emissão do RPS sem limite

**Reprodução:** um lote com 2 RPS, um com `DataEmissao` 15/03/2019 e outro com 20/01/2031, foi **processado com sucesso** (situação 4):

| Nota | Competência | Emitida em | Guia criada |
|---|---|---|---|
| 1 | 03/2019 | hoje | 03/2019, **aberta, vencimento 10/04/2019** |
| 2 | 01/2031 | hoje | 01/2031, aberta, vencimento 10/02/2031 |

**Causa:** a competência é o mês da `DataEmissao` informada no RPS (`Competencia.PrimeiroDia(rps.DataEmissao)` no `ProcessadorLoteRps`), e não há validação nenhuma da data. A `DT_EMISSAO` da nota é `SYSDATE`.

**Grau de certeza:**
- **Data futura: defeito.** Um RPS não pode ter sido emitido depois de recebido. A nota cai numa competência que nem começou: a guia vence em 2031 e a nota pode ser cancelada até 2031.
- **Data antiga: provável, mas depende do prazo legal** para converter um RPS em NFS-e, que não está no enunciado nem no código. O efeito é ruim de qualquer forma: o contribuinte recebe na hora uma guia **vencida há anos** e já está fora do prazo de cancelamento. Se a guia daquela competência estiver paga, cai no problema 1.

**Medição na base local:** notas com competência posterior ao mês da emissão = **0**; com competência mais de 12 meses antes da emissão = **0**.

**Correção proposta:**
- Recusar `DataEmissao` posterior ao **recebimento do lote**. É o critério seguro, porque o processamento pode acontecer depois.
- Recusar `DataEmissao` anterior ao prazo legal.

As duas recusas precisam de um código de erro novo no catálogo (`CodigosRetorno`) e mudam o contrato para ERPs com relógio errado. Antes do deploy, vale medir nos lotes recebidos quantos RPS cairiam nessas regras.

---

## 3. Cancelamento ignora o CNPJ do pedido (observação)

**Reprodução:** o pedido de cancelamento com a inscrição municipal correta e `<Cnpj>00000000000000</Cnpj>` **cancelou a nota**. A confirmação devolve o CNPJ `00000000000000`.

**Causa:** o `CancelamentoNfseServico` lê o CNPJ só para ecoar na resposta. O prestador é identificado pela inscrição municipal.

**Por que é só observação:** nesta réplica, **todas** as operações (envio de lote e consultas) identificam o prestador só pela inscrição municipal, e não há autenticação. No sistema real, a identidade vem do **certificado digital** da requisição SOAP, e o CNPJ do XML é redundante. Sobra uma inconsistência: a confirmação de um ato fiscal mostra um CNPJ que não é do prestador.

**Correção, se decidida:** recusar com `E010` quando o CNPJ informado não for o do prestador. Isso muda o contrato para ERPs que hoje mandam o campo errado ou vazio.

---

## 4. Menores

- **Senha de desenvolvimento como padrão** (`OracleHelper.ConexaoPadrao`). Só vale sem a variável `NFSE_CONNECTION_STRING`, mas um servidor mal configurado tentaria conectar com ela. O melhor é falhar na inicialização se a variável não existir fora de desenvolvimento.
- **Avisos no build e no CI:** construtor obsoleto do Testcontainers (`AmbienteOracle`) e actions do GitHub em Node 20, que está sendo descontinuado. Não afetam o resultado hoje.

## Investigado e descartado

- **Código de verificação repetido:** 19.490 códigos repetidos na base de 2 milhões, mas são **artefato do script de carga** (`06_seed_volume.sql` gera os códigos com hash). O sistema gera 9 caracteres aleatórios (`DBMS_RANDOM.STRING('X', 9)`), e nenhuma nota emitida pela aplicação nos testes se repetiu. O código não é único por definição: a nota é identificada por prestador + número.
