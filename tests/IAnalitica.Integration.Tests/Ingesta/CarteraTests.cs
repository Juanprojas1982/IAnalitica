using Dapper;
using IAnalitica.Application.Abstracciones;
using IAnalitica.Domain.Modulos;
using IAnalitica.Integration.Tests.Infra;
using IAnalitica.Modulos.Ingreso;
using static IAnalitica.Integration.Tests.Ingesta.Procesamiento;

namespace IAnalitica.Integration.Tests.Ingesta;

/// <summary>
/// Cartera (24 §13 F2): réplica de CARTERAESTADOCUENTAEDADES sobre asientos cargados por la API.
/// El cuadre con datos reales del piloto (≤ 0,5 %) no se puede probar aquí: ver docs/26_NOTAS_IMPLEMENTACION_F2.md.
/// </summary>
[Collection(ColeccionBd.Nombre)]
public class CarteraTests(BaseDeDatosFixture bd)
{
    private static readonly DateOnly Ene1 = new(2026, 1, 1), Mar31 = new(2026, 3, 31);

    private async Task<List<(string Origen, decimal Original, decimal Abonos, decimal Saldo, int Dias, string Rango, string Tipo)>> CalcularAsync(Procesamiento p, string corte)
    {
        // Procesar asientos ya encoló CALCULAR_CARTERA (con el corte de hoy): se fija el corte de la prueba en ese mismo trabajo.
        await p.EjecutarAsync("UPDATE etl.Trabajo SET Payload = @payload, DisponibleEn = SYSUTCDATETIME() WHERE ClaveExclusion = @clave AND Estado = 'PENDIENTE'",
            new { clave = $"EMP:{p.EmpresaId}|CARTERA", payload = $"{{\"corte\":\"{corte}\"}}" });
        // La cola es compartida con las demás pruebas: se vacía (los trabajos de otras empresas también se ejecutan, sin efecto aquí).
        while (await p.Despachador.EjecutarUnoAsync(TiposTrabajo.CalcularCartera, CancellationToken.None)) { }
        var job = await p.EscalarAsync<string>("SELECT Estado + ' ' + ISNULL(Error, '') FROM etl.Trabajo WHERE ClaveExclusion = @c", new { c = $"EMP:{p.EmpresaId}|CARTERA" });
        Assert.True(job.StartsWith("OK"), job);
        await using var c = await p.EtlAsync();
        return (await c.QueryAsync<(string, decimal, decimal, decimal, int, string, string)>(
            "SELECT LineaOrigenSourceKey, ValorOriginal, Abonos, Saldo, Dias, RangoEdad, TipoCartera FROM fact.CarteraDocumento WHERE EmpresaId = @e ORDER BY LineaOrigenSourceKey",
            new { e = p.EmpresaId })).ToList();
    }

    [Fact]
    public async Task Saldo_edad_abonos_y_reversiones_de_cuentas_por_cobrar()
    {
        await using var p = await NuevaEmpresaAsync(bd);
        await p.CargarCatalogosBaseAsync();
        await p.ProcesarAsync("asientos", "VENTANA", new[]
        {
            // F1: 1000, abono parcial de 400 → saldo 600 (50 días al 2026-03-01)
            Linea("F1-CXC", "FAC1", "2026-01-10", "130505", 1000, 0, "P1", numDoc: "F1"),
            Linea("F1-ING", "FAC1", "2026-01-10", "413501", 0, 1000),
            Linea("F1-ABO", "REC1", "2026-02-01", "130505", 0, 400, "P1", rel: "F1-CXC"),
            Linea("F1-BAN", "REC1", "2026-02-01", "111005", 400, 0),
            // F2: 800 pagada completa → no aparece
            Linea("F2-CXC", "FAC2", "2026-01-15", "130505", 800, 0, "P2", numDoc: "F2"),
            Linea("F2-ING", "FAC2", "2026-01-15", "413501", 0, 800),
            Linea("F2-ABO", "REC2", "2026-01-30", "130505", 0, 800, "P2", rel: "F2-CXC"),
            Linea("F2-BAN", "REC2", "2026-01-30", "111005", 800, 0),
            // F3: 300 con abono de 300 que luego se reversa → saldo vuelve a 300
            Linea("F3-CXC", "FAC3", "2026-01-20", "130505", 300, 0, "P1", numDoc: "F3", fechaCartera: "2025-12-01"),
            Linea("F3-ING", "FAC3", "2026-01-20", "413501", 0, 300),
            Linea("F3-ABO", "REC3", "2026-02-05", "130505", 0, 300, "P1", rel: "F3-CXC"),
            Linea("F3-BAN", "REC3", "2026-02-05", "111005", 300, 0),
            Linea("F3-REV", "REV3", "2026-02-10", "130505", 300, 0, "P1", rel: "F3-ABO"),
            Linea("F3-RBA", "REV3", "2026-02-10", "111005", 0, 300),
        }, Ene1, Mar31);

        var cartera = await CalcularAsync(p, "2026-03-01");

        Assert.Equal(2, cartera.Count);
        var f1 = cartera.Single(x => x.Origen == "F1-CXC");
        Assert.Equal((1000m, 400m, 600m, 50, "31-60", "CXC"), (f1.Original, f1.Abonos, f1.Saldo, f1.Dias, f1.Rango, f1.Tipo));
        var f3 = cartera.Single(x => x.Origen == "F3-CXC");
        Assert.Equal((300m, 0m, 300m), (f3.Original, f3.Abonos, f3.Saldo));
        Assert.Equal(90, f3.Dias);                 // edad desde FechaCartera (2025-12-01), no desde el movimiento
        Assert.Equal("61-90", f3.Rango);
    }

