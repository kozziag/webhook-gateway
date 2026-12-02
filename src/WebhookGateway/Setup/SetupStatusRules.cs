namespace WebhookGateway.Setup;

public static class SetupStatusRules
{
    public static SetupStatusReport Evaluate(SetupProbeSnapshot snapshot)
    {
        var healthReady = snapshot.FunctionRunning && snapshot.KeyVaultReachable && snapshot.IdempotencyTableReady;
        var endpointReady = snapshot.PowerAutomateEndpointStored && snapshot.PowerAutomateEndpointLoaded;
        var testAccepted = snapshot.LastTestStatusCode is 200;

        var checks = new[]
        {
            new Check(
                "health",
                "Health",
                healthReady,
                "The function is running, Key Vault is reachable, and the idempotency table is ready.",
                HealthGap(snapshot),
                null),
            new Check(
                "calendlySigningKey",
                "Calendly signing key",
                snapshot.CalendlySigningKeyPresent,
                "A Calendly signing key is stored. Paste a new key here only when you want to replace it.",
                "Paste the signing key you will give Calendly. It is saved in Key Vault and is not shown again.",
                null),
            new Check(
                "gatewayKey",
                "Gateway key",
                snapshot.GatewayKeyPresent && snapshot.GatewayKeyLength > 0,
                $"A gateway key is stored (length {snapshot.GatewayKeyLength}). In the flow, set secure parameter WebhookGatewayKey to the same value as Key Vault secret {SetupSecretNames.GatewayKey}. This page does not show the value.",
                $"No gateway key is stored yet. This step creates one in {SetupSecretNames.GatewayKey}.",
                snapshot.GatewayKeyPresent ? snapshot.GatewayKeyLength : null),
            new Check(
                "calendlySubscription",
                "Calendly subscription",
                snapshot.CalendlySubscriptionRecorded,
                "Calendly is set to POST invitee.created to this gateway.",
                "Create the invitee.created subscription with a Calendly personal access token. The token is used once and is not stored.",
                null),
            new Check(
                "powerAutomate",
                "Power Automate",
                endpointReady,
                "The flow trigger URL is stored and this app has loaded it.",
                EndpointGap(snapshot),
                null),
            new Check(
                "salesforce",
                "Salesforce",
                snapshot.SalesforceObjectRecorded,
                "Integration_Event__c and the gateway fields are recorded as present.",
                "Create Integration_Event__c with a one-time Salesforce access token, or deploy the salesforce metadata. The token is not stored. The flow's Salesforce connection still needs an interactive login.",
                null),
            new Check(
                "test",
                "Test",
                testAccepted,
                "The last signed sample during this app run was accepted.",
                TestGap(snapshot),
                null)
        };

        var steps = new List<SetupStepStatus>(checks.Length);
        var waiting = false;
        foreach (var check in checks)
        {
            string state;
            string detail;
            int? length = null;
            if (!waiting && !check.Satisfied)
            {
                state = "not_done";
                detail = check.NotDoneDetail;
                waiting = true;
            }
            else if (!check.Satisfied)
            {
                state = "blocked";
                detail = "Waiting until the earlier steps are finished.";
            }
            else
            {
                state = "done";
                detail = check.DoneDetail;
                length = check.Length;
            }

            steps.Add(new SetupStepStatus(check.Id, check.Title, state, detail, length));
        }

        var current = steps.FirstOrDefault(step => step.State == "not_done")?.Id
            ?? (steps.All(step => step.State == "done") ? "complete" : steps[0].Id);
        return new SetupStatusReport(current, steps);
    }

    public static string HealthGap(SetupProbeSnapshot snapshot)
    {
        var missing = new List<string>();
        if (!snapshot.FunctionRunning)
        {
            missing.Add("the function is not running");
        }

        if (!snapshot.KeyVaultReachable)
        {
            missing.Add("Key Vault is not reachable with this app's identity");
        }

        if (!snapshot.IdempotencyTableReady)
        {
            missing.Add("the idempotency table is not ready");
        }

        return missing.Count == 0
            ? "Health checks passed."
            : "Not ready: " + string.Join("; ", missing) + ".";
    }

    private static string EndpointGap(SetupProbeSnapshot snapshot)
    {
        if (snapshot.PowerAutomateEndpointStored && !snapshot.PowerAutomateEndpointLoaded)
        {
            return "The trigger URL is stored in Key Vault. This running app has not loaded the Key Vault reference yet.";
        }

        return "Paste the HTTP trigger URL from the imported flow. The URL is stored in Key Vault and is not shown again.";
    }

    private static string TestGap(SetupProbeSnapshot snapshot)
    {
        if (snapshot.LastTestStatusCode is int status)
        {
            return $"Last try returned HTTP {status}. {WebhookTestInterpretation.Interpret(status, snapshot.LastTestReason)}";
        }

        return "Send a signed invitee.created sample after the earlier steps are complete.";
    }

    private readonly record struct Check(
        string Id,
        string Title,
        bool Satisfied,
        string DoneDetail,
        string NotDoneDetail,
        int? Length);
}
