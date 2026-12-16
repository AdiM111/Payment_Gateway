using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace PaymentGateway.API.IntegrationTests;

public sealed class GatewayWebApplicationFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");

        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:Payments"] =
                    "Server=localhost;Database=PaymentGatewayDb_IntegrationTest;Integrated Security=True;TrustServerCertificate=True;Connect Timeout=1;",
                ["Swagger:Enabled"] = "true",
                ["Cors:AllowedOrigins:0"] = "http://localhost:5173"
            });
        });
    }
}