    [Fact]
    public async Task Cuentas_por_pagar_y_cuadre_contra_el_libro()
    {
        await using var p = await NuevaEmpresaAsync(bd);
        await p.CargarCatalogosBaseAsync();
        await p.ProcesarAsync("asientos", "VENTANA", new[]
        {
            Linea("C1-GAS", "COM1", "2026-01-05", "111005", 0, 0, null),            // sin efecto (línea vacía para comprobar que no estorba)
            Linea("C1-CXP", "COM1", "2026-01-05", "233500", 0, 900, "P1", numDoc: "C1"),
            Linea("C1-BAN", "COM1", "2026-01-05", "111005", 900, 0),
            Linea("C1-PAG", "PAG1", "2026-01-25", "233500", 200, 0, "P1", rel: "C1-CXP"),
            Linea("C1-BA2", "PAG1", "2026-01-25", "111005", 0, 200),
        }, Ene1, Mar31);

        var cartera = await CalcularAsync(p, "2026-02-01");

        var cxp = Assert.Single(cartera);
        Assert.Equal(("CXP", 900m, 200m, 700m, 27, "0-30"), (cxp.Tipo, cxp.Original, cxp.Abonos, cxp.Saldo, cxp.Dias, cxp.Rango));
        // la cartera cuadra con el saldo contable de la cuenta
        var saldoLibro = await p.EscalarAsync<decimal>(
            "SELECT SUM(a.Credito - a.Debito) FROM fact.AsientoLinea a JOIN dim.CuentaContable c ON c.CuentaId = a.CuentaId WHERE a.EmpresaId = @e AND c.Codigo = '233500'", new { e = p.EmpresaId });
        Assert.Equal(saldoLibro, cartera.Sum(x => x.Saldo));
    }

    [Fact]
    public async Task Recalcular_el_mismo_corte_reemplaza_sin_duplicar()
    {
        await using var p = await NuevaEmpresaAsync(bd);
        await p.CargarCatalogosBaseAsync();
        await p.ProcesarAsync("asientos", "VENTANA", new[]
        {
            Linea("X-CXC", "FACX", "2026-01-10", "130505", 100, 0, "P1", numDoc: "X"), Linea("X-ING", "FACX", "2026-01-10", "413501", 0, 100),
        }, Ene1, Mar31);
        await CalcularAsync(p, "2026-03-01");
        var otra = await CalcularAsync(p, "2026-03-01");
        Assert.Single(otra);
    }

    // ---------- Roles de cartera (1046): facturas, giros por aplicar, deterioro y otras cuentas ----------

    /// <summary>Catálogo con 1306, 1399 y 1330, una factura de 1.000 (2026-01-10) y las líneas que pida la prueba.</summary>
    private async Task<Procesamiento> ConFacturaAsync(params object[] lineas)
    {
        var p = await NuevaEmpresaAsync(bd);
        await p.CargarCatalogosBaseAsync();
        await p.ProcesarAsync("cuentas", "COMPLETA", new object[]
        {
            new { codigo = "130605", nombre = "Giros para abono a cartera pendientes de aplicar (CR)", nivel = 6, naturaleza = "C", detalleCartera = 2, aceptaMovimiento = true },
            new { codigo = "139905", nombre = "Deterioro de cuentas por cobrar", nivel = 6, naturaleza = "C", detalleCartera = 2, aceptaMovimiento = true },
            new { codigo = "133005", nombre = "Anticipos a proveedores", nivel = 6, naturaleza = "D", detalleCartera = 2, aceptaMovimiento = true },
        });
        var factura = new[]
        {
            Linea("N-CXC", "FACN", "2026-01-10", "130505", 1000, 0, "P1", numDoc: "N"),
            Linea("N-ING", "FACN", "2026-01-10", "413501", 0, 1000),
        };
        await p.ProcesarAsync("asientos", "VENTANA", factura.Concat(lineas).ToArray(), Ene1, Mar31);
        return p;
    }

