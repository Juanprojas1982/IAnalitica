using IAnalitica.Worker;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace IAnalitica.Integration.Tests;

/// <summary>El worker debe arrancar en Development, donde el host valida todo el contenedor al construirlo. No abre conexiones.</summary>
public class ComposicionWorkerTests
{
    [Fact]
    public void El_contenedor_del_worker_se_construye_en_Development()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:App"] = "Server=ninguno;Database=x;Integrated Security=true",
            ["ConnectionStrings:Etl"] = "Server=ninguno;Database=x;Integrated Security=true",
        });

        using var host = builder.AddWorker().Build();

        Assert.NotNull(host);
    }
}
