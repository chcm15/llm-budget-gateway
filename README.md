# llm-budget-gateway

Gateway de LLM em .NET que controla o custo por chave: orçamento como código, limites por chave e troca automática de provedor.

Projeto de estudo pessoal, com dados sintéticos.

## Problema

Quando vários times usam LLM pela mesma conta, o custo só aparece na fatura do fim do mês e ninguém sabe quem gastou o quê. Uma requisição grande pode estourar o orçamento sozinha, e uma queda do provedor derruba todos os sistemas que dependem dele.

O gateway fica entre os sistemas e o provedor. Cada time recebe uma chave virtual com orçamento mensal, modelos permitidos e limites. O gateway calcula o custo de cada chamada, avisa quando o gasto chega a 90%, bloqueia ao chegar a 100% e troca de provedor quando o principal falha.

## Arquitetura

```mermaid
flowchart TD
    A["Cliente: POST /v1/chat/completions com chave virtual"] --> B{"SHA-256 da chave está no budgets.json?"}
    B -->|"não"| R1["401 invalid_api_key"]
    B -->|"sim"| C{"Dentro do limite por minuto da chave?"}
    C -->|"não"| R2["429 rate_limit_exceeded"]
    C -->|"sim"| D{"Modelo permitido e tokens dentro do limite?"}
    D -->|"não"| R3["403 model_not_allowed ou 400 token_limit_exceeded"]
    D -->|"sim"| E{"Custo máximo estimado cabe no saldo do mês?"}
    E -->|"não"| R4["429 insufficient_quota"]
    E -->|"sim"| F["Provedor primário: timeout por tentativa, retry e circuit breaker"]
    F -->|"falha ou timeout"| G["Provedor secundário"]
    F -->|"resposta"| H["Custo real gravado no SQLite"]
    G --> H
    H --> I{"Gasto passou de 90% pela primeira vez no mês?"}
    I -->|"sim"| J["Alerta: log estruturado e webhook opcional"]
    I -->|"não"| K["200 com cabeçalho X-Gateway-Provider"]
    J --> K
```

O código fica em `src/LlmBudgetGateway`, em quatro pastas: `Budgets` (leitura e validação do orçamento), `Accounting` (tokens, custo, razão em SQLite, checagem prévia e alertas), `Providers` (provedores falsos, cliente compatível com OpenAI e fallback) e `Api` (autenticação, rate limit e endpoints).

## Como rodar

Precisa só do .NET SDK 10: rode `dotnet run --project src/LlmBudgetGateway` na raiz. Não usa chave paga nem rede, porque os dois provedores são falsos e rodam dentro do processo. O gateway sobe em `http://localhost:5380`. Chaves de demonstração (o `budgets.json` guarda só o hash delas):

| Chave | Orçamento | Modelos | Req/min | Limite por req |
|---|---|---|---|---|
| `demo-team-alpha` | US$ 5,00 | modelo-a, modelo-b | 60 | 4000 |
| `demo-team-beta` | US$ 1,00 | modelo-b | 10 | 2000 |
| `demo-team-trial` | US$ 0,01 | modelo-a | 5 | 1000 |

```bash
CHAVE=demo-team-alpha
curl -i http://localhost:5380/v1/chat/completions \
  -H "Authorization: Bearer $CHAVE" -H "Content-Type: application/json" \
  -d '{"model":"modelo-a","messages":[{"role":"user","content":"Resuma este texto"}]}'
```

```powershell
$chave = "demo-team-alpha"
$corpo = '{"model":"modelo-a","messages":[{"role":"user","content":"Resuma este texto"}]}'
Invoke-RestMethod -Method Post -Uri http://localhost:5380/v1/chat/completions -Headers @{ Authorization = "Bearer $chave" } -ContentType "application/json" -Body $corpo
```

A resposta segue o formato da API compatível, sem streaming, e traz os cabeçalhos `X-Gateway-Provider` (quem atendeu), `X-Gateway-Cost-Usd` e `X-Gateway-Budget-Remaining-Usd`. Outros cenários:

- Modelo não permitido: `demo-team-beta` com `modelo-a` recebe 403.
- Checagem prévia: `demo-team-trial` sem `max_tokens` recebe 429, porque o pior caso (cerca de US$ 0,0125) passa do saldo de US$ 0,01. Com `"max_tokens": 50` a chamada passa.
- Fallback: suba com `FakeProviders__Primary__FailureRate=1` e o cabeçalho passa a mostrar `fake-secondary`. Com `FakeProviders__Primary__DelayMs=10000` o primário estoura o timeout.
- Uso e saldo por chave em `GET /admin/usage`, e saúde em `GET /health`:

```bash
GATEWAY_ADMIN_KEY=demo-admin dotnet run --project src/LlmBudgetGateway
ADMIN=demo-admin   # em outro terminal
curl http://localhost:5380/admin/usage -H "Authorization: Bearer $ADMIN"
```

