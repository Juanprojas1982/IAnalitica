/* 1046 · Cartera por roles: cada documento queda marcado como factura de cliente, giro por aplicar, deterioro u otra cuenta.
   - La cartera de clientes es CLIENTE + GIRO. 1306 «Giros para abono a cartera pendientes de aplicar (CR)»
     (Res. Supersalud 1121 de 2013) es dinero ya recibido: resta.
   - El signo sale de la naturaleza de la cuenta, así que el total siempre cuadra con el saldo contable.
   - Difiere a propósito de CARTERAESTADOCUENTAEDADES de SaludIPS, que suma las cuentas de naturaleza crédito.
   - Reemplaza lo que definió 1045 (DbUp registra por nombre y no lo vuelve a ejecutar). */
IF OBJECT_ID(N'cfg.CuentaRolCartera', N'U') IS NULL
CREATE TABLE cfg.CuentaRolCartera (
    CuentaRolId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_CuentaRolCartera PRIMARY KEY,
    EmpresaId   int NULL CONSTRAINT FK_CuentaRol_Empresa REFERENCES seg.Empresa,   -- NULL = regla general
    Prefijo     varchar(20) NOT NULL,
    Rol         varchar(10) NOT NULL CONSTRAINT CK_CuentaRol_Rol CHECK (Rol IN ('CLIENTE', 'GIRO', 'DETERIORO', 'OTRA')),
    CONSTRAINT UQ_CuentaRol UNIQUE (EmpresaId, Prefijo)
);
GO
-- Catálogo de IPS privadas. El de la CGN (ESE) no está verificado: no se siembra. Lo que no tenga regla queda en OTRA.
INSERT cfg.CuentaRolCartera (EmpresaId, Prefijo, Rol)
SELECT NULL, v.Prefijo, v.Rol
FROM (VALUES ('1301', 'CLIENTE'), ('1302', 'CLIENTE'), ('1303', 'CLIENTE'), ('1304', 'CLIENTE'), ('1305', 'CLIENTE'),
             ('1390', 'CLIENTE'), ('1306', 'GIRO'), ('1399', 'DETERIORO')) v (Prefijo, Rol)
WHERE NOT EXISTS (SELECT 1 FROM cfg.CuentaRolCartera r WHERE r.EmpresaId IS NULL AND r.Prefijo = v.Prefijo);
GO
IF COL_LENGTH(N'fact.CarteraDocumento', N'Rol') IS NULL
    ALTER TABLE fact.CarteraDocumento ADD Rol varchar(10) NULL;
GO
CREATE OR ALTER PROCEDURE etl.usp_GenerarCorteCartera
    @EmpresaId int,
    @Corte     date,
    @CargaId   bigint = NULL
