using Microsoft.Azure.Functions.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using WebhookGateway.Configuration;
using WebhookGateway.Forwarding;
using WebhookGateway.Idempotency;
using WebhookGateway.Ingress;
using WebhookGateway.Providers;
using WebhookGateway.Security;
using WebhookGateway.Setup;
using WebhookGateway.Time;

var host = new HostBuilder()
    .ConfigureFunctionsWorkerDefaults()
    .ConfigureAppConfiguration((_, config) =>
    {
        config.AddJsonFile("appsettings.json", optional: true, reloadOnChange: false);
        config.AddEnvironmentVariables();
    })
    .ConfigureServices((context, services) =>
    {
        services.AddApplicationInsightsTelemetryWorkerService();
        services.ConfigureFunctionsApplicationInsights();

        services.Configure<KeyVaultOptions>(context.Configuration);
        services.Configure<WebhookOptions>(context.Configuration.GetSection("Webhook"));
        services.Configure<PowerAutomateOptions>(context.Configuration.GetSection("PowerAutomate"));
        services.Configure<IdempotencyOptions>(context.Configuration.GetSection("Idempotency"));

        services.AddSingleton<IClock, SystemClock>();
        services.AddSingleton<ISecretProvider, KeyVaultOrConfigurationSecretProvider>();
        services.AddSingleton<IWebhookProvider, CalendlyWebhookProvider>();
        services.AddSingleton<WebhookProviderRegistry>();
        services.AddSingleton<IIdempotencyStore, TableIdempotencyStore>();
        services.AddSingleton<IPowerAutomateForwarder, PowerAutomateForwarder>();
        services.AddSingleton<WebhookIngressService>();
        if (string.IsNullOrWhiteSpace(context.Configuration["KeyVaultUri"]))
        {
            services.AddSingleton<ISetupSecretStore, MemorySetupSecretStore>();
        }
        else
        {
            services.AddSingleton<ISetupSecretStore, KeyVaultSetupSecretStore>();
        }

        services.AddSingleton<IdempotencyTableProbe>();
        services.AddSingleton<KeyVaultReferenceRefresher>();
        services.AddSingleton<SetupTestMemory>();
        services.AddSingleton<SetupWizardService>();

        services.AddHttpClient("power-automate", (sp, client) =>
        {
            var seconds = sp.GetRequiredService<Microsoft.Extensions.Options.IOptions<PowerAutomateOptions>>().Value.TimeoutSeconds;
            if (seconds <= 0)
            {
                seconds = 12;
            }

            client.Timeout = TimeSpan.FromSeconds(seconds);
        });

        services.AddHttpClient("setup-outbound", client =>
        {
            client.Timeout = TimeSpan.FromSeconds(30);
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            AllowAutoRedirect = false
        });
    })
    .Build();

host.Run();
