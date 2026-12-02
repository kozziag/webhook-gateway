namespace WebhookGateway.Setup;

public static class SetupPage
{
    public static string Html { get; } = """
<!DOCTYPE html>
<html lang="en">
<head>
  <meta charset="utf-8">
  <meta name="viewport" content="width=device-width, initial-scale=1">
  <title>Set up the webhook gateway</title>
  <style>
    body { margin: 0; font-family: "Segoe UI", sans-serif; background: #f3f5f7; color: #1c2430; line-height: 1.45; }
    main { max-width: 42rem; margin: 0 auto; padding: 1.5rem 1rem 3rem; }
    h1 { font-size: 1.6rem; margin-bottom: 0.3rem; }
    h2 { font-size: 1.05rem; margin: 0 0 0.4rem; }
    section { background: #fff; border: 1px solid #d9e0e7; border-radius: 10px; padding: 1rem 1rem 0.9rem; margin: 0.8rem 0; }
    p, li { font-size: 0.95rem; }
    code { font-family: Consolas, monospace; font-size: 0.88em; }
    label { display: block; font-weight: 600; margin: 0.7rem 0 0.25rem; }
    input { width: 100%; box-sizing: border-box; padding: 0.45rem 0.55rem; border: 1px solid #b7c2ce; border-radius: 6px; }
    button { margin-top: 0.7rem; background: #0b3a67; color: #fff; border: 0; border-radius: 6px; padding: 0.45rem 0.8rem; cursor: pointer; }
    button:disabled { background: #8aa0b5; cursor: default; }
    .status { min-height: 1.2rem; font-size: 0.92rem; }
    .done { color: #0d6b3d; }
    .not_done { color: #8a4b08; }
    .blocked { color: #5c6b7a; }
    .error { color: #8a1f11; }
    .note { color: #3d4b5c; }
  </style>
</head>
<body>
<main>
  <h1>Set up the webhook gateway</h1>
  <p>Work through the steps in order. This page never shows secret values. Write steps use the setup key from Key Vault secret <code>webhooks--setup--key</code>.</p>
  <p>Webhook address: <code id="webhookUrl"></code></p>

  <section>
    <h2>Setup key</h2>
    <p class="note">Click prepare, then in the Azure portal open this app's Key Vault and copy the secret named <code>webhooks--setup--key</code>. Paste it here once. The browser keeps it for this tab only.</p>
    <button id="prepare" type="button">Prepare setup key</button>
    <label for="setupKey">Setup key</label>
    <input id="setupKey" type="password" autocomplete="off">
    <button id="saveKey" type="button">Use this key</button>
    <p id="keyMessage" class="status"></p>
  </section>

  <section>
    <h2>1. Health</h2>
    <p class="note">The function, Key Vault, and the idempotency table must all be ready before the later steps matter.</p>
    <p id="health" class="status"></p>
    <button id="refresh" type="button">Refresh status</button>
  </section>

  <section>
    <h2>2. Calendly signing key</h2>
    <p class="note">Paste the signing key you want Calendly to use. It is stored in <code>webhooks--calendly--signing-key</code> and is not shown again.</p>
    <label for="signingKey">Signing key</label>
    <input id="signingKey" type="password" autocomplete="off">
    <button id="saveSigning" type="button">Save signing key</button>
    <p id="calendlySigningKey" class="status"></p>
  </section>

  <section>
    <h2>3. Gateway key</h2>
    <p class="note">If <code>webhooks--power-automate--gateway-key</code> is missing, this step creates it and shows only its length. In the flow, set secure parameter <code>WebhookGatewayKey</code> to that same secret. Optional: paste a Power Automate token, environment id, and flow id to set that parameter now. The token is not stored.</p>
    <label for="paToken">Power Automate token (optional)</label>
    <input id="paToken" type="password" autocomplete="off">
    <label for="paEnv">Environment id (optional)</label>
    <input id="paEnv" autocomplete="off">
    <label for="paFlow">Flow id (optional)</label>
    <input id="paFlow" autocomplete="off">
    <button id="saveGateway" type="button">Confirm gateway key</button>
    <p id="gatewayKey" class="status"></p>
  </section>

  <section>
    <h2>4. Calendly subscription</h2>
    <p class="note">Paste a Calendly personal access token. It is used once to create an <code>invitee.created</code> subscription aimed at the webhook address above, signed with the key already in Key Vault. The token is not stored.</p>
    <label for="pat">Calendly personal access token</label>
    <input id="pat" type="password" autocomplete="off">
    <button id="saveSub" type="button">Create subscription</button>
    <p id="calendlySubscription" class="status"></p>
  </section>

  <section>
    <h2>5. Power Automate</h2>
    <p class="note">Import <code>power-automate/CalendlyToSalesforce.zip</code> with Import Package (Legacy). Choose the Salesforce connection during import. You still sign in to Salesforce in the flow designer. Then paste the HTTP trigger URL. It is stored in <code>webhooks--power-automate--endpoint-url</code> and is not shown again.</p>
    <label for="flowUrl">HTTP trigger URL</label>
    <input id="flowUrl" type="password" autocomplete="off">
    <button id="saveFlow" type="button">Save trigger URL</button>
    <p id="powerAutomate" class="status"></p>
  </section>

  <section>
    <h2>6. Salesforce</h2>
    <p class="note">The repository metadata in <code>salesforce</code> is the object definition. Paste a one-time access token and the instance URL (for example <code>https://yourdomain.my.salesforce.com</code>) to create <code>Integration_Event__c</code> if it is missing. The token is not stored.</p>
    <p class="note">The flow's Salesforce connection still needs an interactive Salesforce login. Get, Update, and Create must use <code>External_Id__c</code>, <code>Subject__c</code>, <code>Invitee_Name__c</code>, <code>Invitee_Email__c</code>, <code>Start__c</code>, <code>End__c</code>, <code>Source__c</code>, and <code>Correlation_Id__c</code>.</p>
    <label for="sfUrl">Instance URL</label>
    <input id="sfUrl" autocomplete="off" placeholder="https://yourdomain.my.salesforce.com">
    <label for="sfToken">Access token</label>
    <input id="sfToken" type="password" autocomplete="off">
    <button id="saveSf" type="button">Create Salesforce object</button>
    <p id="salesforce" class="status"></p>
  </section>

  <section>
    <h2>7. Test</h2>
    <p class="note">Sends the sample <code>invitee.created</code> payload with a fresh signature. You will see the HTTP status and a short reading of it. The signing key is not shown.</p>
    <button id="runTest" type="button">Send signed sample</button>
    <p id="test" class="status"></p>
  </section>
</main>
<script>
const storageKey = "whSetupKey";
document.getElementById("webhookUrl").textContent = location.origin + "/api/webhooks/calendly";
const setupInput = document.getElementById("setupKey");
setupInput.value = sessionStorage.getItem(storageKey) || "";

function setText(id, text, kind) {
  const node = document.getElementById(id);
  node.textContent = text || "";
  node.className = "status" + (kind ? " " + kind : "");
}

function headers() {
  return {
    "Content-Type": "application/json",
    "X-Setup-Key": sessionStorage.getItem(storageKey) || ""
  };
}

async function post(url, body) {
  const response = await fetch(url, {
    method: "POST",
    headers: headers(),
    body: JSON.stringify(body || {})
  });
  const payload = await response.json().catch(() => ({}));
  return { ok: response.ok, status: response.status, payload };
}

async function refresh() {
  const response = await fetch("/api/setup/status", { headers: headers() });
  const payload = await response.json().catch(() => ({}));
  if (!response.ok) {
    setText("keyMessage", payload.message || "The setup key was rejected.", "error");
    return;
  }
  setText("keyMessage", "Setup key accepted for this tab.", "done");
  (payload.steps || []).forEach((step) => {
    setText(step.id, step.detail || "", step.state);
  });
}

document.getElementById("prepare").onclick = async () => {
  const response = await fetch("/api/setup/bootstrap", { method: "POST" });
  const payload = await response.json().catch(() => ({}));
  setText("keyMessage", payload.message || "The setup key could not be prepared.", response.ok ? "done" : "error");
};

document.getElementById("saveKey").onclick = () => {
  sessionStorage.setItem(storageKey, setupInput.value);
  setupInput.value = sessionStorage.getItem(storageKey) || "";
  refresh();
};

document.getElementById("refresh").onclick = refresh;

document.getElementById("saveSigning").onclick = async () => {
  const input = document.getElementById("signingKey");
  const result = await post("/api/setup/calendly-signing-key", { signingKey: input.value });
  input.value = "";
  setText("calendlySigningKey", result.payload.message || "The signing key was not saved.", result.ok ? "done" : "error");
  if (result.ok) refresh();
};

document.getElementById("saveGateway").onclick = async () => {
  const token = document.getElementById("paToken");
  const result = await post("/api/setup/gateway-key", {
    powerAutomateToken: token.value,
    environment: document.getElementById("paEnv").value,
    flowId: document.getElementById("paFlow").value
  });
  token.value = "";
  setText("gatewayKey", result.payload.message || "The gateway key step did not finish.", result.ok ? "done" : "error");
  if (result.status !== 401 && result.status !== 503) refresh();
};

document.getElementById("saveSub").onclick = async () => {
  const input = document.getElementById("pat");
  const result = await post("/api/setup/calendly-subscription", { personalAccessToken: input.value });
  input.value = "";
  setText("calendlySubscription", result.payload.message || "Calendly was not updated.", result.ok ? "done" : "error");
  if (result.ok) refresh();
};

document.getElementById("saveFlow").onclick = async () => {
  const input = document.getElementById("flowUrl");
  const result = await post("/api/setup/power-automate-endpoint", { endpointUrl: input.value });
  input.value = "";
  setText("powerAutomate", result.payload.message || "The trigger URL was not stored.", result.ok ? "done" : "error");
  if (result.ok) refresh();
};

document.getElementById("saveSf").onclick = async () => {
  const token = document.getElementById("sfToken");
  const result = await post("/api/setup/salesforce", {
    instanceUrl: document.getElementById("sfUrl").value,
    accessToken: token.value
  });
  token.value = "";
  setText("salesforce", result.payload.message || "Salesforce was not updated.", result.ok ? "done" : "error");
  if (result.ok) refresh();
};

document.getElementById("runTest").onclick = async () => {
  const result = await post("/api/setup/test", {});
  const payload = result.payload || {};
  const line = payload.interpretation
    ? "HTTP " + payload.webhookStatus + ". " + payload.interpretation
    : (payload.message || "The sample was not sent.");
  setText("test", line, result.ok && payload.webhookStatus === 200 ? "done" : "error");
  if (result.ok) refresh();
};

if (sessionStorage.getItem(storageKey)) refresh();
</script>
</body>
</html>
""";
}
