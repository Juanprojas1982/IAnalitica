using IAnalitica.Application;
using IAnalitica.Application.Abstracciones;
using IAnalitica.Application.Reportes;
using IAnalitica.Application.Semantica;
using IAnalitica.Infrastructure;
using IAnalitica.Infrastructure.Observabilidad;
using IAnalitica.Infrastructure.Reportes;
using IAnalitica.Modulos.Auditor;
using IAnalitica.Modulos.Ese;
using IAnalitica.Modulos.Farmacia;
using IAnalitica.Modulos.Financiero;
using IAnalitica.Modulos.Ingreso;
using IAnalitica.Modulos.Operacion;

namespace IAnalitica.Worker;

/// <summary>Registro de servicios del worker, aparte de <c>Program</c> para poder validar el contenedor en pruebas.</summary>
public static class ComposicionWorker
{
    public static HostApplicationBuilder AddWorker(this HostApplicationBuilder builder)
    {
        var cadenaEtl = builder.Configuration.GetConnectionString("Etl")
                        ?? throw new InvalidOperationException("Falta ConnectionStrings:Etl (usuario de rol_etl). Configúrela con User Secrets o variables de entorno.");
        var cadenaApp = builder.Configuration.GetConnectionString("App")
                        ?? throw new InvalidOperationException("Falta ConnectionStrings:App (usuario de rol_app). Los reportes se generan con la identidad de quien los pidió.");

        builder.Services.AddObservabilidad("IAnalitica.Worker", builder.Configuration.GetSection("Observabilidad").Get<OpcionesObservabilidad>() ?? new());
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddInfrastructure(cadenaApp);
        builder.Services.AddApplication(ModuloFinanciero.Ensamblado, ModuloIngreso.Ensamblado, ModuloOperacion.Ensamblado,
            ModuloFarmacia.Ensamblado, ModuloEse.Ensamblado, ModuloAuditor.Ensamblado);
        builder.Services.AddCapaSemantica(new[] { ModuloFinanciero.Modulo }.Concat(ModuloIngreso.Modulos));
        builder.Services.AddProcesamiento(cadenaEtl);
        // AddApplication registra TODOS los manejadores, incluidos los que solo usan el portal y la API; Development valida que se puedan construir.
        builder.Services.AddFacturacion();
        builder.Services.ExigirAlmacenFacturacion(builder.Configuration, builder.Environment.IsDevelopment());   // el portal lee los PDF que escribe el worker
        builder.Services.ExigirAlmacenReportes(builder.Configuration, builder.Environment.IsDevelopment());   // y descarga los reportes que genera el worker
        builder.Services.AddAuthentication();   // lo exige el SignInManager de AddInfrastructure
        builder.Services.AddSingleton<IConfiguracionPortal>(new ConfiguracionPortalWorker(builder.Configuration));
        builder.Services.AddProcesamientoFacturacion();
        builder.Services.AddCorreoSaliente(builder.Configuration, builder.Environment.IsDevelopment());   // SMTP solo por configuración; la clave por Key Vault / User Secrets
        builder.Services.AddReglasAuditor(ModuloAuditor.Reglas());
        builder.Services.AddGeneracionReportes();
        builder.Services.Configure<LimitesReportes>(builder.Configuration.GetSection("Reportes:Limites"));
        builder.Services.Configure<OpcionesAlmacenReportes>(builder.Configuration.GetSection("Reportes:Almacen"));
        builder.Services.AddSingleton(builder.Configuration.GetSection("Worker").Get<OpcionesWorker>() ?? new());
        builder.Services.AddHostedService<ServicioTrabajos>();
        builder.Services.AddHostedService<ProgramadorFacturacion>();
        return builder;
    }
}

/// <summary>El worker no muestra URLs del portal; existe porque los handlers de Application se registran todos.</summary>
internal sealed class ConfiguracionPortalWorker(IConfiguration configuracion) : IConfiguracionPortal
{
    public string UrlPortal => configuracion["Portal:UrlPortal"] ?? "";
    public string UrlApi => configuracion["Portal:UrlApi"] ?? "";
}
