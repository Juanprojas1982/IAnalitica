using IAnalitica.Application.Abstracciones;
using IAnalitica.Application.Ingesta;
using IAnalitica.Infrastructure.Empresas;
using IAnalitica.Infrastructure.Identity;
using IAnalitica.Domain.Auditoria;
using IAnalitica.Infrastructure.Asistente;
using IAnalitica.Infrastructure.Auditoria;
using IAnalitica.Infrastructure.Ingesta;
using IAnalitica.Infrastructure.Regulacion;
using IAnalitica.Infrastructure.Semantica;
using IAnalitica.Application.Semantica;
using IAnalitica.Application.Asistente;
using IAnalitica.Application.Auditoria;
using IAnalitica.Application.Costos;
using IAnalitica.Application.Facturacion;
using IAnalitica.Infrastructure.Facturacion;
using IAnalitica.Application.Regulacion;
using IAnalitica.Application.Reportes;
using IAnalitica.Infrastructure.Reportes;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.Data.SqlClient;
using IAnalitica.Infrastructure.Persistencia;
using IAnalitica.Infrastructure.Seguridad;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace IAnalitica.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// Infraestructura de F0. <paramref name="cadenaApp"/> es la conexión con un usuario de <c>rol_app</c> (sujeto a RLS);
    /// el worker usará otra cadena con <c>rol_etl</c> (24 §4.2). Las cadenas vienen de User Secrets o Key Vault, nunca de appsettings.
    /// </summary>
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, string cadenaApp)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddDataProtection();   // tokens de Identity; el portal fija dónde persisten las llaves (Web)
        services.AddScoped<IContextoBdAccesor, ContextoBdAccesor>();
        services.AddScoped<SessionContextInterceptor>();
        services.AddScoped<IFabricaConexiones>(sp => new FabricaConexiones(cadenaApp, sp.GetRequiredService<IContextoBdAccesor>()));

        services.AddDbContext<AnaliticaDbContext>((sp, o) =>
        {
            o.UseSqlServer(cadenaApp);
            o.AddInterceptors(sp.GetRequiredService<SessionContextInterceptor>());
        });

        services.AddIdentityCore<UsuarioAplicacion>(opciones =>
            {
                // Política de contraseñas (24 §4.1)
                opciones.Password.RequiredLength = 10;
                opciones.Password.RequireUppercase = true;
                opciones.Password.RequireLowercase = true;
                opciones.Password.RequireDigit = true;
                opciones.Password.RequireNonAlphanumeric = true;
                // Bloqueo: 5 intentos, 15 minutos
                opciones.Lockout.AllowedForNewUsers = true;
                opciones.Lockout.MaxFailedAccessAttempts = 5;
                opciones.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
                opciones.User.RequireUniqueEmail = false;
                opciones.Tokens.AuthenticatorTokenProvider = TokenOptions.DefaultAuthenticatorProvider;
            })
            .AddRoles<RolAplicacion>()
            .AddSignInManager()
            .AddEntityFrameworkStores<AnaliticaDbContext>()
            .AddClaimsPrincipalFactory<ClaimsFactory>()
            .AddPasswordValidator<HistorialClaveValidator>()
            .AddErrorDescriber<DescriptorErroresEs>()
            .AddDefaultTokenProviders();

        services.AddOpenIddict().AddCore(o => o.UseEntityFrameworkCore().UseDbContext<AnaliticaDbContext>());

        // Reportes en segundo plano (spec 21): el portal solicita y descarga; el worker genera con la identidad del solicitante
        services.AddScoped<IRepositorioReportes, RepositorioReportes>();
        services.AddScoped<IRepositorioHallazgos, RepositorioHallazgos>();
        services.AddScoped<IRepositorioCostos, RepositorioCostos>();
        services.AddScoped<IRepositorioAsistente, RepositorioAsistente>();
        services.TryAddSingleton<IAsistenteChatClientFactory, SinProveedorChatClientFactory>();
        services.AddScoped<IImportadorPreciosMaximos, ImportadorPreciosMaximos>();
        services.AddScoped<INotificaciones, Notificaciones>();
        services.AddScoped<IPermisosUsuario, PermisosUsuario>();
        services.AddSingleton<IAlmacenReportes, AlmacenReportesDisco>();
        services.AddSingleton<IExportadorReporte, ExportadorCsv>();
        services.AddSingleton<IExportadorReporte, ExportadorXlsx>();
        services.AddSingleton<IExportadorReporte, ExportadorPdf>();
        services.AddOptions<LimitesReportes>();
        services.AddOptions<OpcionesAlmacenReportes>();
        services.TryAddScoped<IColaTrabajos>(sp => new ColaTrabajosSql(sp.GetRequiredService<IFabricaConexiones>().AbrirAsync));
        services.AddScoped<IMotorMetricas, MotorMetricas>();
        services.AddScoped<IMetasKpi, MetasKpi>();
        services.AddScoped<IOpcionesFiltros, Semantica.OpcionesFiltros>();
        services.AddScoped<IRepositorioCargas, RepositorioCargas>();
        services.AddScoped<IRepositorioApiClientes, RepositorioApiClientes>();
        services.AddScoped<IRepositorioEmpresas, RepositorioEmpresas>();
        services.AddScoped<IGestorUsuarios, GestorUsuarios>();
        services.AddScoped<IGestionUsuariosEmpresa, GestionUsuariosEmpresa>();
        services.AddScoped<IGestorCredencialesApi, GestorCredencialesApi>();
        services.AddScoped<IAuditoriaAdministrativa, AuditoriaAdministrativa>();
        services.AddScoped<IAuditoriaSeguridad, AuditoriaSeguridad>();
        services.AddScoped<ITransaccion, TransaccionEf>();
        services.AddScoped<IModulosEmpresa, ModulosEmpresa>();
        services.AddScoped<IVersionCarga, VersionCarga>();
        services.AddMemoryCache();
        services.AddSingleton<ICacheConsultas, CacheConsultasMemoria>();
        services.AddSingleton<IGeneradorSecretos, GeneradorSecretos>();
        return services;
    }

    /// <summary>
    /// Procesamiento de cargas del worker (24 §8): cola SQL, despachador y manejadores. <paramref name="cadenaEtl"/> es la conexión con
    /// un usuario de <c>rol_etl</c>; la cola vive en la misma base ($0 adicional, D23).
    /// </summary>
    public static IServiceCollection AddProcesamiento(this IServiceCollection services, string cadenaEtl)
    {
        services.AddSingleton<IFabricaConexionesEtl>(new FabricaConexionesEtl(cadenaEtl));
        services.Replace(ServiceDescriptor.Singleton<IColaTrabajos>(sp =>
        {
            var fabrica = sp.GetRequiredService<IFabricaConexionesEtl>();
            return new ColaTrabajosSql(fabrica.AbrirAsync);
        }));
        services.AddSingleton<ProcesadorCargas>();
        services.AddSingleton<IManejadorTrabajo, ManejadorProcesarCarga>();
        services.AddSingleton<IManejadorTrabajo, ManejadorCalcularCartera>();
        services.AddSingleton<IManejadorTrabajo, ManejadorCalcularCostos>();
        services.AddSingleton<MotorAuditoria>();
        services.AddSingleton<IManejadorTrabajo, ManejadorAuditarConfig>();
        services.AddSingleton<ValidadorPrecios>();
        services.AddSingleton<IManejadorTrabajo, ManejadorValidarPrecios>();
        services.AddSingleton<DespachadorTrabajos>();
        services.TryAddSingleton<IAlmacenReportes, AlmacenReportesDisco>();
        services.AddOptions<OpcionesAlmacenReportes>();
        services.AddSingleton<ExpiradorReportes>();
        return services;
    }

    /// <summary>Configuración comercial de la facturación del SaaS (portal): canon, condiciones y parámetros. Requiere <see cref="AddInfrastructure"/>.</summary>
    public static IServiceCollection AddFacturacion(this IServiceCollection services)
    {
        services.AddScoped<IRepositorioFacturacionConfig, RepositorioFacturacionConfig>();
        services.AddScoped<IRepositorioFacturacion, RepositorioFacturacion>();
        services.AddScoped<IRepositorioContactosFacturacion, RepositorioContactosFacturacion>();
        services.TryAddSingleton<IAlmacenDocumentosFacturacion, AlmacenDocumentosDisco>();
        services.AddOptions<OpcionesAlmacenFacturacion>();
        services.TryAddSingleton(TimeProvider.System);
        return services;
    }

    /// <summary>
    /// El portal y el worker comparten la carpeta de los PDF (el worker los escribe; el portal y el envío los leen). Fuera de Development la ruta
    /// debe configurarse: la carpeta por omisión sería distinta en cada proceso o nodo (08 §34, P16). La API no usa el almacén y no lo llama.
    /// </summary>
    public static IServiceCollection ExigirAlmacenFacturacion(this IServiceCollection services, IConfiguration configuracion, bool esDesarrollo)
    {
        if (!esDesarrollo && string.IsNullOrWhiteSpace(configuracion["Facturacion:Almacen:Ruta"]))
            throw new InvalidOperationException("Falta Facturacion:Almacen:Ruta: el portal y el worker deben compartir la carpeta de los PDF (08 §34, P16).");
        return services;
    }

    /// <summary>
    /// Igual que <see cref="ExigirAlmacenFacturacion"/> para los archivos de reportes: el worker los escribe y el portal los descarga.
    /// Fuera de Development <c>Reportes:Almacen:Ruta</c> debe configurarse; la carpeta temporal por omisión sería distinta en cada proceso o nodo (D32, pendiente 10).
    /// </summary>
    public static IServiceCollection ExigirAlmacenReportes(this IServiceCollection services, IConfiguration configuracion, bool esDesarrollo)
    {
        if (!esDesarrollo && string.IsNullOrWhiteSpace(configuracion["Reportes:Almacen:Ruta"]))
            throw new InvalidOperationException("Falta Reportes:Almacen:Ruta: el portal y el worker deben compartir la carpeta de los reportes (D32).");
        return services;
    }

    /// <summary>Procesamiento de la facturación en el worker (generación, prevalidación y programador). Requiere <see cref="AddProcesamiento"/>.</summary>
    public static IServiceCollection AddProcesamientoFacturacion(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<GeneradorCuentas>();
        services.AddSingleton<PlanificadorFacturacion>();
        services.AddSingleton<IManejadorTrabajo, ManejadorPrevalidarFacturacion>();
        services.AddSingleton<IManejadorTrabajo, ManejadorGenerarCuentasCobro>();
        services.AddSingleton<IManejadorTrabajo, ManejadorGenerarCuenta>();
        services.AddSingleton<IGeneradorPdfCuentaCobro, PdfCuentaCobro>();
        services.TryAddSingleton<IAlmacenDocumentosFacturacion, AlmacenDocumentosDisco>();
        services.AddOptions<OpcionesAlmacenFacturacion>();
        services.AddOptions<OpcionesFacturacion>();
        services.AddSingleton<EnviosFacturacion>();
        services.AddSingleton<IManejadorTrabajo, ManejadorGenerarPdfCuentaCobro>();
        services.AddSingleton<IManejadorTrabajo, ManejadorEnviarCorreo>();
        services.AddSingleton<IManejadorTrabajo, ManejadorResumenAlertas>();
        services.AddSingleton<RevisorMora>();
        services.AddSingleton<IManejadorTrabajo, ManejadorRevisarMora>();
        services.AddSingleton<IManejadorTrabajo, ManejadorEncolarEnvio>();
        services.AddSingleton<IManejadorTrabajo, ManejadorRegenerarBorrador>();
        return services;
    }

    /// <summary>
    /// Correo saliente por SMTP genérico (08 §32.3), solo configuración de despliegue en la sección <c>Correo:Smtp</c>; la clave por Key Vault / User Secrets.
    /// Sin configuración el sistema arranca igual y los envíos quedan FALLIDO / SMTP_NO_CONFIGURADO. <c>Seguridad = None</c> fuera de desarrollo impide arrancar.
    /// </summary>
    public static IServiceCollection AddCorreoSaliente(this IServiceCollection services, Microsoft.Extensions.Configuration.IConfiguration configuracion, bool esDesarrollo)
    {
        var seccion = configuracion.GetSection("Correo:Smtp");
        var errores = (seccion.Get<IAnalitica.Infrastructure.Correo.OpcionesCorreoSmtp>() ?? new()).Validar(esDesarrollo);
        if (errores.Count > 0) throw new InvalidOperationException("Configuración de correo inválida: " + string.Join(" ", errores));

        services.Configure<IAnalitica.Infrastructure.Correo.OpcionesCorreoSmtp>(seccion);
        services.Configure<OpcionesFacturacion>(configuracion.GetSection("Facturacion"));
        services.Configure<OpcionesAlmacenFacturacion>(configuracion.GetSection("Facturacion:Almacen"));
        services.AddSingleton<ICorreoSaliente>(sp => sp.GetRequiredService<IOptions<IAnalitica.Infrastructure.Correo.OpcionesCorreoSmtp>>().Value.Modo switch
        {
            IAnalitica.Infrastructure.Correo.ModoCorreo.Smtp => ActivatorUtilities.CreateInstance<IAnalitica.Infrastructure.Correo.CorreoSmtp>(sp),
            IAnalitica.Infrastructure.Correo.ModoCorreo.Archivo => ActivatorUtilities.CreateInstance<IAnalitica.Infrastructure.Correo.CorreoArchivo>(sp),
            _ => new IAnalitica.Infrastructure.Correo.CorreoNoConfigurado(),
        });
        return services;
    }

    /// <summary>Reglas del auditor de configuración (las aporta el módulo; el motor no las conoce).</summary>
    public static IServiceCollection AddReglasAuditor(this IServiceCollection services, IEnumerable<IReglaConfiguracion> reglas)
    {
        foreach (var r in reglas) services.AddSingleton(r);
        return services;
    }

    /// <summary>
    /// Generación de reportes en el worker: el manejador y la sesión del trabajo. Requiere <see cref="AddInfrastructure"/> (cadena de <c>rol_app</c>,
    /// con la que se consulta con la identidad del solicitante) y <see cref="AddProcesamiento"/> (cadena de <c>rol_etl</c>, para la cola y el estado).
    /// </summary>
    public static IServiceCollection AddGeneracionReportes(this IServiceCollection services)
    {
        services.AddScoped<SesionTrabajo>();
        services.AddScoped<ISesionUsuario>(sp => sp.GetRequiredService<SesionTrabajo>());
        services.AddSingleton<IManejadorTrabajo, ManejadorGenerarReporte>();
        return services;
    }
}
