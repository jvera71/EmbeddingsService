# 🧠 EmbeddingsService

**ASP.NET Core Web API (.NET 9)** que genera **embeddings** de texto usando **Ollama** como motor de inferencia local. Puede ejecutarse como aplicación de consola, contenedor Docker o **Servicio de Windows** (mediante `UseWindowsService()`).

Ofrece generación inmediata (síncrona), procesamiento diferido en segundo plano con workers internos (`BackgroundService`), consulta de estado de jobs y notificación por **webhook**. Acceso a Ollama completamente serializado con colas de prioridad y preempción.

---



## 🚀 Instalación

### Opción A — Docker (recomendado para producción)


**1. Clona el repositorio:**

```bash
git clone <url-del-repositorio>
cd EmbeddingsService
```

**2. Arranca todos los servicios:**

```bash
docker compose up --build
```


---

### Opción B — Ejecución local con .NET



**1. Instala el modelo de embeddings en Ollama:**

```powershell
ollama pull nomic-embed-text
```

**2. Arranca Ollama** (si no se ejecuta ya como servicio):

```powershell
ollama serve
```

**3. Ejecuta el servicio:**

```powershell
cd src/EmbeddingsService
dotnet run
```

---

### Opción C — Servicio de Windows

Para entornos locales o legacy que no usan Docker.

**1. Publica la aplicación:**

```powershell
dotnet publish src/EmbeddingsService -c Release -o C:\Services\EmbeddingsService
```

**2. Registra e inicia el servicio de Windows:**

```powershell
sc.exe create EmbeddingsService binPath= "C:\Services\EmbeddingsService\EmbeddingsService.exe" start= auto
sc.exe start EmbeddingsService
```

**3. Para detener o eliminar el servicio:**

```powershell
sc.exe stop EmbeddingsService
sc.exe delete EmbeddingsService
```

---

## ⚙️ Configuración

El servicio se configura mediante `appsettings.json` (o variables de entorno en Docker, sustituyendo `:` por `__`).

```jsonc
{
  "Ollama": {
    "BaseUrl": "http://localhost:11434",   // URL de Ollama
    "Model": "nomic-embed-text",           // Modelo de embeddings
    "RequestTimeoutSeconds": 60,
    "HighPriorityQueueCapacity": 100,      // Cap. cola inmediata; saturada → 503
    "ImmediateMaxWaitSeconds": 120,        // Timeout de peticiones inmediatas → 504
    "NormalizeVectors": false              // Normalización L2 opcional
  },
  "Worker": {
    "WorkerCount": 2,                      // Workers en background
    "QueueCapacity": 1000,
    "MaxJobRetries": 3,
    "DispatchPollIntervalSeconds": 5,
    "VisibilityTimeoutSeconds": 60,
    "RetryBackoffSeconds": [10, 30, 120],  // Backoff por reintento
    "PreemptionRequeueDelaySeconds": 2,
    "MaxBackgroundBatchSize": 16           // Textos por llamada a Ollama
  },
  "Limits": {
    "MaxInputLength": 8192,               // Caracteres máx. por texto → 400
    "MaxBatchSize": 64                    // Textos máx. por lote → 400
  },
  "Auth": {
    "Enabled": false,                     // Activar API Key (recomendado en prod.)
    "HeaderName": "X-Api-Key",
    "ApiKeys": []
  },
  "Retention": {
    "Enabled": true,
    "SweepIntervalMinutes": 60,
    "ResultPayloadTtlHours": 24,          // Vacía el vector tras N horas
    "JobTtlHours": 168,                   // Borra el job tras N horas
    "WebhookTtlHours": 72
  },
  "Webhooks": {
    "Enabled": true,
    "MaxRetries": 5,
    "SigningSecret": "<secreto-hmac>",    // Firma HMAC-SHA256 del payload
    "IncludeEmbedding": true,
    "AllowedHosts": [],                   // Lista blanca de destinos (anti-SSRF)
    "BackoffSeconds": [10, 60, 300, 1800, 7200]
  }
}
```

### Variables de entorno en Docker

En Docker, cada clave de configuración se expone como variable de entorno usando `__` como separador:

```bash
Ollama__BaseUrl=http://ollama:11434
Ollama__Model=nomic-embed-text
Auth__Enabled=true
Auth__ApiKeys__0=mi-clave-secreta
Webhooks__SigningSecret=mi-secreto-hmac
ConnectionStrings__Database=Data Source=/app/data/embeddings.db
```


