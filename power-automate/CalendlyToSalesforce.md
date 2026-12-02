# Calendly to Salesforce cloud flow

Customers import [CalendlyToSalesforce.zip](CalendlyToSalesforce.zip) with **My flows > Import > Import Package (Legacy)**. The import asks them to pick their own Salesforce connection. It does not contain secrets.

The Salesforce object and fields are created by the metadata in [../salesforce](../salesforce). They are selected on the Salesforce actions in this flow. They are not set on the Azure Function. A customer who already has an object edits those three Salesforce actions after import and leaves the function unchanged.

The steps below are the same flow, written so it can be rebuilt in the designer. Proof-of-concept environment: **DemoEnv**, account **kg@spendsail.com**.

Turn on **Secure Inputs** and **Secure Outputs** for the trigger, the gateway-key condition, and every Salesforce action so the gateway key and invitee details are not stored in run history.

## Trigger

Action: **When an HTTP request is received**

- Method: POST
- Who can trigger: Anyone (the Azure Function holds the URL and sends `X-Webhook-Gateway-Key`)
- Request Body JSON Schema: use the schema in the next section

After you save, copy the HTTP POST URL into Key Vault secret `webhooks--power-automate--endpoint-url`. That URL is a secret.

## JSON schema for the trigger and Parse JSON

The function sends this envelope. `payload` is the original Calendly body.

```json
{
  "type": "object",
  "required": ["source", "eventType", "correlationId", "receivedTimestamp", "idempotencyKey", "payload"],
  "properties": {
    "source": { "type": "string" },
    "eventType": { "type": "string" },
    "correlationId": { "type": "string" },
    "receivedTimestamp": { "type": "string" },
    "idempotencyKey": { "type": "string" },
    "payload": {
      "type": "object",
      "properties": {
        "event": { "type": "string" },
        "created_at": { "type": "string" },
        "created_by": { "type": "string" },
        "payload": {
          "type": "object",
          "properties": {
            "uri": { "type": "string" },
            "name": { "type": "string" },
            "email": { "type": "string" },
            "timezone": { "type": "string" },
            "rescheduled": { "type": "boolean" },
            "tracking": {
              "type": "object",
              "properties": {
                "salesforce_uuid": {}
              }
            },
            "scheduled_event": {
              "type": "object",
              "properties": {
                "name": { "type": "string" },
                "start_time": { "type": "string" },
                "end_time": { "type": "string" },
                "uri": { "type": "string" },
                "event_memberships": {
                  "type": "array",
                  "items": {
                    "type": "object",
                    "properties": {
                      "user_email": { "type": "string" },
                      "user_name": { "type": "string" }
                    }
                  }
                }
              }
            }
          }
        }
      }
    }
  }
}
```

Use that schema on the trigger. On **Parse JSON**, you can use the same schema. The content is `triggerBody()`.

## Flow parameter

Create a flow parameter or solution environment variable:

| Name | Type | Value |
| --- | --- | --- |
| `WebhookGatewayKey` | Secure string | Same value as Key Vault secret `webhooks--power-automate--gateway-key` |

Do not commit the value. In [workflow.json](workflow.json) the default is empty.

## Actions in execution order

Variables must be initialized at the top level. Power Automate does not allow Initialize variable inside a scope.

1. **Initialize variable** `correlationId` (String)
2. **Initialize variable** `flowResult` (String) = `pending`
3. **Scope** `Scope_Try`
4. **Scope** `Scope_Catch` — run after `Scope_Try` has **failed** or **timed out**
5. **Scope** `Scope_Finally` — run after `Scope_Try` has succeeded, failed, timed out, or been skipped, and after `Scope_Catch` has succeeded, failed, or been skipped

### 1. Initialize correlationId

```
coalesce(triggerBody()?['correlationId'], guid())
```

### 2. Initialize flowResult

Value: `pending`

### 3. Scope_Try

#### 3.1 Condition `Condition_Authorized`

```
equals(
  coalesce(
    triggerOutputs()?['headers']?['X-Webhook-Gateway-Key'],
    triggerOutputs()?['headers']?['x-webhook-gateway-key']
  ),
  parameters('WebhookGatewayKey')
)
```

**If no**

1. **Set variable** `flowResult` = `unauthorized`
2. **Response** status `401`

```json
{
  "status": "unauthorized",
  "correlationId": "@{variables('correlationId')}"
}
```

**If yes**, continue.

#### 3.2 Parse JSON `Parse_JSON`

- Content: `triggerBody()`
- Schema: the schema above

#### 3.3 Condition `Condition_Valid`

Run after Parse JSON succeeds.

```
and(
  equals(body('Parse_JSON')?['source'], 'calendly'),
  equals(body('Parse_JSON')?['eventType'], 'invitee.created'),
  not(empty(body('Parse_JSON')?['payload']?['payload']?['uri'])),
  not(empty(body('Parse_JSON')?['payload']?['payload']?['email']))
)
```

Subscribe the Calendly webhook to `invitee.created` only. Any other event type returns 400, and Calendly retries 4xx responses for up to 24 hours.

**If no**

1. **Set variable** `flowResult` = `invalid_request`
2. **Response** status `400`

```json
{
  "status": "invalid_request",
  "correlationId": "@{variables('correlationId')}"
}
```

**If yes**, continue.

#### 3.4 Compose `Meeting_fields`

