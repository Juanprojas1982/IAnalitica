# IAnalitica — Plan por fases, pendientes, riesgos, decisiones D01–D65, divergencias

Parte de `docs/CONTEXTO.md` (índice). La numeración §N es global y se conserva entre archivos. Precedencia y reglas de uso: `01_reglas_arquitectura_seguridad.md` §0.

## 9. Plan por fases
| Fase | Estado | Criterio de aceptación | ¿Cerrado con datos reales? |
|---|---|---|---|
| F0 Base | ✅ | 2 empresas; `Admin{NIT}` de A no ve B | Sí (prueba automatizada) |
| F1 Conector | ✅ fase 1 en rama `feature/analitica-conector` de SaludIPS (2026-12-08): catálogos, asientos, facturas; simulación contra copia real OK (42 cargas, facturas cuadran contra `mFacturas`) | JSON cuadran contra `SIPS_5` y `ESTADORESULTADOSCENTROCOSTOHORIZONTAL` | Parcial: envío contra la API local OK (2026-12-08); falta cuadre con reportes |
| F2 Ingesta | ✅ | 13 meses; cartera ≤ 0,5 % vs `CARTERAESTADOCUENTAEDADES` | No |
| F3 Dashboards | ✅ parcial | Los 3 pilotos los usan | No |
| F4 Auditor y validador | ✅ parcial | ≥ 80 % de hallazgos confirmados reales | No |
| F5 Costos e IA | ✅ parcial | Conservación del costo; consumo IA dentro del tope | Conservación y tope: sí (sintético). Pilotos y modelo real: no |
| Facturación (cuenta de cobro, `fac`) | ✅ parcial | Pasos 1–9 en `main` (PR #8); paso 10 (excedente IA) diferido a D50. Pruebas de integración en CI: 318/318 | No |
| F6 Despliegue piloto | ⏳ | 95 % de noches con carga correcta durante 30 días | — (bloqueada por P1 y por datos reales) |

## 10. Pendientes y decisiones abiertas
### Técnicos (próximos)
1. Adaptador Anthropic (`IAsistenteChatClientFactory`): instalar y probar el paquete `Anthropic`; requiere clave y aprobación D32.
2. Ingesta de `nomina`, `prestaciones`, `movimientos-inventario` (bases COSTO_PERSONAL, ACTIVIDADES, ATENCIONES, CONSUMO_INSUMOS) y de los hechos de agenda, farmacia, tesorería (`recibos`), presupuesto, admisiones/prestaciones. Hoy se rechazan con `ENTIDAD_NO_SOPORTADA`.
3. Clasificación de centros de costo (`TipoCC`) y carga de bases manuales de costos.
4. Cierre de periodo (`etl.PeriodoCierre`) y trabajo `ALERTAS`; alerta para `VENENO`; llamar `ia.usp_CerrarPeriodo`.
5. Bajada del catálogo regulatorio a SaludIPS y validación en tiempo real; reglas R3, R4, R7–R9; descarga automática del dataset `nauz-qkjw` (campos por validar).
6. Resto del auditor (CON-03, CON-05…09, TAR-03…05/07/08, FE-04/05, AGE, ALM, PAR, USU-02/03); parte CxP de CON-04; resumen semanal por correo (sin proveedor de correo, D32).
7. Asistente: streaming SSE, panel `Ctrl+K`, valoración 👍/👎, evaluaciones (`ia.Modelo.EvaluacionAprobada`), caché de prompt, conteo exacto de tokens, resumen de historial, `ModeloRespaldoId`, consumo visible y alertas 70/90 %.
8. Contrato 05: agregar `tarifas-suministros`, `catalogo-medicamentos`, `ordenes-externas`, `presupuesto-publico`, `contratos-publicos` con tablas destino (P9). Compartir DTO `Ingesta.Contracts` con el conector (NuGet privado vs copia verificada por pruebas).
9. Selector de empresa del superadmin con motivo y registro `aud.AccesoSuperadmin` (no existe); dashboards del superadmin.
10. Almacenamiento de reportes compartido o Blob si hay varios nodos (`Reportes:Almacen:Ruta`; igual `Facturacion:Almacen:Ruta`; ambas ya son obligatorias fuera de Development en Web y Worker, que fallan al arrancar si faltan); llaves de Data Protection y de firma de token en Key Vault (F6).
11. Gráficos en PDF (hoy tablas y KPI); logo en PDF; QR del 2FA.

12. Facturación: paso 10 (excedente IA, script 1042) al activar la IA a clientes (D50); decisiones D49 y D45 abiertas (detalle en `08` §35).
14. Conector SaludIPS (F1, fase 1 hecha 2026-12-08; código en el repo SaludIPS, rama `feature/analitica-conector`, PR #13; manual `SaludIPS/docs/manuales/desarrollo/conector-analitica.md`). Siguientes pasos, en orden:
    1. ✅ **Envío real contra la API (2026-12-08)**, API y Worker locales, SQL en contenedor, copia `SIFacturacionApiPalermo`: 42 cargas `OK`, 0 fallidas. Filas, débitos/créditos y `valorNeto` por mes iguales entre `analitica.fn_Asientos`/`fn_Facturas` y `fact.*` (202512–202610). 1 rechazo (`CAMPO_REQUERIDO`): factura anulada de 2023 con `valorNeto` vacío en el origen. Observado: las anulaciones insertan 2.109 líneas anuladas con emisión anterior a la ventana (`Anulada = 1`). Corregido el mismo día: el Worker no arrancaba con `DOTNET_ENVIRONMENT=Development` (faltaban registros de DI); ahora se componen en `ComposicionWorker` y hay prueba.
    2. ✅ **Login `analitica_lector` (2026-12-08)** creado en `10.0.0.5` (hubo que corregir `scripts/sql/2026-12-08_AnaliticaLector.sql`: `EXEC()` con `DB_NAME()` no compilaba). Envío repetido con él: 18 cargas OK (14 `SIN_CAMBIOS`, asientos y facturas en `VENTANA` desde 202609 solo actualizan, sin duplicar). El encadenamiento de propiedad funciona y el login no puede leer ninguna tabla fuera de `analitica`.
    3. Cuadre contra `ESTADORESULTADOSCENTROCOSTOHORIZONTAL`, `CARTERAESTADOCUENTAEDADES`, `SIPS_5`; validar `[S]`: `VrCosto`, `TipoPersona`, `pCajas.IdCuenta`, `Anulado <> 0` = anulada.
       Resultado (BD de prueba, datos al 21-oct-2026): estado de resultados, facturación y cartera cuadran; `SIPS_5` oculta empresas inactivas. Confirmados `Anulado <> 0` y `TipoPersona` (0 natural, 1 jurídica). Sin datos para validar `VrCosto` ni `pCajas.IdCuenta`.
       Cartera (`1046`, reemplaza a `1045`): cada documento tiene un rol según `cfg.CuentaRolCartera` (`CLIENTE` 1301–1305 y 1390, `GIRO` 1306, `DETERIORO` 1399, `OTRA` el resto; se ajusta por empresa). La cartera de clientes y el DSO son `CLIENTE` + `GIRO`; deterioro y otras cuentas van aparte. Lo que el saldo contable no explica con documentos queda en `SIN CRUZAR`. **Difiere a propósito** de `CARTERAESTADOCUENTAEDADES`, que suma las cuentas de naturaleza crédito. Criterio: el total de todos los roles cuadra con el saldo contable. `[S]`: catálogo CGN (ESE) sin prefijos sembrados; dinámica oficial de `1399`; que `1330`, `1365` y `1380` no sean cartera de clientes (confirmar con contabilidad).
    4. Menores diferidos de la revisión: fila `EN_CURSO` si se detiene el servicio; sin fila general si falla `/v1/estado`; `ex.Message` de `SqlException` al log/monitor; `HttpClientHandler` sin liberar; tope de 64 MB descomprimido; anulación por servicio fuera de ventana; documentar forma exacta del hash (UTF-16, sin trim); comilla en `ClaveLector`; `ejecutar-ahora` sin validar entidad ni mutex; permiso de carpeta de simulación con `LocalService`.
    5. Fase 2: pantalla «Integración analítica» en SaludIPS, `especialidades` y entidades que la API aún rechaza (recibos, inventario, glosas, nómina, agenda…).
    BD de prueba: `10.0.0.5/SIFacturacionApiPalermo` (P75, copia real) tiene el esquema `analitica` aplicado sin registrar en `__MigrationHistory`, los parámetros con `Habilitado = NO` y una sal de prueba; se entra con la cadena `ModelSIFacturacion` de `SaludIPSNet.Web/ConnectionStrings.config` (clave cifrada con el Cipher de SaludIPS; la autenticación de Windows falla). **Ojo:** ese archivo puede apuntar a otra base (el 2026-12-08 apuntaba a `SIFacturacionProinsaludprueba`): forzar `Initial Catalog=SIFacturacionApiPalermo`.
    Repetir la prueba local: SQL Server 2022 en contenedor (el `ianalitica-local` queda detenido en `127.0.0.1:14333`; usar `127.0.0.1`, no `localhost`; las claves de esa sesión eran temporales, así que lo normal es borrarlo y crearlo de nuevo), migrar según `README.md`, usuarios de `rol_app` y `rol_etl`, API con `Ingesta__PermitirHttp=true` en `http://localhost:5255`, Worker, y alta de la empresa (portal). En SaludIPS se ponen `Analitica.UrlBase`/`ClientId`/`ClientSecret.Secreto`, `ModoSimulacion = NO` y `Habilitado = SI`, y al terminar se vuelven a `Habilitado = NO` y `ModoSimulacion = SI`.
13. Landing (carpeta `landing/`): **LD-01 a LD-04 implementados el 2026-11-17** (PR 15 a 18). Quedan: LD-05 B (prueba social, tras los pilotos), probar Firefox y Safari, y resolver los 9 pendientes de `build.py --publicar` antes de publicar (7 avisos `data-provisional` por P5, P17/P11, P1, referencias normativas y caso SaludIPS; y `correoComercial`/`urlPortal` de `config.js`, por P8).

### Decisiones de diseño abiertas
- Usuarios únicos globales vs. sufijo por empresa.
- Transacción única por carga vs. partir por día si la carga inicial de ~2 M líneas lo exige.
- Dashboard gerencial propio vs. widgets de otros módulos (`ModulosAdicionales`).
- Exportador de Azure Monitor y su límite de ingesta; licencias de Mapperly y ApexCharts.
- Permiso propio `costos.configurar`.

### Para el dueño / equipo funcional
| # | Pendiente | Responsable | Bloquea |
|---|---|---|---|
| P1 | Región de Azure | Dueño + abogado | F6 |
| P2 | Validar `[S]` de 06, 11 y 15 (fechas de atención, `VrCosto`, `DiaHorario`, `TipoPersona`, `ClaseTercero`, `TipoCentroCosto`, `EstadoEntidad = 0`, factores por CUM) | Equipo funcional | Métricas que los usan |
| P3 | Cobertura de `dFacturasServicios` | Técnico | Enlace de facturas (hay respaldo) |
| P5 | Revisión y firma de documentos legales | Abogado | Contratos y pilotos |
| P6 | Fórmulas de riesgo de la ESE | ESE piloto | Simulador (fase 2) |
| P7 | Reglas de distribución de costos por piloto (centros, orden, base) | Cada piloto | Cierre de F5 |
| P8 | Dominio (la marca ya se aplicó al landing el 2026-11-17 con el manual de identidad de Procesos en Línea; falta confirmar los tonos derivados y si IAnalitica tendrá isotipo propio) | Dueño | Landing |
| P10 | Confirmar matriz rol × permiso | Dueño | Nada (script nuevo) |
| DP-14 | Grupos: por dónde lee el portal la membresía. D60 dice «conexión `rol_etl`», pero el portal no la tiene (solo el Worker). Recomendado: procedimiento fijo con `EXECUTE AS`; alternativas en `planes/PL-15` | Dueño | PL-15 |
| DP-15 | Grupos: aceptar que `siempre/9000_rls.sql` deje la escritura de `seg.UsuarioGrupo` y `seg.GrupoEmpresa` solo al superadmin (D60 daba la RLS por intacta); sin eso una empresa puede inscribirse en un grupo ajeno | Dueño | PL-15 |
| P11 | Planes de IA, tarifa de venta (COP por millón de tokens), cupo, autorización de excedente, visibilidad del costo | Dueño | IA a clientes |
| — | ¿`CodPlan` es parte del cruce de tarifas? ¿`pSuministros.Costo` y `Valor` son por unidad o por presentación? ¿Tabla de CxP para CON-04? ¿Ruta del menú SaludIPS por hallazgo? ¿Campos del dataset `nauz-qkjw`? | Equipo funcional | TAR-02, validador, CON-04 |
| — | Homologación `TipoOrigen` → administrativo/apoyo/productivo | Equipo funcional | Reglas por defecto de costos |
| P13 | Ajustar SEXTA (a), (b), (d) y Anexo A 6(c) del contrato con el texto de `08` §34; fijar [N] días | Abogado + dueño | Primer cobro real |
| P15 | Cuenta SMTP, dominio con SPF/DKIM/DMARC, secreto en Key Vault, costo (D32) | Dueño (depende de P8) | Primer envío real |
| P16 | Blob para PDF de cuentas (durabilidad/retención), con cotización | Dueño (D32) | Producción |
| P17 | Canon por plan y planes comerciales (amplía P11) | Dueño | Primer cobro real |
| P18 | Datos del emisor, instrucciones de pago, `CORREO_OPERACION` | Dueño | Paso 6 de facturación |
| P19 | Tarifa de IA publicada para el cliente | Técnico | D50 |
| P21 | Plazo de retención de cuentas, pagos y destinatarios | Abogado / contador | Política de borrado |
| P22 | **Resuelto el 2026-11-17:** el landing se integró a este repo como carpeta `landing/` (con su historial); ya no existe como repo aparte | — | — |
| — | Diagnóstico SIPS_108 vs SIPS_550_1: ejecutar el script de §4 de `30_DIAGNOSTICO_SIPS108_vs_SIPS550.md` contra una base real; causa probable (sin confirmar) = INNER JOIN a la tarifa del manual | Técnico | — |

## 11. Riesgos
| Riesgo | Control |
|---|---|
| Cifras que no cuadran | Cuadre contra reportes de SaludIPS antes de mostrar un dashboard a un cliente |
| Falsos positivos en auditor/validador | Reglas de alta certeza, `FALSO_POSITIVO`, factores validados |
| Fuga entre empresas | RLS + filtro en handlers + pruebas por PR |
| Costo de nube o IA | D32, presupuesto con alertas, topes de IA, cupo gratuito con pausa |
| Licencias comerciales | Verificar al instalar; QuestPDF revisión anual (umbral USD 1 M) |
| Alcance creciente | Lo nuevo entra como fase posterior |
| Ramas largas sin integrar | Cadena F0–F6 integrada en `main` (PR #8); borrar las ramas `feature/*` intermedias |

## 12. Decisiones (registro)
| # | Decisión |
|---|---|
| D01 | Producto IAnalitica, solo sector salud |
| D02 | Paga la institución, cada una por su cuenta |
| D03 | La implementación incluye configuración, cuadre, reglas y capacitación |
| D04 | 3 pilotos: operador farmacéutico, IPS privada, ESE |
| D05 | Landing sin precios (solo «Cotizar»), independiente del HIS; caso SaludIPS sin cifras de mejora hasta medir y autorizar |
| D06 | Landing en SmarterASP con dominio propio; la plataforma se aloja aparte |
| D10 | .NET 10, Clean Architecture, CQRS con mediador propio, EF Core, SQL Server, Blazor. Repo `Juanprojas1982/IAnalitica` |
| D11 | BD central multiempresa con `EmpresaId` + RLS; usuario de una sola empresa; superadmin ve todas |
| D12 | ASP.NET Core Identity (no Entra); 2FA obligatorio para administradores |
| D13 | Ingesta por API OAuth2 client credentials; en el conector «usuario/contraseña» = ClientId/ClientSecret |
| D14 | Conector dentro de SaludIPS (`SaludIPSNet.Analitica.Conector`, net48, servicio de Windows); SaludIPS es on-premise con salida a internet |
| D15 | Los parámetros de SaludIPS se copian solos a la nueva vigencia |
| D16 | Dashboards declarativos sobre capa semántica; perfiles por módulos activos |
| D17 | Auditor de configuración: solo lectura, sugiere y hace seguimiento |
| D18 | Validador de precios máximos con catálogo regulatorio central |
| D19 | Hosting Azure; región pendiente |
| D20 | Anthropic: Haiku 5.5 en pruebas, Sonnet 5.5 en producción; sin proveedores chinos |
| D21 | Cobro IA: cupo en el canon + excedente a tarifa configurable con tope |
| D22 | OpenTelemetry → Azure Monitor con muestreo; auditoría de negocio en `aud.*` |
| D23 | Cola detrás de `IColaTrabajos`; pilotos con cola SQL; Storage Queues solo con cotización |
| D24 | Reportes imprimibles/descargables siempre en segundo plano |
| D25–D27 | Solo el superadmin crea empresas; contraseña inicial aleatoria de 14 caracteres (72 h, cambio y 2FA obligatorios); un solo `Admin{NIT}` por empresa |
| D30 | Diseño con Opus, implementación con Sonnet |
| D31 | Documentos legales: borradores que revisa y firma un abogado |
| D32 | Costo primero: precio oficial con fecha + estimado mensual + aprobación explícita |
| D33 | Licencias comunitarias: la empresa factura < USD 1 M/año (declarado por el dueño, 2026-10-26); QuestPDF comunitaria |
| D34 | Mediador propio, sin MediatR; preferir componentes .NET o MIT/Apache sin vencimientos |
| D35 | RLS por `SESSION_CONTEXT`; desactivación controlada por la aplicación; dos roles de BD |
| D36 | RLS en script que corre en cada despliegue |
| D37 | Matriz rol × permiso `[S]` |
| D38 | Primer superadmin por comando del migrador; plan `PILOTO` con cupo 0 `[S]` |
| D39 | Una serie global CC asignada al emitir; sin reutilización; la anulación conserva el número |
| D40 | Emisión y envío automáticos; interruptor «requiere aprobación» global/por empresa, apagado |
| D42 | PDF adjunto solo para la cuenta de cobro |
| D44 | Periodo de IA a hora Colombia (1042), previo a cobrar excedente |
| D47 | Mes vencido; generación y envío el día 1 06:00 Bogotá |
| D48 | Prorrateo por días calendario en altas, terminaciones y cambios a mitad de mes `[S]` |
| D51 | El canon se cobra siempre, también en suspensión por mora (confirmar con abogado, P13) |
| D52 | Sin DIAN, sin IVA, sin notas; corrección = anular + reemitir |
| D53 | SMTP genérico solo por configuración de despliegue; clave en Key Vault/User Secrets |
| D54 | Disponible = cuentas con `EsBanco = 1` o grupo 11 del PUC comercial; saldos iniciales fuera del flujo, en columna propia. ESE (CGN) por validar (PL-01, DP-1) |
| D55 | Fotos de admisiones pendientes: diarias 35 días + la última de cada mes (PL-03, DP-3) |
| D56 | Metas, presupuesto, deterioro y cierre de periodo usan `admin.usuarios` hasta cerrar P10 (DP-4) |
| D57 | Cierre de periodo en dos fases: blando ahora (no bloquea la ingesta; foto de KPI y aviso si cambian) y duro por empresa cuando su conector esté actualizado (PL-05, DP-5) |
| D58 | Presupuesto gerencial por portal en CSV; Excel después (PL-06, DP-6) |
| D59 | Deterioro de cartera: porcentaje por rango de edad y empresa, excepción por pagador, rotulado «estimado, no contable»; alcance nuevo fuera de la spec (PL-08, DP-7) |
| D60 | Grupos de instituciones: el usuario sigue en una empresa (D11 intacta), un servicio consulta empresa por empresa, la RLS no cambia; la membresía se lee con una consulta fija por `rol_etl`, única excepción (PL-15, DP-9) |
| D61 | Costo de personal por cargo: mínimo 3 empleados con supresión complementaria; sin productividad individual de administrativos (PL-12, DP-10) |
| D62 | Corte de salida por piloto: IPS privada, operador farmacéutico y ESE según `docs/planes/00_INDICE.md` (DP-11) |
| D63 | Producción por profesional dentro de `AGENDA`; no se crea el módulo `PRODUCTIVIDAD` (PL-12, DP-12) |
| D64 | El trabajo `ALERTAS` evalúa el último mes completo; KPI por corte, el último corte (PL-04, DP-13) |
| D65 | `inventario` se recibe sin exigir el módulo `INVENTARIO` (alimenta el costeo); los tableros sí lo exigen (PL-10) |
| D66 | Render de dashboards: SSR + estado en URL + SVG, con JS propio solo como mejora progresiva (tooltips); sin InteractiveAuto, MudBlazor ni librerías de gráficos. Se reabre si un piloto pide filtros cruzados sin recargar (UI-03, UI-05) |
| Abiertas | D45 (motivo para ver facturación como superadmin), D49 (`fac.consultar` a FINANCIERO/TESORERO), D50 (excedente IA); ver `08`. D60 pendiente de precisar con DP-14 y DP-15 (§10) antes de implementar PL-15 |

## 13. Divergencias spec original ↔ implementación (la implementación manda)
| Spec original | Realidad |
|---|---|
| Dashboards con MudBlazor/ApexCharts, `InteractiveAuto` | SSR + estado en URL + SVG; JS propio solo para tooltips (`js/graficos.js`, sin librerías) |
| Descarga de reportes por SAS de 15 min en Blob | Disco local, descarga por el portal con sesión |
| Diez herramientas fijas del asistente | Dos herramientas genéricas sobre el catálogo semántico |
| Dashboard `auditor_config` en la capa semántica | Página dedicada `/auditor` (permiso `dash.auditor_config` sí aplica) |
| Cadena nocturna incluye `DISTRIBUIR_COSTOS` y `ALERTAS` | Existe `CALCULAR_COSTOS` (por mes); `ALERTAS` no existe |
| Exportador Azure Monitor | Consola/OTLP |
| README y menciones a MediatR | No se usa MediatR |

