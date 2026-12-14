/* 1045 · Cartera: las cuentas por cobrar de naturaleza crédito restan y el deterioro queda fuera.
   1306 «Giros para abono a cartera pendientes de aplicar (CR)» (Res. Supersalud 1121 de 2013) es dinero ya recibido.
   Redefine objetos de 0150 y 0170: DbUp registra por nombre y no los vuelve a ejecutar en bases ya creadas.
   Difiere a propósito de CARTERAESTADOCUENTAEDADES de SaludIPS, que suma estas cuentas. */
CREATE OR ALTER PROCEDURE etl.usp_GenerarCorteCartera
    @EmpresaId int,
    @Corte     date,
    @CargaId   bigint = NULL
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    DECLARE @CorteKey int = YEAR(@Corte) * 10000 + MONTH(@Corte) * 100 + DAY(@Corte);

    SELECT a.SourceKey, a.RelacionadoSourceKey, a.FechaKey, a.NumeroComprobante, a.NumDocumento,
           a.CuentaId, a.TerceroId, a.SedeId, a.CentroCostoId, a.Debito, a.Credito,
           a.FechaCartera, a.FechaVencimiento, c.Naturaleza, c.DetalleCartera,
           -- cuenta CxC de naturaleza crédito (p. ej. 1306, giros por aplicar): resta de la cartera
           CASE WHEN c.DetalleCartera = 2 AND c.Naturaleza = 'C' THEN 1 ELSE 0 END AS Resta
    INTO #lin
    FROM fact.AsientoLinea a
    JOIN dim.CuentaContable c ON c.CuentaId = a.CuentaId
    WHERE a.EmpresaId = @EmpresaId AND a.Estado = 1 AND a.FechaKey <= @CorteKey
      -- el deterioro (1399; 1386 en el catálogo CGN) no es documento ni abono: no hace parte de la cartera bruta
      AND NOT (c.DetalleCartera = 2 AND (c.Codigo LIKE '1399%' OR c.Codigo LIKE '1386%'));

    CREATE CLUSTERED INDEX CX ON #lin (SourceKey);
    CREATE INDEX IX_Rel ON #lin (RelacionadoSourceKey) INCLUDE (CuentaId, TerceroId, Debito, Credito);

    -- abonos directos (TP)
    SELECT o.SourceKey AS OrigenKey, p.SourceKey AS AbonoKey, p.Debito, p.Credito
    INTO #abono
    FROM #lin o
    JOIN #lin p ON p.RelacionadoSourceKey = o.SourceKey AND p.CuentaId = o.CuentaId AND p.TerceroId = o.TerceroId
    WHERE o.DetalleCartera IN (1, 2) AND o.Resta = 0;

    -- reversiones de abonos (TDev)
    SELECT ab.OrigenKey, SUM(r.Debito) AS Debito, SUM(r.Credito) AS Credito
    INTO #rev
    FROM #abono ab
    JOIN #lin r ON r.RelacionadoSourceKey = ab.AbonoKey
    GROUP BY ab.OrigenKey;

    BEGIN TRAN;
    DELETE fact.CarteraDocumento WHERE EmpresaId = @EmpresaId AND CorteFechaKey = @CorteKey;

    WITH o AS (
        SELECT l.*,
               CASE l.Naturaleza WHEN 'D' THEN l.Debito ELSE l.Credito END AS ValorOriginal,
               CASE l.Naturaleza WHEN 'D' THEN ISNULL(ab.Credito, 0) - ISNULL(rv.Debito, 0)
                                          ELSE ISNULL(ab.Debito, 0)  - ISNULL(rv.Credito, 0) END AS Abonos,
               DATEDIFF(DAY, COALESCE(l.FechaCartera, f.Fecha), @Corte) AS Dias
        FROM #lin l
        JOIN dim.Fecha f ON f.FechaKey = l.FechaKey
        OUTER APPLY (SELECT SUM(x.Debito) AS Debito, SUM(x.Credito) AS Credito FROM #abono x WHERE x.OrigenKey = l.SourceKey) ab
        LEFT JOIN #rev rv ON rv.OrigenKey = l.SourceKey
        WHERE l.DetalleCartera IN (1, 2) AND l.Resta = 0
          AND NOT EXISTS (SELECT 1 FROM #lin p                       -- excluir reversiones de abonos
                          JOIN #lin q ON q.SourceKey = p.RelacionadoSourceKey
                          WHERE p.SourceKey = l.RelacionadoSourceKey AND q.SourceKey IS NOT NULL)
    )
    INSERT fact.CarteraDocumento (EmpresaId, CorteFechaKey, TipoCartera, LineaOrigenSourceKey, NumeroComprobante, NumeroDocumento,
           CuentaCobro, TerceroId, PagadorId, CuentaId, SedeId, CentroCostoId, FechaMovimientoKey, FechaCartera, FechaVencimiento,
           ValorOriginal, Abonos, Saldo, Dias, RangoEdad, CargaId)
    SELECT @EmpresaId, @CorteKey, CASE o.DetalleCartera WHEN 2 THEN 'CXC' ELSE 'CXP' END, o.SourceKey, o.NumeroComprobante, o.NumDocumento,
           (SELECT MAX(fl.CuentaCobro) FROM fact.FacturaLinea fl WHERE fl.EmpresaId = @EmpresaId AND fl.NumeroDocumento = o.NumDocumento),
           o.TerceroId,
           (SELECT MIN(pg.PagadorId) FROM dim.Pagador pg WHERE pg.EmpresaId = @EmpresaId AND pg.TerceroId = o.TerceroId),
           o.CuentaId, o.SedeId, o.CentroCostoId, o.FechaKey, o.FechaCartera, o.FechaVencimiento,
           o.ValorOriginal, o.Abonos, o.ValorOriginal - o.Abonos, o.Dias,
           CASE WHEN o.Dias <= 30 THEN '0-30' WHEN o.Dias <= 60 THEN '31-60' WHEN o.Dias <= 90 THEN '61-90'
                WHEN o.Dias <= 120 THEN '91-120' WHEN o.Dias <= 150 THEN '121-150' WHEN o.Dias <= 180 THEN '151-180'
                WHEN o.Dias <= 360 THEN '181-360' ELSE '>360' END,
           @CargaId
    FROM o
    WHERE o.ValorOriginal <> 0 AND o.ValorOriginal - o.Abonos <> 0;

    -- Cuentas que restan: saldo neto por cuenta, tercero y sede (débito - crédito), sin depender de que los cruces vengan enlazados
    INSERT fact.CarteraDocumento (EmpresaId, CorteFechaKey, TipoCartera, LineaOrigenSourceKey, TerceroId, PagadorId, CuentaId, SedeId,
           FechaMovimientoKey, ValorOriginal, Abonos, Saldo, Dias, RangoEdad, CargaId)
    SELECT @EmpresaId, @CorteKey, 'CXC', MAX(l.SourceKey), l.TerceroId,
           (SELECT MIN(pg.PagadorId) FROM dim.Pagador pg WHERE pg.EmpresaId = @EmpresaId AND pg.TerceroId = l.TerceroId),
           l.CuentaId, l.SedeId, MAX(l.FechaKey), -SUM(l.Credito), -SUM(l.Debito), SUM(l.Debito - l.Credito),
           DATEDIFF(DAY, MAX(f.Fecha), @Corte), 'SIN CRUZAR', @CargaId
    FROM #lin l
    JOIN dim.Fecha f ON f.FechaKey = l.FechaKey
    WHERE l.Resta = 1
    GROUP BY l.CuentaId, l.TerceroId, l.SedeId
    HAVING SUM(l.Debito - l.Credito) <> 0;
    COMMIT;
END;
GO
CREATE OR ALTER VIEW rpt.vw_AntiguedadCartera AS
SELECT c.EmpresaId, c.CorteFechaKey, c.TipoCartera, c.PagadorId, c.TerceroId, c.SedeId, c.RangoEdad,
       SUM(CASE WHEN c.RangoEdad = 'SIN CRUZAR' THEN 0 ELSE 1 END) AS Documentos, SUM(c.ValorOriginal) AS ValorOriginal, SUM(c.Saldo) AS Saldo,
       SUM(CASE WHEN c.RangoEdad IN ('91-120', '121-150', '151-180', '181-360', '>360') THEN c.Saldo ELSE 0 END) AS SaldoMas90
FROM fact.CarteraDocumento c
GROUP BY c.EmpresaId, c.CorteFechaKey, c.TipoCartera, c.PagadorId, c.TerceroId, c.SedeId, c.RangoEdad;
GO
CREATE OR ALTER VIEW rpt.vw_ConciliacionCartera AS
WITH k AS (SELECT DISTINCT EmpresaId, CorteFechaKey FROM fact.CarteraDocumento),
t AS (SELECT 'CXC' AS TipoCartera, 2 AS Detalle UNION ALL SELECT 'CXP', 1)
SELECT k.EmpresaId, k.CorteFechaKey, t.TipoCartera,
       ISNULL(cart.Saldo, 0) AS SaldoCartera,
       ISNULL(lib.Saldo, 0) AS SaldoLibro,
       ISNULL(cart.Saldo, 0) - ISNULL(lib.Saldo, 0) AS Diferencia
FROM k CROSS JOIN t
OUTER APPLY (SELECT SUM(c.Saldo) AS Saldo FROM fact.CarteraDocumento c
             WHERE c.EmpresaId = k.EmpresaId AND c.CorteFechaKey = k.CorteFechaKey AND c.TipoCartera = t.TipoCartera) cart
OUTER APPLY (SELECT CASE WHEN t.Detalle = 2 THEN SUM(a.Debito - a.Credito) ELSE SUM(a.Credito - a.Debito) END AS Saldo
             FROM fact.AsientoLinea a JOIN dim.CuentaContable cu ON cu.CuentaId = a.CuentaId
             WHERE a.EmpresaId = k.EmpresaId AND a.Estado = 1 AND a.FechaKey <= k.CorteFechaKey AND cu.DetalleCartera = t.Detalle
               AND NOT (t.Detalle = 2 AND (cu.Codigo LIKE '1399%' OR cu.Codigo LIKE '1386%'))) lib;
GO