    private static object[] Giro400() => new[]
    {
        Linea("G-GIR", "GIR1", "2026-02-01", "130605", 0, 400, "P1"),
        Linea("G-BAN", "GIR1", "2026-02-01", "111005", 400, 0),
    };

    private static object[] Pago400() => new[]
    {
        Linea("S-PAG", "RECS", "2026-02-01", "130505", 0, 400, "P1"),
        Linea("S-BAN", "RECS", "2026-02-01", "111005", 400, 0),
    };

    private static Task<decimal> SaldoAsync(Procesamiento p, params string[] roles)
        => p.EscalarAsync<decimal>("SELECT ISNULL(SUM(Saldo), 0) FROM fact.CarteraDocumento WHERE EmpresaId = @e AND TipoCartera = 'CXC' AND Rol IN @roles",
            new { e = p.EmpresaId, roles });

    private static Task<decimal> DiferenciaAsync(Procesamiento p)
        => p.EscalarAsync<decimal>("SELECT Diferencia FROM rpt.vw_ConciliacionCartera WHERE EmpresaId = @e AND TipoCartera = 'CXC'", new { e = p.EmpresaId });

    [Fact]
    public async Task Giro_sin_aplicar_resta_con_su_edad()
    {
        await using var p = await ConFacturaAsync(Giro400());

        var cartera = await CalcularAsync(p, "2026-03-01");

        Assert.Equal(2, cartera.Count);
        var factura = cartera.Single(x => x.Origen == "N-CXC");
        Assert.Equal((1000m, "31-60"), (factura.Saldo, factura.Rango));
        var giro = cartera.Single(x => x.Origen == "G-GIR");
        Assert.Equal((-400m, 0m, -400m, "0-30"), (giro.Original, giro.Abonos, giro.Saldo, giro.Rango));
        Assert.Equal(-400m, await SaldoAsync(p, "GIRO"));
        Assert.Equal(600m, await SaldoAsync(p, "CLIENTE", "GIRO"));
        Assert.Equal(0m, await DiferenciaAsync(p));
    }

    [Fact]
    public async Task Aplicar_el_giro_cierra_el_giro_y_abona_la_factura()
    {
        await using var p = await ConFacturaAsync(Giro400().Concat(new[]
        {
            Linea("A-GIR", "APL1", "2026-02-10", "130605", 400, 0, "P1", rel: "G-GIR"),
            Linea("A-FAC", "APL1", "2026-02-10", "130505", 0, 400, "P1", rel: "N-CXC"),
        }).ToArray());

        var cartera = await CalcularAsync(p, "2026-03-01");

        var factura = Assert.Single(cartera);
        Assert.Equal(("N-CXC", 600m), (factura.Origen, factura.Saldo));
        Assert.Equal(0m, await SaldoAsync(p, "GIRO"));
        Assert.Equal(0m, await DiferenciaAsync(p));
    }

    [Fact]
    public async Task El_deterioro_va_aparte_de_la_cartera_de_clientes()
    {
        await using var p = await ConFacturaAsync(Giro400().Concat(new[]
        {
            Linea("D-DET", "DET1", "2026-02-15", "139905", 0, 100, "P1"),
            Linea("D-GAS", "DET1", "2026-02-15", "413501", 100, 0),
        }).ToArray());

        await CalcularAsync(p, "2026-03-01");

        Assert.Equal(600m, await SaldoAsync(p, "CLIENTE", "GIRO"));
        Assert.Equal(-100m, await SaldoAsync(p, "DETERIORO"));
        Assert.Equal(500m, await SaldoAsync(p, "CLIENTE", "GIRO", "DETERIORO"));
        Assert.Equal(0m, await DiferenciaAsync(p));
    }

