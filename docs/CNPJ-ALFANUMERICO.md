# Evolução: CNPJ alfanumérico

| | |
|---|---|
| **Norma** | IN RFB nº 2.229/2024: CNPJs alfanuméricos a partir de julho de 2026 |
| **Formato** | 12 posições `[0-9A-Z]` (8 da raiz + 4 da ordem) + **2 dígitos verificadores numéricos**. Exemplo oficial: `12.ABC.345/01DE-35` |
| **Exigência** | Prestadores e tomadores com o novo formato funcionam em todo o fluxo, e **quem já integra não percebe diferença** |
| **Camadas** | Domínio (`ValidadorDocumento.vb`), Dados (`RpsRepositorio`, `NfseRepositorio`), Serviços (`XmlNfseBuilder`), banco (`V005`) |
| **Testes** | `NotaCarioca.Testes/CnpjAlfanumericoTests.cs` (23 casos) e `NotaCarioca.TestesIntegracao/CnpjAlfanumericoFluxoTests.cs` (5, Oracle real) |
| **Commits** | `6b206e2` (testes, vermelho) → `c83797d` (implementação) |

## Mapa do impacto (levantado antes de alterar)

| Ponto | Antes | Problema com letra |
|---|---|---|
| `ValidarCnpj` | `IsNumeric` + `CInt` em cada posição | **Recusava** qualquer CNPJ alfanumérico (E020) |
| `ValidarCpfOuCnpj` / `SomenteDigitos` | Descartava todo não-dígito | `'12ABC34501DE35'` virava `'1234501 35'`, um documento de outro tamanho. E lixo era aceito: `'11444777000161#'` passava como válido |
| `RPS.TOMADOR_CNPJ` | `NUMBER(14)`, gravado com `ParaNumero` (`CLng`) | Não comporta letra |
| `NFSE.TOMADOR_DOCUMENTO` | `VARCHAR2(14)` | ✅ Já comporta |
| `CONTRIBUINTES.DOCUMENTO` | `VARCHAR2(14)` | ✅ Já comporta. O prestador é identificado pela **inscrição municipal**, então o fluxo do prestador alfanumérico já funcionava (o teste passou antes da correção) |
| `XmlNfseBuilder` | `Convert.ToInt64(TOMADOR_DOCUMENTO)` | `FormatException` ao montar qualquer resposta com a nota |
| Consultas (`ConsultarNfse`, `ConsultarNfseServicoTomado`) | Bind de `SomenteDigitos` (o bind numérico foi corrigido no CH-04) | Procurariam outro documento |
| WSDL | `inputXML` é `string`, sem XSD | ✅ Contrato inalterado |

## Regras implementadas

**Dígito verificador.** É o mesmo módulo 11 do CNPJ numérico, com pesos 5..2,9..2 e 6..2,9..2. Cada caractere vale o **código ASCII − 48**: `'0'..'9'` = 0..9, `'A'` = 17 … `'Z'` = 42. Para um CNPJ só de dígitos o resultado é idêntico ao anterior, e por isso **não existem dois algoritmos**. Os dois DVs são sempre numéricos.

**Normalização** (decisão tomada no desafio):

| Entrada | Tratamento |
|---|---|
| espaço, `.`, `/`, `,`, `-` | removidos (máscara) |
| letras minúsculas | convertidas para maiúsculas (`12abc…` → `12ABC…`) |
| letras `A-Z` | fazem parte do documento |
| **qualquer outro caractere** (`#`, `_`, `(`, letra acentuada…) | **documento inválido (E020)**. Antes era ignorado |
| CPF | continua só numérico (CPF com letra = inválido) |

O documento é **gravado e comparado** normalizado. Por exemplo, `12.abc.345/01de-35` vira `12ABC34501DE35`.

**Saída (XML).** O documento numérico continua saindo **exatamente como hoje**, sem zeros à esquerda (`1234567000195`, o comportamento de referência do exemplo `05`). O alfanumérico sai como gravado.

## Banco: V005

```sql
ALTER TABLE RPS ADD (TOMADOR_DOCUMENTO VARCHAR2(14));   -- só dicionário: instantâneo
ALTER PACKAGE PKG_NFSE COMPILE BODY;                     -- o ADD invalida o corpo (UPDATE RPS)
-- + verificação: falha (-20005) se sobrar objeto inválido
```