---

## 📡 Uso de la API


### Generación inmediata


```bash
curl -X POST http://localhost:5265/v1/embeddings \
  -H "Content-Type: application/json" \
  -d '{"input": "El rápido zorro marrón salta sobre el perro perezoso"}'
```

**Respuesta `200 OK`:**

```json
{
  "model": "nomic-embed-text",
  "dimensions": 768,
  "embedding": [0.012, -0.045, "..."],
  "usage": { "promptTokens": 11 }
}
```

### Generación diferida (jobs)


```bash
curl -X POST http://localhost:5265/v1/embeddings/jobs \
  -H "Content-Type: application/json" \
  -d '{
    "inputs": ["primer texto", "segundo texto"],
    "callbackUrl": "https://mi-servicio.com/webhook",
    "metadata": { "ref": "documento-123" }
  }'
```

**Respuesta `202 Accepted`:**

```json
{
  "jobId": "job_01H...",
  "status": "Pending",
  "statusUrl": "/v1/embeddings/jobs/job_01H...",
  "createdAt": "2026-06-09T10:00:00Z"
}
```

### Consultar estado de un job

```bash
curl http://localhost:5265/v1/embeddings/jobs/job_01H...
```

**Respuesta `200 OK` cuando está completado:**

```json
{
  "jobId": "job_01H...",
  "status": "Completed",
  "model": "nomic-embed-text",
  "createdAt": "2026-06-09T10:00:00Z",
  "completedAt": "2026-06-09T10:00:03Z",
  "results": [
    { "input": "primer texto", "dimensions": 768, "embedding": ["..."] },
    { "input": "segundo texto", "dimensions": 768, "embedding": ["..."] }
  ],
  "metadata": { "ref": "documento-123" }
}
```

| Estado | Significado |
|--------|-------------|
| `Pending` | En cola, pendiente de procesar |
| `Processing` | Un worker lo está calculando ahora |
| `Completed` | Embedding generado y disponible |
| `Failed` | No se pudo generar tras los reintentos |

### Consultar varios jobs a la vez

```bash
curl "http://localhost:5265/v1/embeddings/jobs?ids=job_01H...,job_02H..."
```

### Registrar un webhook

```bash
curl -X PUT http://localhost:5265/v1/embeddings/jobs/job_01H.../webhook \
  -H "Content-Type: application/json" \
  -d '{"callbackUrl": "https://mi-servicio.com/nuevo-webhook"}'
```

Al completarse el job, recibirás una petición `POST` firmada con **HMAC-SHA256** en la cabecera `X-Signature: sha256=...`.

---

## 🗺️ Endpoints de la API

| Método | Ruta | Descripción |
|--------|------|-------------|
| `POST` | `/v1/embeddings` | Generación inmediata (síncrona) |
| `POST` | `/v1/embeddings/jobs` | Encolar generación diferida → `202` con `jobId` |
| `GET` | `/v1/embeddings/jobs/{jobId}` | Consultar estado y resultado de un job |
| `GET` | `/v1/embeddings/jobs?ids=a,b,c` | Consultar varios jobs por lote |
| `PUT` | `/v1/embeddings/jobs/{jobId}/webhook` | Registrar/actualizar el webhook de un job |
| `POST` | `/v1/webhooks/test` | Enviar una notificación de prueba |
| `GET` | `/health` | Liveness check |
| `GET` | `/health/ready` | Readiness check (Ollama + base de datos) |
| `GET` | `/metrics` | Métricas en formato Prometheus |
| `GET` | `/openapi/v1.json` | Especificación OpenAPI |
| `GET` | `/scalar` | UI interactiva de la API (solo en desarrollo) |

---

## 🔐 Autenticación

Por defecto la autenticación está **deshabilitada**. Para activarla en producción:

```jsonc
"Auth": {
  "Enabled": true,
  "ApiKeys": ["tu-clave-secreta-aqui"]
}
```

Todas las peticiones a `/v1/*` deben incluir la cabecera:

```
X-Api-Key: tu-clave-secreta-aqui
```

---

<div align="center">

# 🤔 ¿Programas mejor que yo?

<br/>

## *Me gusta aprender, cuéntamelo...*

<br/>

# 📬 [programomejorquetu@hotmail.com](mailto:programomejorquetu@hotmail.com)

</div>