    [Fact]
    public async Task Un_pago_sin_cruzar_en_una_cuenta_debito_resta_de_la_cartera()
    {
        await using var p = await ConFacturaAsync(Pago400());

        var cartera = await CalcularAsync(p, "2026-03-01");

        Assert.Equal(2, cartera.Count);
        var suelto = cartera.Single(x => x.Origen != "N-CXC");
        Assert.Equal((0m, 400m, -400m, "SIN CRUZAR"), (suelto.Original, suelto.Abonos, suelto.Saldo, suelto.Rango));
        Assert.Equal(600m, await SaldoAsync(p, "CLIENTE"));
        Assert.Equal(1, await p.EscalarAsync<int>("SELECT SUM(Documentos) FROM rpt.vw_AntiguedadCartera WHERE EmpresaId = @e", new { e = p.EmpresaId }));
        Assert.Equal(0m, await DiferenciaAsync(p));
    }

    [Fact]
    public async Task Reversar_un_pago_sin_cruzar_no_infla_la_cartera_bruta()
    {
        await using var p = await ConFacturaAsync(Pago400().Concat(new[]
        {
            Linea("S-REV", "REVS", "2026-02-05", "130505", 400, 0, "P1", rel: "S-PAG"),
            Linea("S-RBA", "REVS", "2026-02-05", "111005", 0, 400),
        }).ToArray());

        var cartera = await CalcularAsync(p, "2026-03-01");

        var factura = Assert.Single(cartera);
        Assert.Equal(("N-CXC", 1000m), (factura.Origen, factura.Saldo));
    }

    /// <summary>Limitación conocida: sin RelacionadoSourceKey no se sabe que es una reversión; el neto da bien y la bruta queda inflada.</summary>
    [Fact]
    public async Task Una_reversion_sin_relacionado_cuadra_en_el_neto()
    {
        await using var p = await ConFacturaAsync(Pago400().Concat(new[]
        {
            Linea("S-REV", "REVS", "2026-02-05", "130505", 400, 0, "P1"),
            Linea("S-RBA", "REVS", "2026-02-05", "111005", 0, 400),
        }).ToArray());

        var cartera = await CalcularAsync(p, "2026-03-01");

        Assert.Equal(1000m, cartera.Sum(x => x.Saldo));
        Assert.Equal(1400m, cartera.Where(x => x.Rango != "SIN CRUZAR").Sum(x => x.Saldo));
    }

    [Fact]
    public async Task Las_cuentas_que_no_son_de_clientes_van_a_otras_y_la_empresa_puede_reclasificarlas()
    {
        await using var p = await ConFacturaAsync(
            Linea("O-ANT", "ANT1", "2026-02-01", "133005", 300, 0, "P1", numDoc: "ANT"),
            Linea("O-BAN", "ANT1", "2026-02-01", "111005", 0, 300));

        await CalcularAsync(p, "2026-03-01");

        Assert.Equal(1000m, await SaldoAsync(p, "CLIENTE", "GIRO"));
        Assert.Equal(300m, await SaldoAsync(p, "OTRA"));

        // regla de la empresa: 1330 cuenta como cliente; se recalcula el corte
        await BaseDeDatosFixture.EjecutarAsync(bd.CadenaPropietario,
            $"EXEC sys.sp_set_session_context N'EsSuperAdmin', 1; INSERT cfg.CuentaRolCartera (EmpresaId, Prefijo, Rol) VALUES ({p.EmpresaId}, '1330', 'CLIENTE')");
        await p.EjecutarAsync("EXEC etl.usp_GenerarCorteCartera @e, '2026-03-01'", new { e = p.EmpresaId });

        Assert.Equal(1300m, await SaldoAsync(p, "CLIENTE", "GIRO"));
        Assert.Equal(0m, await SaldoAsync(p, "OTRA"));
    }

    [Fact]
    public async Task El_dso_usa_la_cartera_de_clientes_neta_de_giros()
    {
        await using var p = await ConFacturaAsync(Giro400().Concat(new[]
        {
            Linea("O-ANT", "ANT1", "2026-02-01", "133005", 300, 0, "P1", numDoc: "ANT"),
            Linea("O-BAN", "ANT1", "2026-02-01", "111005", 0, 300),
        }).ToArray());
        await p.ProcesarAsync("facturas", "VENTANA", new[] { Factura("N-1", "N", "2026-01-10", "E1", 1000) }, Ene1, Mar31);

        await CalcularAsync(p, "2026-03-01");

        Assert.Equal(54m, await p.EscalarAsync<decimal>(
            "SELECT CAST(90.0 * SUM(SaldoCxC) / SUM(Facturado90) AS decimal(9,1)) FROM rpt.vw_CarteraPagador WHERE EmpresaId = @e", new { e = p.EmpresaId }));
    }

