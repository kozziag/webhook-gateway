# Start here

Customer walkthrough, with every deploy and setup step: [../docs/deploy-guide.html](../docs/deploy-guide.html).

Finish a deployed webhook gateway from the setup page. The technical reference stays in the repository README.

## 1. Deploy

Use Deploy to Azure when `infra/main.bicep` is available at a public HTTPS URL:

[![Deploy to Azure](https://aka.ms/deploytoazurebutton)](https://portal.azure.com/#create/Microsoft.Template/uri/<url-encoded-raw-url-of-infra/main.bicep>)

Until then:

```bash
az deployment group create --resource-group <resource-group> --template-file infra/main.bicep --parameters infra/parameters.dev.json
```

Publish the function package after the deployment. Flex Consumption keeps the package in the private `deploymentpackage` container. Do not set `WEBSITE_RUN_FROM_PACKAGE`, `FUNCTIONS_WORKER_RUNTIME`, or `linuxFxVersion`.

## 2. Open the wizard

Go to `https://<function-app>.azurewebsites.net/setup`.

The page is anonymous. Every write, and the status call, sends header `X-Setup-Key`.

## 3. Setup key

On the page, choose **Prepare setup key**. In the Azure portal, open this deployment's Key Vault and copy the secret named `webhooks--setup--key`. Paste it into the page. The browser keeps it for that tab only. The page does not show the secret, and this document does not contain the value.

## 4. Follow the steps

1. **Health.** The function is running, Key Vault answers, and the idempotency table is ready.
2. **Calendly signing key.** Paste the key Calendly should use. It is stored as `webhooks--calendly--signing-key`.
3. **Gateway key.** If `webhooks--power-automate--gateway-key` is missing, the page creates it and shows the length only. Set the flow's secure parameter `WebhookGatewayKey` to that secret. A Power Automate token can be pasted for a one-time parameter update and is not stored.
4. **Calendly subscription.** Paste a personal access token once. The page creates an `invitee.created` subscription aimed at `/api/webhooks/calendly` and signed with the key from Key Vault. The token is not stored.
5. **Power Automate.** Import `power-automate/CalendlyToSalesforce.zip` with Import Package (Legacy), then paste the HTTP trigger URL. It is stored as `webhooks--power-automate--endpoint-url`.
6. **Salesforce.** Deploy `salesforce` or paste a one-time access token and instance URL so the page can create `Integration_Event__c` if it is missing. Sign in to Salesforce in the flow designer. Point Get, Update, and Create at `External_Id__c`, `Subject__c`, `Invitee_Name__c`, `Invitee_Email__c`, `Start__c`, `End__c`, `Source__c`, and `Correlation_Id__c`.
7. **Test.** Send the signed sample. Read the HTTP status: 401 signature, 403 stale, 502 flow rejected, or 200 accepted.

## What still needs a person

- Copy the setup key from Key Vault.
- Paste the Calendly signing key and a Calendly personal access token.
- Import the legacy Power Automate package and paste the trigger URL.
- Sign in to Salesforce on the flow connection, then save the three Salesforce actions.

The page stores the signing key, gateway key, and trigger URL. It can create the Calendly subscription and the Salesforce object only while those tokens are in the form. It does not keep the tokens.