AS
BEGIN
    SET NOCOUNT, XACT_ABORT ON;
    DECLARE @CorteKey int = YEAR(@Corte) * 10000 + MONTH(@Corte) * 100 + DAY(@Corte);

    -- rol por cuenta: gana la regla de la empresa sobre la general y, dentro de cada una, el prefijo más largo
    SELECT c.CuentaId,
           CASE WHEN c.DetalleCartera = 2 THEN ISNULL(rol.Rol, 'OTRA') ELSE 'CXP' END AS Rol
    INTO #rol
    FROM dim.CuentaContable c
    OUTER APPLY (SELECT TOP (1) r.Rol FROM cfg.CuentaRolCartera r
                 WHERE (r.EmpresaId = @EmpresaId OR r.EmpresaId IS NULL) AND c.Codigo LIKE r.Prefijo + '%'
                 ORDER BY CASE WHEN r.EmpresaId IS NULL THEN 1 ELSE 0 END, LEN(r.Prefijo) DESC) rol
    WHERE c.EmpresaId = @EmpresaId AND c.DetalleCartera IN (1, 2);

    SELECT a.SourceKey, a.RelacionadoSourceKey, a.FechaKey, a.NumeroComprobante, a.NumDocumento,
           a.CuentaId, a.TerceroId, a.SedeId, a.CentroCostoId, a.Debito, a.Credito,
           a.FechaCartera, a.FechaVencimiento, c.Naturaleza, c.DetalleCartera,
           rol.Rol
    INTO #lin
    FROM fact.AsientoLinea a
    JOIN dim.CuentaContable c ON c.CuentaId = a.CuentaId
    LEFT JOIN #rol rol ON rol.CuentaId = a.CuentaId
    WHERE a.EmpresaId = @EmpresaId AND a.Estado = 1 AND a.FechaKey <= @CorteKey;

    CREATE CLUSTERED INDEX CX ON #lin (SourceKey);
    CREATE INDEX IX_Rel ON #lin (RelacionadoSourceKey) INCLUDE (CuentaId, TerceroId, Debito, Credito);

    -- abonos directos (TP)
    SELECT o.SourceKey AS OrigenKey, p.SourceKey AS AbonoKey, p.Debito, p.Credito
    INTO #abono
    FROM #lin o
    JOIN #lin p ON p.RelacionadoSourceKey = o.SourceKey AND p.CuentaId = o.CuentaId AND p.TerceroId = o.TerceroId
    WHERE o.DetalleCartera IN (1, 2);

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
               -- cartera: la cuenta de naturaleza crédito resta; cuentas por pagar: resta la de naturaleza débito
               CASE WHEN (l.DetalleCartera = 2 AND l.Naturaleza = 'C') OR (l.DetalleCartera = 1 AND l.Naturaleza = 'D') THEN -1 ELSE 1 END AS Signo,
               CASE l.Naturaleza WHEN 'D' THEN l.Debito ELSE l.Credito END AS ValorOriginal,
               CASE l.Naturaleza WHEN 'D' THEN ISNULL(ab.Credito, 0) - ISNULL(rv.Debito, 0)
                                          ELSE ISNULL(ab.Debito, 0)  - ISNULL(rv.Credito, 0) END AS Abonos,
               DATEDIFF(DAY, COALESCE(l.FechaCartera, f.Fecha), @Corte) AS Dias
        FROM #lin l
        JOIN dim.Fecha f ON f.FechaKey = l.FechaKey
        OUTER APPLY (SELECT SUM(x.Debito) AS Debito, SUM(x.Credito) AS Credito FROM #abono x WHERE x.OrigenKey = l.SourceKey) ab
        LEFT JOIN #rev rv ON rv.OrigenKey = l.SourceKey
        WHERE l.DetalleCartera IN (1, 2)
          AND NOT EXISTS (SELECT 1 FROM #lin p                       -- excluir reversiones de abonos
                          JOIN #lin q ON q.SourceKey = p.RelacionadoSourceKey
                          WHERE p.SourceKey = l.RelacionadoSourceKey AND q.SourceKey IS NOT NULL)
          AND NOT EXISTS (SELECT 1 FROM #lin p                       -- ni reversiones de pagos sin documento
                          WHERE p.SourceKey = l.RelacionadoSourceKey AND p.CuentaId = l.CuentaId AND p.TerceroId = l.TerceroId
                            AND ((l.Debito <> 0 AND p.Credito <> 0) OR (l.Credito <> 0 AND p.Debito <> 0)))
    )
    INSERT fact.CarteraDocumento (EmpresaId, CorteFechaKey, TipoCartera, LineaOrigenSourceKey, NumeroComprobante, NumeroDocumento,
           CuentaCobro, TerceroId, PagadorId, CuentaId, SedeId, CentroCostoId, FechaMovimientoKey, FechaCartera, FechaVencimiento,
           ValorOriginal, Abonos, Saldo, Dias, RangoEdad, CargaId, Rol)
    SELECT @EmpresaId, @CorteKey, CASE o.DetalleCartera WHEN 2 THEN 'CXC' ELSE 'CXP' END, o.SourceKey, o.NumeroComprobante, o.NumDocumento,
           (SELECT MAX(fl.CuentaCobro) FROM fact.FacturaLinea fl WHERE fl.EmpresaId = @EmpresaId AND fl.NumeroDocumento = o.NumDocumento),
           o.TerceroId,
           (SELECT MIN(pg.PagadorId) FROM dim.Pagador pg WHERE pg.EmpresaId = @EmpresaId AND pg.TerceroId = o.TerceroId),
           o.CuentaId, o.SedeId, o.CentroCostoId, o.FechaKey, o.FechaCartera, o.FechaVencimiento,
           o.Signo * o.ValorOriginal, o.Signo * o.Abonos, o.Signo * (o.ValorOriginal - o.Abonos), o.Dias,
           CASE WHEN o.Dias <= 30 THEN '0-30' WHEN o.Dias <= 60 THEN '31-60' WHEN o.Dias <= 90 THEN '61-90'
                WHEN o.Dias <= 120 THEN '91-120' WHEN o.Dias <= 150 THEN '121-150' WHEN o.Dias <= 180 THEN '151-180'
                WHEN o.Dias <= 360 THEN '181-360' ELSE '>360' END,
           @CargaId, o.Rol
    FROM o
    WHERE o.ValorOriginal <> 0 AND o.ValorOriginal - o.Abonos <> 0;

    -- Sin cruzar: lo que el saldo contable de la cuenta, tercero y sede no explica con documentos
    -- (pagos o descuentos sin factura relacionada, reversiones sueltas y cruces entre terceros o sedes)
    WITH m AS (
        -- un abono (o su reversión) cuenta en la sede del documento que afecta, aunque se registre en otra
        SELECT l.CuentaId, l.TerceroId,
               CASE WHEN q.SourceKey IS NOT NULL THEN q.SedeId WHEN p.SourceKey IS NOT NULL THEN p.SedeId ELSE l.SedeId END AS SedeId,
               l.DetalleCartera, l.Rol, l.SourceKey, l.FechaKey,
               CASE l.DetalleCartera WHEN 2 THEN l.Debito - l.Credito ELSE l.Credito - l.Debito END AS Valor
        FROM #lin l
        LEFT JOIN #lin p ON p.SourceKey = l.RelacionadoSourceKey AND p.CuentaId = l.CuentaId AND p.TerceroId = l.TerceroId
        LEFT JOIN #lin q ON q.SourceKey = p.RelacionadoSourceKey AND q.CuentaId = p.CuentaId AND q.TerceroId = p.TerceroId
        WHERE l.DetalleCartera IN (1, 2)
        UNION ALL
        SELECT d.CuentaId, d.TerceroId, d.SedeId, CASE d.TipoCartera WHEN 'CXC' THEN 2 ELSE 1 END, d.Rol, NULL, NULL, -d.Saldo
        FROM fact.CarteraDocumento d
        WHERE d.EmpresaId = @EmpresaId AND d.CorteFechaKey = @CorteKey
    ),
    s AS (
        SELECT CuentaId, TerceroId, SedeId, DetalleCartera, Rol, MAX(SourceKey) AS SourceKey, MAX(FechaKey) AS FechaKey, SUM(Valor) AS Saldo
        FROM m
        GROUP BY CuentaId, TerceroId, SedeId, DetalleCartera, Rol
        HAVING SUM(Valor) <> 0
    )
    INSERT fact.CarteraDocumento (EmpresaId, CorteFechaKey, TipoCartera, LineaOrigenSourceKey, TerceroId, PagadorId, CuentaId, SedeId,
           FechaMovimientoKey, ValorOriginal, Abonos, Saldo, Dias, RangoEdad, CargaId, Rol)
    SELECT @EmpresaId, @CorteKey, CASE s.DetalleCartera WHEN 2 THEN 'CXC' ELSE 'CXP' END, s.SourceKey, s.TerceroId,
           (SELECT MIN(pg.PagadorId) FROM dim.Pagador pg WHERE pg.EmpresaId = @EmpresaId AND pg.TerceroId = s.TerceroId),
           s.CuentaId, s.SedeId, s.FechaKey, 0, -s.Saldo, s.Saldo, DATEDIFF(DAY, f.Fecha, @Corte), 'SIN CRUZAR', @CargaId, s.Rol
    FROM s
    JOIN dim.Fecha f ON f.FechaKey = s.FechaKey;
    COMMIT;
