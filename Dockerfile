# ---- Build ----
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

# Restauración cacheada por csproj.
COPY src/EmbeddingsService/EmbeddingsService.csproj src/EmbeddingsService/
RUN dotnet restore src/EmbeddingsService/EmbeddingsService.csproj

COPY src/ src/
RUN dotnet publish src/EmbeddingsService/EmbeddingsService.csproj \
    -c Release -o /app/publish /p:UseAppHost=false

# ---- Runtime ----
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS final
WORKDIR /app

# curl para el HEALTHCHECK del contenedor.
RUN apt-get update \
    && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .

# Directorio persistente para la base de datos SQLite (montar volumen aquí).
RUN mkdir -p /app/data
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    ConnectionStrings__Database="Data Source=/app/data/embeddings.db"

EXPOSE 8080

HEALTHCHECK --interval=15s --timeout=3s --start-period=20s --retries=3 \
    CMD curl -fsS http://localhost:8080/health || exit 1

ENTRYPOINT ["dotnet", "EmbeddingsService.dll"]
