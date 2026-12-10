# syntax=docker/dockerfile:1

FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

# Restore dependencies as a separate cached layer
COPY src/HnHiring.Web/HnHiring.Web.csproj src/HnHiring.Web/
RUN dotnet restore src/HnHiring.Web/HnHiring.Web.csproj

# Copy source and publish Release build
COPY src/HnHiring.Web/ src/HnHiring.Web/
RUN dotnet publish src/HnHiring.Web/HnHiring.Web.csproj \
    -c Release \
    --no-restore \
    -o /app/publish \
    /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS final
WORKDIR /app

# Create writable data directory for SQLite WAL files owned by the non-root app user
RUN mkdir -p /data && chown -R $APP_UID:$APP_UID /data

COPY --from=build /app/publish .

ENV ASPNETCORE_HTTP_PORTS=8000 \
    HnHiring__DatabasePath=/data/hnhiring.db

EXPOSE 8000
VOLUME ["/data"]

USER $APP_UID

# Supports both normal web server startup and CLI subcommands (e.g. `sync --month 2026/11`)
ENTRYPOINT ["dotnet", "HnHiring.Web.dll"]