END;
GO
CREATE OR ALTER VIEW rpt.vw_AntiguedadCartera AS
SELECT c.EmpresaId, c.CorteFechaKey, c.TipoCartera, c.PagadorId, c.TerceroId, c.SedeId, c.RangoEdad,
       SUM(CASE WHEN c.RangoEdad = 'SIN CRUZAR' THEN 0 ELSE 1 END) AS Documentos, SUM(c.ValorOriginal) AS ValorOriginal, SUM(c.Saldo) AS Saldo,
       SUM(CASE WHEN c.RangoEdad IN ('91-120', '121-150', '151-180', '181-360', '>360') THEN c.Saldo ELSE 0 END) AS SaldoMas90,
       c.Rol,
       -- en positivo para las métricas (el motor no admite expresiones con signo)
       SUM(CASE WHEN c.Rol = 'GIRO' THEN -c.Saldo ELSE 0 END) AS GiroSinAplicar,
       SUM(CASE WHEN c.Rol = 'DETERIORO' THEN -c.Saldo ELSE 0 END) AS Deterioro
FROM fact.CarteraDocumento c
GROUP BY c.EmpresaId, c.CorteFechaKey, c.TipoCartera, c.PagadorId, c.TerceroId, c.SedeId, c.RangoEdad, c.Rol;
GO
-- DSO por pagador: cartera de clientes neta de giros frente a lo facturado en los 90 días anteriores (DSO = saldo / facturado × 90).
-- Lo vencido se mide sobre las facturas abiertas (un giro por aplicar no vence).
CREATE OR ALTER VIEW rpt.vw_CarteraPagador AS
WITH k AS (
    SELECT DISTINCT EmpresaId, CorteFechaKey, PagadorId FROM fact.CarteraDocumento
    WHERE PagadorId IS NOT NULL AND TipoCartera = 'CXC' AND Rol IN ('CLIENTE', 'GIRO'))