- A aplicação grava `TOMADOR_DOCUMENTO` **para todos** e continua preenchendo `TOMADOR_CNPJ`/`TOMADOR_CPF` para os **numéricos**: relatórios e integrações que leem as colunas antigas não mudam. Para o alfanumérico, `TOMADOR_CNPJ` fica nulo.
- **Sem carga retroativa.** Linhas antigas ficam com a coluna nova nula; o documento delas está nas colunas numéricas e na NFS-e.
- **Converter `TOMADOR_CNPJ` para texto foi descartado.** O Oracle não muda o tipo de uma coluna `NUMBER` com dados: seria preciso copiar centenas de milhões de linhas (ou usar `DBMS_REDEFINITION`), e isso quebraria quem lê a coluna como número.
- **Invalidação do `PKG_NFSE`.** Medido localmente: o `ADD` deixa o corpo do pacote inválido. O pacote não tem estado, então a recompilação automática não causaria `ORA-04068`; mesmo assim, a migration recompila logo e confere.
- **Rollback:** `SET UNUSED` (instantâneo) + recompilação. Atenção: o documento de RPS com tomador alfanumérico só existe nessa coluna e na NFS-e.

## Compatibilidade: o que muda para quem já integra

| Situação | Antes | Depois |
|---|---|---|
| CNPJ/CPF numérico, com ou sem máscara | aceito | **aceito, igual** |
| Resposta com documento numérico | sem zeros à esquerda | **igual** |
| CNPJ alfanumérico | E020 | aceito |
| Documento com caractere estranho (`11444777000161#`) | aceito (o caractere era ignorado) | **E020** |
| Documento numérico com letra sobrando (`11444777000161X`) | aceito | **E020** |

As duas últimas linhas são a **única mudança de comportamento** para clientes atuais, e é intencional: o sistema deixa de aceitar como válido um documento que não é. Antes do deploy, o relatório `db/relatorios/cnpj_alfa_documentos_que_passam_a_ser_recusados.sql` lê os lotes recebidos nos últimos N dias e lista, por inscrição municipal, quem envia documentos assim. Esses contribuintes devem ser avisados antes da mudança. Na base local, nenhum caso foi encontrado.

## Testes

| Teste | Antes (`6b206e2`) | Depois |
|---|---|---|
| Exemplo oficial e outros CNPJs alfanuméricos válidos (com máscara, minúsculas, espaço e vírgula) | ❌ 7 recusados | ✅ |
| Alfanuméricos inválidos (DV errado, letra no DV, 13 e 15 posições, acento, todos iguais) | ✅ | ✅ |
| Numéricos com e sem máscara, CPF | ✅ | ✅ (proteção contra regressão) |
| Caractere fora do padrão → inválido | ❌ 4 aceitos | ✅ |
| Lote com tomador alfanumérico vira NFS-e com o documento oficial; RPS com `TOMADOR_DOCUMENTO` e `TOMADOR_CNPJ` nulo | ❌ E020 | ✅ |
| Tomador alfanumérico aparece em `ConsultarLoteRps`, `ConsultarNfseServicoTomado` e `ConsultarNfse` (filtro por tomador) | ❌ | ✅ |
| Prestador alfanumérico emite, consulta e cancela | ✅ (já funcionava) | ✅ |
| `11444777000161#` → E020 e nenhuma nota | ❌ nota emitida | ✅ |
| Tomador numérico: RPS continua com `TOMADOR_CNPJ` preenchido | (novo) | ✅ |

Os testes de caracterização (`CaracterizacaoWebServicesTests`, que comparam as respostas com `tools/exemplos`) continuam passando: o contrato dos clientes numéricos não mudou. A suíte completa tem 47 testes unitários (1 ignorado) e 45 de integração, todos passando, e o CI está verde (`c83797d`).

```bash
bash tools/testar.sh --filter "FullyQualifiedName~CnpjAlfanumerico"
```

## Aplicação em produção

1. **Antes:** rodar o relatório de documentos que passam a ser recusados e avisar os contribuintes listados.
2. **V005**, a qualquer hora: o `ADD` é instantâneo e a recompilação dura frações de segundo.
3. **Deploy da aplicação.** A aplicação nova **exige a V005** (grava a coluna), então a V005 vai antes.
4. **Depois:** acompanhar o volume de E020 por contribuinte nos primeiros dias.

## Fora do escopo (registrado)

- Integrações externas que leiam `RPS.TOMADOR_CNPJ` precisam passar a ler `TOMADOR_DOCUMENTO` para enxergar os tomadores alfanuméricos.
- `SomenteDigitos` e `ParaNumero` continuam existindo: o segundo só é chamado para documentos numéricos.
