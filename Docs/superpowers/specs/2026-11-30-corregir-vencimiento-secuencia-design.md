# Corregir fecha de vencimiento de secuencia y reenviar

Fecha: 2026-11-30
Repos: ZynstormECFPlatform (rama Staging), ZynstormECFPlatform-FrontEnd (rama Dev)

## Problema

La DGII rechaza un e-CF con "Fecha de vencimiento de secuencia inválida" cuando la
`FechaVencimientoSecuencia` del XML no coincide con la que tiene autorizada para ese rango de
e-NCF. La plataforma copia la fecha tal como la manda el integrador, así que el único arreglo hoy
es que el integrador emita de nuevo. Queremos poder corregir la fecha desde la plataforma y
reenviar ese comprobante.

## Alcance

- Solo el comprobante seleccionado (no se guarda la fecha autorizada por cliente ni se corrige en bloque).
- Lo puede usar un SA o cualquier usuario asignado al cliente del comprobante (misma regla que el re-encolado).

## Enfoque

Cada intento de un eNCF es una fila de `EcfDocument`; los intentos fallidos pasan a 13
("Reemplazado"). La corrección sigue esa regla: crea un intento nuevo copiado del rechazado, con
el XML corregido y firmado de nuevo, y lo deja en cola para el envío diferido normal.

No se reutiliza el XML firmado: la fecha está dentro de la firma, así que se firma otra vez y
cambian `FechaHoraFirma`, el código de seguridad y el QR.

## 1. Regla: cuándo se ofrece

`EcfExpirationCorrectionPolicy.CanCorrect(int ecfStatusId, int ecfType, bool hasUnsignedXml, bool superseded)`,
función pura. Es verdadera solo si:

- `ecfStatusId == 11` (Rechazado por la DGII);
- `ecfType` no es 32 ni 34 (sus XML no llevan `FechaVencimientoSecuencia`);
- `hasUnsignedXml`;
- `!superseded` (no hay otro documento del mismo cliente y eNCF aceptado (10) o con id mayor;
  misma comprobación que ya hace `EcfDocumentController.GetByGuid`).

`EcfDocumentViewDto` agrega:

- `CanCorrectSequenceExpiration` (bool), calculado en `GetByGuid` con la regla;
- `SequenceExpirationDate` (string `yyyy-MM-dd`, la fecha actual del documento).

## 2. Parche del XML

`EcfXmlExpirationPatcher.Apply(string unsignedXml, DateTime newExpiration, DateTime signatureTimeDr)`,
función pura sobre `XDocument`:

- reemplaza el valor de `ECF/Encabezado/IdDoc/FechaVencimientoSecuencia` por `dd-MM-yyyy`;
- reemplaza el valor de `ECF/FechaHoraFirma` por `dd-MM-yyyy HH:mm:ss`;
- conserva el resto del documento y la declaración `<?xml version="1.0" encoding="utf-8"?>`;
- lanza `InvalidOperationException` si falta `FechaVencimientoSecuencia`.

## 3. Copia del documento

`EcfDocumentCorrectionCloner.Clone(EcfDocument original, DateTime newExpiration, DateTime signatureTimeDr, DateTime nowUtc)`,
función pura: devuelve un `EcfDocument` nuevo con los mismos valores escalares del original y
copias de `EcfDocumentDetails`, `EcfDocumentTotals`, `EcfDocumentAdditionalTaxes` y
`EcfGlobalAdjustments` (ids en 0, FK al documento nuevo vía navegación). Cambia:

- `EcfDocumentId = 0`, `GuidId` nuevo;
- `EcfStatusId = 7` (en cola);
- `SequenceExpirationDate = newExpiration`;
- `SignatureDateTime = signatureTimeDr`;
- `RegisteredAt = nowUtc`, `LastUpdateUtc = null`, `HangfireJobId = null`, `BillingCountedAtUtc = null`.

No copia transmisiones, XML, historial ni logs.

## 4. Servicio