SELECT k.EmpresaId, k.CorteFechaKey, k.PagadorId,
       s.SaldoCxC, s.SaldoCxCMas90, ISNULL(f.Facturado90, 0) AS Facturado90
FROM k
CROSS APPLY (SELECT DATEADD(DAY, -90, CONVERT(date, CAST(k.CorteFechaKey AS char(8)), 112)) AS Desde) d
CROSS APPLY (SELECT SUM(c.Saldo) AS SaldoCxC,
                    SUM(CASE WHEN c.Rol = 'CLIENTE' AND c.RangoEdad IN ('91-120', '121-150', '151-180', '181-360', '>360') THEN c.Saldo ELSE 0 END) AS SaldoCxCMas90
             FROM fact.CarteraDocumento c
             WHERE c.EmpresaId = k.EmpresaId AND c.CorteFechaKey = k.CorteFechaKey AND c.PagadorId = k.PagadorId
               AND c.TipoCartera = 'CXC' AND c.Rol IN ('CLIENTE', 'GIRO')) s
OUTER APPLY (SELECT SUM(fl.ValorNeto) AS Facturado90
             FROM fact.FacturaLinea fl
             WHERE fl.EmpresaId = k.EmpresaId AND fl.PagadorId = k.PagadorId AND fl.Anulada = 0
               AND fl.FechaEmisionKey > YEAR(d.Desde) * 10000 + MONTH(d.Desde) * 100 + DAY(d.Desde)
               AND fl.FechaEmisionKey <= k.CorteFechaKey) f;
GO
-- Conciliación: cartera calculada (todos los roles) frente al saldo contable de las cuentas con DetalleCartera (2 CxC, 1 CxP)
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
             WHERE a.EmpresaId = k.EmpresaId AND a.Estado = 1 AND a.FechaKey <= k.CorteFechaKey AND cu.DetalleCartera = t.Detalle) lib;
GO
-- Recalcula los cortes que ya existan (no tienen Rol). Cada corte se confirma por separado: si el despliegue se corta
-- por tiempo, al reintentar sigue con los que faltan. El migrador también queda filtrado por RLS: se usa contexto de superadmin.
EXEC sys.sp_set_session_context N'EsSuperAdmin', 1;
DECLARE @e int, @k int, @corte date, @i int = 1;
-- tabla variable y WHILE: no se puede abrir un cursor sobre una tabla con índice columnstore agrupado
DECLARE @cortes TABLE (n int IDENTITY(1,1) PRIMARY KEY, EmpresaId int, CorteFechaKey int);
INSERT @cortes (EmpresaId, CorteFechaKey) SELECT DISTINCT EmpresaId, CorteFechaKey FROM fact.CarteraDocumento WHERE Rol IS NULL;
WHILE @i <= (SELECT COUNT(*) FROM @cortes)
BEGIN
    SELECT @e = EmpresaId, @k = CorteFechaKey FROM @cortes WHERE n = @i;
    SET @corte = CONVERT(date, CAST(@k AS char(8)), 112);
    EXEC etl.usp_GenerarCorteCartera @EmpresaId = @e, @Corte = @corte;
    SET @i += 1;
END;
EXEC sys.sp_set_session_context N'EsSuperAdmin', NULL;
GO