    [Fact]
    public async Task Un_abono_registrado_en_otra_sede_no_crea_sin_cruzar()
    {
        static object EnSede2(object linea) { ((Dictionary<string, object?>)linea)["sedeCodigo"] = "2"; return linea; }
        await using var p = await NuevaEmpresaAsync(bd);
        await p.CargarCatalogosBaseAsync();
        await p.ProcesarAsync("sedes", "COMPLETA", new object[]
        {
            new { codigoOrigen = "1", nombre = "Sede principal", activa = true }, new { codigoOrigen = "2", nombre = "Sede norte", activa = true },
        });
        await p.ProcesarAsync("asientos", "VENTANA", new[]
        {
            Linea("N-CXC", "FACN", "2026-01-10", "130505", 1000, 0, "P1", numDoc: "N"),
            Linea("N-ING", "FACN", "2026-01-10", "413501", 0, 1000),
            // abono en la sede 2, con una reversión parcial también en la sede 2
            EnSede2(Linea("N-ABO", "REC1", "2026-02-01", "130505", 0, 500, "P1", rel: "N-CXC")),
            EnSede2(Linea("N-BAN", "REC1", "2026-02-01", "111005", 500, 0)),
            EnSede2(Linea("N-REV", "REV1", "2026-02-05", "130505", 100, 0, "P1", rel: "N-ABO")),
            EnSede2(Linea("N-RBA", "REV1", "2026-02-05", "111005", 0, 100)),
        }, Ene1, Mar31);

        var cartera = await CalcularAsync(p, "2026-03-01");

        var factura = Assert.Single(cartera);
        Assert.Equal(("N-CXC", 600m), (factura.Origen, factura.Saldo));
    }

    [Fact]
    public async Task Las_metricas_separan_clientes_giros_deterioro_y_otras()
    {
        await using var p = await ConFacturaAsync(Giro400().Concat(new[]
        {
            Linea("D-DET", "DET1", "2026-02-15", "139905", 0, 100, "P1"),
            Linea("D-GAS", "DET1", "2026-02-15", "413501", 100, 0),
            Linea("O-ANT", "ANT1", "2026-02-01", "133005", 300, 0, "P1", numDoc: "ANT"),
            Linea("O-BAN", "ANT1", "2026-02-01", "111005", 0, 300),
        }).ToArray());
        await CalcularAsync(p, "2026-03-01");
        var catalogo = CatalogoAnalitico.Construir(ModuloIngreso.Modulos);

        async Task<decimal> MetricaAsync(string codigo)
        {
            var m = catalogo.Metricas[codigo];
            var filtro = m.FiltroFijo is null ? "" : " AND " + m.FiltroFijo;
            return await p.EscalarAsync<decimal>($"SELECT ISNULL({m.Expresion}, 0) FROM {m.Fuente} WHERE EmpresaId = @e{filtro}", new { e = p.EmpresaId });
        }

        Assert.Equal(600m, await MetricaAsync("cartera.saldo_cxc"));
        Assert.Equal(1000m, await MetricaAsync("cartera.facturas_abiertas"));
        Assert.Equal(400m, await MetricaAsync("cartera.giros_sin_aplicar"));
        Assert.Equal(100m, await MetricaAsync("cartera.deterioro"));
        Assert.Equal(500m, await MetricaAsync("cartera.neta_deterioro"));
        Assert.Equal(300m, await MetricaAsync("cartera.otras_cxc"));
        Assert.Equal(1000m, await MetricaAsync("cartera.saldo_edades"));
    }

    [Fact]
    public async Task El_script_1046_recalcula_los_cortes_anteriores_sin_rol()
    {
        await using var p = await ConFacturaAsync(Giro400());
        await CalcularAsync(p, "2026-03-01");
        // como quedaba un corte calculado antes de 1046
        await p.EjecutarAsync("UPDATE fact.CarteraDocumento SET Rol = NULL, Saldo = ABS(Saldo) WHERE EmpresaId = @e", new { e = p.EmpresaId });

        var carpeta = new DirectoryInfo(AppContext.BaseDirectory);
        while (carpeta is not null && !File.Exists(Path.Combine(carpeta.FullName, "IAnalitica.sln"))) carpeta = carpeta.Parent;
        var script = await File.ReadAllTextAsync(Path.Combine(carpeta!.FullName, "database", "scripts", "1046_cartera_roles.sql"));
        var recalculo = script.Replace("\r\n", "\n").Split("\nGO\n", StringSplitOptions.RemoveEmptyEntries).Last(l => l.Trim().Length > 0);
        await BaseDeDatosFixture.EjecutarAsync(bd.CadenaPropietario, recalculo);

        Assert.Equal(600m, await SaldoAsync(p, "CLIENTE", "GIRO"));
    }
}