`IEcfSequenceExpirationCorrectionService.CorrectAndResendAsync(string guid, DateTime newExpiration, string? userId, bool isSuperAdmin, string userName, CancellationToken ct)`
devuelve `EcfCorrectionResult(EcfCorrectionOutcome Outcome, string? NewGuid, string Message)` con
`Outcome` en `Ok | NotFound | Invalid | Conflict`.

Pasos:

1. Carga el documento por GUID con sus hijos y su XML; si no es SA, filtra por `UserClients`.
   No existe → `NotFound`.
2. Calcula `superseded` y aplica la regla. No cumple → `Conflict` con el motivo.
3. `newExpiration` (solo fecha) debe ser ≥ hoy en hora RD y distinta de la actual → si no, `Invalid`.
4. Parchea el XML (sección 2), lo valida contra el XSD del tipo
   (`IEcfProductionGeneratorService.ValidateXmlAgainstSchema`) y lo firma
   (`SignXml` con el certificado del cliente, mismo material que la emisión). Errores → `Conflict`.
5. En una transacción READ COMMITTED con `pg_advisory_xact_lock(EcfEmitDecision.LockKey(clientId, ncf))`:
   - vuelve a comprobar que el original sigue en 11 y no está reemplazado; si cambió → `Conflict`
     ("Este comprobante ya fue corregido o reenviado.");
   - inserta la copia (sección 3) y su `EcfXmlDocument` (sin firmar y firmado);
   - pasa el original a 13 con `EcfStatusHistory`:
     "Reemplazado por corrección de vencimiento de secuencia ({vieja} → {nueva}) hecha por {usuario}; documento {idNuevo}.";
   - agrega historial (7, "Vencimiento de secuencia corregido; la transmisión a la DGII quedó en cola.")
     y `SystemLog` al documento nuevo.
6. Tras confirmar, encola `EcfTransmitJob.Execute(idNuevo, 1, DgiiEnvironment.Production)`
   (el ambiente real lo impone `EcfXmlValidation:TargetDgiiEnvironment`).

El envío, seguimiento, reintentos, notificaciones y RI siguen el flujo diferido existente.

## 5. Endpoint

`POST api/EcfDocument/guid/{guid}/correct-sequence-expiration`, cuerpo
`{ "sequenceExpirationDate": "2028-12-31" }`.

- 200 `{ newGuid, message }`
- 400 `{ message }` (fecha inválida)
- 404 `{ message }`
- 409 `{ message }`
- 500 `{ message }` con log.

## 6. Frontend

En `app/facturas/page.tsx`, modal "XML de la Factura": si `canCorrectSequenceExpiration`, botón
"Corregir vencimiento y reenviar". Abre un formulario con selector de fecha precargado con
`sequenceExpirationDate` y el aviso: "Se firmará de nuevo: cambian el código de seguridad y el QR.
Reimprima la factura." Al confirmar llama a `invoiceService.correctSequenceExpiration(guid, date)`,
muestra el mensaje, cierra el modal y recarga la lista.

## 7. Casos límite

- Doble clic o dos usuarios: el candado más la re-comprobación dejan pasar solo uno.
- Sin certificado: `Conflict`, no se crea nada.
- XSD inválido: `Conflict`, no se crea nada.
- La DGII vuelve a rechazar: el nuevo documento queda en 11 y se puede corregir otra vez.
- El integrador conserva el código de seguridad y QR de la primera firma; la factura debe reimprimirse.

## 8. Pruebas

xUnit, sin base de datos (el proyecto de pruebas no tiene infraestructura de BD):

- `EcfXmlExpirationPatcherTests`: cambia solo los dos nodos, formato `dd-MM-yyyy`, error si falta el nodo.
- `EcfExpirationCorrectionPolicyTests`: estados, tipos 32/34, reemplazado, sin XML.
- `EcfDocumentCorrectionClonerTests`: copia escalares e hijos, ids en 0, campos cambiados, sin transmisiones.
