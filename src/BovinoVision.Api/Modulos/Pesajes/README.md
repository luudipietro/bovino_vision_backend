# Pesaje asíncrono y confirmación

El pesaje se solicita sobre una captura con imagen y se procesa en segundo plano. Solo una estimación válida crea un evento; confirmar el resultado registra la revisión, sin cambiar el pesaje.

## Flujo HTTP

1. Crear una sesión con `POST /sesiones-captura` y subir una imagen mediante `POST /capturas` (multipart: `id_sesion`, `id_animal`, `imagen` y `fecha_captura` opcional; una fecha más de 5 minutos posterior al momento actual se rechaza con 422).
2. Enviar `POST /pesajes` con `{"id_captura":"<UUID>"}`. Responde **202**, sin cuerpo, con `Location: /capturas/{id}`.
3. Consultar `GET /capturas/{id}` hasta que `estado` sea `procesada` o `fallida`. Los estados intermedios son `pendiente` y `procesando`; antes de solicitar, la captura está `registrada`.
4. Si está `procesada`, consultar `GET /pesajes/{id_evento_pesaje}` y, cuando el operador revise el resultado, enviar `POST /capturas/{id}/confirmar` sin cuerpo.

El JSON usa `snake_case` y los identificadores son UUID v7 en texto. La captura expone `intentos`, `motivo_fallo`, `id_evento_pesaje` y `fecha_revision`. Una falla no crea evento ni alerta; requiere registrar otra captura. Una imagen inválida se rechaza con 422 antes de guardar captura o archivo (tipo permitido JPEG o PNG, contenido no vacío y máximo 10 MiB).

| Ruta | Respuesta y errores |
| --- | --- |
| `POST /pesajes` | 202 al encolar; 404 si la captura no existe; 409 si ya está pendiente, procesándose o procesada; 422 si falló o no tiene imágenes. No duplica eventos. |
| `GET /capturas/{id}` | 200 con el estado y el identificador del evento, o el motivo de falla; 404 si no existe. |
| `GET /pesajes/{id}` | 200 con peso, fecha de captura como `fecha_pesaje`, versión del modelo, identificador del animal, lote histórico, peso previo, alerta e `id_imagen` (la imagen utilizada por el evento); 404 si no existe el evento. |
| `GET /imagenes/{id}` | 200 con el archivo de la foto, su `Content-Type` guardado y `Cache-Control: private`; 401 sin sesión; 403 sin `capturas_registrar` ni `rodeo_consultar`; 404 si la imagen no existe, es de otro establecimiento o su archivo ya no está. |
| `DELETE /capturas/{id}` | 204 al descartar una captura `registrada` (borra captura, imagen y archivo); 404 si no existe; 422 si ya fue enviada a estimar o está en otro estado. |
| `POST /capturas/{id}/confirmar` | 200 con la captura revisada; 404 si no existe; 422 si no está procesada. Repetir la confirmación conserva la primera `fecha_revision`; nunca crea ni modifica eventos. |

Los errores de negocio usan ProblemDetails con el mensaje en `detail`. El historial expone también `fecha_procesamiento`; esta fecha no reemplaza la fecha de captura para calcular la GMD. Ver [analítica y alertas](../Analitica/README.md) para historial, panel, reportes y configuración de reglas.

## Opciones de inferencia

Sección `Inferencia` de configuración (variables de entorno con `__`, por ejemplo `Inferencia__MaximoIntentos=3`):

| Opción | Predeterminado | Uso |
| --- | --- | --- |
| `ProcesarEnSegundoPlano` | `true` | Activa el consumidor hospedado; desactivarlo no impide encolar solicitudes. |
| `MaximoIntentos` | `3` | Límite de reclamos, incluidos los recuperados tras vencer un arrendamiento. |
| `DemoraReintentoSegundos` | `30` | Espera tras indisponibilidad o timeout del estimador. |
| `ArrendamientoSegundos` | `120` | Vigencia del reclamo y timeout de inferencia. |
| `IntervaloSegundos` | `1` | Espera mínima antes de volver a mirar la cola si hay trabajo pendiente o falló la consulta. |
| `IntervaloRespaldoMinutos` | `60` | Revisión con la cola vacía (máximo `10080`). |

Los límites e intervalos deben ser positivos. Sin `Estimador:UrlBase` se usa el adaptador simulado (400 kg, `version_modelo: simulado-v1`); con ella, `EstimadorPesoHttp` consume el servicio de estimación (ver [Estimador de peso](../../../../README.md#estimador-de-peso)). Solo un peso confiable crea el evento. Los resultados inválidos o no confiables fallan sin reintento; los errores de transporte, los timeouts y las fallas que el servicio marca como reintentables se reintentan hasta el límite.

El consumidor no sondea la cola vacía, para que una base como Neon pueda suspenderse. Drena lo pendiente al arrancar y después espera lo primero que ocurra: el aviso de `POST /pesajes` tras confirmar la transacción, el próximo reintento o vencimiento de arrendamiento, o la revisión de respaldo. El aviso es interno del proceso: con varias instancias sobre la misma base, lo que encola una sin consumidor activo se procesa recién en la revisión de respaldo de otra.

## Persistencia y arranque

La cola usa bloqueos breves y arrendamientos persistidos: no mantiene una transacción abierta durante la inferencia y descarta resultados de intentos vencidos. Cada fecha tiene su columna: `proximo_intento` es el reintento más temprano de una captura `pendiente` y `vence_procesamiento`, el fin del arrendamiento de una `procesando`; la migración `VencimientoProcesamiento` traslada los arrendamientos que estaban en `proximo_intento`. Evento, alerta y transición a procesada se confirman juntos mediante la unidad de trabajo. Se reutilizan las invariantes del agregado `Captura` y la fábrica `EventoPesaje.Registrar`; no hay actualización de eventos.

Con `BaseDeDatos:AplicarMigracionesAlIniciar=true`, la API aplica las migraciones y la semilla antes de arrancar los servicios hospedados. Si se desactiva, la base debe estar migrada antes del arranque. Los tests desactivan el consumidor del host compartido y lo habilitan solo en el host que posee el escenario, para evitar que otro host reclame su trabajo.
