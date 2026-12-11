using IAnalitica.Infrastructure;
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

    [Fact]
    public void El_worker_fuera_de_Development_exige_la_ruta_del_almacen_de_facturacion()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:App"] = "Server=ninguno;Database=x;Integrated Security=true",
            ["ConnectionStrings:Etl"] = "Server=ninguno;Database=x;Integrated Security=true",
        });

        var e = Assert.Throws<InvalidOperationException>(() => builder.AddWorker());

        Assert.Contains("Facturacion:Almacen:Ruta", e.Message);
    }

    [Fact]
    public void El_worker_fuera_de_Development_exige_la_ruta_del_almacen_de_reportes()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Production });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["ConnectionStrings:App"] = "Server=ninguno;Database=x;Integrated Security=true",
            ["ConnectionStrings:Etl"] = "Server=ninguno;Database=x;Integrated Security=true",
            ["Facturacion:Almacen:Ruta"] = @"C:\compartida\facturacion",
        });

        var e = Assert.Throws<InvalidOperationException>(() => builder.AddWorker());

        Assert.Contains("Reportes:Almacen:Ruta", e.Message);
    }

    [Theory]
    [InlineData(true, null, false)]
    [InlineData(false, "", true)]
    [InlineData(false, null, true)]
    [InlineData(false, @"C:\compartida\reportes", false)]
    public void ExigirAlmacenReportes_solo_falla_fuera_de_Development_sin_ruta(bool desarrollo, string? ruta, bool debeFallar)
    {
        var configuracion = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Reportes:Almacen:Ruta"] = ruta }).Build();
        var servicios = new Microsoft.Extensions.DependencyInjection.ServiceCollection();

        if (debeFallar) Assert.Throws<InvalidOperationException>(() => servicios.ExigirAlmacenReportes(configuracion, desarrollo));
        else Assert.Same(servicios, servicios.ExigirAlmacenReportes(configuracion, desarrollo));
    }

    [Theory]
    [InlineData(true, null, false)]       // desarrollo: sin ruta se usa la carpeta temporal
    [InlineData(false, "", true)]
    [InlineData(false, "   ", true)]
    [InlineData(false, null, true)]
    [InlineData(false, @"C:\compartida\facturacion", false)]
    public void ExigirAlmacenFacturacion_solo_falla_fuera_de_Development_sin_ruta(bool desarrollo, string? ruta, bool debeFallar)
    {
        var configuracion = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Facturacion:Almacen:Ruta"] = ruta }).Build();
        var servicios = new Microsoft.Extensions.DependencyInjection.ServiceCollection();

        if (debeFallar) Assert.Throws<InvalidOperationException>(() => servicios.ExigirAlmacenFacturacion(configuracion, desarrollo));
        else Assert.Same(servicios, servicios.ExigirAlmacenFacturacion(configuracion, desarrollo));
    }
}
