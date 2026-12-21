# Contratos com outros repositórios

Contratos escritos pelos consumidores deste repositório e conferidos no CI dos dois lados
([ADR-0039](../docs/adr/0039-contrato-com-o-servico-de-contas.md)).

| Arquivo | Provedor | Consumidores | Lado do consumidor | Lado do provedor |
|---|---|---|---|---|
| `budgetplus.account.api.json` | `budgetplus.account.api` | `transactions`, `reporting` | `services/*/tests/*IntegrationTests/ConsumerContracts/` | testes da categoria `Contract` do `budgetplus.account.api` |

## Formato

```json
{
  "provider": "budgetplus.account.api",
  "state": "Os dados que o provedor monta antes; daqui saem os marcadores ({cardId}...).",
  "interactions": [
    {
      "id": "cartao-pelo-id",
      "consumers": ["transactions", "reporting"],
      "request": "GET /credit-cards/{cardId}",
      "auth": "user",
      "status": 200,
      "body": { "id": "uuid", "cycles": [ { "fromDueMonth": "month?", "dueDay": "integer" } ] }
    }
  ]
}
```

- `auth`: `user` (token do usuário dono dos dados do `state`) ou `service <escopo>` (token de serviço com o escopo).
- `body`: só os campos que algum consumidor lê. Sem `body`, o consumidor só usa o status (um 404, por exemplo).
- Tipos: `uuid`, `string`, `integer`, `number`, `boolean`, `date` (aaaa-mm-dd), `month` (aaaa-mm) e `enum(A,B)`. Com
  `?` no fim, o campo pode vir `null`, mas precisa vir.
- Lista: um item só, com a forma que todos os itens da resposta seguem. O provedor precisa responder a lista com ao
  menos um item.

## Ao mudar

- Campo novo lido de uma resposta, ou chamada nova ao provedor: entra aqui e no mapa do teste do consumidor
  (`AccountApiConsumerTests`). Se o provedor ainda não entrega o campo, o PR dele vem antes.
- Campo que nenhum consumidor lê mais: sai daqui antes de o provedor tirá-lo.