Provedor real é opcional. Exporte `UPSTREAM_BASE_URL` (qualquer API compatível com OpenAI), `UPSTREAM_API_KEY` e `UPSTREAM_MODEL`: ele vira o primário e o falso continua como secundário. O webhook de alerta vem de `ALERT_WEBHOOK_URL`. As variáveis estão em `.env.example`; o .NET não lê `.env` sozinho, então exporte antes de rodar.

## Orçamento como código

O arquivo `src/LlmBudgetGateway/budgets.json` define os preços e as regras de cada chave:

```json
{
  "alertAtPercent": 90,
  "models": {
    "modelo-a": { "inputPerMillion": 4.20, "outputPerMillion": 12.60 },
    "modelo-b": { "inputPerMillion": 0.70, "outputPerMillion": 2.30 }
  },
  "keys": [
    {
      "name": "team-alpha",
      "sha256": "8bcdd53c35a6ff1e6425bf3d603a3fa1ac5320d852922beb6ef60112586ad7bb",
      "monthlyBudgetUsd": 5.00,
      "allowedModels": ["modelo-a", "modelo-b"],
      "requestsPerMinute": 60,
      "maxTokensPerRequest": 4000
    }
  ]
}
```

A tabela de preços é fictícia, em dólares por milhão de tokens, e não corresponde a nenhum provedor. O arquivo é validado na inicialização: campo faltando, campo desconhecido (erro de digitação), hash que não é SHA-256, orçamento zero ou negativo e modelo sem preço impedem o gateway de subir, e a mensagem lista todos os problemas de uma vez. Para cadastrar uma chave nova, gere o hash com `printf '%s' 'demo-nova-chave' | sha256sum`.

## Decisões

- **Só o hash da chave fica guardado.** Se o arquivo vazar, as chaves não vazam. Chaves reais devem ser longas e aleatórias; por isso SHA-256 sem salt basta, ao contrário de senha.
- **Checagem prévia pelo pior caso, com reserva.** O custo real só se conhece depois da resposta. Antes da chamada, o gateway soma a entrada estimada e o `max_tokens` (que ele mesmo limita quando o cliente não envia) e reserva esse valor até gravar o custo real. Assim duas requisições simultâneas não passam juntas do teto.
- **Dinheiro em micro dólares inteiros, arredondado para cima.** A soma não acumula erro de ponto flutuante, e o razão nunca cobra a menos.
- **Alerta único garantido pelo banco.** A tabela de alertas tem chave primária (chave, mês, limiar). O alerta sai uma vez só, mesmo com requisições concorrentes ou depois de reiniciar.
- **Resiliência no HttpClient, fallback no gateway.** O handler padrão do `Microsoft.Extensions.Http.Resilience` já traz timeout por tentativa, retry exponencial com jitter só para erros transitórios (rede, timeout, 408, 429 e 5xx) e circuit breaker. Escolher o próximo provedor é regra do gateway, por isso fica no `ProviderRouter`.
- **Provedor falso como `HttpMessageHandler`.** O falso entra no lugar do socket. O cliente HTTP e o pipeline de resiliência são os mesmos do provedor real, e os testes exercitam retry e timeout de verdade, sem rede.
- **Rate limiter nativo do ASP.NET Core, particionado pela chave.** Janela fixa de um minuto por chave, sem dependência externa. A autenticação roda antes, então a partição é a chave e não o IP.
- **Configuração inválida impede a subida.** Erro de orçamento descoberto em produção custa dinheiro. É melhor falhar no deploy com uma mensagem clara.
- **SQLite.** Um arquivo, sem servidor, suficiente para o razão de uso de uma instância.

## Testes

Rode `dotnet test` na raiz. São 22 testes xUnit: unitários para custo e validação, e de integração com `WebApplicationFactory`, provedores falsos, relógio controlado e um receptor de webhook em memória. Nenhum teste usa rede. Eles cobrem chave desconhecida, modelo não permitido, limite de tokens, cálculo de custo, alerta a 90% uma vez por mês, bloqueio a 100%, checagem prévia, fallback por erro 5xx e por timeout, retry só em erro transitório, rate limit por chave, rota administrativa e configuração inválida. O CI (`.github/workflows/ci.yml`) roda build e testes e faz a varredura de segredos com gitleaks.

## Limitações e próximos passos

- Sem streaming (`"stream": true` recebe 400) e tokens estimados por caracteres, cerca de 4 por token. Próximos passos: SSE com a contagem no fim e tokenizador por modelo.
- Reservas e rate limit ficam em memória e valem para uma instância. Para várias, usar Redis ou banco com transação.
- O retry de um POST pode gerar cobrança dupla no provedor real se a primeira tentativa foi processada depois do timeout.
- O webhook é enviado durante a requisição, com timeout de 3 segundos, e o orçamento só é lido na inicialização. Próximos passos: fila com reenvio e recarga sem reiniciar.
- Uma única chave administrativa, por variável de ambiente. Próximo passo: identidade de verdade (OIDC).

## Licença

MIT. Veja [LICENSE](LICENSE).
