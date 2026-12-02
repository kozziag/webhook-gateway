# Webhook gateway: Calendly to Salesforce

Private repository: https://github.com/SpendSail/webhook-gateway

This package lives in a private GitHub repository. The link only works for people who have been invited. It does not appear in GitHub search.

Customer walkthrough, with every deploy and setup step: [docs/deploy-guide.html](docs/deploy-guide.html).

## Start here

Deploy the Azure resources, publish the function, then open `/setup` and follow the page. The chapters below are the technical reference. A short walkthrough is in [scripts/Setup-Wizard.md](scripts/Setup-Wizard.md).

When `infra/main.bicep` is reachable at a public HTTPS URL, Deploy to Azure uses that file:

[![Deploy to Azure](https://aka.ms/deploytoazurebutton)](https://portal.azure.com/#create/Microsoft.Template/uri/<url-encoded-raw-url-of-infra/main.bicep>)

This repository does not have a public raw URL yet, so deploy with the Azure CLI:

```bash
az deployment group create --resource-group <resource-group> --template-file infra/main.bicep --parameters infra/parameters.dev.json
```

Proof-of-concept resource group:

```bash
az deployment group create --resource-group rg-webhook-gateway --template-file infra/main.bicep --parameters infra/parameters.dev.json
```

Publish the .NET 10 isolated build to the Flex Consumption app, then open `https://<function-app>.azurewebsites.net/setup`.

Azure Function validates provider webhooks. Power Automate maps a normalized envelope and writes Salesforce. Calendly is the first provider. The function is not hard-wired to Calendly's field names beyond signature verification and reading `event` plus `payload.uri` for the idempotency key.

Proof of concept deployed in Azure subscription **KGTesting**, resource group `rg-webhook-gateway`. That subscription had no Key Vault, so this deployment created `kv-wh-2lysplcpsnrhy`. SpendSail Dev has vaults, and they were left unused because they are in a different subscription.

| Resource | Name |
| --- | --- |
| Function App | `func-webhooks-dev-2lysplcpsnrhy` |
| Webhook URL | `https://func-webhooks-dev-2lysplcpsnrhy.azurewebsites.net/api/webhooks/calendly` |
| Key Vault | `kv-wh-2lysplcpsnrhy` |
| Storage | `st2lysplcpsnrhy` |
| Idempotency table | `WebhookIdempotency` |

Power Automate environment **DemoEnv**, maker **kg@spendsail.com**. Import [power-automate/CalendlyToSalesforce.zip](power-automate/CalendlyToSalesforce.zip). The step-by-step designer guide is [power-automate/CalendlyToSalesforce.md](power-automate/CalendlyToSalesforce.md).

## Where the Salesforce fields are set

`Integration_Event__c` and fields such as `External_Id__c` are not configured in the Azure Function. The function never mentions Salesforce. They are set in two places:

1. **Salesforce.** The object and fields must exist before a record can be saved. Deploy [salesforce](salesforce) with the Salesforce CLI (`sf project deploy start --source-dir force-app` from that folder), or create the same object and fields in Setup. A customer who already has an object does not deploy this one. They change the object and field API names in the flow instead.
2. **Power Automate.** The Get records, Create record, and Update record actions are where those API names are selected. That is the only place the mapping is edited. After import, open the flow and confirm the Salesforce connection and the object `Integration Event`.

Nothing else needs those names. Key Vault holds the Calendly signing key and the gateway key, not Salesforce fields.

## 1. Architecture

```
Calendly
  POST /api/webhooks/calendly
  header Calendly-Webhook-Signature
        |
        v
Azure Function (anonymous HTTP, HMAC is the trust boundary)
  provider from the route
  signing secret from Key Vault (managed identity) or local config
  HMAC-SHA256 over the raw body
  timing-safe compare
  timestamp window
  idempotency row in Azure Table
        |
        | only after the signature is valid and the row is claimed
        v
Power Automate "When an HTTP request is received"
  gateway key header
  parse, validate, map
  Salesforce get + create or update
        |
        v
Salesforce placeholder object
```

The provider is chosen from the URL, not the body, so the raw bytes stay intact until after HMAC.

Normalized body posted to Power Automate:

```json
{
  "source": "calendly",
  "eventType": "invitee.created",
  "correlationId": "guid",
  "receivedTimestamp": "2026-01-01T00:00:00.0000000+00:00",
  "idempotencyKey": "calendly:invitee.created:https://api.calendly.com/scheduled_events/EVENT/invitees/INVITEE",
  "payload": {}
}
```

`payload` is the original Calendly JSON. Power Automate owns the Salesforce mapping.

## 2. Sequence

```mermaid
sequenceDiagram
    participant Calendly
    participant Function as AzureFunction
    participant Kv as KeyVault
    participant Table as IdempotencyTable
    participant Pa as PowerAutomate
    participant Sf as Salesforce

    Calendly->>Function: POST /api/webhooks/calendly raw body plus signature
    Function->>Kv: Get Calendly signing secret via managed identity
    Function->>Function: HMAC-SHA256 of t dot rawBody, timing-safe compare, timestamp window
    alt Invalid signature or stale timestamp
        Function-->>Calendly: 401 or 403, no Power Automate call
    else Valid
        Function->>Table: Insert Processing by source plus invitee URI
        alt Already succeeded
            Function-->>Calendly: 200 duplicate
        else Claimed
            Function->>Pa: POST normalized envelope plus gateway key
            Pa->>Pa: Parse, validate, map invitee.created
            Pa->>Sf: Create or update placeholder record by external id
            Pa-->>Function: 200 or 4xx or 5xx
            Function->>Table: Mark Succeeded or Failed
            Function-->>Calendly: 200, or 502 or 504 so Calendly retries
        end
    end
```

## 3. Components

| Piece | Role |
| --- | --- |
| `IWebhookProvider` | Signature header, algorithm, signed content, timestamp rule, and how to read an idempotency key. |
| `CalendlyWebhookProvider` | First provider. A later source is a new class registered in `Program.cs`. |
| `KeyVaultOrConfigurationSecretProvider` | Key Vault when `KeyVaultUri` is set. Local configuration only when it is empty. Values are not logged. Cached in memory for five minutes. |
| `TableIdempotencyStore` | Azure Table. Partition is the source. Row key is SHA-256 of the idempotency key. |
| `PowerAutomateForwarder` | POST the envelope with `X-Correlation-Id` and `X-Webhook-Gateway-Key`. Timeout default 12 seconds. |
| `WebhookIngressService` | Status codes, claim, forward, complete. |
| `WebhookFunction` | `POST /api/webhooks/{provider}`. Copies the raw body before any JSON parse. |
| `SetupFunction` | `GET /setup` and the setup APIs. Writes require header `X-Setup-Key`. |
| Power Automate flow | Parse, business checks, Salesforce placeholder write, Try / Catch / Finally. |

## 4. Azure Function source

Project: [src/WebhookGateway](src/WebhookGateway)

| Path | Purpose |
| --- | --- |
| `Functions/WebhookFunction.cs` | HTTP trigger |
| `Ingress/WebhookIngressService.cs` | Request pipeline |
| `Providers/CalendlyWebhookProvider.cs` | Calendly HMAC and event id |
| `Providers/IWebhookProvider.cs` | Provider contract |
| `Security/SignatureComparer.cs` | Timing-safe hex compare |
| `Security/KeyVaultOrConfigurationSecretProvider.cs` | Secrets |
| `Idempotency/TableIdempotencyStore.cs` | Duplicate handling |
| `Forwarding/PowerAutomateForwarder.cs` | Call the cloud flow |
| `Program.cs` | Dependency injection |

Add a provider by implementing `IWebhookProvider` and adding `services.AddSingleton<IWebhookProvider, YourProvider>()` in `Program.cs`. Add a `Webhook:Providers:<name>` config section with the Key Vault secret name and timestamp limits.

## 5. Configuration

`appsettings.json` holds defaults and empty secrets. Azure App Settings use the same keys with `__` as the nesting separator. Copy `src/WebhookGateway/local.settings.json.example` to `local.settings.json` for local runs. `local.settings.json` is gitignored.

| Setting | Purpose |
| --- | --- |
| `KeyVaultUri` | Vault URI. When set, local signing keys are ignored. |
| `Webhook__Providers__calendly__SigningSecretName` | `webhooks--calendly--signing-key` |
| `Webhook__Providers__calendly__SigningKey` | Local only. Leave unset in Azure. |
| `Webhook__Providers__calendly__TimestampToleranceSeconds` | `180` |
| `Webhook__Providers__calendly__FutureSkewSeconds` | `60` |
| `Webhook__InFlightWindowSeconds` | `30` |
| `Webhook__MaxBodyBytes` | `262144` |
| `PowerAutomate__EndpointUrl` | Flow trigger URL. Key Vault reference in Azure. |
| `PowerAutomate__GatewayKeySecretName` | `webhooks--power-automate--gateway-key` |
| `PowerAutomate__GatewayKey` | Local only. |
| `PowerAutomate__TimeoutSeconds` | `12` |
| `Idempotency__TableName` | `WebhookIdempotency` |
| `Idempotency__TableEndpoint` | `https://<account>.table.core.windows.net` when using managed identity |
| `Idempotency__ConnectionString` | Local Azurite only. Leave empty in Azure. |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | Application Insights |

Dev, test, and production are separate resource groups (`environmentName` is `dev`, `test`, or `prod`), separate vaults, and separate Power Automate environments. DemoEnv is the proof-of-concept environment.

## 6. Key Vault

RBAC vault (not access policies). The setup page writes these secrets. Do not put the values in Bicep, git, or the setup page responses.

| Secret | Who writes it |
| --- | --- |
| `webhooks--setup--key` | The setup page, the first time you choose Prepare setup key. Read the value in the Key Vault portal. |
| `webhooks--calendly--signing-key` | The setup page, from the signing-key step. |
| `webhooks--power-automate--gateway-key` | The setup page, when the secret is missing. |
| `webhooks--power-automate--endpoint-url` | The setup page, when you paste the flow trigger URL. |

Operators who are not using the page can still set the three runtime secrets with the Azure CLI. Do not use that path for the setup key, and do not print secret values in command output.

```bash
az keyvault secret set --vault-name <vault> --name webhooks--calendly--signing-key --value "<calendly signing key>"
az keyvault secret set --vault-name <vault> --name webhooks--power-automate--gateway-key --value "<random gateway key>"
az keyvault secret set --vault-name <vault> --name webhooks--power-automate--endpoint-url --value "<power automate trigger url>"
```

The Calendly signing key is the `signing_key` you set when creating the webhook subscription with a personal access token, or the key Calendly generates for an OAuth app. Calendly does not sign webhooks when a personal-access-token subscription has no signing key. This function rejects those calls.

The function identity reads the signing key and the gateway key with the Key Vault SDK. The trigger URL is an app setting Key Vault reference so the Functions host resolves it before the process starts.

## 7. Managed identity and RBAC

[infra/main.bicep](infra/main.bicep) creates a Linux Flex Consumption Function App (.NET 10 isolated), storage, the idempotency table, Application Insights, and a Key Vault. The function app has a system-assigned identity. Flex Consumption publishes into a private `deploymentpackage` blob container. It does not use `WEBSITE_RUN_FROM_PACKAGE`.

| Role | Scope | Id |
| --- | --- | --- |
| Key Vault Secrets User | The vault | `4633458b-17de-408a-b874-0445c86b69e6` |
| Key Vault Secrets Officer | The vault | `b86a8fe4-44ce-4948-aee5-eccb2c155cd7` |
| Storage Table Data Contributor | The storage account | `0a9a7e1f-b9d0-4cc4-a60d-0319b160aaa3` |
| Website Contributor | The function app | `de139f84-1756-47ae-9be6-808fbbe84772` |

Secrets Officer lets the setup page store keys. Website Contributor is scoped to the function app so the page can refresh its own Key Vault references. The deployer needs permission to create role assignments. The Functions host still uses `AzureWebJobsStorage` (account key) for its own runtime storage. Idempotency traffic uses the managed identity and `Idempotency__TableEndpoint`.

## 8. Power Automate flow

Document: [power-automate/CalendlyToSalesforce.md](power-automate/CalendlyToSalesforce.md)

Definition: [power-automate/workflow.json](power-automate/workflow.json)

Trigger: **When an HTTP request is received**. Scopes: `Scope_Try`, `Scope_Catch`, `Scope_Finally`.

The flow checks `X-Webhook-Gateway-Key` against parameter `WebhookGatewayKey`, parses the envelope, requires `source = calendly`, `eventType = invitee.created`, and a non-empty invitee URI and email, then gets or creates the placeholder Salesforce row.

## 9. Actions in order

1. Initialize `correlationId` from `coalesce(triggerBody()?['correlationId'], guid())`
2. Initialize `flowResult` = `pending`
3. `Scope_Try`
   1. If the gateway key does not match, set `flowResult` = `unauthorized` and respond **401**
   2. Parse JSON of `triggerBody()`
   3. If source, event type, URI, or email is missing, set `flowResult` = `invalid_request` and respond **400**
   4. Compose `Meeting_fields`
   5. Salesforce Get records by placeholder `External_Id__c`
   6. Update the row if it exists, otherwise Create record
   7. Set `flowResult` = `accepted` and respond **200**
4. `Scope_Catch` (Try failed or timed out): compose a sanitized failure, set `flowResult` = `failed`, respond **500**
5. `Scope_Finally`: compose correlation id, source, result, and `utcNow()`

Salesforce actions use retry count 3, exponential, interval 5 seconds. Secure inputs and outputs are on for the trigger, the key check, and Salesforce actions.

## 10. Expressions

Gateway key:

```
equals(
  coalesce(
    triggerOutputs()?['headers']?['X-Webhook-Gateway-Key'],
    triggerOutputs()?['headers']?['x-webhook-gateway-key']
  ),
  parameters('WebhookGatewayKey')
)
```

Required fields:

```
and(
  equals(body('Parse_JSON')?['source'], 'calendly'),
  equals(body('Parse_JSON')?['eventType'], 'invitee.created'),
  not(empty(body('Parse_JSON')?['payload']?['payload']?['uri'])),
  not(empty(body('Parse_JSON')?['payload']?['payload']?['email']))
)
```

Invitee email, meeting name, and host email:

```
body('Parse_JSON')?['payload']?['payload']?['email']
body('Parse_JSON')?['payload']?['payload']?['scheduled_event']?['name']
if(
  greater(length(coalesce(body('Parse_JSON')?['payload']?['payload']?['scheduled_event']?['event_memberships'], json('[]'))), 0),
  first(body('Parse_JSON')?['payload']?['payload']?['scheduled_event']?['event_memberships'])?['user_email'],
  ''
)
```

The full field list is in the flow guide.

## 11. HTTP trigger and Parse JSON schema

The schema is in [power-automate/CalendlyToSalesforce.md](power-automate/CalendlyToSalesforce.md) and in `definition.triggers` inside [power-automate/workflow.json](power-automate/workflow.json).

## 12. Example Calendly payload

[samples/calendly-invitee.created.json](samples/calendly-invitee.created.json) follows Calendly's published `invitee.created` sample: top-level `event`, `created_at`, `created_by`, and `payload` with invitee `uri`, `email`, `name`, and `scheduled_event`.

Official references:

- [Webhook signatures](https://developer.calendly.com/api-docs/overview/webhooks/webhook-signatures)
- [Sample webhook data](https://developer.calendly.com/api-docs/calendly-api/webhooks/get-sample-webhook-data)

## 13. HMAC validation

Calendly header:

```
Calendly-Webhook-Signature: t=1492774577,v1=5257a869e7ecebeda32affa62cdca3fa51cad7e77a0e56ff536d0ce8e108d8bd
```

Signed content is the timestamp, a period, and the **raw request body bytes**. Algorithm is HMAC-SHA256. The digest is hex. The key is the webhook signing key as a UTF-8 string, not a hex-decoded key.

Comparison uses `CryptographicOperations.FixedTimeEquals` on the decoded digest. A length mismatch fails closed. The signature is checked before the timestamp, matching Calendly's sample order. Calendly's sample uses a normal string compare and a 180 second tolerance (`signedAt < now - 180 seconds` is rejected; the exact 180 second boundary is accepted). This function also rejects timestamps more than 60 seconds in the future. That future skew is additional local policy.

Unit vector (key `test-signing-key`, timestamp `1700000000`):

```
{"event":"invitee.created","payload":{"uri":"https://api.calendly.com/scheduled_events/EVENT/invitees/INVITEE","email":"test@example.com"}}
```

Expected `v1`: `f70956ddfb2e9b47e03eced85402fd58ccd5e226d2dba0131c5816c45dca48d9`

## 14. Salesforce field mapping

These names are filled in Salesforce and in the Power Automate actions. They are not filled in the Azure Function. The metadata in [salesforce](salesforce) creates this object so a customer can deploy it as-is. To use a different object, change the three Salesforce actions after import. Do not change the function.

| Placeholder API name | Value |
| --- | --- |
| Object `Integration_Event__c` | Target object. Replace. |
| `External_Id__c` | Idempotency key. Mark as External ID / unique in Salesforce. |
| `Subject__c` | `scheduled_event.name` |
| `Invitee_Name__c` | `payload.name` |
| `Invitee_Email__c` | `payload.email` |
| `Start__c` | `scheduled_event.start_time` |
| `End__c` | `scheduled_event.end_time` |
| `Source__c` | `calendly` |
| `Correlation_Id__c` | Correlation id |

Not mapped until you add fields: host email, timezone, rescheduled flag, `tracking.salesforce_uuid`, invitee URI. There is no Contact or Lead match. `salesforce_uuid` is passed through on `Meeting_fields` only.

## 15. Error handling

| Condition | Function status | Power Automate called | Idempotency |
| --- | --- | --- | --- |
| Unknown provider | 401 `unknown_provider` | No | No row |
| Missing or bad HMAC | 401 `invalid_signature` | No | No row |
| Timestamp older than 180s or more than 60s ahead | 403 `stale_timestamp` or `future_timestamp` | No | No row |
| Body larger than 256 KiB | 413 `payload_too_large` | No | No row |
| Signature valid, JSON unusable or missing `event` / `payload.uri` | 400 `malformed_payload` | No | No row |
| Secret or flow URL missing | 500 `not_configured` | No | No row |
| Same invitee already succeeded | 200 `duplicate` | No | Unchanged |
| Another delivery is still `Processing` inside 30s | 409 `in_progress` | No | Unchanged |
| Flow returns 2xx | 200 `accepted` | Yes | `Succeeded` |
| Flow returns non-2xx, or the HTTP call fails | 502 `upstream_failure` | Yes | `Failed` |
| Flow does not answer within 12s | 504 `upstream_timeout` | Yes | `Failed` |
| Unexpected exception | 500 `internal_error` | Maybe | `Failed` when a claim exists |

Calendly treats non-2xx as failure, retries with backoff for about 24 hours, then disables the subscription. Timeouts are about 10 seconds to connect and 15 seconds to read. The 12 second client timeout leaves room for the function to answer. A 400 from the flow (unexpected event type) becomes 502 to Calendly, which will retry. Subscribe only to `invitee.created` for this proof of concept.

Flow failures are caught in `Scope_Catch`, which returns 500 and does not include the raw payload. Salesforce connector failures use the action retry policy before the scope fails.

A `Failed` or expired `Processing` row can be claimed again, so a Calendly retry is not stuck.

## 16. Idempotency

Key: `calendly:{event}:{payload.uri}`

Calendly's invitee URI is stable for that invitee. A reschedule is a new invitee (`invitee.created` with `old_invitee` set) plus `invitee.canceled`. Those are different keys.

The table row is `Processing`, then `Succeeded` or `Failed`. SHA-256 is the row key so the URI is not the Azure row key. The URI is stored on the entity as operational data and is not written to logs.

Salesforce side: create versus update on placeholder `External_Id__c`, so a double forward still lands on one row after you create that unique field.

## 17. Logging and monitoring

Application Insights is wired in `Program.cs` and `host.json`. Each outcome is one information log:

`Provider`, `CorrelationId`, `StatusCode`, `Reason`

Not logged: signing keys, gateway key, HMAC header, raw body, Salesforce tokens, or the Power Automate URL.

The flow's `Compose_ExecutionResult` records correlation id, source, result, and time in the run history. Turn on secure inputs/outputs so invitee PII and the gateway key are masked.

Useful queries: status code 401/403 spikes, 502/504, and `not_configured`.

## 18. Deployment

### Customer import

Give the customer this repository. They import three pieces into their own tenant:

1. **Azure.** `az deployment group create` with [infra/main.bicep](infra/main.bicep) into their resource group, or the Deploy to Azure link in [Start here](#start-here) once the template has a public URL. The template creates a Linux Flex Consumption plan (`FC1`) and a .NET 10 isolated function (`functionAppConfig.runtime` `dotnet-isolated` `10.0`, project TFM `net10.0`). If they already have a Key Vault, they can skip creating a second one and point `KeyVaultUri` and the secret names at that vault. Publish the function package, then open `/setup`. Flex Consumption stores the package in the `deploymentpackage` container. Do not set `WEBSITE_RUN_FROM_PACKAGE`, `FUNCTIONS_WORKER_RUNTIME`, or `linuxFxVersion`. Flex rejects those properties.
2. **Salesforce.** From `salesforce/`, `sf project deploy start --source-dir force-app`. Skip this if they will point the flow at an existing object.
3. **Power Automate.** My flows, Import, Import Package (Legacy), select [power-automate/CalendlyToSalesforce.zip](power-automate/CalendlyToSalesforce.zip). During import, choose the Salesforce connection for that environment. After import, open the flow, set the secure parameter `WebhookGatewayKey` to the Key Vault secret `webhooks--power-automate--gateway-key`, save, and copy the HTTP trigger URL into secret `webhooks--power-automate--endpoint-url`. Restart the Function App so the Key Vault reference refreshes.

The zip contains no signing keys and no environment URL. Each customer gets a new trigger URL and uses their own Salesforce connection.

### This proof of concept

Deployed to subscription KGTesting, resource group `rg-webhook-gateway`:

- Function: `func-webhooks-dev-2lysplcpsnrhy`
- Vault: `kv-wh-2lysplcpsnrhy` (created here; KGTesting had no existing vault)
- Secrets stored, values not written to the repo: `webhooks--calendly--signing-key`, `webhooks--power-automate--gateway-key`, `webhooks--power-automate--endpoint-url` (placeholder until the DemoEnv flow URL exists)
- The function app is on the existing plan `plan-webhooks-dev-2lysplcpsnrhy`, converted in place from Linux Consumption (`Y1`) to Flex Consumption (`FC1`). The app name, system identity, Key Vault, and storage account did not change. Runtime is .NET 10 isolated (`dotnet-isolated` `10.0`). An unsigned POST to `/api/webhooks/calendly` returns 401. Copy the Calendly signing key from the vault into the Calendly webhook subscription. Do not invent a second key.

Local:

```powershell
Copy-Item src\WebhookGateway\local.settings.json.example src\WebhookGateway\local.settings.json
# Edit local.settings.json. Set SigningKey, GatewayKey, and PowerAutomate__EndpointUrl.
# Start Azurite so Idempotency__ConnectionString UseDevelopmentStorage=true works.
cd src\WebhookGateway
func start
```

Azure (after you choose a subscription and resource group):

```bash
az deployment group create \
  --resource-group <rg> \
  --template-file infra/main.bicep \
  --parameters infra/parameters.dev.json

# Then set the three Key Vault secrets from section 6.
# Publish the .NET 10 isolated build to the Flex Consumption app.
# Zip entries must use forward slashes. System.IO.Compression on Windows writes backslashes, and Flex then rejects the package.
cd src/WebhookGateway
dotnet publish -c Release -o ../../artifacts/publish
# az functionapp deployment source config-zip --resource-group <rg> --name <functionAppName> --src <zip>
```

Use a different resource group and `environmentName` for test and production. Create the DemoEnv flow only in the SpendSail demo environment. Point production at a different Power Automate environment and a different Salesforce connection.

Calendly subscription URL:

```
https://<functionApp>.azurewebsites.net/api/webhooks/calendly
```

Event: `invitee.created`. Signing key: the vault secret. Scope and organization come from your Calendly account.

Give the Function App a few minutes after the first deploy so the new identity's Key Vault role is visible, then restart the app if secret reads fail once.

## 19. Testing

Unit tests (run in this repo):

```powershell
dotnet test WebhookGateway.sln
```

Covered: known HMAC vector, tampered body, wrong key, missing header, uppercase hex, stale and future timestamps, tolerance boundary, unknown provider, malformed JSON, duplicate, in-progress, upstream 500, timeout, and oversize body. Invalid signatures do not call the forwarder.

Not covered here: live Key Vault, live Power Automate in DemoEnv, or a real Salesforce org. Those need your tenant.

Local end-to-end against a flow that is not wired to Salesforce yet: point `PowerAutomate__EndpointUrl` at the trigger, set the same gateway key on both sides, and run the script in the next section. Then enable the Salesforce actions after the placeholder object exists.

## 20. Sample requests

Set the signing key in the shell. Do not commit it.

```powershell
$env:CALENDLY_SIGNING_KEY = '<same value the function is using>'
.\samples\Invoke-CalendlyWebhook.ps1 -Mode Valid -Url http://localhost:7071/api/webhooks/calendly
.\samples\Invoke-CalendlyWebhook.ps1 -Mode Invalid -Url http://localhost:7071/api/webhooks/calendly
.\samples\Invoke-CalendlyWebhook.ps1 -Mode Stale -Url http://localhost:7071/api/webhooks/calendly
```

The script prints a `curl.exe` line and the `Calendly-Webhook-Signature` header. It does not print the key.

Expected results:

| Mode | Signature | Expected status |
| --- | --- | --- |
| Valid | HMAC-SHA256 of `{now}.{file bytes}` | 200 `accepted`, or 200 `duplicate` on the second call |
| Invalid | `v1` is 64 zeroes, current timestamp | 401 `invalid_signature` |
| Stale | Valid HMAC for a timestamp 10 minutes ago | 403 `stale_timestamp` |

Postman: POST the raw file bytes from `samples/calendly-invitee.created.json`, header `Content-Type: application/json`, header `Calendly-Webhook-Signature` copied from the script. Do not let Postman reformat the JSON or the signature will not match.

## 21. End-to-end checklist

Function logic verified in this workspace: `dotnet test` — 26 passed.

Operator checklist once Azure, DemoEnv, and Salesforce are available:

- [ ] Bicep deployed to the chosen resource group. Function identity has Key Vault Secrets User and Storage Table Data Contributor.
- [ ] Three Key Vault secrets exist and none of them are in git or App Settings as plain text, except the endpoint URL as a Key Vault reference.
- [ ] `local.settings.json` is not deployed. Azure has no `SigningKey` or `GatewayKey` app setting.
- [ ] Placeholder Salesforce object and `External_Id__c` (unique) exist, or the flow was edited to the real object and fields.
- [ ] Flow exists in **DemoEnv**, owned by **kg@spendsail.com**, Salesforce connection authorized, gateway key parameter set, secure inputs/outputs on.
- [ ] Trigger URL stored in `webhooks--power-automate--endpoint-url`. Function setting resolves the reference (restart if it was just granted access).
- [ ] Valid script returns 200 `accepted`. A flow run shows the same correlation id. One Salesforce row exists.
- [ ] Running Valid again returns 200 `duplicate` and does not create a second Salesforce row.
- [ ] Invalid script returns 401 and there is no new flow run.
- [ ] Stale script returns 403 and there is no new flow run.
- [ ] A forced Salesforce failure returns 500 from the flow and 502 from the function. The table row is `Failed`. A later valid retry with the same invitee URI is claimed again.
- [ ] Application Insights shows reason codes and does not show the signing key, gateway key, or raw body.
- [ ] Calendly subscription points at `/api/webhooks/calendly`, uses the same signing key, and is limited to `invitee.created`.
- [ ] A real booking creates or updates the Salesforce row and the correlation id matches the function log and the flow run.
