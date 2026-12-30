# NosGM.PacketInspector

Panel local para la prueba de Login → World del piloto de .NET 11. Se activa
solo a petición. Usa los datos de los servidores de prueba, sin instalar
nada en el cliente ni abrir otro puerto.

## Español / English

Elige **English** o **Español** en el encabezado. La selección inicial es
español. El navegador recuerda el idioma si permite almacenamiento local.
Cambiar de idioma conserva los filtros y la pausa. Los nombres técnicos de
los eventos se mantienen para que coincidan con los registros.

To open a bilingual report, run the command below from the repository root
on Windows with PowerShell 7.2+, the SDK in `eng/dotnet11/global.json` and
SQL Server LocalDB. Select **English** at the top. Use `-InspectPackets`
instead of `-OpenInspector` to generate the report without launching a browser.
Keep the four generated files together. Only open trusted reports.

## Abrir el panel

Desde la raíz del repositorio en Windows, con PowerShell 7.2 o posterior,
el SDK indicado en `eng/dotnet11/global.json` y SQL Server LocalDB, ejecuta
la prueba de [Login de Foundation 41.0](../../docs/dotnet11-migration.md#foundation-410--private-tcp-login-to-world).

```powershell
pwsh -NoProfile -File ./scripts/start-local-world.ps1 -Mode login -Connections 3 -Wire GRPCWEB -OpenInspector
```

Usa `-Wire HTTP2` para el otro transporte de la autoridad. Cambia
`-OpenInspector` por `-InspectPackets` para generar el informe sin abrir el
navegador. Sin ambos parámetros, el laboratorio no crea el inspector.
La consola imprime la ruta bajo `$HOME/NosGM-Reports/<run>/PacketInspector`.
Abre el `index.html` generado junto a `viewer.js`, `Login.js` y `World.js`.
Estos archivos se ejecutan en el navegador. Usa solo informes de confianza.
Al borrar esa carpeta se elimina el informe.

## Leer una ejecución

- La tabla se puede filtrar por servidor, dirección, evento, número de
  conexión y alerta. Cada proceso numera sus conexiones por separado.
  Pausar congela la vista. El servidor sigue contando.
- La página consulta los archivos locales cada medio segundo. Al finalizar
  ambos procesos, deja de leerlos. El gráfico muestra un minuto de eventos
  retenidos hasta la última actividad. La tabla conserva 256 eventos de Login
  y 512 de World. Muestra cuántos se han reemplazado. Los totales cubren toda
  la prueba, aunque se filtre la tabla.
- Las entradas se cuentan al completar la trama y validar su formato.
  En World se incluye el parámetro inicial aceptado. Una entrada no
  implica que el jugador haya sido autorizado. Una salida cuenta al
  terminar una escritura completa en el socket. El cliente puede no
  haberla procesado. Los bytes corresponden a esas entradas y salidas.
- `NoReply` indica una solicitud de Login completa que terminó sin escritura.
  `NoReplyBurst` señala tres casos en diez segundos en el mismo servidor.
  Tras cada alerta empieza una nueva serie. Los rechazos deliberados del
  laboratorio pueden activarla. También se muestran tramas inválidas,
  plazos vencidos, límites de tráfico, saturación y fallos de transporte.
  El inspector nunca sanciona ni desconecta a nadie.
- Solo se registran etiquetas predefinidas, hora, secuencia, conexión local,
  dirección, tamaño y alerta. Cualquier comando de World fuera de la lista
  se convierte en `Other`. Se excluyen las IP, los nombres, los identificadores
  de cuenta o sesión de juego, los tickets y los cuerpos de los mensajes.

## Verificación

La fase `CoreRuntime` prueba fragmentación, agrupación, límites, privacidad,
concurrencia, orden, alertas y escrituras fallidas. La fase `GrpcLive` verifica
los dos informes finales en GRPCWEB y HTTP2. La prueba de [Login con SQL](../../docs/dotnet11-login-sql.md)
de la versión 41.1 comprueba diez solicitudes de Login, cuatro escrituras,
seis solicitudes sin respuesta y trece tramas de World.

Esta integración se limita al recorrido privado de Login y World. No activa
la inspección en los ejecutables públicos, en SCS ni en pruebas de carga.
