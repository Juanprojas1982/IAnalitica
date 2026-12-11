## Contexto del proyecto (leer primero)
Índice: `docs/CONTEXTO.md`. Cargar solo el archivo de `docs/contexto/` que aplique al cambio; `01_reglas_arquitectura_seguridad.md` siempre. DDL: manda `database/scripts`. `docs/archivo/` es histórico (solo la spec maestra 24): no usar como fuente. Estado: F0–F5 hechas; facturación `fac` pasos 1–9 hechos (paso 10 diferido, D50); conector SaludIPS fase 1 hecho en el repo SaludIPS (PR Informaticaygestion/SaludIPS#13, sin fusionar) y probado contra la API local con el login lector; siguiente: cuadre contra reportes de SaludIPS (`06` §10 punto 14.3); F6 despliegue sin iniciar. Hay supuestos marcados `[S]` y pendientes en `06_plan_pendientes_decisiones.md`; no inventar lo que no esté ahí.

## Análisis de código (SharpLens, MCP `sharplens`)

Servidor Roslyn registrado en el registro global (user scope) de cada equipo, no en `.mcp.json`; si la solución no está cargada, llamar `load_solution` con `IAnalitica.sln`. Coordenadas **base 0** (línea y columna); se puede direccionar por nombre con `typeName`/`memberName`. Tras editar archivos con Edit/Write, llamar `sync_documents` antes de volver a consultar.

**Antes de editar un símbolo C# existente**
- Tipo o miembro: `find_references`; método: `find_callers` (resuelve despacho por interfaz, p. ej. `Mediador.RequestWrapper.Handle`). Reportar llamadores y riesgo antes de tocar.
- Handler (`IRequestHandler<,>`): analizar también el **request** (`find_references` sobre el command/query: endpoints, `.razor`, Worker, tests), sus atributos de pipeline (`[RequierePermiso]`, módulo, caché, transacción) y `find_tests`.
- Cambio de firma: `analyze_change_impact` (`rename|changeType|addParameter|removeParameter|changeAccessibility|delete`) o `change_signature` con `preview: true`.
- Registro por reflexión (`MediacionExtensions`, `DependencyInjection`): un resultado vacío no prueba que el símbolo no se use; confirmar con `find_reflection_usage` y búsqueda de texto.

**Renombrar**: siempre `rename_symbol` (nunca buscar y reemplazar). Luego `dotnet build` sin advertencias y pruebas.
- Las referencias desde `.razor` aparecen en el `.g.cs` generado y el rename no edita el markup: revisar los `.razor` a mano. Componentes Razor (`<Componente>`): sin soporte de referencias ni rename; usar búsqueda de texto.
- Entidades EF Core: la clase se puede renombrar si hay `ToTable` explícito. Renombrar una **propiedad** sin `HasColumnName` cambia la columna por convención y rompe en ejecución; contrastar con el DDL en `database/scripts`.

**Fuera de C#** (T-SQL, markup Razor, `appsettings*.json`, docs): búsqueda de texto. Los procedimientos `usp_*` se invocan como cadenas desde Dapper; buscar el nombre en `src` y `tests`.

**Antes de commit**: `dotnet build` sin advertencias, pruebas afectadas (`find_tests` sobre los símbolos cambiados) y, si cambia API pública, `diff_api_surface` contra `main`.