| Field | Expression |
| --- | --- |
| idempotencyKey | `body('Parse_JSON')?['idempotencyKey']` |
| correlationId | `variables('correlationId')` |
| inviteeUri | `body('Parse_JSON')?['payload']?['payload']?['uri']` |
| inviteeName | `body('Parse_JSON')?['payload']?['payload']?['name']` |
| inviteeEmail | `body('Parse_JSON')?['payload']?['payload']?['email']` |
| meetingName | `body('Parse_JSON')?['payload']?['payload']?['scheduled_event']?['name']` |
| startTime | `body('Parse_JSON')?['payload']?['payload']?['scheduled_event']?['start_time']` |
| endTime | `body('Parse_JSON')?['payload']?['payload']?['scheduled_event']?['end_time']` |
| hostEmail | see below |
| timezone | `body('Parse_JSON')?['payload']?['payload']?['timezone']` |
| rescheduled | `body('Parse_JSON')?['payload']?['payload']?['rescheduled']` |
| salesforceUuid | `body('Parse_JSON')?['payload']?['payload']?['tracking']?['salesforce_uuid']` |

hostEmail:

```
if(
  greater(
    length(coalesce(body('Parse_JSON')?['payload']?['payload']?['scheduled_event']?['event_memberships'], json('[]'))),
    0
  ),
  first(body('Parse_JSON')?['payload']?['payload']?['scheduled_event']?['event_memberships'])?['user_email'],
  ''
)
```

#### 3.5 Salesforce — get existing row

Connector: **Salesforce**, connection reference `shared_salesforce`, signed in by `kg@spendsail.com` in DemoEnv.

Action: **Get records**

- Object: `Integration_Event__c` (**PLACEHOLDER**)
- Filter: `External_Id__c` equals `outputs('Meeting_fields')?['idempotencyKey']` (**PLACEHOLDER** field)

Retry policy: exponential, count 3, interval 5 seconds, maximum 1 minute.

Secure inputs and outputs: on.

#### 3.6 Condition `Condition_Record_exists`

```
greater(length(body('Salesforce_Get_records_PLACEHOLDER')?['value']), 0)
```

The action name in your flow must match the name you gave the Get records action. If the connector returns a bare array instead of `{ "value": [...] }`, use `length(body('<Get records action name>'))`.

**If yes:** **Update record**

- Id: `first(body('<Get records action name>')?['value'])?['Id']`

**If no:** **Create record**

- Set `External_Id__c` to `outputs('Meeting_fields')?['idempotencyKey']`

Both write these **PLACEHOLDER** fields:

| PLACEHOLDER field | Source |
| --- | --- |
| `External_Id__c` | `outputs('Meeting_fields')?['idempotencyKey']` (create only; this is the upsert key) |
| `Subject__c` | `outputs('Meeting_fields')?['meetingName']` |
| `Invitee_Name__c` | `outputs('Meeting_fields')?['inviteeName']` |
| `Invitee_Email__c` | `outputs('Meeting_fields')?['inviteeEmail']` |
| `Start__c` | `outputs('Meeting_fields')?['startTime']` |
| `End__c` | `outputs('Meeting_fields')?['endTime']` |
| `Source__c` | `calendly` |
| `Correlation_Id__c` | `variables('correlationId')` |

`hostEmail`, `timezone`, `rescheduled`, `salesforceUuid`, and `inviteeUri` are available on `Meeting_fields` but are not mapped until you supply real Salesforce fields.

Retry policy on create and update: exponential, count 3, interval 5 seconds.

#### 3.7 Set variable and respond

Run after the record condition succeeds.

1. **Set variable** `flowResult` = `accepted`
2. **Response** status `200`

```json
{
  "status": "accepted",
  "correlationId": "@{variables('correlationId')}"
}
```

### 4. Scope_Catch

1. **Compose** `Compose_Failure`

```
{
  "correlationId": variables('correlationId'),
  "source": "calendly",
  "failedActions": result('Scope_Try')
}
```

`result()` keeps action names and status codes. Leave secure outputs on the Salesforce actions so record data is not copied here.

2. **Set variable** `flowResult` = `failed`
3. **Response** status `500`

```json
{
  "status": "failed",
  "correlationId": "@{variables('correlationId')}"
}
```

The Azure Function treats any non-2xx response as a failure, marks the idempotency row `Failed`, and returns **502** to Calendly so Calendly retries. A timeout of the function's 12 second client returns **504** instead.

### 5. Scope_Finally

**Compose** `Compose_ExecutionResult`

```
{
  "correlationId": variables('correlationId'),
  "source": "calendly",
  "result": variables('flowResult'),
  "recordedAt": utcNow()
}
```

This stays in the flow run. It is the audit record for this proof of concept. Add a separate log sink later if you need it outside Power Automate.

## Run-after settings

| Action | Run after |
| --- | --- |
| `Scope_Catch` | `Scope_Try` failed, timed out |
| `Scope_Finally` | `Scope_Try` succeeded, failed, timed out, skipped; `Scope_Catch` succeeded, failed, skipped |

Validation responses stay inside `Scope_Try`, so a 401 or 400 still lets `Scope_Finally` run. `Terminate` is not used, because it would skip `Scope_Finally`.

## What this flow does not decide

- It does not verify the Calendly HMAC. The Azure Function does that and only then calls this URL.
- It does not create a real Salesforce object. `Integration_Event__c` and the fields listed above are placeholders.
- It does not return the Salesforce record id to Calendly. The function returns only `correlationId`, `status`, and `reason`.
