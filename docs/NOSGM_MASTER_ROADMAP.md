# NosGM Master Roadmap 2.0 / Hoja de ruta maestra

**Repository / Repositorio:** [KILL009/NosGm](https://github.com/KILL009/NosGm)  
**Status / Estado:** Experimental, under development / Experimental, en desarrollo  
**Revision / Revisión:** 2026-12-12  
**Baseline / Línea base:** Owner-supplied bilingual 16-phase roadmap, reviewed 2026-11-27 (last main merge cited: PR #280).  
**Purpose / Propósito:** Single versioned planning reference for development, testing and production-readiness decisions / Referencia versionada para desarrollo, pruebas y decisiones de preparación para producción.

> ES: Los porcentajes son estimaciones históricas de la línea base, no mediciones actuales ni garantías de producción. Las capacidades históricas se conservan como inventario aportado, no como auditoría independiente del código. Los PR abiertos, objetivos y pruebas sintéticas no equivalen a funcionalidades terminadas o producción validada.
>
> EN: Percentages are historical baseline estimates, not current measurements or production guarantees. Historical capabilities are retained as supplied inventory, not as an independent code audit. Open PRs, targets and synthetic tests do not establish completed features or production readiness.

## 1. Executive status / Estado ejecutivo

| ID | Phase / Fase | Historical estimate / Estimación histórica |
|---|---|---:|
| 01 | Infrastructure / Infraestructura | 85% |
| 02 | Login & Gameforge authentication / Login y autenticación | 90% |
| 03 | Character select / Selección de personajes | 90% |
| 04 | Networking & TCP / Redes y TCP | 85% |
| 05 | Performance & scalability / Rendimiento y escalabilidad | 75% |
| 06 | Gameplay & game systems / Sistemas del juego | 50% |
| 07 | Skills, SP & buffs / Habilidades, SP y buffs | 25% |
| 08 | AI & pathfinding / IA y navegación | 30% |
| 09 | Database & persistence / Base de datos y persistencia | 75% |
| 10 | .NET 10 modernization / Modernización .NET 10 | 50% |
| 11 | Security & anti-exploit / Seguridad y anti-exploit | 75% |
| 12 | Portal, website & launcher / Portal, web y launcher | 90% |
| 13 | Localization / Traducciones | 80% |
| 14 | Discord integration / Integración Discord | 85% |
| 15 | Testing & QA / Pruebas y calidad | 60% |
| 16 | Official release / Lanzamiento oficial | 0% |

Unweighted historical mean / Promedio histórico sin ponderar: **65.3%**. Do not use as a release-readiness score / No utilizar como indicador de preparación para lanzamiento.

### Recent verified PR metadata / Metadatos recientes verificados

GitHub metadata and workflow snapshot, 2026-12-12. This is a targeted update, not an exhaustive audit of PRs #281–292, main HEAD, diffs or logs / Actualización puntual, no auditoría exhaustiva de PR #281–292, HEAD de main, diffs ni logs.

| PR | Scope / Alcance | Observed status / Estado observado |
|---|---|---|
| [#288](https://github.com/KILL009/NosGm/pull/288) | Combat & BCard Simulator 2.0: elemental matchups, MP, expiration and dispatch helpers | Merged / Fusionado |
| [#289](https://github.com/KILL009/NosGm/pull/289) | Combat 3.0: compiled entities, buff lifecycle and HP/MP shields | Merged / Fusionado |
| [#290](https://github.com/KILL009/NosGm/pull/290) | Inventory regressions, conservation, atomic direct insertion and transaction decisions | Merged / Fusionado |
| [#291](https://github.com/KILL009/NosGm/pull/291) | Isolated SQL Server LocalDB trade integration, rollback, idempotency and controlled restart | Merged / Fusionado |
| [#292](https://github.com/KILL009/NosGm/pull/292) | Competing OperationIds, stale saves, abrupt SQL client termination and recovery | Open, not merged / Abierto, sin fusionar |

PR #292 observed head: `8ed31eb4b2504be3d8ed190203c2a2dacb1a6e71`. Latest queried workflow snapshot: **14 successes, 1 failure** (Windows .NET Framework build). [Actions](https://github.com/KILL009/NosGm/actions). Exact SQL exception, deadlock evidence, benchmark figures and cause of the failed build have not been audited in this roadmap revision. Re-query before acting. Do not merge until defects are resolved, required checks pass and owner authorization is obtained.

PR #292: **14 exitosos, 1 fallido** (build Windows .NET Framework). Esta revisión no inspeccionó la excepción SQL exacta, deadlocks, métricas ni causa del fallo. Consultar nuevamente antes de actuar. No fusionar sin resolver defectos, aprobar checks requeridos y autorización del propietario.

## 2. Phase backlog / Backlog por fases

Legend / Leyenda: **Baseline / Base** = historical supplied inventory; **[ ]** = proposed or remaining, not a verified absence or completion claim. Audit current code before implementing; reuse existing systems / Auditar el código actual antes de implementar; reutilizar sistemas existentes.

### 01. Infrastructure / Infraestructura
**Baseline / Base:** Login, Master, World and Channel services; inter-service communication, sessions, disconnect cleanup, concurrent save controls and crash-respawn cascade protections / Servicios Login, Master, World y Channel; comunicación, sesiones, limpieza de desconexiones, controles de guardado y protección frente a reinicios en cascada.
- [ ] Remove legacy SCS dependencies; modernize services and reduce coupling / Eliminar dependencias SCS, modernizar servicios y reducir acoplamiento.
- [ ] Auto-reboot with supervised restart, bounded backoff, circuit breaker and health/readiness probes; prevent restart loops / Reinicio supervisado con backoff limitado, circuit breaker y sondas; evitar bucles.
- [ ] Graceful shutdown, drain traffic and flush durable pending work within bounded deadlines / Apagado ordenado, drenaje y persistencia de trabajo pendiente con plazos limitados.
- [ ] Document final service architecture and run long-duration fault tests / Documentar arquitectura y probar fallos prolongados.
- **Acceptance / Aceptación:** Repeated service failures and restarts preserve state and do not cascade; recovery time measured / Fallos y reinicios repetidos sin cascada ni pérdida de estado comprometido; medir recuperación.

### 02. Login & Gameforge authentication / Login y autenticación Gameforge
**Baseline / Base:** AuthBridge, NoS0577/NoS0576, short-lived AuthTicket, one-use World Permit, account/session validation, gRPC, asynchronous authentication, bounded idempotent retries and LoadTest authentication / AuthBridge, NoS0577/NoS0576, tickets breves, permisos de un uso, validaciones, gRPC, procesamiento asíncrono y reintentos idempotentes.
- [ ] Official-client acceptance across supported regions; reconnect and connection-loss scenarios / Aceptación con cliente oficial por regiones, reconexión y pérdida de conexión.
- [ ] Ticket replay, expiry, session takeover and failure regression tests / Pruebas de replay, expiración, sustitución de sesión y regresiones.
- **Acceptance / Aceptación:** Valid client flows reach WorldReady; expired/replayed permits rejected; no leaked sessions / Flujo válido llega a WorldReady; permisos expirados/repetidos rechazados, sin sesiones huérfanas.
- References / Referencias: [#237](https://github.com/KILL009/NosGm/pull/237), [#268](https://github.com/KILL009/NosGm/pull/268), [#270](https://github.com/KILL009/NosGm/pull/270).

### 03. Character select / Selección de personajes
**Baseline / Base:** Character list, selection, session checks, World entry, clist/select/game_start/finit sequence and WorldReady measurement / Lista, selección, validación, entrada al World y secuencia de paquetes.
- [ ] Official-client validation, character switching, reconnect, mid-selection disconnect and regression coverage / Validar cliente oficial, cambios de personaje, reconexión, desconexiones intermedias y regresiones.
- **Acceptance / Aceptación:** Repeated transitions maintain correct character identity, ownership and session state / Transiciones repetidas conservan identidad, propiedad y estado.
- Reference / Referencia: [#236](https://github.com/KILL009/NosGm/pull/236).

### 04. Networking & TCP / Redes y TCP
**Baseline / Base:** TCP sockets, high/low-priority queues, optimized broadcast, reused session snapshots, movement classification, one outstanding send per connection and buffer limits / Sockets, colas prioritarias, broadcast, snapshots reutilizados, clasificación de movimiento y límites de envíos/buffers.
- [ ] Complete SCS-to-gRPC transport migration including RelationRefresh; remove obsolete paths only after parity tests / Completar migración SCS a gRPC, incluido RelationRefresh, retirando rutas antiguas tras pruebas de paridad.
- [ ] Packet batching with bounded flush delay, priority isolation, ordering guarantees and queue backpressure; avoid batching latency-sensitive packets blindly / Agrupar paquetes con retardo acotado, prioridad, orden y backpressure; no agrupar indiscriminadamente paquetes sensibles a latencia.
- [ ] Packet/queue metrics, connection rate limits, prolonged traffic and mass movement tests / Métricas, límites por conexión y pruebas prolongadas de tráfico y movimiento.
- **Acceptance / Aceptación:** Protocol parity, bounded queues and buffers; compare latency, bytes, sends and CPU against baseline / Paridad de protocolo, colas acotadas y comparación de latencia, bytes, envíos y CPU.
- References / Referencias: [#235](https://github.com/KILL009/NosGm/pull/235), [#271](https://github.com/KILL009/NosGm/pull/271), [#277](https://github.com/KILL009/NosGm/pull/277), [#278](https://github.com/KILL009/NosGm/pull/278), [#279](https://github.com/KILL009/NosGm/pull/279).

### 05. Performance & scalability / Rendimiento y escalabilidad
**Baseline / Base:** NosGM.LoadTest, staged connections, active movement, CPU/RAM/process/latency metrics and TCP bottleneck work; historical report mentions 1,500 clients and 10 GB peak heap (not revalidated) / LoadTest, conexiones escalonadas, movimiento, métricas y trabajo TCP; informe histórico menciona 1,500 clientes y 10 GB de heap máximo (sin revalidar).
- [ ] Repeat comparable post-#279 tests; reduce memory, GC pauses, allocation rate, movement CPU and World-entry latency / Repetir pruebas comparables, reducir memoria, GC, asignaciones, CPU y latencia.
- [ ] Multi-core map scheduler: preserve single-owner map mutation and deterministic ordering; distribute independent maps; migrate ownership only at safe boundaries / Scheduler multinúcleo: un propietario por mapa, orden determinista y migración segura.
- [ ] Adaptive load balancing and entity scheduling based on measured work, bounded queues and fairness; parallelize independent computation only / Balanceo y procesamiento adaptativos según carga, colas acotadas y equidad; paralelizar solo cálculos independientes.
- [ ] Reuse buffers safely with explicit ownership/return, avoid retaining oversized pools and measure allocations / Reutilizar buffers con propiedad y devolución explícitas, evitar pools sobredimensionados.
- [ ] Internal profiler and real-time health dashboard: CPU, RSS/heap, GC, map tick p95/p99, queue depth, active connections and SQL timings / Profiler y dashboard con CPU, RAM/heap, GC, ticks, colas, conexiones y SQL.
- **Acceptance / Aceptación:** Measured throughput/latency gains without races, state divergence or sustained resource growth / Mejoras medidas sin carreras, divergencia ni crecimiento sostenido.
- Reference / Referencia: [#234](https://github.com/KILL009/NosGm/pull/234).

### 06. Gameplay & game systems / Sistemas del juego
**Baseline / Base:** Movement, maps, NPCs, legacy inventory/equipment, groups, AutoLoot/order/direct delivery, pet combat/aggro/tanking/XP/models/owner buffs, Sushi Party taunt, Instant Battle and event fixes / Movimiento, mapas, NPC, inventario, grupos, AutoLoot, mascotas, taunt, Instant Battle y eventos.
- [ ] Finish combat, quests, partners, families, trading/Bazaar, raids, Act4, Land of Death, TimeSpaces and events; validate official-client behavior / Completar combate, misiones, compañeros, familias, comercio/Bazaar, raids, Act4, Land of Death, TimeSpaces y eventos; validar cliente.
- [ ] **AFK Reward System** (P2): hourly configurable rewards for eligible online players in Nosville, durable unique period/account claim, server time, reconnect and multi-channel replay protection; economy limits and abuse audit / Recompensas por hora en Nosville, reclamo único durable por período/cuenta, protección ante reconexión y multicanal, límites y auditoría.
- [ ] **Raid Marathon** (P2): persistent team and consecutive raid runs, membership/leader permissions, progression, reconnect/resume, cancellation and atomic rewards / Equipos persistentes, permisos, progresión, reconexión, cancelación y recompensas atómicas.
- [ ] **World Boss** (P1): server-wide encounter identity, cross-channel coordination, authoritative damage contribution, configurable eligibility/reward distribution and idempotent grants / Jefe global, identidad y coordinación multicanal, daño autorizado, elegibilidad y recompensas idempotentes.
- **Acceptance / Aceptación:** No duplicate grants on replay or restart; inventory-full handling, disconnects, concurrent claims and economic conservation tested / Sin recompensas duplicadas al repetir o reiniciar; probar inventario lleno, desconexiones, reclamos concurrentes y conservación económica.
- References / Referencias: [#182](https://github.com/KILL009/NosGm/pull/182), [#188](https://github.com/KILL009/NosGm/pull/188), [#189](https://github.com/KILL009/NosGm/pull/189), [#266](https://github.com/KILL009/NosGm/pull/266), [#269](https://github.com/KILL009/NosGm/pull/269).

### 07. Skills, SP & buffs / Habilidades, SP y buffs
**Baseline / Base:** Legacy skill structure, pet attacks, separate cooldowns, manual pet skills, owner buffs, skill 663 taunt; recent merged PRs #288–289 expand component and compiled-entity integration coverage, not all live combat / Estructura heredada, habilidades y buffs de mascotas; #288–289 amplían pruebas sin cubrir todo el combate real.
- [ ] Modernize Skill Engine, class skills, Specialist Cards, Buff/Debuff Engine, damage/hit, elements/resistances, cooldowns/upgrades and PvE/PvP balance / Modernizar motor, habilidades, SP, buffs/debuffs, daño, acierto, elementos, resistencias, cooldowns y balance.
- [ ] Optimize combat with indexed buff/debuff lookups and versioned derived-stat cache; invalidate on equipment, buff lifecycle and all other stat dependencies (level, class, SP, map rules, etc.) / Optimizar consultas y caché versionada; invalidar ante todos los cambios relevantes.
- [ ] Extend BCard parity tests, actual handler dispatch, eligibility, Rx expiration races, shield notifications and official-client acceptance / Ampliar pruebas BCard, handlers reales, elegibilidad, expiración Rx, escudos y cliente.
- **Acceptance / Aceptación:** Existing formulas/RNG order preserved unless explicit balance changes; cold/warm cache results identical, measurable CPU/allocation reduction / Fórmulas y orden RNG preservados salvo cambios autorizados; caché equivalente y mejoras medidas.
- References / Referencias: [#187](https://github.com/KILL009/NosGm/pull/187), [#188](https://github.com/KILL009/NosGm/pull/188), [#189](https://github.com/KILL009/NosGm/pull/189), [#288](https://github.com/KILL009/NosGm/pull/288), [#289](https://github.com/KILL009/NosGm/pull/289).

### 08. AI & pathfinding / IA y navegación
**Baseline / Base:** NosGm.AI; Blackboard, BehaviorTree, Selector, Sequence, Inverter, Repeat, Roam, FollowOwner, AttackTarget, MoveToTarget, AlertAllies; monster/pet/boss/raid profiles; historically .NET Framework 4.8.1 / Proyecto independiente, árboles y nodos de comportamiento, perfiles de IA; destino histórico .NET Framework 4.8.1.
- [ ] Migrate AI to .NET 10 and modernize PathFinder; improve large-map navigation / Migrar IA, modernizar PathFinder y navegación de mapas grandes.
- [ ] Complete monster, boss, raid, pet and partner AI; adaptive entity budgets with fairness and cancellation / Completar IA y presupuestos adaptativos con equidad y cancelación.
- [ ] Behavior, collision, unreachable-target, path invalidation and high-population tests / Pruebas de comportamiento, colisiones, destinos inaccesibles, invalidación de rutas y alta población.
- **Acceptance / Aceptación:** Correct routes and behavior, no unsafe concurrent map mutations, measured CPU/path latency / Rutas y comportamiento correctos, sin mutaciones concurrentes inseguras, medir CPU y latencia.

### 09. Database & persistence / Base de datos y persistencia
**Baseline / Base:** SQL Server, character and disconnect saves, async save limits, mail optimization and tracing, mail item delivery, AutoLoot duplicate protection and least-privilege Portal SQL access. PR #290 adds selected inventory/trade regression coverage and atomic insertion; #291 adds real isolated LocalDB trade tests / SQL Server, guardados, correo, trazabilidad, privilegios limitados; #290 y #291 amplían pruebas de inventario y SQL aislado.
- [ ] **P0 Economic Persistence 3.0:** diagnose exact SQL errors, collect deadlock graphs/blocking evidence, canonical lock ordering and short transactions; bounded jittered retry of whole transactions only for demonstrably safe transient errors with durable OperationId / Diagnosticar excepciones exactas, deadlocks/bloqueos, orden de locks, transacciones breves y reintentos completos solo seguros con OperationId durable.
- [ ] Preserve all existing SQL scenarios (owner-requested minimum of 21; actual count must be verified), versions and anti-dupe controls; resolve competing/stale saves and abrupt client recovery from #292 without weakening assertions / Conservar escenarios existentes (mínimo solicitado 21, conteo por verificar), versiones y Antidupe; resolver conflictos y recuperación sin debilitar pruebas.
- [ ] Query plans, indexes, stored procedures, connection pooling, batch sizes and read/write cache strategy; measure DB contention and query counts / Planes, índices, procedimientos, conexiones, lotes y caché; medir contención y consultas.
- [ ] Adaptive persistence: stagger checkpoints, cap concurrency, bound queues, prioritize critical state and apply save pressure/backpressure / Persistencia adaptativa: escalonar checkpoints, limitar concurrencia, colas y presión de guardado.
- [ ] **Smart Save:** configurable 180-second autosave target for dirty/versioned state; skip clean state, not AFK status; preserve dirty generations until durable acknowledgment / Guardado inteligente cada 180 s como objetivo configurable, omitir estado limpio, no AFK; conservar generaciones pendientes hasta confirmación durable.
- [ ] **Emergency Save:** configurable incremental checkpoint target of 30 seconds, durable journal/snapshots and restart replay; no reliance on crash handlers alone. Critical economic commits must be durable before acknowledgment / Checkpoints incrementales objetivo 30 s, diario/snapshots durables y replay; no depender solo de handlers de caída; confirmar economía tras commit durable.
- [ ] **Save Monitoring Dashboard:** queue age/depth, dirty entities, retries, failures, durations, checkpoint lag, DB pool pressure, alerts; sanitize private data / Panel con antigüedad y tamaño de colas, cambios, reintentos, fallos, duraciones, retraso y presión SQL; proteger datos.
- [ ] Independent SQL reads for inventory, wallet, bank and ledger conservation; rollback, restart, process kill and cross-channel acceptance / Lecturas SQL independientes para conservación, rollback, reinicio, terminación de proceso y aceptación multicanal.
- **Acceptance / Aceptación:** No duplicate grants or acknowledged economic loss in specified tests; monotonic versions, exact balances and unique ledger rows; report RPO/RTO and p50/p95/p99/TPS / Sin duplicados ni pérdida económica confirmada en escenarios probados; versiones monotónicas, saldos exactos, ledger único; medir RPO/RTO y latencias/TPS.
- References / Referencias: [#257](https://github.com/KILL009/NosGm/pull/257), [#263](https://github.com/KILL009/NosGm/pull/263), [#290](https://github.com/KILL009/NosGm/pull/290), [#291](https://github.com/KILL009/NosGm/pull/291), [#292](https://github.com/KILL009/NosGm/pull/292).

### 10. .NET 10 modernization / Modernización .NET 10
**Baseline / Base:** Launcher, Updater, LoadTest, Packet Catalog, TimeSpace Parser, Resource Explorer, DataUpdater, ClientThemeEditor, modern Authentication Server, dual-target libraries and migration/build tooling. Historical inventory: 17 explicit .NET 10, 8 multi-target, 19 .NET Framework 4.8.1, 3 web projects inheriting .NET 10; not current counts / Herramientas y bibliotecas modernizadas; inventario histórico, no actual.
- [ ] Resolve [Issue #208](https://github.com/KILL009/NosGm/issues/208); modernize NosTale.Modules, NosTale.Module.Bazaar, NosGm.GameObject, NosGm.Packets, NosGm.DAL.Interface and NosGm.AI / Resolver #208 y modernizar módulos y bibliotecas.
- [ ] Migrate World, Master and remaining Login components incrementally; remove legacy Framework only after compatibility and parity / Migrar World, Master y Login por etapas; eliminar Framework solo tras paridad.
- [ ] Windows and Linux build/runtime acceptance for supported services, packaging and documented rollback / Aceptación Windows/Linux, empaquetado y rollback.
- **Acceptance / Aceptación:** Required service builds and integration tests pass on target runtime, no protocol/data regressions / Builds y pruebas pasan en runtime objetivo sin regresiones.

### 11. Security & anti-exploit / Seguridad y anti-exploit
**Baseline / Base:** Session and permission validation, one-use tickets, packet validation, HMAC and dual signatures, allowlists, GM roles, replay protection, secret rotation, audit, SQL credentials and CI security checks / Sesiones, permisos, tickets, paquetes, HMAC doble, allowlists, roles, replay, secretos, auditoría y checks.
- [ ] Global/per-connection rate limits, flood/bot protection, packet validation audit and least privilege / Límites globales y por conexión, protección flood/bots, auditoría y privilegio mínimo.
- [ ] Anti-dupe invariants for trade, inventory, mail, marketplace, rewards, item grants, reconnect and cross-channel persistence / Invariantes Antidupe en comercio, inventario, correo, mercado, recompensas, entregas y multicanal.
- [ ] Exploit detection: block unsafe operations, record evidence, quarantine high-risk accounts where appropriate; sanctions configurable, auditable and reversible, avoid automatic permanent bans based only on ambiguous signals / Bloquear operaciones inseguras, registrar evidencia y aplicar sanciones configurables, auditables y reversibles; evitar ban permanente por señales ambiguas.
- [ ] Security review, authorized isolated penetration testing, GM permission audit and safe secret management / Revisión, pruebas de penetración autorizadas y aisladas, permisos GM y secretos.
- **Acceptance / Aceptación:** Negative-path and replay tests reject invalid operations without harming valid player flows; no secrets or production data in artifacts / Rechazo de operaciones inválidas sin afectar flujos legítimos; sin secretos ni datos reales en artefactos.

### 12. Portal, website & launcher / Portal, web y launcher
**Baseline / Base:** Responsive portal, news, status, statistics, ASP.NET Core 10, Community Hub, launcher integration, account hub, companion tray, maintenance alerts, diagnostics, repair, Rich Presence, Portal 2.0, GM Bridge, NosMall, PowerShell installers and docs / Portal, noticias, estado, estadísticas, ASP.NET Core 10, Community Hub, launcher, cuentas, companion, alertas, diagnóstico, reparación, Rich Presence, GM Bridge, NosMall e instalación.
- [ ] Staging validation, purchases, character deliveries, deduplication, GM command testing and restart recovery / Validar staging, compras, entregas, Antidupe, comandos GM y recuperación.
- [ ] Secure deployment, user documentation and access-controlled operational dashboards / Despliegue seguro, documentación y paneles con control de acceso.
- **Acceptance / Aceptación:** Purchase and delivery retries do not double grant; authentication/authorization, recovery and install tested / Reintentos sin doble entrega; probar autorización, recuperación e instalación.
- References / Referencias: [#192](https://github.com/KILL009/NosGm/pull/192), [#193](https://github.com/KILL009/NosGm/pull/193), [#201](https://github.com/KILL009/NosGm/pull/201), [#202](https://github.com/KILL009/NosGm/pull/202), [#280](https://github.com/KILL009/NosGm/pull/280).

### 13. Localization / Traducciones
**Baseline / Base:** ES, EN, DE, FR, IT, PL, CS, RU, JA, ZH portal catalogs, translation-key checks, DataUpdater BCard catalogs and internationalization foundation / Catálogos del portal en diez idiomas, validación de claves, DataUpdater e internacionalización. Portal language coverage is not full game translation / El portal no equivale a juego traducido.
- [ ] Complete server/item/skill/quest/NPC/dialogue/error/launcher/client-facing translations; validate Japanese/Chinese encoding and fallback / Completar traducciones del servidor, objetos, habilidades, misiones, NPC, errores, launcher y cliente; validar codificación y fallback.
- **Acceptance / Aceptación:** Catalog coverage and placeholder parity checks, correct encoding and client rendering / Cobertura, paridad de marcadores, codificación y visualización.

### 14. Discord integration / Integración Discord
**Baseline / Base:** Bridge, status, Rich Presence, player info, teleport/kick/ban/unban/mute/unmute/announce/inventory/whisper/unstuck/history; dual HMAC, roles, audit and replay protection / Bridge, estado, comandos GM, HMAC doble, roles, auditoría y replay.
- [ ] Review safe Give Item and remote Shutdown; historically explicitly disabled, do not enable without authorization, idempotency/limits/audit and security review / Revisar Give Item y Shutdown remoto; históricamente deshabilitados, no habilitar sin autorización, límites, idempotencia y auditoría.
- [ ] All command tests, error notifications, bot recovery and disconnect tests / Pruebas de comandos, notificaciones, recuperación y desconexión.
- **Acceptance / Aceptación:** Role boundaries, signature/replay checks, auditable commands and failure recovery / Límites de roles, firmas, replay, auditoría y recuperación.
- References / Referencias: [#191](https://github.com/KILL009/NosGm/pull/191), [#203](https://github.com/KILL009/NosGm/pull/203), [#273](https://github.com/KILL009/NosGm/pull/273).

### 15. Testing & QA / Pruebas y calidad
**Baseline / Base:** LoadTest 250/500/1,000/1,500-client historical tests, movement and World entry, CPU/RAM/latency, gRPC contracts, auth self-tests, .NET/SCS checks, Discord, pet/event tests, Packet Catalog, TimeSpace Parser, Resource Explorer, ClientThemeEditor. Recent TestKit combat and inventory/SQL PRs #288–291 merged / Herramientas y pruebas históricas; TestKit reciente amplía combate e inventario/SQL.
- [ ] Extend NosGM.TestKit using production logic for combat/BCard, all skills, inventory/persistence, networking, security, AI/pathfinding, raids, TimeSpaces and events / Ampliar TestKit con código real en todas estas áreas.
- [ ] Retain legacy Windows build and .NET 10 checks; add isolated integration, deterministic regressions, fault injection and compatible PowerShell scripts / Conservar builds y checks; agregar integración aislada, regresiones, inyección de fallos y scripts compatibles.
- [ ] Benchmark 4/8/16/32 workers; sustained 64/128/250 synthetic player workloads; scale cautiously beyond that / Benchmarks 4/8/16/32 trabajadores; cargas sostenidas 64/128/250 jugadores sintéticos; escalar con cautela.
- [ ] Long-duration 24/48/72-hour soak and failure/recovery exercises; validate official-client and real-player staging before release / Pruebas prolongadas 24/48/72 h, recuperación, cliente oficial y jugadores reales en staging.
- **Acceptance / Aceptación:** Reproducible artifacts with commit, environment, workload and raw metrics, no disabled tests/security checks, documented coverage limits / Artefactos reproducibles con commit, entorno, carga y métricas; sin desactivar pruebas ni seguridad; límites documentados.

### 16. Official release / Lanzamiento oficial
**Baseline / Base:** Public experimental project, portal/launcher, technical docs, tooling and community integrations; no official stable release claimed / Proyecto experimental público, portal/launcher, documentación y herramientas; no se declara release estable.
- [ ] Complete critical architecture, runtime, gRPC, gameplay, skills, AI, persistence and security gates / Completar requisitos críticos.
- [ ] Closed Alpha: invite testers, collect real-client telemetry and feedback, triage regressions / Alpha cerrada con testers, telemetría y correcciones.
- [ ] Open Beta: scale gradually, monitor real players, validate backup/restore and operating procedures / Beta abierta escalonada, monitorización y recuperación.
- [ ] Stable release only after acceptance, documented known issues, rollback and owner approval / Release estable solo con aceptación, problemas conocidos, rollback y aprobación.
- **Acceptance / Aceptación:** Production-readiness checklist signed off against evidence; no claim of zero crashes or zero lag without observation / Checklist aprobado con evidencia; no prometer cero caídas ni lag.

## 3. Priority order / Orden de prioridades

P0 = blocking integrity or correctness / integridad o corrección bloqueante. P1 = high-value prerequisite / prerrequisito de alto valor. P2 = feature expansion / expansión.

| Priority / Prioridad | Workstream / Trabajo | Dependency / Dependencia |
|---|---|---|
| P0 | PR #292 and economic correctness, deadlock diagnostics and safe transaction retries / Corrección económica | Isolated SQL tests and actual CI logs |
| P0 | Smart Save, Emergency Save, recovery and Anti-Dupe / Guardado, recuperación y Antidupe | Versioned durable persistence; #292 gate |
| P0/P1 | .NET 10, Issue #208; gRPC, PR #235 | Inventory of dependencies, parity tests |
| P1 | Performance baseline and combat/cache / Rendimiento y caché | Reproducible TestKit measurements |
| P1 | Map scheduler, AI/pathfinding, packet batching, memory optimization | Ownership and protocol correctness |
| P1 | Monitoring and operations / Monitorización y operación | Instrumentation from day one |
| P1/P2 | World Boss, AFK Reward and Raid Marathon | Durable reward APIs, economic audit |
| P0 release gate | QA, security review, staged alpha/beta | All relevant acceptance criteria |

Parallelize independent work, not conflicting changes to the same core paths / Paralelizar trabajo independiente, no cambios incompatibles en rutas centrales.

## 4. Proposed 20-day development sprint / Plan provisional de 20 días

Relative days, not confirmed calendar dates or completion guarantees / Días relativos, sin fechas confirmadas ni promesa de finalización. Replan at each gate; use the period to deliver validated slices, not to rush all migrations.

| Day / Día | Focus / Enfoque | Exit evidence / Evidencia de salida |
|---:|---|---|
| 1 | Audit main and active PRs; #292 triage / Auditoría y diagnóstico | SHA, logs, SQL error and failure reproduction |
| 2 | Economic Persistence Optimization | Lock order, safe retry tests, comparative benchmark |
| 3 | Smart Save | Dirty-generation and stale-save tests |
| 4 | Emergency Save & Crash Recovery | Fault/replay tests, RPO/RTO |
| 5 | .NET 10 migration inventory and slice | Dependency graph, compatible build |
| 6 | Modernize selected modules / Modernizar módulos | Parity checks, rollback |
| 7 | SCS to gRPC slice | Contract tests and legacy parity |
| 8 | Combat Engine | Golden formula tests, profiling |
| 9 | Skills/SP/BCard/Buff cache | Invalidation and lifecycle tests |
| 10 | Modern PathFinding | Route/collision/latency tests |
| 11 | Advanced Monster/Boss AI | Deterministic behavior tests |
| 12 | Multi-Core map scheduler | Ownership/order invariants |
| 13 | Adaptive load balancing/entities | Fairness, tick and load comparison |
| 14 | Packet batching and memory | Protocol parity, queue/GC metrics |
| 15 | Anti-Dupe & Anti-Exploit | Negative/replay tests and audit |
| 16 | AFK Reward | Durable hourly claim tests |
| 17 | Raid Marathon & World Boss | Persistent team/encounter/reward tests or validated initial slice |
| 18 | Monitoring dashboards | Secure health/save metrics and alerts |
| 19 | Stress and regression testing | Reproducible load reports, soak results available so far |
| 20 | Production-readiness audit | Evidence matrix, gaps and next sprint |

Start long-duration soak early enough to finish within the sprint if resources permit; do not claim a 72-hour test passed after only a shorter run / Iniciar soak con antelación si es viable; no declarar 72 h superadas con una ejecución menor.

## 5. Benchmark contract / Contrato de benchmarks

| Metric / Métrica | Target or measurement / Objetivo o medición |
|---|---|
| Initial production capacity / Capacidad inicial | 250 concurrent real players (target, not established); SQL Server, 2–3 channels / Objetivo, no verificado |
| Synthetic sustained load / Carga sintética | 64, 128, 250 players; future stages 500, 1,000, 1,500 where feasible |
| SQL worker sweep / Trabajadores SQL | 4, 8, 16, 32 |
| Latency / Latencia | p50, p95, p99 for transaction/save, network and tick as applicable |
| Throughput / Rendimiento | Successful transactions per second; distinguish attempts and retries |
| Database / Base de datos | Deadlocks, blocked duration, retry count, query count, pool and transaction duration |
| Runtime / Runtime | CPU, RSS, heap, allocations, GC pauses, queue age/depth and tick times |
| Economic invariants / Invariantes | Exact item/gold/bank/ledger conservation; zero duplicate grants in tested cases; legitimate sources/sinks explicitly accounted |
| Smart Save / Guardado inteligente | Configurable 180 s target for dirty state; measure actual maximum lag |
| Emergency Save / Guardado de emergencia | Configurable 30 s incremental checkpoint target; measure actual RPO/RTO |
| Stability / Estabilidad | 24/48/72 h soak; crash/restart/failure counts, recovery and resource trends |

Record baseline and candidate SHA, OS/runtime, SQL engine/version, hardware, channels, data seed, test duration, warm-up, workload, sample count, measurement definitions, raw artifacts and limitations. Use identical workloads for comparisons; separate LocalDB tests from deployment SQL Server and synthetic clients from actual players. Do not invent throughput or latency thresholds: establish from comparable baselines, capacity objectives and operational SLOs before acceptance.

Registrar SHA base/candidato, SO/runtime, SQL, hardware, canales, semilla, duración, calentamiento, carga, muestras, definiciones, artefactos y límites. Comparar cargas idénticas; distinguir LocalDB de SQL de despliegue y clientes sintéticos de jugadores reales. Definir umbrales con evidencia, no inventar métricas.

## 6. Permanent engineering rules / Reglas permanentes

1. Inspect repository, branches, commits, PRs and workflows before implementation / Inspeccionar repositorio, ramas, commits, PR y workflows antes de implementar.
2. Diagnose exact root cause; preserve existing behavior, security, anti-dupe, tests and monotonic versions / Diagnosticar causa exacta; preservar comportamiento, seguridad, Antidupe, pruebas y versiones monotónicas.
3. Reuse production code in TestKit; isolate destructive SQL tests from real players and production databases / Reutilizar código real; aislar pruebas destructivas de datos y bases reales.
4. Small reviewable PRs, feature flags or rollback plans for risky changes; no unnecessary dependencies or formula changes / PR pequeños, flags o rollback para riesgo; sin dependencias o cambios de fórmulas innecesarios.
5. Never weaken assertions, skip required checks or bypass security to obtain green CI / Nunca debilitar aserciones, omitir checks ni eludir seguridad.
6. Preserve compatibility until replacement is validated; document supported runtimes and protocols / Preservar compatibilidad hasta validar reemplazo.
7. Compare before/after performance; report failed tests, limitations and risks honestly / Comparar rendimiento y reportar fallos, límites y riesgos.
8. No merge without required checks and explicit owner authorization; no unrelated changes to active PRs / No fusionar sin checks y autorización explícita; no modificar PR activos sin relación.
9. Record technical decisions, data migration/rollback and operational instructions in the repository / Documentar decisiones, migraciones, rollback y operación.
10. Treat zero crashes, zero lag and zero wasted memory as aspirations, not claims. Use measured SLOs, error budgets and verified invariants / Cero caídas, lag o desperdicio son aspiraciones; usar SLO, presupuestos de error e invariantes verificadas.

### Definition of done / Definición de terminado

- [ ] Acceptance criteria agreed and production code reviewed / Criterios acordados y código revisado.
- [ ] Unit, integration, regression and security tests pass as applicable / Pruebas aplicables aprobadas.
- [ ] Required GitHub Actions green on exact candidate SHA / Checks requeridos aprobados en SHA exacto.
- [ ] Performance and recovery evidence where relevant; limitations documented / Evidencias de rendimiento y recuperación cuando correspondan; límites documentados.
- [ ] Documentation, operational controls and rollback complete / Documentación, operación y rollback.
- [ ] Owner approval and merge verified; release acceptance remains a separate gate / Aprobación y merge verificado; aceptación de release separada.

## 7. Maintenance / Mantenimiento

Update this roadmap in the same PR when an acceptance criterion materially changes, or via a dedicated documentation PR after verified evidence. Keep historical estimates labeled with their dates; replace them only after an explicit phase-by-phase audit. Track work using linked issues/PRs rather than duplicate tasks. For each weekly update record date, main SHA, merged/open PRs, checks and artifacts, regressions, risks, and three highest-value next steps.

Actualizar este roadmap en el PR correspondiente cuando cambien criterios, o mediante PR documental con evidencia. Mantener porcentajes históricos fechados; sustituirlos solo tras auditoría por fase. Vincular issues/PR sin duplicar tareas. Cada resumen semanal: fecha, SHA de main, PR fusionados/abiertos, checks y artefactos, regresiones, riesgos y tres próximos pasos.

### Revision log / Historial de revisiones

- 2026-11-27: Owner-supplied 16-phase bilingual baseline / Línea base bilingüe aportada por el propietario.
- 2026-12-12: Master Roadmap 2.0 proposal, integrates new gameplay, reliability and performance goals, 20-day sprint and targeted PR #288–292 metadata check. No code changes / Integra nuevas metas, sprint y revisión puntual de PR #288–292. Sin cambios de código.
